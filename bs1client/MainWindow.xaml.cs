using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace Bs1.AP.Client;

public partial class MainWindow : Window
{
    static readonly Brush Progression = Freeze(0xD8, 0xB4, 0xFE);
    static readonly Brush Useful = Freeze(0x7D, 0xD3, 0xFC);
    static readonly Brush Trap = Freeze(0xF0, 0xA0, 0xA0);
    static readonly Brush Filler = Freeze(0x8F, 0xB8, 0xB4);

    readonly Catalog _catalog;
    readonly Prefs _prefs;
    readonly Session _session;
    readonly ObservableCollection<CheckRow> _checks = [];
    readonly Dictionary<long, CheckRow> _byId = [];
    readonly ObservableCollection<ItemRow> _items = [];
    readonly List<ItemNote> _notes = [];
    readonly ICollectionView _view;
    Phrase _game = Phrase.Of("Jeu non lancé");
    Phrase _status = Phrase.Of("Hors ligne");
    bool _ready;
    bool _busy;
    string _page = "home";
    PatchFeed? _feed;
    PatchInfo? _offer;
    bool _offerManual;
    bool _checking;
    bool _checksLive;
    FileSystemWatcher? _patchWatch;

    public MainWindow()
    {
        InitializeComponent();
        if (File.Exists(Path.Combine(AppContext.BaseDirectory, "playtest.txt")))
        {
            PlaytestBanner.Visibility = Visibility.Visible;
            Title += " — VERSION PLAYTEST";
        }
        _catalog = Catalog.Load();
        Markers.Bind(_catalog);
        _prefs = Prefs.Load();
        if (string.IsNullOrWhiteSpace(_prefs.Uuid))
        {
            _prefs.Uuid = Guid.NewGuid().ToString("N");
            _prefs.Save();
        }
        ServerBox.Text = _prefs.Server;
        SlotBox.Text = _prefs.Slot;
        RadarBox.IsChecked = _prefs.ShowRadar;
        Markers.SetEnabled(_prefs.ShowRadar);
        LoadMarkerSettings();
        _session = new Session(_catalog) { AutoSave = _prefs.AutoSave };
        SaveBox.IsChecked = _prefs.AutoSave;
        ResyncBox.IsChecked = _session.AutoResync = _prefs.AutoResync;
        ForgottenBox.IsChecked = _session.SendForgottenChecks = _prefs.SendForgottenChecks;
        Markers.BindSession(_session);
        Home.Link = _session;
        Wire();

        var order = new Dictionary<string, int>();
        for (var i = 0; i < _catalog.Regions.Count; i++)
            order[_catalog.Regions[i]] = i;
        foreach (var place in _catalog.Places)
        {
            var row = new CheckRow(place, order.GetValueOrDefault(place.Region, 999));
            _checks.Add(row);
            _byId[place.Id] = row;
        }
        CheckList.ItemsSource = _checks;
        ItemList.ItemsSource = _items;
        _view = CollectionViewSource.GetDefaultView(_checks);
        _view.Filter = Match;
        /* checks demandes par un indice en tete de liste */
        _view.SortDescriptions.Add(new SortDescription(nameof(CheckRow.Hinted), ListSortDirection.Descending));
        _view.SortDescriptions.Add(new SortDescription(nameof(CheckRow.RegionIndex), ListSortDirection.Ascending));
        _view.SortDescriptions.Add(new SortDescription(nameof(CheckRow.Short), ListSortDirection.Ascending));

        RegionBox.Items.Add("Tous les niveaux");
        foreach (var region in _catalog.Regions)
            RegionBox.Items.Add(region);
        RegionBox.SelectedIndex = 0;
        _ready = true;
        ApplyArgs(App.LaunchArgs);
        UpdateCount();
        var exe = GamePaths.Exe();
        _game = Phrase.Of(exe == null ? "Jeu introuvable. Définis BS1_PATH." : "Jeu trouvé.");
        Lang.Skip(GameText);
        Lang.Skip(LinkText);
        Lang.Skip(SeedText);
        Lang.Skip(ConnectButton);
        Lang.Skip(LangLabel);
        Lang.Skip(UpdateTitle);
        Lang.Skip(CheckUpdatesText);
        Setup.Bind(ShowStatus);
        Report.Bind(ReportSnapshot, ShowStatus, _catalog.Regions);
        OptionsView.Bind(_catalog, _prefs, slot => SlotBox.Text = slot, ShowStatus);
        OptionsView.Attach((server, slot, password) =>
        {
            ServerBox.Text = server;
            SlotBox.Text = slot;
            PasswordBox.Password = password;
            Connect_Click(this, new RoutedEventArgs());
        }, () => ShowPage("play"));
        Host.Bind(_prefs, Append, ShowStatus, () => ShowPage("play"));
        Home.JoinRequested += () => ShowPage("join");
        Home.HostRequested += () => ShowPage("host");
        Home.LaunchRequested += () => Launch_Click(this, new RoutedEventArgs());
        Home.ResumeRequested += () => ResumeSession();
        Home.DoneRequested += () => _ = FinishSession();
        Updates.Cleared += () => _ = LookForUpdates(true);
        Lang.Changed += OnLang;
        OnLang();
        ShowPage("home");
        Loaded += async (_, _) =>
        {
            PatchUpdater.EnsureFolder();
            WatchPatches();
            AutoUpdateMod();
            WatchMod();
            Setup.Refresh(_prefs);
            Home.Refresh(_prefs);
            await LookForUpdates(true);
        };
        Closed += (_, _) =>
        {
            _prefs.Server = ServerBox.Text.Trim();
            _prefs.Slot = SlotBox.Text.Trim();
            _prefs.Save();
            _patchWatch?.Dispose();
            Toasts.Close();
            Markers.Close();
            _session.Dispose();
        };
        _session.Start();
    }

    string _modMessage = "";

    void AutoUpdateMod()
    {
        var message = ModInstaller.AutoUpdate();
        /* un echec qui se repete n'est journalise qu'une fois */
        if (message == null || message == _modMessage)
            return;
        _modMessage = message;
        Append(message);
        Setup.Refresh(_prefs);
        Home.Refresh(_prefs);
    }

    /* Le jeu etait ouvert, ou un patch vient d'arriver : on reessaie des que possible. */
    void WatchMod()
    {
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        timer.Tick += (_, _) => AutoUpdateMod();
        timer.Start();
        Closed += (_, _) => timer.Stop();
    }

    void Wire()
    {
        _session.Status += phrase => Ui(() => ShowStatus(phrase));
        _session.LinkChanged += up => Ui(() =>
        {
            ConnectButton.Content = Phrase.Of(up ? "Quitter" : "Rejoindre").Show();
            Markers.SetLinked(up);
            if (up)
            {
                SeedText.Text = _session.Seed.Length == 0 ? Phrase.Of("room").Show() : _session.Seed;
                if (_prefs.Session != null)
                {
                    _prefs.Session.Seed = _session.Seed;
                    _prefs.Save();
                    if (_page == "home")
                        Home.Refresh(_prefs);
                }
            }
        });
        _session.Game += phrase => Ui(() =>
        {
            _game = phrase;
            GameText.Text = phrase.Show();
        });
        _session.Log += text => Ui(() => Append(text));
        _session.HintsChanged += () => Ui(() =>
        {
            foreach (var row in _checks)
                row.Hinted = _session.IsHinted(row.Id);
            _view.Refresh();
        });
        _session.ItemNotice += text => Ui(() =>
        {
            if (text.Length == 0)
                return;
            Toasts.Push(false, Phrase.Of("Item"), text);
            Append(Phrase.Of("Item").Show() + " — " + text);
        });
        _session.KeyWarning += text => Ui(() =>
        {
            Toasts.Center(text);
            Append(text);
        });
        _session.KeyZone += text => Ui(() => Toasts.Zone(text));
        _session.Goal += () => Ui(() => GoalBanner.Visibility = Visibility.Visible);
        _session.ChecksReplaced += ids => Ui(() => Mark(ids, true));
        _session.ChecksAdded += ids => Ui(() => Mark(ids, false));
        _session.PickupsFound += rows => Ui(() => NotifyPickups(rows));
        _session.ItemsReplaced += notes => Ui(() => ReplaceItems(notes));
        _session.ItemAdded += note => Ui(() =>
        {
            AddItem(note);
            NotifyItem(note);
        });
        _session.NamesReady += () => Ui(RefreshItems);
        _session.QueueChanged += (checks, items, cap) => Ui(() =>
        {
            QueueText.Text = Phrase.Of("File d'attente : checks {0} · items {1} (max {2})",
                checks, items, cap).Show();
        });
        _session.MarkersReady += reply => Ui(() =>
        {
            /* les filtres "niveau actuel" / "accessibles" suivent le jeu : relance quand le niveau ou les objets changent */
            var sig = _session.LiveMap + "|" + _session.ItemCount;
            if (sig != _filterSig && (ZoneOnly.IsChecked == true || AccessOnly.IsChecked == true))
                RefreshFilter();
            _filterSig = sig;
            if (_prefs.ShowRadar)
            {
                Markers.SetDone(_checks.Where(row => row.Checked).Select(row => row.Id));
                Markers.SetOpen(_checks.Where(row => !row.Checked).Select(row => row.Id));
                Markers.Update(reply);
            }
        });
    }

    void LoadMarkerSettings()
    {
        MkRange.Value = _prefs.MarkerRangeM;
        MkMax.Value = _prefs.MarkerMax;
        MkAngle.Value = _prefs.MarkerAngle;
        MkOpacity.Value = _prefs.MarkerOpacity;
        MkFov.Value = _prefs.MarkerFov;
        MkEdge.IsChecked = _prefs.MarkerEdgeHints;
        ApplyMarkerSettings(false);
    }

    void ApplyMarkerSettings(bool save)
    {
        _prefs.MarkerRangeM = (int)MkRange.Value;
        _prefs.MarkerMax = (int)MkMax.Value;
        _prefs.MarkerAngle = (int)MkAngle.Value;
        _prefs.MarkerOpacity = (int)MkOpacity.Value;
        _prefs.MarkerFov = (int)MkFov.Value;
        _prefs.MarkerEdgeHints = MkEdge.IsChecked == true;
        MkRangeText.Text = $"Distance maximale : {_prefs.MarkerRangeM} m";
        MkMaxText.Text = $"Nombre maximum de marqueurs : {_prefs.MarkerMax}";
        MkAngleText.Text = _prefs.MarkerAngle >= 90 ? "Champ de vision : tout l'écran" : $"Champ de vision : ±{_prefs.MarkerAngle}° autour du regard";
        MkOpacityText.Text = $"Opacité : {_prefs.MarkerOpacity} %";
        MkFovText.Text = $"FOV du jeu : {_prefs.MarkerFov}° (ajuste si les marqueurs glissent quand tu tournes)";
        Markers.Configure(_prefs.MarkerRangeM, _prefs.MarkerMax, _prefs.MarkerAngle, _prefs.MarkerOpacity, _prefs.MarkerEdgeHints, _prefs.MarkerFov);
        if (save)
            _prefs.Save();
    }

    void Marker_Changed(object sender, RoutedEventArgs e)
    {
        if (_prefs == null || MkEdge == null || MkFov == null || MkOpacity == null)
            return;
        ApplyMarkerSettings(_ready);
    }

    void MarkerReset_Click(object sender, RoutedEventArgs e)
    {
        MkRange.Value = 40;
        MkMax.Value = 16;
        MkAngle.Value = 90;
        MkOpacity.Value = 100;
        MkFov.Value = 90;
        MkEdge.IsChecked = true;
        ApplyMarkerSettings(true);
    }

    void Radar_Box(object sender, RoutedEventArgs e)
    {
        if (!_ready)
            return;
        _prefs.ShowRadar = RadarBox.IsChecked == true;
        _prefs.Save();
        Markers.SetEnabled(_prefs.ShowRadar);
    }

    void Ui(Action action)
    {
        if (!Dispatcher.HasShutdownStarted)
            Dispatcher.BeginInvoke(action);
    }

    async void Force_Click(object sender, RoutedEventArgs e)
    {
        const string title = "BioShock Remastered Archipelago";
        if (CheckList.SelectedItem is not CheckRow row || row.Checked || !_byId.ContainsKey(row.Id))
        {
            MessageBox.Show(Lang.T("Choisis d'abord un check ouvert dans la liste."), title);
            return;
        }
        if (MessageBox.Show(Lang.TF("Envoyer le check « {0} » sans le ramasser en jeu ? C'est définitif.", row.Name),
                title, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        var place = _catalog.Places.First(p => p.Id == row.Id);
        if (!await _session.ForceCheck(place))
            MessageBox.Show(Lang.T("Impossible : connecte-toi à la room, ou ce check ne fait pas partie de ta seed."), title);
    }

    async void ForceZone_Click(object sender, RoutedEventArgs e)
    {
        const string title = "BioShock Remastered Archipelago";
        var reply = await Task.Run(GamePipe.Poll);
        var ids = reply.Ok && reply.Player ? _session.NearbyChecks(reply, 600f) : [];
        if (ids.Count == 0)
        {
            MessageBox.Show(Lang.T("Aucun check ouvert autour de toi. Vérifie que le jeu est lancé et la room connectée."), title);
            return;
        }
        var places = _catalog.Places.Where(p => ids.Contains(p.Id)).ToList();
        var names = string.Join("\n", places.Take(15).Select(p => p.Name));
        if (places.Count > 15)
            names += "\n...";
        if (MessageBox.Show(Lang.TF("Envoyer ces {0} check(s) sans les ramasser ? C'est définitif.", places.Count) + "\n\n" + names,
                title, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        foreach (var place in places)
            await _session.ForceCheck(place);
    }

    void Resync_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(Lang.T("Tous les objets reçus sont redonnés, sauf les pièges (tu peux les avoir en double). Continuer ?"),
                "BioShock Remastered Archipelago", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            _session.ResyncGrants();
    }

    void AutoResync_Box(object sender, RoutedEventArgs e)
    {
        _prefs.AutoResync = _session.AutoResync = ResyncBox.IsChecked == true;
        _prefs.Save();
    }

    void Forgotten_Box(object sender, RoutedEventArgs e)
    {
        _prefs.SendForgottenChecks = _session.SendForgottenChecks = ForgottenBox.IsChecked == true;
        _prefs.Save();
    }

    async void Goal_Click(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(this, Lang.T("Envoyer l'objectif au serveur ? Fais-le seulement si tu as battu Fontaine."),
            "BioShock AP", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer == MessageBoxResult.Yes)
            await _session.DeclareVictory();
    }

    void Save_Box(object sender, RoutedEventArgs e)
    {
        _prefs.AutoSave = _session.AutoSave = SaveBox.IsChecked == true;
        _prefs.Save();
    }

    bool Match(object obj)
    {
        if (obj is not CheckRow row)
            return false;
        if (OpenOnly.IsChecked == true && row.Checked)
            return false;
        if (ZoneOnly.IsChecked == true)
        {
            var here = _session.RegionOfMap(_session.LiveMap);
            if (here.Length > 0 && row.Region != here)
                return false;
        }
        if (AccessOnly.IsChecked == true && !_session.RegionAccessible(row.Region))
            return false;
        if (RegionBox.SelectedItem is string region
            && region != "Tous les niveaux"
            && region != Lang.T("Tous les niveaux")
            && row.Region != region)
            return false;
        var filter = SearchBox.Text.Trim();
        if (filter.Length == 0)
            return true;
        return row.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
            || row.Region.Contains(filter, StringComparison.OrdinalIgnoreCase)
            || row.Short.Contains(filter, StringComparison.OrdinalIgnoreCase);
    }

    string _filterSig = "";

    void RefreshFilter()
    {
        if (!_ready)
            return;
        _view.Refresh();
    }

    void Filter_Text(object sender, TextChangedEventArgs e) => RefreshFilter();
    void Filter_Select(object sender, SelectionChangedEventArgs e) => RefreshFilter();
    void Filter_Box(object sender, RoutedEventArgs e) => RefreshFilter();

    async void Connect_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;
        if (_session.Connected)
        {
            _busy = true;
            ConnectButton.IsEnabled = false;
            try { await _session.Disconnect(true); }
            finally
            {
                _busy = false;
                ConnectButton.IsEnabled = true;
            }
            return;
        }

        var slot = SlotBox.Text.Trim();
        if (slot.Length == 0)
        {
            ShowStatus(Phrase.Of("Indique le nom du slot."));
            return;
        }
        NormalizeServer();
        _busy = true;
        ConnectButton.IsEnabled = false;
        ShowStatus(Phrase.Of("Connexion…"));
        try
        {
            var error = await _session.Connect(ServerBox.Text.Trim(), slot, PasswordBox.Password, _prefs.Uuid);
            if (error is null)
            {
                _prefs.Server = ServerBox.Text.Trim();
                _prefs.Slot = slot;
                RememberSession(PasswordBox.Password);
                ShowPage("home");
            }
            else
                ShowStatus(error.Value);
        }
        catch (Exception ex)
        {
            ShowStatus(Phrase.Of("Connexion interrompue : {0}", ex.Message));
        }
        finally
        {
            _busy = false;
            ConnectButton.IsEnabled = true;
        }
    }

    BugReport.Snapshot ReportSnapshot()
    {
        var done = 0;
        var open = 0;
        var scouts = 0;
        foreach (var row in _checks)
        {
            if (row.Checked)
                done++;
            else
            {
                open++;
                if (_session.TryScout(row.Id, out _))
                    scouts++;
            }
        }
        var items = new List<string>(_items.Count);
        foreach (var row in _items)
            items.Add(row.Index + "  " + row.Name + "  " + row.From);
        return new BugReport.Snapshot(
            ServerBox.Text.Trim(),
            SlotBox.Text.Trim(),
            _session.Connected,
            _session.Seed,
            _session.SlotNumber,
            GameText.Text,
            LogBox.Text,
            items,
            done,
            _checks.Count,
            GoalBanner.Visibility == Visibility.Visible,
            scouts,
            open,
            _prefs.ShowRadar);
    }

    void Nav_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement element && element.Uid.Length > 0)
            ShowPage(element.Uid);
    }

    internal void ShowPage(string page)
    {
        _page = page;
        Home.Visibility = page == "home" ? Visibility.Visible : Visibility.Collapsed;
        OptionsView.Visibility = page == "join" ? Visibility.Visible : Visibility.Collapsed;
        Host.Visibility = page == "host" ? Visibility.Visible : Visibility.Collapsed;
        Setup.Visibility = page == "setup" ? Visibility.Visible : Visibility.Collapsed;
        Updates.Visibility = page == "updates" ? Visibility.Visible : Visibility.Collapsed;
        Report.Visibility = page == "report" ? Visibility.Visible : Visibility.Collapsed;
        PlayRoot.Visibility = page == "play" ? Visibility.Visible : Visibility.Collapsed;
        PageScroll.Visibility = page == "play" ? Visibility.Collapsed : Visibility.Visible;
        if (page == "join")
            OptionsView.Open();
        if (page == "host")
            Host.Open();
        if (page == "setup")
        {
            Setup.Refresh(_prefs);
            SetFooter(new FooterButton("Actualiser", false, () => Setup.Refresh(_prefs)));
        }
        if (page == "updates")
        {
            Updates.ShowFeed(_feed);
            SetFooter(new FooterButton("Rechercher des mises à jour", true, () => _ = LookForUpdates(false)));
        }
        if (page == "report")
            Report.Refresh();
        if (page == "home")
            Home.Refresh(_prefs);
        if (page is "home" or "play" or "report")
            SetFooter();
        MarkNav(page);
    }

    void RememberSession(string password)
    {
        /* Reconnexion à la même seed : on garde la date du premier branchement. */
        var old = _prefs.Session;
        var started = old != null && old.Seed == _session.Seed ? old.StartedUtc : DateTime.UtcNow;
        _prefs.Session = new SessionRecord
        {
            StartedUtc = started,
            Server = ServerBox.Text.Trim(),
            Slot = SlotBox.Text.Trim(),
            Password = password,
            Seed = _session.Seed,
            DoneChecks = _checks.Count(row => row.Checked),
            TotalChecks = _checks.Count,
        };
        _prefs.Save();
        Home.Refresh(_prefs);
    }

    void ResumeSession()
    {
        var session = _prefs.Session;
        if (session == null)
            return;
        ServerBox.Text = session.Server;
        SlotBox.Text = session.Slot;
        PasswordBox.Password = session.Password;
        ShowPage("play");
        if (!_session.Connected)
            Connect_Click(this, new RoutedEventArgs());
    }

    async Task FinishSession()
    {
        var session = _prefs.Session;
        var result = (Moved: 0, Failed: 0, Folder: "");
        if (session != null)
        {
            result = SeedCleanup.Run(session);
        }
        try { await _session.EndSeed(session?.Seed ?? ""); }
        catch (Exception ex) { Append(ex.Message); }
        ClearSeedView();
        _prefs.Session = null;
        _prefs.Save();
        GoalBanner.Visibility = Visibility.Collapsed;
        Home.Refresh(_prefs);
        if (result.Moved > 0)
            Append(Lang.TF("{0} fichier(s) de la seed retiré(s) du jeu, rangé(s) dans {1}", result.Moved, result.Folder));
        ShowStatus(result.Failed > 0
            ? Phrase.Of("Session oubliée, mais {0} fichier(s) n'ont pas pu être retirés.", result.Failed)
            : Phrase.Of("Session oubliée. Tu peux rejoindre une nouvelle seed."));
        ShowPage("home");
    }

    /* Écran remis à neuf : checks décochés, objets reçus et marqueurs vidés. */
    void ClearSeedView()
    {
        _checksLive = false;
        Mark(Array.Empty<long>(), true);
        _checksLive = false;
        ReplaceItems(Array.Empty<ItemNote>());
        SeedText.Text = Phrase.Of("Aucune room").Show();
    }

    void RefreshSessionProgress()
    {
        if (_prefs.Session == null)
            return;
        _prefs.Session.DoneChecks = _checks.Count(row => row.Checked);
        _prefs.Session.TotalChecks = _checks.Count;
        if (_session.Seed.Length > 0)
            _prefs.Session.Seed = _session.Seed;
        _prefs.Save();
        if (_page == "home")
            Home.Refresh(_prefs);
    }

    internal void SetFooter(params FooterButton[] buttons)
    {
        FooterPanel.Children.Clear();
        foreach (var item in buttons)
        {
            var button = new Button
            {
                Content = Phrase.Of(item.Label).Show(),
                Style = (Style)FindResource(item.Primary ? "FooterPrimaryButtonStyle" : "FooterButtonStyle"),
                IsEnabled = item.Enabled,
            };
            var run = item.Run;
            button.Click += (_, _) => run();
            FooterPanel.Children.Add(button);
        }
    }

    void MarkNav(string page)
    {
        foreach (var button in new[] { NavHome, NavJoin, NavHost, NavPlay, NavSetup, NavUpdates })
            button.Tag = button.Uid == page ? "on" : "off";
    }

    void WatchPatches()
    {
        _patchWatch?.Dispose();
        _patchWatch = new FileSystemWatcher(PatchUpdater.ManualFolder)
        {
            Filter = "*.*",
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite,
            EnableRaisingEvents = true,
        };
        FileSystemEventHandler ping = (_, _) => Ui(() => _ = LookForUpdates(true));
        _patchWatch.Created += ping;
        _patchWatch.Changed += ping;
        _patchWatch.Renamed += (_, _) => Ui(() => _ = LookForUpdates(true));
    }

    async void CheckUpdates_Click(object sender, RoutedEventArgs e) => await LookForUpdates(false);

    async Task LookForUpdates(bool silent)
    {
        if (_checking)
            return;
        _checking = true;
        CheckUpdatesText.Text = Phrase.Of("Recherche en cours...").Show();
        try
        {
            PatchUpdater.EnsureFolder();
            _feed = await PatchUpdater.CheckAsync();
            var manual = PatchUpdater.FindManual();
            _offer = null;
            _offerManual = false;
            if (manual != null)
            {
                _offer = manual;
                _offerManual = true;
            }
            else if (_feed.Latest != null
                && PatchUpdater.Compare(_feed.Latest.Version, PatchUpdater.CurrentVersion) > 0)
            {
                _offer = _feed.Latest;
            }
            if (_offer == null)
            {
                UpdateBanner.Visibility = Visibility.Collapsed;
                if (!silent && _feed.Error == null)
                    ShowStatus(Phrase.Of("Le client est à jour (version {0}).", PatchUpdater.CurrentLabel));
                else if (!silent && _feed.Error != null)
                    ShowStatus(Phrase.Of(_feed.Error));
            }
            else
            {
                UpdateTitle.Text = _offerManual
                    ? Phrase.Of("Patch trouvé dans le dossier des patchs : version {0}", _offer.Name).Show()
                      + Phrase.Of("   (installée : {0})", PatchUpdater.CurrentLabel).Show()
                    : Phrase.Of("Mise à jour disponible : version {0}", _offer.Name).Show()
                      + Phrase.Of("   (installée : {0})", PatchUpdater.CurrentLabel).Show();
                UpdateBanner.Visibility = Visibility.Visible;
            }
            if (_page == "updates")
                Updates.ShowFeed(_feed);
        }
        finally
        {
            _checking = false;
            CheckUpdatesText.Text = Phrase.Of("Rechercher des mises à jour").Show();
        }
    }

    async void Update_Click(object sender, RoutedEventArgs e)
    {
        if (_offer == null || _checking)
            return;
        UpdateButton.IsEnabled = false;
        try
        {
            var summary = await PatchUpdater.ApplyAsync(_offer, _offerManual, _prefs.ArchipelagoPath);
            UpdateBanner.Visibility = Visibility.Collapsed;
            ShowStatus(Phrase.Of(summary));
            Append(summary);
            if (PatchUpdater.LauncherReplaced)
            {
                PatchUpdater.Restart();
                Close();
                return;
            }
            await LookForUpdates(true);
        }
        catch (Exception ex)
        {
            ShowStatus(Phrase.Of(ex.Message));
        }
        finally
        {
            UpdateButton.IsEnabled = true;
        }
    }

    void UpdateLater_Click(object sender, RoutedEventArgs e)
    {
        UpdateBanner.Visibility = Visibility.Collapsed;
    }

    void OpenLogs_Click(object sender, RoutedEventArgs e)
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "bs1ap");
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo("explorer.exe", dir) { UseShellExecute = true });
    }

    void ArchipelagoLink_Click(object sender, RoutedEventArgs e)
    {
        Process.Start(new ProcessStartInfo("https://archipelago.gg") { UseShellExecute = true });
    }

    void Language_Click(object sender, RoutedEventArgs e)
    {
        _prefs.Language = Lang.English ? "fr" : "en";
        _prefs.Save();
        Lang.Use(_prefs.Language);
    }

    void OnLang()
    {
        Lang.Apply(this);
        GameText.Text = _game.Show();
        LinkText.Text = _status.Show();
        ConnectButton.Content = Phrase.Of(_session.Connected ? "Quitter" : "Rejoindre").Show();
        LangLabel.Text = Lang.English ? "Language: English" : "Langue : Français";
        if (!_checking)
            CheckUpdatesText.Text = Phrase.Of("Rechercher des mises à jour").Show();
        if (_page == "updates")
            Updates.ShowFeed(_feed);
        OptionsView.Relabel();
        Host.Relabel();
        if (_page == "report")
            Report.Refresh();
        if (_page == "setup")
            Setup.Refresh(_prefs);
        if (_page == "home")
            Home.Refresh(_prefs);
        MarkNav(_page);
        SeedText.Text = _session.Connected && _session.Seed.Length > 0
            ? _session.Seed
            : Phrase.Of("Aucune room").Show();
        RefreshRegions();
        foreach (var row in _checks)
            row.RefreshState();
        _view.Refresh();
        if (_notes.Count > 0)
            RefreshItems();
    }

    void ShowStatus(Phrase phrase)
    {
        _status = phrase;
        LinkText.Text = phrase.Show();
    }

    void RefreshRegions()
    {
        if (RegionBox.Items.Count == 0)
            return;
        var index = RegionBox.SelectedIndex;
        RegionBox.Items[0] = Lang.T("Tous les niveaux");
        if (index >= 0 && index < RegionBox.Items.Count)
            RegionBox.SelectedIndex = index;
    }

    void Launch_Click(object sender, RoutedEventArgs e)
    {
        EnsureGameMod();
        if (GamePaths.IsRunning())
        {
            _game = Phrase.Of("BioShock Remastered est déjà lancé.");
            GameText.Text = _game.Show();
            Toasts.Push(true, Phrase.Of("BioShock Remastered"), Lang.T("déjà lancé"));
            return;
        }
        if (!GamePaths.Launch(out var error))
        {
            _game = Phrase.Of(error.Length > 0 ? error : "Jeu introuvable. Définis BS1_PATH.");
            GameText.Text = _game.Show();
            Toasts.Push(false, Phrase.Of("Lancement"), _game.Show());
            return;
        }
        _game = Phrase.Of("Lancement de BioShock Remastered…");
        GameText.Text = _game.Show();
        Toasts.Push(true, Phrase.Of("BioShock Remastered"), Lang.T("lancement…"));
    }

    /* Relance jeu seulement : jamais d'install silencieuse du mod. */
    void EnsureGameMod()
    {
        Setup.Refresh(_prefs);
        Home.Refresh(_prefs);
    }

    void NotifyPickups(IReadOnlyList<(string Map, string Path, string Kind, long? Id)> rows)
    {
        foreach (var (map, path, kind, id) in rows.Take(6))
        {
            /* Priorité : nom d'item AP (scout), pas le pickup vanilla. */
            if (id is long placeId && _session.TryScout(placeId, out var scout))
            {
                var body = _session.ApLabel(scout.Player, _session.ItemTitleForPlayer(scout.Player, scout.Item));
                Toasts.Push(true, Phrase.Of("Item"), body);
                Append(Phrase.Of("Item").Show() + " — " + body);
                continue;
            }
            var tag = kind.Length == 0 ? "" : " [" + kind + "]";
            if (id is long known && _byId.TryGetValue(known, out var row))
            {
                var body = (row.Region.Length == 0 ? row.Short : row.Short + " · " + row.Region) + tag;
                Toasts.Push(true, Phrase.Of("Check"), body);
                Append(Phrase.Of("Check").Show() + " — " + body);
            }
            else
            {
                var body = (map.Length == 0 ? path : path + " · " + map) + tag;
                Toasts.Push(true, Phrase.Of("Check"), body);
                Append(Phrase.Of("Check").Show() + " — " + body);
            }
        }
    }

    void NotifyItem(ItemNote note)
    {
        /* Toujours le nom AP catalogue, jamais le path Unreal. */
        var body = _session.ApLabel(note.Player, _session.ItemTitle(note.Item));
        Toasts.Push(false, Phrase.Of("Item"), body);
        Append(Phrase.Of("Item").Show() + " — " + body);
    }

    void Mark(IReadOnlyList<long> ids, bool replace)
    {
        var before = new HashSet<long>();
        foreach (var row in _checks)
        {
            if (row.Checked)
                before.Add(row.Id);
        }
        if (replace)
        {
            var set = new HashSet<long>(ids);
            foreach (var row in _checks)
                row.Checked = set.Contains(row.Id);
        }
        else
        {
            foreach (var id in ids)
            {
                if (_byId.TryGetValue(id, out var row))
                    row.Checked = true;
            }
        }
        if (_checksLive)
        {
            var gained = 0;
            string? spot = null;
            foreach (var row in _checks)
            {
                if (!row.Checked || before.Contains(row.Id))
                    continue;
                gained++;
                spot = row.Short;
            }
            if (gained > 0)
                CheckMouse.Note(gained, spot);
        }
        else if (replace)
            _checksLive = true;
        _view.Refresh();
        UpdateCount();
        Markers.SetDone(_checks.Where(row => row.Checked).Select(row => row.Id));
        Markers.SetOpen(_checks.Where(row => !row.Checked).Select(row => row.Id));
    }

    void ReplaceItems(IReadOnlyList<ItemNote> notes)
    {
        _notes.Clear();
        _notes.AddRange(notes);
        RefreshItems();
    }

    void AddItem(ItemNote note)
    {
        _notes.Add(note);
        _items.Add(Make(note));
        ItemCount.Text = _notes.Count.ToString();
    }

    void RefreshItems()
    {
        _items.Clear();
        foreach (var note in _notes)
            _items.Add(Make(note));
        ItemCount.Text = _notes.Count.ToString();
    }

    ItemRow Make(ItemNote note)
    {
        var kind = _session.ItemKind(note.Item, note.Flags);
        return new ItemRow(
            note.Index,
            _session.ApLabel(note.Player, _session.ItemTitle(note.Item)),
            "",
            BrushFor(kind));
    }

    void UpdateCount()
    {
        var done = 0;
        foreach (var row in _checks)
        {
            if (row.Checked)
                done++;
        }
        CheckCount.Text = done + " / " + _checks.Count;
        RefreshSessionProgress();
    }

    void Append(string line)
    {
        if (line.Length == 0)
            return;
        LogBox.AppendText(line + Environment.NewLine);
        if (LogBox.LineCount > 400)
        {
            var cut = LogBox.Text.IndexOf('\n');
            if (cut >= 0)
                LogBox.Text = LogBox.Text[(cut + 1)..];
        }
        LogBox.ScrollToEnd();
    }

    void NormalizeServer()
    {
        var text = ServerBox.Text.Trim();
        if (text.StartsWith("/connect ", StringComparison.OrdinalIgnoreCase))
            text = text[9..].Trim();
        if (!text.Contains("://", StringComparison.Ordinal))
        {
            ServerBox.Text = text;
            return;
        }
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri))
            return;
        var port = uri.IsDefaultPort ? "" : ":" + uri.Port;
        ServerBox.Text = uri.Host + port;
        if (string.IsNullOrEmpty(uri.UserInfo))
            return;
        var parts = uri.UserInfo.Split(':', 2);
        if (parts.Length > 0 && parts[0].Length > 0)
            SlotBox.Text = Uri.UnescapeDataString(parts[0]);
        if (parts.Length > 1)
            PasswordBox.Password = Uri.UnescapeDataString(parts[1]);
    }

    void ApplyArgs(string[] args)
    {
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg is "--connect" or "--password" or "--name")
            {
                if (i + 1 >= args.Length)
                    continue;
                var value = args[++i];
                if (arg == "--connect")
                    ServerBox.Text = value;
                else if (arg == "--password")
                    PasswordBox.Password = value;
                else
                    SlotBox.Text = value;
            }
            else if (!arg.StartsWith('-'))
            {
                ServerBox.Text = arg;
                NormalizeServer();
            }
        }
    }

    static Brush BrushFor(string kind) => kind switch
    {
        "progression" => Progression,
        "useful" => Useful,
        "trap" => Trap,
        _ => Filler,
    };

    static Brush Freeze(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
