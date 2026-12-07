using System.IO;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Bs1.AP.Client;

sealed record ItemNote(int Index, long Item, int Player, long Location, int Flags);

sealed record ScoutInfo(long Item, int Player, int Flags, bool Mine);

sealed class Session : IDisposable
{
    readonly Catalog _catalog;
    readonly CancellationTokenSource _stop = new();
    readonly SemaphoreSlim _send = new(1, 1);
    readonly SemaphoreSlim _grant = new(1, 1);
    readonly object _gate = new();
    readonly object _meta = new();
    readonly List<NetItem> _items = [];
    readonly HashSet<long> _checked = [];
    readonly HashSet<long> _active = [];
    readonly Dictionary<long, ScoutInfo> _scouts = [];
    readonly HashSet<long> _stripDone = [];
    readonly Queue<long> _stripQueue = new();
    readonly Queue<long> _checkWait = new();
    /* Checks pris en jeu mais pas encore CONFIRMÉS par la room. Persisté sur disque :
       la DLL n'émet chaque check qu'une fois (déjà claim/strip côté jeu). */
    readonly Dictionary<long, PendingCheck> _pending = [];
    /* Anti-perte grants : indices envoyés à la DLL mais pas encore confirmés (give_ok). */
    readonly Queue<int> _inflight = new();
    int _giveBase = -1;
    int _giveSeen;
    int _issued;
    int _pollFails;
    const int ResendAfterSeconds = 15;
    const int MaxAttempts = 3;
    const int WaitCap = 5;
    readonly Dictionary<int, string> _names = [];
    readonly Dictionary<int, string> _games = [];
    readonly Dictionary<string, Dictionary<long, string>> _foreignItems = new(StringComparer.Ordinal);
    readonly Dictionary<string, Dictionary<long, string>> _foreignPlaces = new(StringComparer.Ordinal);

    ClientWebSocket? _socket;
    TaskCompletionSource<Phrase?>? _hello;
    int _gen;
    int _team;
    int _slot;
    int _granted;
    bool _connected;
    bool _goalSent;
    bool _closing;
    bool _catchUp;
    bool _gameWasReady;
    volatile bool _inGame;
    bool _cfgSent;
    /* Emplacements dont le mod conna�t d�j� le libell� "Joueur - Objet". */
    readonly HashSet<long> _labelled = [];
    int _scopeMask = 0xFF;
    bool _stripVanilla = true;
    readonly Dictionary<long, (string Kind, string Name, int Amount)> _grants = [];
    string _seed = "";
    DateTime _grantPauseUntil = DateTime.MinValue;

    public Session(Catalog catalog) => _catalog = catalog;

    public bool Connected => _connected;
    public string Seed => _seed;
    public int SlotNumber => _slot;

    public event Action<Phrase>? Status;
    public event Action<bool>? LinkChanged;
    public event Action<string>? Log;
    public event Action<string>? ItemNotice;
    public event Action<Phrase>? Game;
    public event Action? Goal;
    public event Action<IReadOnlyList<long>>? ChecksReplaced;
    public event Action<IReadOnlyList<long>>? ChecksAdded;
    public event Action<IReadOnlyList<(string Map, string Path, string Kind, long? Id)>>? PickupsFound;
    public event Action<IReadOnlyList<ItemNote>>? ItemsReplaced;
    public event Action<ItemNote>? ItemAdded;
    public event Action? NamesReady;
    public event Action<PipeReply>? MarkersReady;
    /* checkWait, itemPending, waitCap */
    public event Action<int, int, int>? QueueChanged;

    public const int QueueCap = WaitCap;

    sealed class PendingCheck
    {
        public long Id;
        public string Map = "";
        public string Path = "";
        public string Kind = "";
        public string Seed = "";
        public int Slot = -1;
        public bool Sent;
        public DateTime SentAt;
        public int Attempts;
    }

    public void Start()
    {
        LoadPending();
        _ = Task.Run(Watch);
    }

    static string DataDir() => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "bs1ap");

    static string PendingPath() => System.IO.Path.Combine(DataDir(), "pending-checks.json");

    /* Écriture atomique : un crash en plein write ne corrompt jamais le fichier. */
    static void WriteAtomic(string path, string text)
    {
        var dir = System.IO.Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, text);
        File.Move(tmp, path, true);
    }

    void LoadPending()
    {
        try
        {
            var path = PendingPath();
            if (!File.Exists(path))
                return;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return;
            lock (_gate)
            {
                foreach (var el in doc.RootElement.EnumerateArray())
                {
                    if (!el.TryGetProperty("id", out var idEl) || !idEl.TryGetInt64(out var id))
                        continue;
                    string Str(string key) =>
                        el.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                    _pending[id] = new PendingCheck
                    {
                        Id = id,
                        Map = Str("map"),
                        Path = Str("path"),
                        Kind = Str("kind"),
                        Seed = Str("seed"),
                        Slot = el.TryGetProperty("slot", out var s) && s.TryGetInt32(out var sl) ? sl : -1,
                    };
                }
            }
            if (_pending.Count > 0)
                Log?.Invoke(Lang.TF("{0} check(s) en attente rechargé(s) depuis le disque.", _pending.Count));
        }
        catch (Exception ex)
        {
            Log?.Invoke(Lang.TF("Lecture checks en attente échouée : {0}", ex.Message));
        }
    }

    void SavePending()
    {
        try
        {
            List<Dictionary<string, object>> rows;
            lock (_gate)
            {
                rows = _pending.Values.OrderBy(p => p.Id).Select(p => new Dictionary<string, object>
                {
                    ["id"] = p.Id,
                    ["map"] = p.Map,
                    ["path"] = p.Path,
                    ["kind"] = p.Kind,
                    ["seed"] = p.Seed,
                    ["slot"] = p.Slot,
                }).ToList();
            }
            WriteAtomic(PendingPath(), JsonSerializer.Serialize(rows));
        }
        catch (Exception ex)
        {
            Log?.Invoke(Lang.TF("Sauvegarde checks en attente échouée : {0}", ex.Message));
        }
    }

    /* Multimonde terminé : remet tout à zéro pour la prochaine seed. */
    /* Everything the client remembers about one seed; called when a seed ends or a new one is joined. */
    void ResetSeedState()
    {
        lock (_gate)
        {
            _hinted.Clear();
            _labelled.Clear();
            _claimedSent.Clear();
            _undelivered.Clear();
            _inflight.Clear();
            _granted = 0;
            _issued = 0;
            _giveBase = -1;
            _lastProcessed = 0;
            _saveDue = false;
            _catchUp = false;
            _goalSent = false;
        }
        _access.Clear();
        _reloadSeen = -1;
        _gameLost = false;
        _warnMap = "";
        _visitedLast = "";
        _cfgSent = false;
        HintsChanged?.Invoke();
    }

    public async Task EndSeed(string seed)
    {
        await Disconnect(true);
        _conn = null;
        ForgetPending(seed);
        lock (_gate)
        {
            _items.Clear();
            _checked.Clear();
            _active.Clear();
            _scouts.Clear();
            _checkWait.Clear();
            _inflight.Clear();
            _undelivered.Clear();
            _granted = 0;
            _issued = 0;
            _giveBase = -1;
            _catchUp = false;
            _goalSent = false;
            _seed = "";
        }
        ResetSeedState();
        _resetGame = true;
        RaiseQueue();
    }

    /* Le mod garde en mémoire les checks émis tant que le jeu tourne : à vider quand la seed change. */
    volatile bool _resetGame;

    void NoteSeed()
    {
        try
        {
            var path = System.IO.Path.Combine(DataDir(), "last-seed.txt");
            var key = _seed + "|" + _slot;
            var old = File.Exists(path) ? File.ReadAllText(path) : "";
            if (old == key)
                return;
            if (old.Length > 0)
            {
                ResetSeedState();
                _resetGame = true;
            }
            WriteAtomic(path, key);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _resetGame = true;
        }
    }

    /* Ses checks en attente (et ceux pris hors ligne, sans seed) ne seront plus envoyés. */
    void ForgetPending(string seed)
    {
        lock (_gate)
        {
            foreach (var p in _pending.Values.Where(p => p.Seed == seed || p.Seed.Length == 0).ToList())
                _pending.Remove(p.Id);
        }
        SavePending();
    }

    /* Retire des "en attente" les checks que la room confirme. */
    void ConfirmPending(IEnumerable<long> ids)
    {
        List<long> done = [];
        lock (_gate)
        {
            foreach (var id in ids)
            {
                if (!_pending.TryGetValue(id, out var p))
                    continue;
                if (p.Seed.Length > 0 && (p.Seed != _seed || p.Slot != _slot))
                    continue;
                _pending.Remove(id);
                done.Add(id);
            }
        }
        if (done.Count == 0)
            return;
        SavePending();
        foreach (var id in done)
            Log?.Invoke(Lang.TF("Check confirmé : {0}", PlaceTitle(id)));
        RaiseQueue();
    }

    /* À la connexion : la liste serveur fait foi. Tout le reste est (re)mis en file. */
    void ReconcilePending()
    {
        var requeued = 0;
        var dropped = 0;
        var foreign = 0;
        HashSet<long> open;
        HashSet<long> done;
        lock (_gate)
        {
            open = new HashSet<long>(_active);
            done = new HashSet<long>(_checked);
            _checkWait.Clear();
            foreach (var p in _pending.Values.OrderBy(p => p.Id).ToList())
            {
                if (p.Seed.Length > 0 && (!string.Equals(p.Seed, _seed, StringComparison.Ordinal) || p.Slot != _slot))
                {
                    foreign++;
                    continue;
                }
                p.Seed = _seed;
                p.Slot = _slot;
                if (done.Contains(p.Id))
                {
                    _pending.Remove(p.Id);
                    dropped++;
                    continue;
                }
                p.Sent = false;
                p.Attempts = 0;
                _checkWait.Enqueue(p.Id);
                requeued++;
            }
        }
        SavePending();
        if (requeued > 0)
            Log?.Invoke(Lang.TF("Reconnexion : {0} check(s) non confirmé(s) à renvoyer.", requeued));
        if (dropped > 0)
            Log?.Invoke(Lang.TF("Reconnexion : {0} check(s) déjà confirmé(s) par la room.", dropped));
        if (foreign > 0)
            Log?.Invoke(Lang.TF("{0} check(s) en attente appartiennent à une autre seed/slot (conservés).", foreign));
        RaiseQueue();
    }

    /* Renvoie les checks envoyés mais jamais confirmés (paquet perdu / room lente). */
    void RequeueStale()
    {
        var now = DateTime.UtcNow;
        List<(int Try, long Id)> retried = [];
        lock (_gate)
        {
            foreach (var p in _pending.Values)
            {
                if (!p.Sent || p.Attempts >= MaxAttempts || (now - p.SentAt).TotalSeconds < ResendAfterSeconds)
                    continue;
                p.Sent = false;
                _checked.Remove(p.Id);
                _checkWait.Enqueue(p.Id);
                retried.Add((p.Attempts + 1, p.Id));
            }
        }
        /* Log hors verrou : les handlers UI ne doivent jamais tourner sous _gate. */
        foreach (var (attempt, id) in retried)
            Log?.Invoke(Lang.TF("Check non confirmé, nouvel essai {0}/{1} : {2}", attempt, MaxAttempts, PlaceTitle(id)));
    }

    /* Suivi des grants envoyés à la DLL : un grant n'est "acquis" que quand give_ok augmente. */
    void ReconcileGives(PipeReply reply)
    {
        var requeued = 0;
        lock (_gate)
        {
            var restarted = _giveBase >= 0 && (reply.GiveOk < _giveSeen || _pollFails >= 5);
            _pollFails = 0;
            if (_giveBase < 0 || restarted)
            {
                if (restarted && _inflight.Count > 0)
                {
                    var from = _inflight.Peek();
                    _granted = Math.Min(_granted, from);
                    requeued = _inflight.Count;
                }
                _inflight.Clear();
                _issued = 0;
                _giveBase = reply.GiveOk;
            }
            _giveSeen = reply.GiveOk;
            var outstanding = Math.Max(0, _giveBase + _issued - reply.GiveOk);
            var confirmed = false;
            while (_inflight.Count > outstanding)
            {
                _inflight.Dequeue();
                confirmed = true;
            }
            if (confirmed)
                _saveDue = true;
        }
        if (_saveDue)
        {
            _saveDue = false;
            SaveProgress();
        }
        if (requeued > 0)
            Log?.Invoke(Lang.TF("Jeu relancé : {0} objet(s) non livré(s) remis en file.", requeued));
    }

    /* Objets que le jeu ne peut pas recevoir : avertissement visible + liste persistée (jamais silencieux). */
    readonly List<string> _undelivered = [];

    void NoteUndelivered(string name, string reason)
    {
        lock (_gate)
            _undelivered.Add(name);
        Log?.Invoke(Lang.TF("ATTENTION : {0} reçu mais non livrable en jeu ({1}). Signale-le avec le rapport de bug.", name, Lang.T(reason)));
        SaveProgress();
    }

    /* Valeur écrite sur disque : jamais au-delà d'un grant non confirmé. */
    int SafeGranted()
    {
        lock (_gate)
            return _inflight.Count > 0 ? Math.Min(_granted, _inflight.Peek()) : _granted;
    }

    /* Après un chargement de sauvegarde plus ancienne : rejoue tous les objets reçus. */

    /* Anti-duplicate state, kept outside the game saves (ap_state_<seed>_<slot>.json): number of
       received items already processed once.  It only goes up.  Below it, a replay (death, reload)
       gives everything back except traps. */
    int _lastProcessed;
    bool _saveDue;

    string StatePath() => Path.Combine(Path.GetDirectoryName(ProgressPath())!,
        "ap_state_" + string.Concat(_seed.Where(char.IsLetterOrDigit).Take(40)) + "_" + _slot + ".json");

    void LoadState()
    {
        _lastProcessed = _granted;          /* first run with this file: everything granted so far */
        try
        {
            if (!File.Exists(StatePath()))
                return;
            using var doc = JsonDocument.Parse(File.ReadAllText(StatePath()));
            if (doc.RootElement.TryGetProperty("last_processed_index", out var value) && value.TryGetInt32(out var last))
                _lastProcessed = Math.Max(0, last);
        }
        catch (Exception ex)
        {
            Log?.Invoke(ex.Message);
        }
    }

    void SaveState()
    {
        _lastProcessed = Math.Max(_lastProcessed, SafeGranted());
        WriteAtomic(StatePath(), JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["last_processed_index"] = _lastProcessed,
        }));
    }

    /* Redon automatique apres une mort ou une sauvegarde rechargee (compteur "reload" du mod). */
    public bool AutoResync { get; set; } = true;
    int _reloadSeen = -1;
    bool _gameLost;

    void CheckReload(PipeReply reply)
    {
        if (!reply.Ok)
            return;
        var again = _reloadSeen >= 0 && reply.Reload > _reloadSeen;
        _reloadSeen = reply.Reload;
        if (_gameLost && reply.Player && reply.Map.Length > 0)
        {
            _gameLost = false;
            again = true;
        }
        if (again && AutoResync && _connected)
            ResyncGrants();
    }

    public void ResyncGrants()
    {
        lock (_gate)
        {
            _granted = 0;
            _inflight.Clear();
            _issued = 0;
            _giveBase = -1;
            _catchUp = true;
        }
        SaveProgress();
        Log?.Invoke(Lang.T("Resync inventaire : tous les objets reçus vont être redonnés."));
        RaiseQueue();
    }

    void RaiseQueue()
    {
        int checks;
        int items;
        lock (_gate)
        {
            checks = _checkWait.Count;
            items = Math.Max(0, _items.Count - _granted);
        }
        QueueChanged?.Invoke(checks, items, WaitCap);
    }

    /* Reconnexion automatique : mêmes identifiants, attente croissante, stop sur refus / déconnexion voulue. */
    (string Address, string Slot, string Password, string Uuid)? _conn;
    volatile bool _userStopped;
    volatile bool _refused;
    int _reconnecting;
    static readonly int[] ReconnectDelays = [2, 5, 15, 30, 60];

    void StartReconnect()
    {
        if (_conn is null || _userStopped || _refused || _stop.IsCancellationRequested)
            return;
        if (Interlocked.Exchange(ref _reconnecting, 1) == 1)
            return;
        _ = Task.Run(ReconnectLoop);
    }

    async Task ReconnectLoop()
    {
        try
        {
            for (var attempt = 0; !_stop.IsCancellationRequested; attempt++)
            {
                var wait = ReconnectDelays[Math.Min(attempt, ReconnectDelays.Length - 1)];
                Log?.Invoke(Lang.TF("Reconnexion dans {0} s (essai {1})…", wait, attempt + 1));
                try { await Task.Delay(TimeSpan.FromSeconds(wait), _stop.Token); }
                catch (OperationCanceledException) { return; }
                if (_userStopped || _refused || _connected || _conn is not { } c)
                    return;
                var error = await Connect(c.Address, c.Slot, c.Password, c.Uuid, auto: true);
                if (_userStopped)
                {
                    await Disconnect(false);
                    return;
                }
                if (error == null)
                {
                    Log?.Invoke(Lang.T("Reconnecté à la room."));
                    return;
                }
                if (_refused)
                    return;
                Log?.Invoke(Lang.TF("Reconnexion échouée : {0}", error.Value.Show()));
            }
        }
        finally
        {
            Interlocked.Exchange(ref _reconnecting, 0);
            /* Coupure survenue pendant qu'on finissait : on relance au lieu de rester déconnecté. */
            if (!_connected && !_userStopped && !_refused)
                StartReconnect();
        }
    }

    public async Task<Phrase?> Connect(string address, string slot, string password, string uuid, bool auto = false)
    {
        await Disconnect(false);
        if (!auto)
        {
            _userStopped = false;
            _refused = false;
        }
        _conn = (address, slot, password, uuid);
        _hello =new TaskCompletionSource<Phrase?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var gen = _gen;
        _connectSent = false;
        _goalSent = false;
        ClientWebSocket? opened = null;
        Exception? last = null;
        try
        {
            foreach (var uri in Candidates(address))
            {
                var ws = new ClientWebSocket();
                ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
                try
                {
                    using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                    using var linked = CancellationTokenSource.CreateLinkedTokenSource(limit.Token, _stop.Token);
                    await ws.ConnectAsync(uri, linked.Token);
                    opened = ws;
                    break;
                }
                catch (Exception ex)
                {
                    last = ex;
                    ws.Dispose();
                }
            }
        }
        catch (Exception ex)
        {
            return Phrase.Of("Adresse invalide : {0}", ex.Message);
        }

        if (opened == null)
        {
            return last == null
                ? Phrase.Of("Impossible de joindre la room : adresse invalide")
                : Phrase.Of("Impossible de joindre la room : {0}", last.Message);
        }

        _socket = opened;
        _ = Task.Run(() => ReadLoop(gen, slot, password, uuid));
        try
        {
            var error = await _hello.Task.WaitAsync(TimeSpan.FromSeconds(20), _stop.Token);
            if (error is Phrase phrase && phrase.French != "fermé")
            {
                await Disconnect(false);
                return phrase;
            }
            return null;
        }
        catch (TimeoutException)
        {
            await Disconnect(false);
            return Phrase.Of("La room ne répond pas.");
        }
    }

    public async Task Disconnect(bool announce)
    {
        if (announce)
            _userStopped = true;
        _gen++;
        _closing = true;
        var was = _connected;
        _connected = false;
        var ws = _socket;
        _socket = null;
        if (ws != null)
        {
            try { ws.Abort(); } catch (Exception) { }
            try { ws.Dispose(); } catch (Exception) { }
        }
        _hello?.TrySetResult(announce ? null : Phrase.Of("fermé"));
        _closing = false;
        if (was)
        {
            SaveProgress();
            LinkChanged?.Invoke(false);
        }
        if (announce)
            Status?.Invoke(Phrase.Of("Déconnecté"));
        await Task.CompletedTask;
    }

    bool _connectSent;

    public async Task<IReadOnlyList<long>> SendChecks(IReadOnlyCollection<long> ids)
    {
        if (!_connected)
            throw new InvalidOperationException(Lang.T("Pas connecté à la room."));
        var fresh = new List<long>();
        lock (_gate)
        {
            foreach (var id in ids)
            {
                if (_checked.Add(id))
                    fresh.Add(id);
            }
        }
        if (fresh.Count == 0)
            return Array.Empty<long>();
        try
        {
            var locations = new JsonArray();
            foreach (var id in fresh)
                locations.Add(id);
            var packet = new JsonObject { ["cmd"] = "LocationChecks", ["locations"] = locations };
            await Send(new JsonArray(packet).ToJsonString());
            ChecksAdded?.Invoke(fresh);
            return fresh;
        }
        catch
        {
            lock (_gate)
            {
                foreach (var id in fresh)
                    _checked.Remove(id);
            }
            throw;
        }
    }

    public string ItemTitle(long itemId)
    {
        var name = _catalog.ItemName(itemId);
        return name.Length > 0 ? name : Lang.TF("objet {0}", itemId);
    }

    public string ItemKind(long itemId, int flags)
    {
        var kind = _catalog.Kind(itemId);
        if (kind.Length > 0)
            return kind;
        if ((flags & 1) != 0)
            return "progression";
        if ((flags & 2) != 0)
            return "useful";
        if ((flags & 4) != 0)
            return "trap";
        return "filler";
    }

    public string FoundLine(int player, long location)
    {
        if (location < 0)
            return Lang.T("départ");
        var who = player == _slot ? Lang.T("toi") : PlayerName(player);
        var where = LocationTitle(player, location);
        return where.Length == 0 ? Lang.TF("par {0}", who) : who + " · " + where;
    }

    /* Format unique d'un objet AP : [Joueur] - [Objet]. */
    public string ApLabel(int player, string item) => PlayerName(player) + " - " + item;

    public string PlayerName(int slot)
    {
        lock (_meta)
        {
            if (_names.TryGetValue(slot, out var name) && name.Length > 0)
                return name;
        }
        return slot == 0 ? Lang.T("Serveur") : Lang.TF("Joueur {0}", slot);
    }

    public void Dispose()
    {
        _stop.Cancel();
        try { _socket?.Abort(); } catch (Exception) { }
        try { _socket?.Dispose(); } catch (Exception) { }
    }

    async Task ReadLoop(int gen, string slot, string password, string uuid)
    {
        try
        {
            while (gen == _gen && _socket?.State == WebSocketState.Open)
            {
                var text = await Receive(gen);
                if (gen != _gen)
                    return;
                using var doc = JsonDocument.Parse(text);
                if (doc.RootElement.ValueKind != JsonValueKind.Array)
                    continue;
                foreach (var packet in doc.RootElement.EnumerateArray())
                {
                    if (await Handle(gen, packet, slot, password, uuid))
                        continue;
                    try { _socket?.Abort(); } catch (Exception) { }
                    return;
                }
            }
        }
        catch (Exception ex) when (gen == _gen && !_stop.IsCancellationRequested)
        {
            if (_hello?.Task.IsCompleted == false)
                _hello.TrySetResult(Phrase.Of("Connexion interrompue : {0}", ex.Message));
            else if (_connected)
                Log?.Invoke(ex.Message);
        }
        finally
        {
            if (gen == _gen)
            {
                var was = _connected;
                _connected = false;
                if (was)
                {
                    LinkChanged?.Invoke(false);
                    if (!_closing)
                    {
                        Status?.Invoke(Phrase.Of("Connexion perdue"));
                        StartReconnect();
                    }
                }
            }
        }
    }

    async Task<bool> Handle(int gen, JsonElement packet, string slot, string password, string uuid)
    {
        var cmd = packet.TryGetProperty("cmd", out var cmdEl) ? cmdEl.GetString() : null;
        switch (cmd)
        {
            case "RoomInfo" when !_connectSent:
                if (packet.TryGetProperty("seed_name", out var seed))
                    _seed = seed.GetString() ?? "";
                _connectSent = true;
                await Send(ConnectPacket(slot, password, uuid));
                break;
            case "ConnectionRefused":
                _refused = true;
                _hello?.TrySetResult(Refusal(packet));
                return false;
            case "Connected":
                if (!await HandleConnected(packet))
                    return false;
                break;
            case "ReceivedItems":
                await ApplyItems(packet);
                await ConsiderGoal();
                /* Toujours 1 grant / tour — burst PE = crash BioshockHD. */
                await FlushGrants(oneOnly: true);
                break;
            case "LocationInfo":
                ApplyScouts(packet);
                break;
            case "RoomUpdate":
                /* RoomUpdate = delta : on fusionne, on ne remplace surtout pas. */
                if (packet.TryGetProperty("checked_locations", out _))
                    MergeChecks(ReadIds(packet, "checked_locations"));
                break;
            case "Retrieved":
                ReadGoal(packet);
                break;
            case "SetReply":
                if (packet.TryGetProperty("key", out var key) && key.GetString() == HintKey()
                    && packet.TryGetProperty("value", out var value))
                    ReadHints(value);
                break;
            case "DataPackage":
                ReadPackage(packet);
                NamesReady?.Invoke();
                break;
            case "PrintJSON":
                var line = Print(packet);
                if (line.Length > 0)
                {
                    Log?.Invoke(line);
                    if (IsItemPrint(packet))
                        ItemNotice?.Invoke(line);
                }
                break;
            case "InvalidPacket":
                var why = packet.TryGetProperty("text", out var text) ? text.GetString() : "paquet refusé";
                Log?.Invoke(why ?? Lang.T("paquet refusé"));
                break;
        }
        return gen == _gen;
    }

    async Task<bool> HandleConnected(JsonElement packet)
    {
        _team = packet.GetProperty("team").GetInt32();
        _slot = packet.GetProperty("slot").GetInt32();
        ReadPlayers(packet);
        var game = GameOf(_slot);
        if (game.Length > 0 && !string.Equals(game, _catalog.Game, StringComparison.Ordinal))
        {
            _refused = true;
            _hello?.TrySetResult(Phrase.Of("Ce slot joue à « {0} », pas à {1}.", game, _catalog.Game));
            return false;
        }
        NoteSeed();
        LoadProgress();
        LoadState();
        lock (_gate)
        {
            _items.Clear();
            _checked.Clear();
            _active.Clear();
            _scouts.Clear();
            _hinted.Clear();
        }
        HintsChanged?.Invoke();
        ReadGrantSlot(packet);
        _cfgSent = false;
        _connected = true;
        ReplaceChecks(ReadIds(packet, "checked_locations"));
        SetActive(ReadIds(packet, "missing_locations"), ReadIds(packet, "checked_locations"));
        ReconcilePending();
        Status?.Invoke(Phrase.Of("Connecté · {0}", _seed.Length == 0 ? new Tr("room") : _seed));
        LinkChanged?.Invoke(true);
        _hello?.TrySetResult(null);
        await Send(GetPacket());
        await Send(new JsonArray(new JsonObject { ["cmd"] = "SetNotify", ["keys"] = new JsonArray(HintKey()) }).ToJsonString());
        var games = OtherGames();
        if (games.Count > 0)
            await Send(DataPacket(games));
        await RequestScouts();
        /* Force la file ReceivedItems complète (objets reçus hors ligne). */
        try { await Send("[{\"cmd\":\"Sync\"}]"); }
        catch (Exception ex) { Log?.Invoke(ex.Message); }
        return true;
    }

    /* Cles de niveau (option level_keys) : map -> id de l'item exige. */
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, long> _access = new();
    DateTime _bounceAt;

    static readonly string[] StoryMaps =
        ["1-Medical", "2-Fisheries", "2-SubBay", "3-Arcadia", "3-Market", "4-Recreation",
         "5-Hephaestus", "5-Ryan", "6-Resi", "6-Slums", "7-Science"];

    /* Niveau ou se trouve le joueur (dernier niveau vu en jeu) et accessibilite d'un niveau, comme dans l'apworld :
       chaque passage de l'histoire exige ses objets (Rules.py) et, avec level_keys, la cle du niveau. */
    public string LiveMap { get; private set; } = "";

    public int ItemCount
    {
        get { lock (_gate) return _items.Count; }
    }

    public string RegionOfMap(string map) => _catalog.Places.FirstOrDefault(p => p.Map == map)?.Region ?? "";

    static readonly Dictionary<string, string[]> RegionItemReqs = new()
    {
        ["Neptune's Bounty"] = ["Telekinesis"],
        ["Smuggler's Hideout"] = ["Incineration", "Research Camera"],
    };

    public bool RegionAccessible(string region)
    {
        var order = _catalog.Regions;
        var target = -1;
        for (var i = 0; i < order.Count; i++)
            if (order[i] == region)
                target = i;
        if (target < 0)
            return true;
        HashSet<string> owned;
        lock (_gate)
            owned = _items.Select(item => _catalog.ItemName(item.Item)).ToHashSet();
        var hasItems = owned.Count > 0;
        for (var i = 1; i <= target; i++)
        {
            var name = order[i];
            if (hasItems && RegionItemReqs.TryGetValue(name, out var reqs) && reqs.Any(r => !owned.Contains(r)))
                return false;
            var map = _catalog.Places.FirstOrDefault(p => p.Region == name)?.Map;
            if (map != null && Locked(map))
                return false;
        }
        return true;
    }

    public bool Locked(string map)
    {
        if (!_access.TryGetValue(map, out var key))
            return false;
        lock (_gate)
            return _items.Count > 0 && !_items.Exists(item => item.Item == key);
    }

    /* Avertissement AVANT de changer de niveau : le niveau suivant de l'histoire n'a pas encore sa cle.
       Affiche en arrivant dans un niveau, puis rappele toutes les 2 minutes. */
    public event Action<string>? KeyWarning;
    string _warnMap = "";
    DateTime _warnAt;

    void WarnKeys(string map)
    {
        var at = Array.IndexOf(StoryMaps, map);
        if (at < 0 && map != "1-Welcome")
            return;
        var next = StoryMaps.Skip(at + 1).Take(2).FirstOrDefault(m => _access.ContainsKey(m));
        if (next == null || !Locked(next) || Locked(map))
        {
            _warnMap = "";
            return;
        }
        if (_warnMap == map && DateTime.UtcNow < _warnAt)
            return;
        _warnMap = map;
        _warnAt = DateTime.UtcNow.AddMinutes(2);
        var name = _catalog.Places.FirstOrDefault(p => p.Map == next)?.Region ?? next;
        KeyWarning?.Invoke(Lang.TF("Attention : tu n'as pas la clé de {0}. Ne change pas de niveau.", name));
    }

    /* Exit zones.  The game files do not tell the mod where level exits are, so they are learnt: the last
       position seen in a level before it changed to another one is the exit towards that level.
       While the player stands near the exit of a level whose key is missing, a message stays on screen. */
    public event Action<string?>? KeyZone;
    const float ZoneRadius = 1500f;
    Dictionary<string, float[]>? _exits;
    string _exitMap = "";
    float[] _exitPos = [0, 0, 0];
    string? _zoneText;

    static string ExitsPath() => Path.Combine(DataDir(), "level-exits.json");

    void ShowZone(string? text)
    {
        if (text == _zoneText)
            return;
        _zoneText = text;
        KeyZone?.Invoke(text);
    }

    void TrackExit(PipeReply reply)
    {
        if (_exits == null)
        {
            try { _exits = JsonSerializer.Deserialize<Dictionary<string, float[]>>(File.ReadAllText(ExitsPath())); }
            catch (Exception) { }
            _exits ??= [];
        }
        var map = reply.Map;
        if (_exitMap.Length > 0 && _exitMap != map && !Locked(_exitMap))   /* leaving a locked level = sent back */
        {
            var from = Array.IndexOf(StoryMaps, _exitMap);
            var to = Array.IndexOf(StoryMaps, map);
            /* neighbours only: loading a save can jump between any two levels */
            if (from >= 0 && to >= 0 && Math.Abs(from - to) <= 2)
            {
                _exits[_exitMap + ">" + map] = _exitPos;
                try { WriteAtomic(ExitsPath(), JsonSerializer.Serialize(_exits)); }
                catch (Exception ex) { Log?.Invoke(ex.Message); }
            }
        }
        _exitMap = map;
        _exitPos = [reply.PlayerX, reply.PlayerY, reply.PlayerZ];
        string? text = null;
        foreach (var (key, pos) in _exits)
        {
            var sep = key.IndexOf('>');
            if (sep < 0 || pos.Length < 3 || key[..sep] != map || !Locked(key[(sep + 1)..]))
                continue;
            float dx = pos[0] - reply.PlayerX, dy = pos[1] - reply.PlayerY, dz = pos[2] - reply.PlayerZ;
            if (dx * dx + dy * dy + dz * dz > ZoneRadius * ZoneRadius)
                continue;
            var next = key[(sep + 1)..];
            var name = _catalog.Places.FirstOrDefault(p => p.Map == next)?.Region ?? next;
            text = Lang.TF("Accès fermé : il te manque la clé de {0}.", name);
            break;
        }
        ShowZone(text);
    }

    /* Option "checks oublies" : en passant au niveau suivant, envoie tous les checks restants du niveau quitte. */
    public bool SendForgottenChecks { get; set; }
    string _forgetMap = "";

    static readonly string[] ForwardMaps =
        ["0-Lighthouse", "1-Welcome", "1-Medical", "2-Fisheries", "2-SubBay", "3-Arcadia", "3-Market", "4-Recreation",
         "5-Hephaestus", "5-Ryan", "6-Resi", "6-Slums", "7-Science", "7-Gauntlet", "7-BossFight"];

    async Task SendForgotten(string map)
    {
        var left = _forgetMap;
        _forgetMap = map;
        if (!SendForgottenChecks || left == map || Locked(left) || Locked(map))
            return;
        var from = Array.IndexOf(ForwardMaps, left);
        var to = Array.IndexOf(ForwardMaps, map);
        /* seulement vers l'avant et vers un voisin : charger une sauvegarde peut sauter n'importe ou */
        if (from < 0 || to <= from || to - from > 2)
            return;
        List<(string Map, string Path, string Kind, long? Id)> rows =
            _catalog.Places.Where(p => p.Map == left && CanForce(p.Id))
                .Select(p => (p.Map, p.Path, "force", (long?)p.Id)).ToList();
        if (rows.Count == 0)
            return;
        var name = _catalog.Places.First(p => p.Map == left).Region;
        Log?.Invoke(Lang.TF("{0} check(s) oubli\u00e9(s) dans {1} : envoi automatique.", rows.Count, name));
        await IngestChecks(rows);
    }

    /* Niveau sans cle : retour au dernier niveau ouvert (jamais SubBay, sans retour dans l'histoire). */
    async Task EnforceKeys(string map)
    {
        if (DateTime.UtcNow < _bounceAt || !Locked(map))
            return;
        var back = StoryMaps.Take(Array.IndexOf(StoryMaps, map))
            .LastOrDefault(m => m is not ("2-SubBay" or "5-Ryan") && !Locked(m));
        if (back == null)
            return;
        _bounceAt = DateTime.UtcNow.AddSeconds(20);
        var locked = _catalog.Places.FirstOrDefault(p => p.Map == map)?.Region ?? map;
        KeyWarning?.Invoke(Lang.TF("Accès refusé : il te manque la clé de {0}. Retour en arrière.", locked));
        var reply = await Task.Run(() => GamePipe.Warp(back));
        Log?.Invoke(Lang.TF(reply.Ok ? "Niveau {0} verrouill\u00e9 : retour vers {1}."
            : "Niveau {0} verrouill\u00e9 : retour vers {1} impossible, mets le mod \u00e0 jour.", map, back));
    }

    void ReadGrantSlot(JsonElement packet)
    {
        _grants.Clear();
        _access.Clear();
        _scopeMask = 0xFF;
        _stripVanilla = true;
        try
        {
            if (!packet.TryGetProperty("slot_data", out var data))
                return;
            if (data.TryGetProperty("scope_mask", out var scope) && scope.TryGetInt32(out var mask))
                _scopeMask = mask;
            if (data.TryGetProperty("access", out var access) && access.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in access.EnumerateObject())
                    if (prop.Value.TryGetInt64(out var key))
                        _access[prop.Name] = key;
            }
            if (data.TryGetProperty("strip_vanilla", out var strip))
            {
                if (strip.ValueKind == JsonValueKind.False)
                    _stripVanilla = false;
                else if (strip.ValueKind == JsonValueKind.True)
                    _stripVanilla = true;
                else if (strip.TryGetInt32(out var n))
                    _stripVanilla = n != 0;
            }
            if (!data.TryGetProperty("grant", out var table) || table.ValueKind != JsonValueKind.Object)
                return;
            foreach (var prop in table.EnumerateObject())
            {
                if (!long.TryParse(prop.Name, out var id) || prop.Value.ValueKind != JsonValueKind.Array)
                    continue;
                var rows = prop.Value.EnumerateArray().ToList();
                var kind = rows.Count > 0 ? rows[0].GetString() ?? "none" : "none";
                var name = rows.Count > 1 ? rows[1].GetString() ?? "" : "";
                var amount = 1;
                if (rows.Count > 2 && rows[2].TryGetInt32(out var a))
                    amount = a;
                _grants[id] = (kind, name, amount);
            }
        }
        catch (Exception)
        {
        }
    }

    async Task ApplyItems(JsonElement packet)
    {
        var index = packet.TryGetProperty("index", out var indexEl) && indexEl.TryGetInt32(out var at) ? at : 0;
        var batch = new List<NetItem>();
        if (packet.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
        {
            foreach (var el in items.EnumerateArray())
                batch.Add(ReadItem(el));
        }

        List<ItemNote>? reset = null;
        var fresh = new List<ItemNote>();
        var gap = false;
        var pending = 0;
        lock (_gate)
        {
            if (index == 0)
            {
                _items.Clear();
                _items.AddRange(batch);
                if (_granted > _items.Count)
                    _granted = _items.Count;
                reset = NotesLocked();
            }
            else if (index > _items.Count)
            {
                gap = true;
            }
            else
            {
                var skip = _items.Count - index;
                for (var i = skip; i < batch.Count; i++)
                {
                    _items.Add(batch[i]);
                    fresh.Add(NoteLocked(_items.Count, _items[^1]));
                }
            }
            pending = Math.Max(0, _items.Count - _granted);
        }
        if (gap)
        {
            try { await Send("[{\"cmd\":\"Sync\"}]"); }
            catch (Exception ex) { Log?.Invoke(ex.Message); }
            return;
        }
        if (reset != null)
            ItemsReplaced?.Invoke(reset);
        else
        {
            foreach (var note in fresh)
                ItemAdded?.Invoke(note);
        }
        if (pending > 0)
        {
            _catchUp = true;
            Log?.Invoke(Lang.TF("Rattrapage : {0} objet(s) en attente (reçus hors ligne).", pending));
        }
        RaiseQueue();
    }

    async Task ConsiderGoal()
    {
        if (_goalSent)
            return;
        bool have;
        lock (_gate)
            have = _items.Exists(item => _catalog.IsGoal(item.Item));
        if (!have)
            return;
        await ConsiderVictory();
    }

    /* La mort de Fontaine n'est pas toujours detectee : le joueur peut declarer la fin lui-meme. */
    public async Task DeclareVictory()
    {
        if (!_connected)
        {
            Log?.Invoke(Lang.T("Connecte-toi au serveur avant d'envoyer l'objectif."));
            return;
        }
        _goalSent = false;
        await ConsiderVictory();
    }

    async Task ConsiderVictory()
    {
        if (_goalSent)
            return;
        _goalSent = true;
        try
        {
            await Send("[{\"cmd\":\"StatusUpdate\",\"status\":30}]");
            Goal?.Invoke();
            Log?.Invoke(Lang.T("Objectif atteint."));
        }
        catch (Exception ex)
        {
            _goalSent = false;
            Log?.Invoke(Lang.TF("Objectif non enregistré : {0}", ex.Message));
        }
    }

    async Task FlushGrants(bool oneOnly = false)
    {
        if (!_connected || !await _grant.WaitAsync(0, _stop.Token))
            return;
        var dirty = false;
        var gave = 0;
        /* En rattrapage on remplit la file de la DLL d'un coup ; elle espace elle-meme les dons (~100ms). */
        var burst = _catchUp ? WaitCap - 1 : 1;
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                NetItem item;
                lock (_gate)
                {
                    if (_granted > _items.Count)
                        _granted = _items.Count;
                    if (_granted >= _items.Count)
                    {
                        _catchUp = false;
                        break;
                    }
                    item = _items[_granted];
                }
                var info = _catalog.Find(item.Item);
                var label = info?.Name ?? item.Item.ToString();
                if (!_grants.TryGetValue(item.Item, out var g))
                    g = ("none", "", 0);
                if (string.Equals(g.Kind, "none", StringComparison.OrdinalIgnoreCase)
                    || (string.IsNullOrEmpty(g.Name) && g.Kind is "class" or ""))
                {
                    lock (_gate) _granted++;
                    dirty = true;
                    Log?.Invoke(Lang.TF("Reçu {0}", label));
                    continue;
                }
                /* Menu ou chargement : la classe peut être absente, l'objet serait perdu. */
                if (!_inGame)
                    break;
                var replay = _granted < _lastProcessed;
                /* after a death or a reload everything is given back at once; only traps are not replayed */
                if (replay && (info?.Kind == "trap" || string.Equals(g.Kind, "trap", StringComparison.OrdinalIgnoreCase)))
                {
                    lock (_gate) _granted++;
                    dirty = true;
                    continue;
                }
                var cls = g.Name;
                if (cls.Contains('|'))
                {
                    /* Amélioration progressive : la Nième copie reçue donne le Nième niveau. */
                    var chain = cls.Split('|');
                    int nth;
                    lock (_gate)
                        nth = _items.Take(_granted).Count(other => other.Item == item.Item);
                    cls = chain[Math.Min(nth, chain.Length - 1)];
                }
                var reply = await Task.Run(() => GamePipe.Grant(g.Kind, cls, g.Amount));
                if (!reply.Ok)
                {
                    if (reply.Error is "name" or "class")
                    {
                        lock (_gate) _granted++;
                        dirty = true;
                        NoteUndelivered(label, "classe absente");
                        continue;
                    }
                    if (reply.Error.Contains("full", StringComparison.OrdinalIgnoreCase))
                    {
                        Log?.Invoke(Lang.TF("File items jeu pleine ({0}/{1}) — attente.", WaitCap, WaitCap));
                        _grantPauseUntil = DateTime.UtcNow.AddMilliseconds(250);
                    }
                    break;
                }
                lock (_gate)
                {
                    _inflight.Enqueue(_granted);
                    _issued++;
                    _granted++;
                }
                dirty = true;
                gave++;
                int left;
                lock (_gate) left = Math.Max(0, _items.Count - _granted);
                Log?.Invoke(Lang.TF("Reçu {0} · file {1}", label, left));
                if (gave >= burst || oneOnly)
                    break;
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (dirty)
                SaveProgress();
            lock (_gate)
            {
                if (_granted >= _items.Count)
                    _catchUp = false;
            }
            RaiseQueue();
            _grant.Release();
        }
    }

    async Task Watch()
    {
        while (!_stop.IsCancellationRequested)
        {
            PipeReply reply;
            try
            {
                reply = await Task.Run(GamePipe.Poll);
            }
            catch (Exception ex)
            {
                reply = PipeReply.Fail(ex.Message);
            }
            if (_stop.IsCancellationRequested)
                return;
            Game?.Invoke(GamePhrase(reply));
            MarkersReady?.Invoke(reply);
            /* Jeu fermé ou relancé : il faudra renvoyer la config (portée + remplacement du loot). */
            if (!reply.Ok)
            {
                _cfgSent = false;
                _visitedLast = "";
                _forgetMap = "";
            }
            if (reply.Ok && reply.Proto >= 2 && _resetGame)
            {
                /* La réponse en main date de l'ancienne seed : on l'ignore. */
                var done = await Task.Run(GamePipe.Reset);
                if (done.Ok)
                    _resetGame = false;
            }
            else if (reply.Ok && reply.Proto >= 2)
            {
                if (_connected && !_cfgSent)
                {
                    var cfg = await Task.Run(() => GamePipe.CfgScope(_scopeMask, _stripVanilla));
                    _cfgSent = cfg.Ok;
                    lock (_gate)
                    {
                        _labelled.Clear();
                        _claimedSent.Clear();
                    }
                }
                if (_connected)
                {
                    await SendLabels();
                    await SendClaims();
                }
                _inGame = reply.Player && reply.Map.Length > 0;
                if (_inGame)
                    LiveMap = reply.Map;
                if (_inGame && _connected)
                    NoteVisited(reply.Map);
                if (_inGame && _connected)
                    await EnforceKeys(reply.Map);
                if (_inGame && _connected)
                    WarnKeys(reply.Map);
                if (_inGame && _connected)
                    TrackExit(reply);
                if (_inGame && _connected)
                    await SendForgotten(reply.Map);
                else
                    ShowZone(null);
                ReconcileGives(reply);
                CheckReload(reply);
                await IngestChecks(CollectPickups(reply));
                if (reply.Victory && _connected && !_goalSent)
                    await ConsiderVictory();
                if (!_gameWasReady && _connected)
                {
                    int pending;
                    lock (_gate)
                        pending = Math.Max(0, _items.Count - _granted);
                    if (pending > 0)
                    {
                        _catchUp = true;
                        Log?.Invoke(Lang.TF("Jeu prêt — rattrapage de {0} objet(s).", pending));
                    }
                }
                _gameWasReady = true;
                if (_connected && DateTime.UtcNow >= _grantPauseUntil)
                    await FlushGrants();
            }
            else
            {
                _gameWasReady = false;
                _inGame = false;
                ShowZone(null);
                _pollFails++;
                if (_pollFails >= 5 && _reloadSeen >= 0)
                    _gameLost = true;          /* jeu quitte : tout redonner a la prochaine partie */
            }
            /* Hors du bloc "jeu prêt" : les checks persistés partent même si le jeu est fermé. */
            try { await DrainChecks(); }
            catch (Exception ex) { Log?.Invoke(Lang.TF("Envoi check échoué : {0}", ex.Message)); }
            /* Catch-up lent : laisse la DLL digérer GiveItemClass (~550ms). */
            try { await Task.Delay(_catchUp ? 250 : 200, _stop.Token); }
            catch (OperationCanceledException) { return; }
        }
    }

    /* Le check est déjà claim côté DLL (émis une seule fois) : on le persiste AVANT tout envoi,
       connecté ou non. Il ne quitte le disque que quand la room le confirme. */
    public bool AutoSave { get; set; }

    async Task IngestChecks(List<(string Map, string Path, string Kind, long? Id)> found)
    {
        if (found.Count == 0)
            return;
        foreach (var row in found.Where(r => r.Id is null).Take(3))
            Log?.Invoke(Lang.TF("Check inconnu (catalog) : {0} - {1}", row.Map, row.Path));
        var added = 0;
        lock (_gate)
        {
            foreach (var row in found)
            {
                if (row.Id is not long id || _pending.ContainsKey(id))
                    continue;
                if (_connected && _checked.Contains(id))
                    continue;
                _pending[id] = new PendingCheck
                {
                    Id = id,
                    Map = row.Map,
                    Path = row.Path,
                    Kind = row.Kind,
                    Seed = _connected ? _seed : "",
                    Slot = _connected ? _slot : -1,
                };
                if (_connected)
                    _checkWait.Enqueue(id);
                added++;
            }
        }
        if (added > 0)
            SavePending();
        /* Ack DLL seulement après persistance : sinon elle rejoue le check au poll suivant. */
        foreach (var row in found)
        {
            var (map, path) = (row.Map, row.Path);
            try { await Task.Run(() => GamePipe.Ack(map, path)); }
            catch (Exception) { /* DLL sans op ack : elle vide déjà sa queue */ }
        }
        if (added == 0)
            return;
        Log?.Invoke(_connected
            ? Lang.TF("{0} check(s) en attente d'envoi (sauvegardé(s)).", added)
            : Lang.TF("Hors ligne : {0} check(s) gardé(s) sur disque, envoi à la reconnexion.", added));
        RaiseQueue();
    }

    /* Envoi manuel d'un check bloque en jeu : meme chemin qu'un ramassage (disque, serveur, claim DLL). */
    public bool CanForce(long id)
    {
        lock (_gate)
            return _connected && !_checked.Contains(id) && (_active.Count == 0 || _active.Contains(id));
    }

    /* Checks encore ouverts a moins de `radius` unites du joueur, d'apres les marqueurs du mod. */
    public List<long> NearbyChecks(PipeReply reply, float radius)
    {
        var found = new List<long>();
        foreach (var mark in reply.Markers)
        {
            float dx = mark.X - reply.PlayerX, dy = mark.Y - reply.PlayerY, dz = mark.Z - reply.PlayerZ;
            if (mark.Map != reply.Map || dx * dx + dy * dy + dz * dz > radius * radius)
                continue;
            /* un conteneur compte aussi pour son meuble ("TrashCan.Container" et "TrashCan") */
            var dot = mark.Path.LastIndexOf('.');
            foreach (var path in dot > 0 ? new[] { mark.Path, mark.Path[..dot] } : new[] { mark.Path })
                if (_catalog.TryPlaceStrict(mark.Map, path, out var id) && CanForce(id) && !found.Contains(id))
                    found.Add(id);
        }
        return found;
    }

    public async Task<bool> ForceCheck(Place place)
    {
        if (!CanForce(place.Id))
            return false;
        await IngestChecks([(place.Map, place.Path, "force", place.Id)]);
        return true;
    }

    async Task DrainChecks()
    {
        if (!_connected)
            return;
        RequeueStale();
        List<long> batch = [];
        var outside = 0;
        lock (_gate)
        {
            while (batch.Count < WaitCap && _checkWait.Count > 0)
            {
                var id = _checkWait.Dequeue();
                if (!_pending.ContainsKey(id) || batch.Contains(id))
                    continue;
                /* Emplacement absent de cette seed (portée) : le serveur AP plante et coupe
                   la connexion si on l'envoie. On le jette. */
                if (_active.Count > 0 && !_active.Contains(id))
                {
                    _pending.Remove(id);
                    outside++;
                    continue;
                }
                batch.Add(id);
            }
        }
        if (outside > 0)
        {
            SavePending();
            Log?.Invoke(Lang.TF("{0} ramassage(s) hors de la portée de cette seed : ignoré(s).", outside));
        }
        if (batch.Count == 0)
            return;
        IReadOnlyList<long> sent;
        try
        {
            /* Un seul paquet LocationChecks pour tout le lot. */
            sent = await SendChecks(batch);
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                foreach (var id in batch)
                {
                    if (_pending.ContainsKey(id))
                        _checkWait.Enqueue(id);
                }
            }
            Log?.Invoke(Lang.TF("Envoi check échoué : {0}", ex.Message));
            return;
        }

        var rows = new List<(string Map, string Path, string Kind, long? Id)>();
        lock (_gate)
        {
            foreach (var id in batch)
            {
                if (!_pending.TryGetValue(id, out var p))
                    continue;
                if (!sent.Contains(id))
                {
                    /* Déjà connu de la room : rien à renvoyer. */
                    if (!p.Sent)
                        _pending.Remove(id);
                    continue;
                }
                var first = p.Attempts == 0;
                p.Sent = true;
                p.SentAt = DateTime.UtcNow;
                p.Attempts++;
                if (first)
                    rows.Add((p.Map, p.Path, p.Kind, id));
            }
        }
        SavePending();
        if (sent.Count == 0)
            return;
        foreach (var id in sent)
            Log?.Invoke(Lang.TF("Check envoyé (attente confirmation) : {0}", PlaceTitle(id)));
        int waitLeft;
        lock (_gate) waitLeft = _checkWait.Count;
        if (waitLeft > 0)
            Log?.Invoke(Lang.TF("File checks : {0} en attente", waitLeft));
        RaiseQueue();
        if (rows.Count == 0)
            return;
        PickupsFound?.Invoke(rows);
        await ApplyCheckScouts(rows);
        SaveProgress();
        _grantPauseUntil = DateTime.UtcNow.AddMilliseconds(1200);
    }

    List<(string Map, string Path, string Kind, long? Id)> CollectPickups(PipeReply reply)
    {
        var found = new List<(string Map, string Path, string Kind, long? Id)>();
        /* 5 polls/s : rien à faire (et surtout aucune copie de 2875 ids) quand il n'y a pas de check. */
        if (reply.Checks.Count == 0)
            return found;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Add(string map, string path, string kind)
        {
            if (map.Length == 0 || path.Length == 0)
                return;
            var key = map + "\n" + path;
            if (!seen.Add(key))
                return;
            long? id = null;
            if (_catalog.TryPlaceStrict(map, path, out var place))
                id = place;
            found.Add((map, path, kind, id));
        }

        foreach (var (map, path, kind) in reply.Checks)
            Add(map, path, kind);
        return found;
    }

    /* Après envoi : journalise le scout et claim l'emplacement côté DLL. */
    async Task ApplyCheckScouts(List<(string Map, string Path, string Kind, long? Id)> rows)
    {
        var needScout = new List<long>();
        foreach (var row in rows)
        {
            if (row.Id is long id)
            {
                ScoutInfo? scout;
                lock (_gate)
                    _scouts.TryGetValue(id, out scout);
                if (scout == null)
                    needScout.Add(id);
                else if (scout.Mine)
                    Log?.Invoke(Lang.TF("Scout à toi {0} : {1}", PlaceTitle(id), ItemTitleFor(scout.Player, scout.Item)));
                else
                    Log?.Invoke(Lang.TF("Scout foreign {0} : {1} pour {2}",
                        PlaceTitle(id), ItemTitleFor(scout.Player, scout.Item), PlayerName(scout.Player)));
            }
            await ClaimWorld(row);
        }
        if (needScout.Count > 0)
            await ScoutLocations(needScout);
    }

    /* Par petits lots, pour ne pas retarder le poll. */
    /* Checks deja faits (connus de la room) : redits au mod apres un redemarrage du jeu, pour qu'ils ne
       soient ni remarques ni a refaire.  Par petits lots. */
    readonly HashSet<long> _claimedSent = [];

    async Task SendClaims()
    {
        List<Place> batch;
        lock (_gate)
            batch = _catalog.Places.Where(p => _checked.Contains(p.Id) && !_claimedSent.Contains(p.Id))
                .Take(20).ToList();
        foreach (var place in batch)
        {
            var reply = await Task.Run(() => GamePipe.Claim(place.Map, place.Path));
            if (!reply.Ok)
                return;
            lock (_gate)
                _claimedSent.Add(place.Id);
        }
    }

    async Task SendLabels()
    {
        List<(Place Place, ScoutInfo Scout)> batch;
        lock (_gate)
            batch = _catalog.Places
                .Where(p => !_labelled.Contains(p.Id) && _scouts.ContainsKey(p.Id))
                .Take(20).Select(p => (p, _scouts[p.Id])).ToList();
        foreach (var (place, scout) in batch)
        {
            var text = ApLabel(scout.Player, ItemTitleForPlayer(scout.Player, scout.Item));
            if (IsHinted(place.Id))
                text = "INDICE! " + text;
            var reply = await Task.Run(() => GamePipe.Label(place.Map, place.Path, text));
            if (!reply.Ok)
                return;
            lock (_gate)
                _labelled.Add(place.Id);
        }
    }

    async Task ClaimWorld((string Map, string Path, string Kind, long? Id) row)
    {
        try
        {
            var reply = await Task.Run(() => GamePipe.Claim(row.Map, row.Path));
            if (reply.Ok)
                Log?.Invoke(Lang.TF("Check claim : {0}", row.Path));
        }
        catch (Exception)
        {
        }
    }

    void SetActive(List<long> missing, List<long> checkedIds)
    {
        lock (_gate)
        {
            _active.Clear();
            foreach (var id in missing)
                _active.Add(id);
            foreach (var id in checkedIds)
                _active.Add(id);
            /* Fallback catalog si le serveur n'envoie pas missing_locations. */
            if (_active.Count == 0)
            {
                foreach (var place in _catalog.Places)
                    _active.Add(place.Id);
            }
        }
    }

    async Task RequestScouts()
    {
        List<long> need;
        lock (_gate)
        {
            need = _active.Where(id => !_scouts.ContainsKey(id) && !_checked.Contains(id)).ToList();
        }
        if (need.Count == 0)
            return;
        await ScoutLocations(need);
        Log?.Invoke(Lang.TF("LocationScouts : {0} emplacement(s)", need.Count));
    }

    async Task ScoutLocations(IReadOnlyList<long> ids)
    {
        if (ids.Count == 0 || !_connected)
            return;
        const int batch = 80;
        for (var i = 0; i < ids.Count; i += batch)
        {
            var locations = new JsonArray();
            var end = Math.Min(i + batch, ids.Count);
            for (var j = i; j < end; j++)
                locations.Add(ids[j]);
            var packet = new JsonObject
            {
                ["cmd"] = "LocationScouts",
                ["locations"] = locations,
                ["create_as_hint"] = 0,
            };
            try
            {
                await Send(new JsonArray(packet).ToJsonString());
            }
            catch (Exception ex)
            {
                Log?.Invoke(Lang.TF("LocationScouts échoué : {0}", ex.Message));
                return;
            }
        }
    }

    void ApplyScouts(JsonElement packet)
    {
        if (!packet.TryGetProperty("locations", out var list) || list.ValueKind != JsonValueKind.Array)
            return;
        var n = 0;
        lock (_gate)
        {
            foreach (var el in list.EnumerateArray())
            {
                var loc = Num(el, "location", -1);
                if (loc < 0 && el.ValueKind == JsonValueKind.Array)
                {
                    var values = el.EnumerateArray().ToList();
                    /* NetworkItem array: [item, location, player, flags] */
                    var item = At(values, 0, 0);
                    loc = At(values, 1, -1);
                    var player = (int)At(values, 2, 0);
                    var flags = (int)At(values, 3, 0);
                    if (loc < 0)
                        continue;
                    _scouts[loc] = new ScoutInfo(item, player, flags, player == _slot);
                    n++;
                    continue;
                }
                if (loc < 0)
                    continue;
                var itemId = Num(el, "item", 0);
                var who = (int)Num(el, "player", 0);
                var flag = (int)Num(el, "flags", 0);
                _scouts[loc] = new ScoutInfo(itemId, who, flag, who == _slot);
                n++;
            }
        }
        if (n > 0)
            Log?.Invoke(Lang.TF("Scouts reçus : {0}", n));
    }

    public bool TryScout(long locationId, out ScoutInfo scout)
    {
        lock (_gate)
            return _scouts.TryGetValue(locationId, out scout!);
    }

    string PlaceTitle(long locationId)
    {
        var name = _catalog.PlaceName(locationId);
        return name.Length > 0 ? name : Lang.TF("lieu {0}", locationId);
    }

    async Task<string> Receive(int gen)
    {
        var ws = _socket ?? throw new IOException("pas connecté");
        var buf = new byte[64 * 1024];
        using var raw = new MemoryStream();
        while (gen == _gen)
        {
            var result = await ws.ReceiveAsync(buf, _stop.Token);
            if (result.MessageType == WebSocketMessageType.Close)
                throw new IOException("la room a fermé la connexion");
            raw.Write(buf, 0, result.Count);
            if (raw.Length > 32 * 1024 * 1024)
                throw new IOException("message trop gros");
            if (result.EndOfMessage)
                break;
        }
        return Encoding.UTF8.GetString(raw.ToArray());
    }

    async Task Send(string json)
    {
        var ws = _socket;
        if (ws == null || ws.State != WebSocketState.Open)
            throw new IOException("pas connecté");
        var bytes = Encoding.UTF8.GetBytes(json);
        await _send.WaitAsync(_stop.Token);
        try
        {
            if (ws.State != WebSocketState.Open)
                throw new IOException("pas connecté");
            await ws.SendAsync(bytes, WebSocketMessageType.Text, true, _stop.Token);
        }
        finally
        {
            _send.Release();
        }
    }

    string ConnectPacket(string slot, string password, string uuid)
    {
        var version = new JsonObject
        {
            ["major"] = 0,
            ["minor"] = 6,
            ["build"] = 2,
            ["class"] = "Version",
        };
        var packet = new JsonObject
        {
            ["cmd"] = "Connect",
            ["password"] = password,
            ["game"] = _catalog.Game,
            ["name"] = slot,
            ["uuid"] = uuid,
            ["version"] = version,
            ["items_handling"] = 7,
            ["tags"] = new JsonArray("AP"),
            ["slot_data"] = true,
        };
        return new JsonArray(packet).ToJsonString();
    }

    string GetPacket()
    {
        var packet = new JsonObject
        {
            ["cmd"] = "Get",
            ["keys"] = new JsonArray(StatusKey(), HintKey()),
        };
        return new JsonArray(packet).ToJsonString();
    }

    static string DataPacket(List<string> games)
    {
        var list = new JsonArray();
        foreach (var game in games)
            list.Add(game);
        var packet = new JsonObject { ["cmd"] = "GetDataPackage", ["games"] = list };
        return new JsonArray(packet).ToJsonString();
    }

    string StatusKey() => "_read_client_status_" + _team + "_" + _slot;
    string HintKey() => "_read_hints_" + _team + "_" + _slot;

    /* Indices (!hint) dont l'objet se trouve dans MON monde et n'est pas encore trouve. */
    readonly HashSet<long> _hinted = [];
    public event Action? HintsChanged;

    public bool IsHinted(long locationId)
    {
        lock (_gate)
            return _hinted.Contains(locationId);
    }

    void ReadHints(JsonElement list)
    {
        if (list.ValueKind != JsonValueKind.Array)
            return;
        var now = new HashSet<long>();
        foreach (var hint in list.EnumerateArray())
        {
            if (!hint.TryGetProperty("finding_player", out var finder) || finder.GetInt32() != _slot)
                continue;
            if (hint.TryGetProperty("found", out var found) && found.ValueKind == JsonValueKind.True)
                continue;
            if (hint.TryGetProperty("location", out var location) && location.TryGetInt64(out var id))
                now.Add(id);
        }
        List<long> fresh;
        lock (_gate)
        {
            if (now.SetEquals(_hinted))
                return;
            fresh = now.Where(id => !_hinted.Contains(id)).ToList();
            /* le nom en jeu change (prefixe INDICE) : a renvoyer au mod */
            foreach (var id in now.Concat(_hinted))
                _labelled.Remove(id);
            _hinted.Clear();
            _hinted.UnionWith(now);
        }
        foreach (var id in fresh)
            Log?.Invoke(Lang.TF("Indice : un objet demandé est chez toi - {0}", PlaceTitle(id)));
        HintsChanged?.Invoke();
    }

    void ReadGoal(JsonElement packet)
    {
        if (!packet.TryGetProperty("keys", out var keys))
            return;
        if (keys.TryGetProperty(HintKey(), out var hints))
            ReadHints(hints);
        if (!keys.TryGetProperty(StatusKey(), out var status) || status.ValueKind != JsonValueKind.Number)
            return;
        if (status.GetInt32() != 30)
            return;
        _goalSent = true;
        Goal?.Invoke();
    }

    void ReadPackage(JsonElement packet)
    {
        if (!packet.TryGetProperty("data", out var data) || !data.TryGetProperty("games", out var games))
            return;
        lock (_meta)
        {
            foreach (var game in games.EnumerateObject())
            {
                if (game.Name == _catalog.Game)
                    continue;
                _foreignItems[game.Name] = Invert(game.Value, "item_name_to_id");
                _foreignPlaces[game.Name] = Invert(game.Value, "location_name_to_id");
            }
        }
    }

    static Dictionary<long, string> Invert(JsonElement game, string field)
    {
        var map = new Dictionary<long, string>();
        if (!game.TryGetProperty(field, out var table) || table.ValueKind != JsonValueKind.Object)
            return map;
        foreach (var entry in table.EnumerateObject())
        {
            if (entry.Value.TryGetInt64(out var id))
                map[id] = entry.Name;
        }
        return map;
    }

    void ReadPlayers(JsonElement packet)
    {
        lock (_meta)
        {
            _names.Clear();
            _games.Clear();
            if (packet.TryGetProperty("slot_info", out var info) && info.ValueKind == JsonValueKind.Object)
            {
                foreach (var entry in info.EnumerateObject())
                {
                    if (!int.TryParse(entry.Name, out var slot))
                        continue;
                    if (entry.Value.TryGetProperty("name", out var name))
                        _names[slot] = name.GetString() ?? "";
                    if (entry.Value.TryGetProperty("game", out var game))
                        _games[slot] = game.GetString() ?? "";
                }
            }
            if (!packet.TryGetProperty("players", out var players) || players.ValueKind != JsonValueKind.Array)
                return;
            foreach (var player in players.EnumerateArray())
            {
                if (!player.TryGetProperty("slot", out var slotEl) || !slotEl.TryGetInt32(out var slot))
                    continue;
                if (_names.ContainsKey(slot) && _names[slot].Length > 0)
                    continue;
                var alias = player.TryGetProperty("alias", out var aliasEl) ? aliasEl.GetString() : null;
                var name = player.TryGetProperty("name", out var nameEl) ? nameEl.GetString() : null;
                _names[slot] = alias ?? name ?? ("Joueur " + slot);
            }
        }
    }

    List<string> OtherGames()
    {
        lock (_meta)
        {
            var games = new HashSet<string>(StringComparer.Ordinal);
            foreach (var game in _games.Values)
            {
                if (game.Length > 0 && game != _catalog.Game)
                    games.Add(game);
            }
            return games.ToList();
        }
    }

    string GameOf(int slot)
    {
        lock (_meta)
            return _games.TryGetValue(slot, out var game) ? game : "";
    }

    string LocationTitle(int player, long id)
    {
        var game = GameOf(player);
        if (game.Length == 0 || game == _catalog.Game || player == _slot)
        {
            var local = _catalog.PlaceName(id);
            if (local.Length > 0)
                return local;
        }
        lock (_meta)
        {
            if (_foreignPlaces.TryGetValue(game, out var map) && map.TryGetValue(id, out var name))
                return name;
        }
        return "";
    }

    string Print(JsonElement packet)
    {
        if (!packet.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            return "";
        var text = new StringBuilder();
        foreach (var part in data.EnumerateArray())
        {
            var type = part.TryGetProperty("type", out var typeEl) ? typeEl.GetString() : null;
            var raw = part.TryGetProperty("text", out var textEl) ? textEl.ToString() : "";
            if (textEl.ValueKind == JsonValueKind.String)
                raw = textEl.GetString() ?? "";
            var player = part.TryGetProperty("player", out var playerEl) && playerEl.TryGetInt32(out var owner) ? owner : _slot;
            if (type == "player_id" && int.TryParse(raw, out var slot))
                raw = PlayerName(slot);
            else if (type == "item_id" && long.TryParse(raw, out var item))
                raw = ItemTitleFor(player, item);
            else if (type == "location_id" && long.TryParse(raw, out var place))
            {
                var name = LocationTitle(player, place);
                if (name.Length > 0)
                    raw = name;
            }
            text.Append(raw);
        }
        return text.ToString().Trim();
    }

    static bool IsItemPrint(JsonElement packet)
    {
        if (!packet.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            return false;
        foreach (var part in data.EnumerateArray())
        {
            var type = part.TryGetProperty("type", out var typeEl) ? typeEl.GetString() : null;
            if (type is "item_id" or "item_name")
                return true;
        }
        return false;
    }

    public string ItemTitleForPlayer(int player, long itemId) => ItemTitleFor(player, itemId);

    string ItemTitleFor(int player, long itemId)
    {
        var game = GameOf(player);
        if (game.Length == 0 || game == _catalog.Game || player == _slot)
        {
            var local = _catalog.ItemName(itemId);
            if (local.Length > 0)
                return local;
        }
        lock (_meta)
        {
            if (_foreignItems.TryGetValue(game, out var map) && map.TryGetValue(itemId, out var name))
                return name;
        }
        return "objet " + itemId;
    }

    void ReplaceChecks(List<long> ids)
    {
        lock (_gate)
        {
            _checked.Clear();
            foreach (var id in ids)
                _checked.Add(id);
        }
        ChecksReplaced?.Invoke(ids);
        ConfirmPending(ids);
    }

    void MergeChecks(List<long> ids)
    {
        if (ids.Count == 0)
            return;
        List<long> all;
        lock (_gate)
        {
            foreach (var id in ids)
                _checked.Add(id);
            all = _checked.ToList();
        }
        ChecksReplaced?.Invoke(all);
        ConfirmPending(ids);
    }

    List<ItemNote> NotesLocked()
    {
        var list = new List<ItemNote>(_items.Count);
        for (var i = 0; i < _items.Count; i++)
            list.Add(NoteLocked(i + 1, _items[i]));
        return list;
    }

    static ItemNote NoteLocked(int index, NetItem item) =>
        new(index, item.Item, item.Player, item.Location, item.Flags);

    static List<long> ReadIds(JsonElement packet, string field)
    {
        var list = new List<long>();
        if (!packet.TryGetProperty(field, out var arr) || arr.ValueKind != JsonValueKind.Array)
            return list;
        foreach (var el in arr.EnumerateArray())
        {
            if (el.TryGetInt64(out var id))
                list.Add(id);
        }
        return list;
    }

    static NetItem ReadItem(JsonElement el)
    {
        if (el.ValueKind == JsonValueKind.Array)
        {
            var values = el.EnumerateArray().ToList();
            return new NetItem(At(values, 0, 0), At(values, 1, -1), (int)At(values, 2, 0), (int)At(values, 3, 0));
        }
        return new NetItem(Num(el, "item", 0), Num(el, "location", -1), (int)Num(el, "player", 0), (int)Num(el, "flags", 0));
    }

    static long At(List<JsonElement> values, int index, long fallback)
    {
        return index < values.Count && values[index].TryGetInt64(out var number) ? number : fallback;
    }

    static long Num(JsonElement el, string name, long fallback)
    {
        return el.TryGetProperty(name, out var value) && value.TryGetInt64(out var number) ? number : fallback;
    }

    static Phrase Refusal(JsonElement packet)
    {
        var reasons = new List<string>();
        if (packet.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array)
        {
            foreach (var el in errors.EnumerateArray())
            {
                var code = el.ValueKind == JsonValueKind.String ? el.GetString() ?? "" : el.ToString();
                reasons.Add(code switch
                {
                    "InvalidSlot" => "aucun slot à ce nom",
                    "InvalidGame" => "ce slot n'est pas BioShock",
                    "InvalidPassword" => "mot de passe incorrect",
                    "IncompatibleVersion" => "version d'Archipelago incompatible",
                    _ => code,
                });
            }
        }
        if (reasons.Count == 0)
            reasons.Add("raison inconnue");
        return Phrase.Of("La room a refusé la connexion : {0}.", new Words(reasons));
    }

    static Phrase GamePhrase(PipeReply reply)
    {
        if (!reply.Ok)
            return reply.Error == "pas de réponse"
                ? Phrase.Of("Jeu non lancé")
                : Phrase.Of("Jeu : {0}", new Tr(reply.Error));
        if (reply.Proto is not (2 or 3 or 4 or 5))
            return Phrase.Of("DLL ancienne. Relance le jeu pour la charger.");
        if (reply.Scan != "ok")
        {
            var scan = reply.Scan.Length == 0 ? "attente" : reply.Scan;
            return Phrase.Of("Jeu en scan ({0})", scan == "attente" ? new Tr("attente") : scan);
        }
        var map = reply.Map.Length == 0 ? (object)new Tr("menu") : reply.Map;
        return Phrase.Of("Jeu : {0}, {1} pickups", map, reply.Pickups);
    }

    void LoadProgress()
    {
        _granted = 0;
        _catchUp = false;
        try
        {
            var path = ProgressPath();
            if (!File.Exists(path))
                return;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;
            lock (_gate)
            {
                _inflight.Clear();
                _issued = 0;
                _giveBase = -1;
            }
            if (root.TryGetProperty("seed", out var seedEl)
                && !string.Equals(seedEl.GetString() ?? "", _seed, StringComparison.Ordinal))
                return;
            if (root.TryGetProperty("slot", out var slotEl)
                && slotEl.TryGetInt32(out var slot)
                && slot != _slot)
                return;
            if (root.TryGetProperty("granted", out var value) && value.TryGetInt32(out var granted))
                _granted = Math.Max(0, granted);
        }
        catch (Exception)
        {
            _granted = 0;
        }
    }

    void SaveProgress()
    {
        try
        {
            var path = ProgressPath();
            List<string> undelivered;
            lock (_gate)
            {
                undelivered = _undelivered.Distinct().ToList();
            }
            var json = JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["granted"] = SafeGranted(),
                ["seed"] = _seed,
                ["slot"] = _slot,
                ["undelivered"] = undelivered,
            });
            WriteAtomic(path, json);
            SaveState();
        }
        catch (Exception ex)
        {
            Log?.Invoke(Lang.TF("Sauvegarde progression échouée : {0}", ex.Message));
        }
    }

    /* Niveaux visites pendant cette seed : seules destinations proposees pour le retour en arriere. */
    string _visitedLast = "";

    string VisitedPath() => ProgressPath() + ".maps";

    public IReadOnlyCollection<string> VisitedMaps()
    {
        try
        {
            return _connected && File.Exists(VisitedPath()) ? File.ReadAllLines(VisitedPath()) : [];
        }
        catch (IOException)
        {
            return [];
        }
    }

    void NoteVisited(string map)
    {
        var key = VisitedPath() + "|" + map;
        if (key == _visitedLast)
            return;
        try
        {
            if (!VisitedMaps().Contains(map))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(VisitedPath())!);
                File.AppendAllLines(VisitedPath(), [map]);
            }
            _visitedLast = key;
            var maps = VisitedMaps().ToArray();
            _ = Task.Run(() => { foreach (var m in maps) GamePipe.Unlock(m); });
        }
        catch (IOException)
        {
        }
    }

    string ProgressPath()
    {
        var clean = new string((_seed.Length == 0 ? "seed" : _seed)
            .Select(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' ? ch : '_')
            .Take(40)
            .ToArray());
        if (clean.Length == 0)
            clean = "seed";
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "bs1ap",
            clean + "-" + _slot + ".json");
    }

    static List<Uri> Candidates(string address)
    {
        var text = address.Trim();
        if (text.StartsWith("/connect ", StringComparison.OrdinalIgnoreCase))
            text = text[9..].Trim();
        text = text.TrimEnd('/');
        if (text.Contains("://", StringComparison.Ordinal))
            return [new Uri(text)];
        if (!text.Contains(':'))
            text += ":38281";
        var name = text.Split(':')[0];
        var local = name is "localhost" or "127.0.0.1" or "::1" || IPAddress.TryParse(name, out _);
        if (local)
            return [new Uri("ws://" + text)];
        return [new Uri("wss://" + text), new Uri("ws://" + text)];
    }

    readonly record struct NetItem(long Item, long Location, int Player, int Flags);
}
