using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Bs1.AP.Client;

sealed class PipeReply
{
    public bool Ok { get; init; }
    public string Error { get; init; } = "";
    public int Proto { get; init; }
    public bool Holo { get; init; }
    public string Scan { get; init; } = "";
    public string Map { get; init; } = "";
    public bool Player { get; init; }
    public int Pickups { get; init; }
    public int GiveOk { get; init; }
    public int GiveFail { get; init; }
    public int Strip { get; init; }
    public int Grants { get; init; }
    public bool Victory { get; init; }
    public int Reload { get; init; }
    public float PlayerX { get; init; }
    public float PlayerY { get; init; }
    public float PlayerZ { get; init; }
    public float PlayerYaw { get; init; }
    public float PlayerPitch { get; init; }
    public List<(string Map, string Path, string Kind)> Checks { get; init; } = [];
    public List<PipeMark> Markers { get; init; } = [];

    public static PipeReply Fail(string error) => new() { Error = error };

    public bool Transient =>
        Error.Contains("231", StringComparison.Ordinal)
        || Error.Contains("All pipe instances", StringComparison.OrdinalIgnoreCase)
        || Error.Contains("pas de réponse", StringComparison.OrdinalIgnoreCase)
        || Error.Contains("timeout", StringComparison.OrdinalIgnoreCase)
        || Error.Contains("occup", StringComparison.OrdinalIgnoreCase);
}

sealed class PipeMark
{
    public string Map { get; init; } = "";
    public string Path { get; init; } = "";
    public string Kind { get; init; } = "";
    public float X { get; init; }
    public float Y { get; init; }
    public float Z { get; init; }
}

static class GamePipe
{
    const string PipeName = "Bs2Live";
    const int Buffer = 32768;
    static readonly SemaphoreSlim Gate = new(1, 1);

    public static PipeReply Poll() => Call("{\"op\":\"poll\"}");

    /* Pose caméra seule (~chaque frame holo) — pas de walk/markers. */
    public static PipeReply Pose() => Call("{\"op\":\"pose\"}");

    public static PipeReply CfgScope(int scope, bool strip)
    {
        var payload = "{\"op\":\"cfg\",\"scope\":" + scope + ",\"strip\":" + (strip ? "1" : "0") + "}";
        return Call(payload);
    }

    public static PipeReply Grant(string name)
    {
        return Grant("class", name, 1);
    }

    public static PipeReply Grant(string kind, string name, int amount)
    {
        if (string.Equals(kind, "trap", StringComparison.OrdinalIgnoreCase))
            kind = name;
        var payload = "{\"op\":\"grant\",\"kind\":" + JsonSerializer.Serialize(kind ?? "class")
            + ",\"name\":" + JsonSerializer.Serialize(name ?? "")
            + ",\"amount\":" + amount + "}";
        return Call(payload);
    }

    /* Retour dans un niveau deja visite (execute par le mod des que le jeu reprend la main). */
    /* Sauvegarde automatique du jeu quelques secondes plus tard. */
    public static PipeReply AutoSave() => Call("{\"op\":\"autosave\"}");

    public static PipeReply Warp(string map) => Call("{\"op\":\"warp\",\"map\":\"" + map + "\"}");

    /* Ajoute un niveau visite au menu de la bathysphere du jeu. */
    public static PipeReply Unlock(string map) => Call("{\"op\":\"unlock\",\"map\":\"" + map + "\"}");

    /* Oublie les checks deja emis par le mod (nouvelle seed sans relancer le jeu). */
    public static PipeReply Reset() => Call("{\"op\":\"reset\"}");

    /* Nom affich� par le jeu dans le conteneur : ASCII seulement, le mod ne d�code pas l'UTF-8. */
    public static PipeReply Label(string map, string path, string text)
    {
        var plain = new string(text.Normalize(System.Text.NormalizationForm.FormD)
            .Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c)
                != System.Globalization.UnicodeCategory.NonSpacingMark)
            .Select(c => c is >= ' ' and <= '~' and not '"' and not '\\' ? c : '\'')
            .Take(63).ToArray());
        return Call("{\"op\":\"label\",\"map\":\"" + map + "\",\"path\":\"" + path
            + "\",\"text\":\"" + plain + "\"}");
    }

    public static PipeReply Claim(string map, string path)
    {
        var payload = "{\"op\":\"claim\",\"map\":" + JsonSerializer.Serialize(map)
            + ",\"path\":" + JsonSerializer.Serialize(path) + "}";
        return Call(payload);
    }

    /* Check persisté côté client : la DLL peut le sortir de sa queue de replay (DLL 1.0.4+). */
    public static PipeReply Ack(string map, string path)
    {
        var payload = "{\"op\":\"ack\",\"map\":" + JsonSerializer.Serialize(map)
            + ",\"path\":" + JsonSerializer.Serialize(path) + "}";
        return Call(payload);
    }

    static PipeReply Call(string payload)
    {
        Gate.Wait();
        try
        {
            PipeReply? last = null;
            for (var attempt = 0; attempt < 5; attempt++)
            {
                last = Exchange(payload);
                if (last.Ok || !last.Transient)
                    return last;
                Thread.Sleep(80 + attempt * 60);
            }
            return last ?? PipeReply.Fail("pipe Bs2Live");
        }
        finally
        {
            Gate.Release();
        }
    }

    static PipeReply Exchange(string payload)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.None);
            pipe.Connect(2500);
            try { pipe.ReadTimeout = 6000; } catch (InvalidOperationException) { }
            var bytes = Encoding.UTF8.GetBytes(payload.EndsWith('\n') ? payload : payload + "\n");
            pipe.Write(bytes, 0, bytes.Length);
            pipe.Flush();
            return Parse(ReadLine(pipe));
        }
        catch (TimeoutException)
        {
            return PipeReply.Fail("pas de réponse");
        }
        catch (IOException ex)
        {
            return PipeReply.Fail(ex.Message);
        }
        catch (Exception ex)
        {
            return PipeReply.Fail(ex.Message);
        }
    }

    static string ReadLine(Stream pipe)
    {
        using var raw = new MemoryStream();
        var buf = new byte[Buffer];
        while (raw.Length < 200000)
        {
            var n = pipe.Read(buf, 0, buf.Length);
            if (n <= 0)
                break;
            var cut = Array.IndexOf(buf, (byte)'\n', 0, n);
            if (cut >= 0)
            {
                raw.Write(buf, 0, cut);
                break;
            }
            raw.Write(buf, 0, n);
        }
        return Encoding.UTF8.GetString(raw.ToArray());
    }

    static PipeReply Parse(string text)
    {
        if (text.Length == 0)
            return PipeReply.Fail("réponse vide");
        using var doc = JsonDocument.Parse(text);
        var root = doc.RootElement;
        var ok = root.TryGetProperty("ok", out var okEl) && okEl.ValueKind == JsonValueKind.True;
        var error = root.TryGetProperty("error", out var err) ? err.GetString() ?? "" : "";
        var proto = root.TryGetProperty("proto", out var protoEl) && protoEl.TryGetInt32(out var p) ? p : 0;
        var holo = root.TryGetProperty("holo", out var holoEl)
            && (holoEl.ValueKind == JsonValueKind.True
                || (holoEl.TryGetInt32(out var hv) && hv != 0));
        var scan = root.TryGetProperty("scan", out var scanEl) ? scanEl.GetString() ?? "" : "";
        var map = root.TryGetProperty("map", out var mapEl) ? mapEl.GetString() ?? "" : "";
        var pickups = root.TryGetProperty("pickups", out var pickEl) && pickEl.TryGetInt32(out var count)
            ? count
            : (root.TryGetProperty("tracked", out var trEl) && trEl.TryGetInt32(out var tracked) ? tracked : 0);
        int Int(string key) =>
            root.TryGetProperty(key, out var el) && el.TryGetInt32(out var n) ? n : 0;
        float Num(string key)
        {
            if (!root.TryGetProperty(key, out var el))
                return 0;
            if (el.TryGetSingle(out var v))
                return v;
            return el.TryGetInt32(out var i) ? i : 0;
        }
        var checks = new List<(string, string, string)>();
        if (root.TryGetProperty("checks", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var row in list.EnumerateArray())
            {
                var rowMap = row.TryGetProperty("map", out var m) ? m.GetString() ?? "" : "";
                var path = row.TryGetProperty("path", out var pathEl) ? pathEl.GetString() ?? "" : "";
                var kind = row.TryGetProperty("kind", out var kindEl) ? kindEl.GetString() ?? "" : "";
                if (rowMap.Length > 0 && path.Length > 0)
                    checks.Add((rowMap, path, kind));
            }
        }
        var markers = new List<PipeMark>();
        if (root.TryGetProperty("markers", out var marks) && marks.ValueKind == JsonValueKind.Array)
        {
            foreach (var row in marks.EnumerateArray())
            {
                var rowMap = row.TryGetProperty("map", out var m) ? m.GetString() ?? "" : "";
                var path = row.TryGetProperty("path", out var pathEl) ? pathEl.GetString() ?? "" : "";
                var kind = row.TryGetProperty("kind", out var kindEl) ? kindEl.GetString() ?? "" : "";
                if (rowMap.Length == 0 || path.Length == 0)
                    continue;
                float MarkNum(string key)
                {
                    if (!row.TryGetProperty(key, out var el))
                        return 0;
                    if (el.TryGetSingle(out var v))
                        return v;
                    return el.TryGetInt32(out var i) ? i : 0;
                }
                markers.Add(new PipeMark
                {
                    Map = rowMap,
                    Path = path,
                    Kind = kind,
                    X = MarkNum("x"),
                    Y = MarkNum("y"),
                    Z = MarkNum("z"),
                });
            }
        }
        return new PipeReply
        {
            Ok = ok,
            Error = error,
            Proto = proto,
            Holo = holo,
            Scan = scan,
            Map = map,
            Player = Int("player") != 0,
            Pickups = pickups,
            GiveOk = Int("give_ok"),
            GiveFail = Int("give_fail"),
            Strip = Int("strip"),
            Grants = Int("grants"),
            Victory = Int("victory") != 0
                || (root.TryGetProperty("victory", out var vic) && vic.ValueKind == JsonValueKind.True),
            Reload = Int("reload"),
            PlayerX = Num("px"),
            PlayerY = Num("py"),
            PlayerZ = Num("pz"),
            PlayerYaw = Num("pyaw"),
            PlayerPitch = Num("ppitch"),
            Checks = checks,
            Markers = markers,
        };
    }
}

static class GamePaths
{
    public const int SteamAppId = 409710;

    public static string? Exe()
    {
        var env = Environment.GetEnvironmentVariable("BS1_PATH");
        if (!string.IsNullOrWhiteSpace(env))
        {
            if (File.Exists(env) && env.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                return env;
            var direct = Path.Combine(env, "Build", "Final", "BioshockHD.exe");
            if (File.Exists(direct))
                return direct;
            var nested = Path.Combine(env, "BioshockHD.exe");
            if (File.Exists(nested))
                return nested;
        }

        foreach (var library in SteamLibraries())
        {
            foreach (var folder in new[] { "BioShock Remastered", "BioShock" })
            {
                var exe = Path.Combine(library, "steamapps", "common", folder, "Build", "Final", "BioshockHD.exe");
                if (File.Exists(exe))
                    return exe;
            }
        }
        return null;
    }

    public static bool IsRunning()
        => Process.GetProcessesByName("BioshockHD").Length > 0;

    public static string? SteamExe()
    {
        foreach (var library in SteamLibraries())
        {
            var steam = Path.Combine(library, "steam.exe");
            if (File.Exists(steam))
                return steam;
        }
        return null;
    }

    /// <summary>Ouvre le jeu via Steam (DRM), sinon l'exe direct.</summary>
    public static bool Launch(out string error)
    {
        error = "";
        if (IsRunning())
            return true;

        try
        {
            Process.Start(new ProcessStartInfo($"steam://rungameid/{SteamAppId}")
            {
                UseShellExecute = true,
            });
            return true;
        }
        catch (Exception)
        {
            /* fallback ci-dessous */
        }

        var steam = SteamExe();
        if (steam != null)
        {
            try
            {
                Process.Start(new ProcessStartInfo(steam)
                {
                    Arguments = $"-applaunch {SteamAppId}",
                    UseShellExecute = true,
                });
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }
        }

        var exe = Exe();
        if (exe == null)
        {
            error = "Jeu introuvable. Définis BS1_PATH.";
            return false;
        }
        try
        {
            Process.Start(new ProcessStartInfo(exe)
            {
                WorkingDirectory = Path.GetDirectoryName(exe)!,
                UseShellExecute = true,
            });
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    static IEnumerable<string> SteamLibraries()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var roots = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Steam"),
        };
        foreach (var root in roots)
        {
            if (Directory.Exists(root) && seen.Add(root))
                yield return root;
            var vdf = Path.Combine(root, "steamapps", "libraryfolders.vdf");
            if (!File.Exists(vdf))
                continue;
            foreach (Match match in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\""))
            {
                var path = match.Groups[1].Value.Replace("\\\\", "\\");
                if (Directory.Exists(path) && seen.Add(path))
                    yield return path;
            }
        }
    }
}
