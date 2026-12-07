using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Bs1.AP.Client;

sealed class PatchInfo
{
    public string Version { get; set; } = "";
    public string Date { get; set; } = "";
    public string Title { get; set; } = "";
    public string Label { get; set; } = "";
    public string TitleEn { get; set; } = "";
    public string File { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public List<string> Notes { get; } = [];
    public List<string> NotesEn { get; } = [];

    public string Name => Label.Length > 0 ? Label : Version;

    public string LocalTitle => Lang.English && TitleEn.Length > 0 ? TitleEn : Title;

    public IReadOnlyList<string> LocalNotes => Lang.English && NotesEn.Count > 0 ? NotesEn : Notes;
}

sealed class PatchFeed
{
    public string Source { get; set; } = "";
    public string DeclaredLatest { get; set; } = "";
    public string? Error { get; set; }
    public List<PatchInfo> Patches { get; } = [];
    public Dictionary<string, string> Assets { get; } = new(StringComparer.OrdinalIgnoreCase);

    public PatchInfo? Latest
    {
        get
        {
            foreach (var patch in Patches)
            {
                if (string.Equals(patch.Version, DeclaredLatest, StringComparison.OrdinalIgnoreCase))
                    return patch;
            }
            PatchInfo? best = null;
            foreach (var patch in Patches)
            {
                if (best == null || PatchUpdater.Compare(patch.Version, best.Version) > 0)
                    best = patch;
            }
            return best;
        }
    }
}

static class PatchUpdater
{
    public const string FeedFile = "patches.json";
    public const string FolderName = "BS1 AP Patches";
    const string ManualFolderName = "Patchs";
    const string DoneName = "installés";
    const string LauncherEntry = "Launcher/Bs1.AP.Client.exe";

    static readonly HttpClient Http = CreateHttp();

    public static bool LauncherReplaced { get; private set; }

    public static string CurrentVersion
    {
        get
        {
            var stamped = ReadField(VersionPath, "version");
            if (!string.IsNullOrEmpty(stamped))
                return stamped;
            return AppInfo.Version;
        }
    }

    public static string CurrentLabel => ReadField(VersionPath, "label") ?? CurrentVersion;

    public static string HomeDir
    {
        get
        {
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe))
                return Path.GetDirectoryName(exe)!;
            return AppContext.BaseDirectory;
        }
    }

    public static string ManualFolder
    {
        get
        {
            var dir = Path.Combine(HomeDir, ManualFolderName);
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string Source
    {
        get
        {
            var custom = (Prefs.Load().PatchSource ?? "").Trim();
            if (custom.Length > 0)
                return custom;
            var local = DefaultSource;
            return local.Length > 0 ? local : AppInfo.UpdateFeedUrl;
        }
    }

    public static string DefaultSource
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                var candidate = Path.Combine(dir.FullName, FolderName);
                if (Directory.Exists(candidate))
                    return candidate;
                dir = dir.Parent;
            }
            return "";
        }
    }

    static string VersionPath => Path.Combine(HomeDir, "client_version.json");

    static string DoneFolder => Path.Combine(ManualFolder, DoneName);

    static string WorkFolder => Path.Combine(AppInfo.DataDir, "patches");

    static HttpClient CreateHttp()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("BS1-AP-Client/" + AppInfo.Version);
        return http;
    }

    public static void EnsureFolder()
    {
        var folder = ManualFolder;
        var target = Path.Combine(folder, FeedFile);
        if (File.Exists(target))
            return;
        var bundled = Path.Combine(AppContext.BaseDirectory, ManualFolderName, FeedFile);
        if (File.Exists(bundled) && !string.Equals(bundled, target, StringComparison.OrdinalIgnoreCase))
            File.Copy(bundled, target);
    }

    public static bool IsRemote(string source)
    {
        return IsWeb(source) || IsGitHub(source);
    }

    static bool IsWeb(string source) =>
        source.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
        || source.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    static bool IsGitHub(string source) =>
        source.StartsWith("github:", StringComparison.OrdinalIgnoreCase);

    public static int Compare(string a, string b)
    {
        Version left = Version.TryParse(Normalize(a), out var parsedLeft) ? parsedLeft : new Version(0, 0);
        Version right = Version.TryParse(Normalize(b), out var parsedRight) ? parsedRight : new Version(0, 0);
        return left.CompareTo(right);
    }

    public static async Task<PatchFeed> CheckAsync()
    {
        var feed = new PatchFeed { Source = Source };
        if (feed.Source.Length == 0)
        {
            feed.Error = Lang.TF("Aucune source de mises à jour (dossier « {0} » introuvable).", FolderName);
            return feed;
        }
        try
        {
            var location = IsGitHub(feed.Source) ? feed.Source : FeedLocation(feed.Source);
            string text;
            if (IsGitHub(location))
                text = await GitHubFeedAsync(feed);
            else if (IsWeb(location))
                text = await Http.GetStringAsync(location);
            else
            {
                if (!File.Exists(location))
                {
                    feed.Error = Lang.TF("Fichier de mises à jour introuvable : {0}", location);
                    return feed;
                }
                text = await Task.Run(() => File.ReadAllText(location));
            }
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.TryGetProperty("latest", out var latest) && latest.ValueKind == JsonValueKind.String)
                feed.DeclaredLatest = latest.GetString() ?? "";
            if (doc.RootElement.TryGetProperty("patches", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                foreach (var entry in list.EnumerateArray())
                {
                    var patch = ReadInfo(entry);
                    if (patch.Version.Length > 0 && patch.File.Length > 0)
                        feed.Patches.Add(patch);
                }
            }
        }
        catch (Exception ex)
        {
            feed.Error = Lang.TF("Vérification des mises à jour impossible : {0}", ex.Message);
        }
        return feed;
    }

    public static PatchFeed ReadFeed() => CheckAsync().GetAwaiter().GetResult();

    public static PatchInfo? FindManual()
    {
        PatchInfo? best = null;
        var current = CurrentVersion;
        foreach (var zip in Directory.GetFiles(ManualFolder, "*.zip"))
        {
            var patch = ReadZip(zip);
            if (patch == null)
                continue;
            if (Compare(patch.Version, current) <= 0)
            {
                MoveToDone(zip);
                continue;
            }
            if (best == null || Compare(patch.Version, best.Version) > 0)
                best = patch;
        }
        return best;
    }

    public static int CountOld()
    {
        var n = Directory.Exists(DoneFolder) ? Directory.GetFiles(DoneFolder, "*.zip").Length : 0;
        if (Directory.Exists(WorkFolder))
            n += Directory.GetFiles(WorkFolder, "*.zip", SearchOption.AllDirectories).Length;
        return n;
    }

    public static int ClearOld()
    {
        var n = 0;
        if (Directory.Exists(DoneFolder))
        {
            foreach (var file in Directory.GetFiles(DoneFolder, "*.zip"))
            {
                File.Delete(file);
                n++;
            }
        }
        if (Directory.Exists(WorkFolder))
        {
            foreach (var file in Directory.GetFiles(WorkFolder, "*.zip", SearchOption.AllDirectories))
            {
                try { File.Delete(file); n++; } catch (Exception) { }
            }
        }
        return n;
    }

    public static async Task<string> ApplyAsync(PatchInfo patch, bool manual, string? archipelago)
    {
        if (Process.GetProcessesByName("BioshockHD").Length > 0)
            throw new InvalidOperationException(Lang.T("BioShock est lancé. Ferme le jeu avant de mettre à jour."));
        if (Compare(patch.Version, CurrentVersion) < 0)
            throw new InvalidOperationException(Lang.TF(
                "Ce patch ({0}) est plus ancien que le client actuel ({1}). Installation annulée pour ne pas baisser la version.",
                patch.Version, CurrentVersion));

        Directory.CreateDirectory(WorkFolder);
        var zip = Path.Combine(WorkFolder, "bs1ap_patch_" + patch.Version + ".zip");
        if (manual)
        {
            if (!File.Exists(patch.File))
                throw new FileNotFoundException(Lang.TF("Patch introuvable : {0}", patch.File));
            File.Copy(patch.File, zip, true);
        }
        else
        {
            var feed = await CheckAsync();
            if (feed.Error != null)
                throw new InvalidOperationException(feed.Error);
            await DownloadAsync(feed, patch, zip);
        }

        if (patch.Sha256.Length == 64 && !string.Equals(Hash(zip), patch.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            try { File.Delete(zip); } catch (Exception) { }
            throw new InvalidDataException(Lang.T("Patch altéré ou corrompu : SHA256 du zip ne correspond pas. Rien n'a été installé."));
        }

        var summary = await ApplyZipAsync(zip, patch, archipelago);
        if (manual)
            MoveToDone(patch.File);
        return summary;
    }

    static async Task DownloadAsync(PatchFeed feed, PatchInfo patch, string zip)
    {
        if (IsGitHub(feed.Source))
        {
            if (!feed.Assets.TryGetValue(patch.File, out var assetUrl))
                throw new FileNotFoundException(Lang.TF("Patch absent du dépôt des mises à jour : {0}", patch.File));
            using var resp = await GitHubGetAsync(assetUrl, "application/octet-stream");
            await File.WriteAllBytesAsync(zip, await resp.Content.ReadAsByteArrayAsync());
            return;
        }
        var from = ZipLocation(feed.Source, patch.File);
        if (IsWeb(from))
        {
            await File.WriteAllBytesAsync(zip, await Http.GetByteArrayAsync(from));
            return;
        }
        if (!File.Exists(from))
            throw new FileNotFoundException(Lang.TF("Patch introuvable : {0}", from));
        File.Copy(from, zip, true);
    }

    static async Task<string> ApplyZipAsync(string zip, PatchInfo patch, string? archipelago)
    {
        await Task.Yield();
        var extracted = Path.Combine(Path.GetTempPath(), "bs1ap_patch_" + patch.Version);
        if (Directory.Exists(extracted))
            Directory.Delete(extracted, true);
        ZipFile.ExtractToDirectory(zip, extracted);
        if (!File.Exists(Path.Combine(extracted, "patch.json")))
            throw new InvalidDataException(Lang.T("Ce zip n'est pas un patch du client BioShock (patch.json absent)."));

        var dll = Find(extracted, "dinput8.dll");
        var world = Find(extracted, "bioshock.apworld");
        var launcher = Find(extracted, LauncherEntry.Replace('/', Path.DirectorySeparatorChar));
        if (dll == null && world == null && launcher == null)
            throw new InvalidDataException(Lang.T("Ce zip n'est pas un patch du client BioShock (dll, apworld ou lanceur absent)."));

        var summary = new StringBuilder();
        if (dll != null)
        {
            var game = GamePaths.Exe();
            if (game == null)
                summary.Append(Lang.T("DLL non copiée : le jeu est introuvable. "));
            else
            {
                var target = Path.Combine(Path.GetDirectoryName(game)!, "dinput8.dll");
                try
                {
                    File.Copy(dll, target, true);
                }
                catch (IOException)
                {
                    File.Copy(dll, target + ".new", true);
                    summary.Append(Lang.T("DLL écrite en dinput8.dll.new (fichier verrouillé). "));
                }
                summary.Append(Lang.T("DLL du jeu mise à jour. Relance BioShock. "));
            }
            try
            {
                File.Copy(dll, Path.Combine(HomeDir, "dinput8.dll"), true);
            }
            catch (IOException)
            {
                File.Copy(dll, Path.Combine(HomeDir, "dinput8.dll.new"), true);
            }
        }
        if (world != null)
        {
            File.Copy(world, Path.Combine(HomeDir, "bioshock.apworld"), true);
            if (!string.IsNullOrWhiteSpace(archipelago))
            {
                var dir = Path.Combine(archipelago, "custom_worlds");
                Directory.CreateDirectory(dir);
                File.Copy(world, Path.Combine(dir, "bioshock.apworld"), true);
                summary.Append(Lang.T("apworld mis à jour dans Archipelago. "));
            }
            else
                summary.Append(Lang.T("apworld copié à côté du client. "));
        }
        var catalog = Find(extracted, "catalog.json");
        if (catalog != null)
        {
            File.Copy(catalog, Path.Combine(HomeDir, "catalog.json"), true);
            summary.Append(Lang.T("catalog.json mis à jour. "));
        }
        var yaml = Find(extracted, "Splicer.yaml");
        if (yaml != null)
            File.Copy(yaml, Path.Combine(HomeDir, "Splicer.yaml"), true);
        LauncherReplaced = false;
        /* Le client ne peut pas écraser ses propres fichiers : on les pose en .new,
           Restart() les met en place une fois le client fermé, puis le relance. */
        var clientDll = Find(extracted, "Bs1.AP.Client.dll");
        if (clientDll != null)
        {
            var target = Path.Combine(HomeDir, "Bs1.AP.Client.dll");
            if (!File.Exists(target) || Hash(target) != Hash(clientDll))
            {
                File.Copy(clientDll, target + ".new", true);
                LauncherReplaced = true;
                summary.Append(Lang.T("DLL client mise à jour. "));
            }
        }
        var running = Environment.ProcessPath;
        if (launcher != null && !string.IsNullOrEmpty(running))
        {
            File.Copy(launcher, running + ".new", true);
            LauncherReplaced = true;
        }

        Stamp(patch);
        try { Directory.Delete(extracted, true); } catch (IOException) { }
        summary.Insert(0, Lang.TF("Client mis à jour en version {0}. ", patch.Name));
        if (LauncherReplaced)
            summary.Append(Lang.T("Le client va redémarrer pour terminer la mise à jour."));
        return summary.ToString().Trim();
    }

    public static void Restart()
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe))
            return;
        static string Quote(string path) => "'" + path.Replace("'", "''") + "'";
        var script = new StringBuilder(
            "$p = Get-Process -Id " + Environment.ProcessId + " -ErrorAction SilentlyContinue; if ($p) { [void]$p.WaitForExit(30000) }; ");
        var pending = 0;
        foreach (var file in new[] { Path.Combine(HomeDir, "Bs1.AP.Client.dll"), exe })
        {
            if (!File.Exists(file + ".new"))
                continue;
            pending++;
            script.Append("for ($i = 0; $i -lt 30; $i++) { try { Move-Item -LiteralPath " + Quote(file + ".new")
                + " -Destination " + Quote(file) + " -Force -ErrorAction Stop; break } catch { Start-Sleep -Seconds 1 } }; ");
        }
        if (pending == 0)
            return;
        script.Append("Start-Process -FilePath " + Quote(exe));
        Process.Start(new ProcessStartInfo("powershell.exe")
        {
            Arguments = "-NoProfile -WindowStyle Hidden -Command \"" + script.ToString().Replace("\"", "\\\"") + "\"",
            CreateNoWindow = true,
            UseShellExecute = false,
        });
        System.Windows.Application.Current?.Shutdown();
    }

    static void Stamp(PatchInfo patch)
    {
        var text = JsonSerializer.Serialize(new
        {
            version = patch.Version,
            label = patch.Name,
            date = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
        }, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(VersionPath, text, new UTF8Encoding(false));
    }

    static async Task<string> GitHubFeedAsync(PatchFeed feed)
    {
        var repo = feed.Source["github:".Length..].Trim().Trim('/');
        string json;
        using (var resp = await GitHubGetAsync("https://api.github.com/repos/" + repo + "/releases?per_page=50", "application/vnd.github+json"))
            json = await resp.Content.ReadAsStringAsync();
        using (var doc = JsonDocument.Parse(json))
        {
            foreach (var release in doc.RootElement.EnumerateArray())
            {
                if (release.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True)
                    continue;
                if (!release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
                    continue;
                foreach (var asset in assets.EnumerateArray())
                {
                    var name = Str(asset, "name");
                    var url = Str(asset, "url");
                    if (name.Length > 0 && url.Length > 0 && !feed.Assets.ContainsKey(name))
                        feed.Assets[name] = url;
                }
            }
        }
        if (!feed.Assets.TryGetValue(FeedFile, out var feedUrl))
            throw new InvalidOperationException(Lang.TF("aucune release avec {0} dans {1}", FeedFile, repo));
        using var feedResp = await GitHubGetAsync(feedUrl, "application/octet-stream");
        return await feedResp.Content.ReadAsStringAsync();
    }

    static HttpRequestMessage GitHubRequest(string url, string accept)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Accept.ParseAdd(accept);
        if (AppInfo.UpdateToken.Length > 0)
            req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", AppInfo.UpdateToken);
        req.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        return req;
    }

    static async Task<HttpResponseMessage> GitHubGetAsync(string url, string accept)
    {
        var resp = await Http.SendAsync(GitHubRequest(url, accept));
        if (resp.IsSuccessStatusCode)
            return resp;
        var code = (int)resp.StatusCode;
        resp.Dispose();
        if (code is 401 or 404)
            throw new InvalidOperationException(Lang.TF("dépôt des mises à jour inaccessible [{0}]", code));
        if (code is 403 or 429)
            throw new InvalidOperationException(Lang.TF("GitHub limite les vérifications pour l'instant, réessaie plus tard [{0}]", code));
        throw new InvalidOperationException(Lang.TF("GitHub a répondu {0}", code));
    }

    static string FeedLocation(string source)
    {
        if (source.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            return source;
        return IsWeb(source) ? source.TrimEnd('/') + "/" + FeedFile : Path.Combine(source, FeedFile);
    }

    static string ZipLocation(string source, string file)
    {
        if (IsWeb(file) || Path.IsPathRooted(file))
            return file;
        var feed = FeedLocation(source);
        if (IsWeb(feed))
            return feed[..(feed.LastIndexOf('/') + 1)] + Uri.EscapeDataString(file);
        return Path.Combine(Path.GetDirectoryName(feed)!, file);
    }

    static PatchInfo? ReadZip(string zip)
    {
        try
        {
            using var archive = ZipFile.OpenRead(zip);
            var entry = archive.GetEntry("patch.json");
            if (entry == null)
                return null;
            using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
            using var doc = JsonDocument.Parse(reader.ReadToEnd());
            var info = ReadInfo(doc.RootElement);
            info.File = zip;
            return info.Version.Length > 0 ? info : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    static PatchInfo ReadInfo(JsonElement entry)
    {
        var info = new PatchInfo
        {
            Version = Str(entry, "version"),
            Date = Str(entry, "date"),
            Title = Str(entry, "title"),
            Label = Str(entry, "label"),
            TitleEn = Str(entry, "title_en"),
            File = Str(entry, "file"),
            Sha256 = Str(entry, "sha256"),
        };
        Notes(entry, "notes", info.Notes);
        Notes(entry, "notes_en", info.NotesEn);
        return info;
    }

    static void Notes(JsonElement entry, string name, List<string> into)
    {
        if (!entry.TryGetProperty(name, out var notes) || notes.ValueKind != JsonValueKind.Array)
            return;
        foreach (var note in notes.EnumerateArray())
        {
            if (note.ValueKind == JsonValueKind.String && note.GetString() is string text)
                into.Add(text);
        }
    }

    static string Str(JsonElement entry, string name)
    {
        return entry.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? (value.GetString() ?? "").Trim()
            : "";
    }

    static string? ReadField(string path, string field)
    {
        try
        {
            if (!File.Exists(path))
                return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String)
            {
                var text = (value.GetString() ?? "").Trim();
                return text.Length > 0 ? text : null;
            }
        }
        catch (Exception)
        {
        }
        return null;
    }

    static string? Find(string root, string relative)
    {
        var path = Path.Combine(root, relative);
        if (File.Exists(path))
            return path;
        var name = Path.GetFileName(relative);
        foreach (var file in Directory.GetFiles(root, name, SearchOption.AllDirectories))
            return file;
        return null;
    }

    static void MoveToDone(string zip)
    {
        try
        {
            Directory.CreateDirectory(DoneFolder);
            var target = Path.Combine(DoneFolder, Path.GetFileName(zip));
            if (File.Exists(target))
                File.Delete(target);
            File.Move(zip, target);
        }
        catch (Exception)
        {
        }
    }

    static string Hash(string path)
    {
        using var sha = SHA256.Create();
        using var file = File.OpenRead(path);
        return Convert.ToHexString(sha.ComputeHash(file));
    }

    static string Normalize(string value)
    {
        value = (value ?? "").Trim().TrimStart('v', 'V');
        return value.Contains('.') ? value : value + ".0";
    }
}
