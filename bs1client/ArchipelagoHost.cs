using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Bs1.AP.Client;

static class ArchipelagoHost
{
    public const string ReleasesUrl = "https://github.com/ArchipelagoMW/Archipelago/releases/tag/0.6.2";
    public const string UploadUrl = "https://archipelago.gg/uploads";

    public static bool IsInstall(string path)
    {
        return !string.IsNullOrWhiteSpace(path) && (HasExe(path) || HasSource(path));
    }

    public static string? Find()
    {
        var roots = new[]
        {
            @"D:\logicel de game\Archipelago-0.6.2\Archipelago-0.6.2",
            @"C:\ProgramData\Archipelago",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Archipelago"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Archipelago"),
        };
        foreach (var root in roots)
        {
            if (IsInstall(root))
                return root;
        }
        return null;
    }

    public static string BundledApworld()
    {
        return Path.Combine(AppContext.BaseDirectory, "bioshock.apworld");
    }

    public static string InstalledApworld(string apPath)
    {
        return Path.Combine(apPath, "custom_worlds", "bioshock.apworld");
    }

    public static bool ApworldReady(string apPath)
    {
        var installed = InstalledApworld(apPath);
        var bundled = BundledApworld();
        if (!File.Exists(installed) || !File.Exists(bundled))
            return false;
        return HashOf(installed) == HashOf(bundled);
    }

    public static void InstallApworld(string apPath)
    {
        var bundled = BundledApworld();
        if (!File.Exists(bundled))
            throw new FileNotFoundException(bundled);
        var dir = Path.Combine(apPath, "custom_worlds");
        Directory.CreateDirectory(dir);
        File.Copy(bundled, InstalledApworld(apPath), true);
    }

    public static async Task<string> GenerateAsync(string apPath, IReadOnlyList<string> yamls, Action<string> log)
    {
        var root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "bs1ap",
            "host");
        var players = Path.Combine(root, "players");
        var output = Path.Combine(root, "output");
        if (Directory.Exists(players))
            Directory.Delete(players, true);
        Directory.CreateDirectory(players);
        Directory.CreateDirectory(output);
        foreach (var yaml in yamls)
            File.Copy(yaml, Path.Combine(players, Path.GetFileName(yaml)), true);

        var started = DateTime.Now.AddSeconds(-2);
        var psi = StartInfo(apPath, true);
        AddArg(psi, "--player_files_path");
        AddArg(psi, players);
        AddArg(psi, "--outputpath");
        AddArg(psi, output);
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        log("Génération lancée.");
        using var process = new Process { StartInfo = psi };
        process.OutputDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) log(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) log(e.Data); };
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0)
            throw new InvalidOperationException("code " + process.ExitCode);

        string? newest = null;
        var newestTime = started;
        foreach (var zip in Directory.GetFiles(output, "AP_*.zip"))
        {
            var time = File.GetLastWriteTime(zip);
            if (time >= newestTime)
            {
                newest = zip;
                newestTime = time;
            }
        }
        if (newest == null)
            throw new InvalidOperationException("AP_*.zip");
        log(newest);
        return newest;
    }

    public static void StartServer(string apPath, string zip)
    {
        var quoted = "\"" + zip + "\"";
        ProcessStartInfo psi;
        if (File.Exists(Path.Combine(apPath, "ArchipelagoServer.exe")))
        {
            psi = new ProcessStartInfo(Path.Combine(apPath, "ArchipelagoServer.exe"))
            {
                WorkingDirectory = apPath,
                UseShellExecute = true,
                Arguments = quoted,
            };
        }
        else
        {
            psi = new ProcessStartInfo("python")
            {
                WorkingDirectory = apPath,
                UseShellExecute = true,
                Arguments = "\"" + Path.Combine(apPath, "MultiServer.py") + "\" " + quoted,
            };
        }
        Process.Start(psi);
    }

    static ProcessStartInfo StartInfo(string apPath, bool capture)
    {
        var psi = new ProcessStartInfo
        {
            WorkingDirectory = apPath,
            UseShellExecute = false,
            CreateNoWindow = capture,
            RedirectStandardOutput = capture,
            RedirectStandardError = capture,
        };
        if (HasExe(apPath))
        {
            psi.FileName = Path.Combine(apPath, "ArchipelagoGenerate.exe");
        }
        else
        {
            psi.FileName = "python";
            psi.ArgumentList.Add(Path.Combine(apPath, "Generate.py"));
        }
        psi.StandardOutputEncoding = Encoding.UTF8;
        psi.StandardErrorEncoding = Encoding.UTF8;
        return psi;
    }

    static void AddArg(ProcessStartInfo psi, string value) => psi.ArgumentList.Add(value);

    static bool HasExe(string path) => File.Exists(Path.Combine(path, "ArchipelagoGenerate.exe"));

    static bool HasSource(string path) => File.Exists(Path.Combine(path, "Generate.py"));

    static string HashOf(string path)
    {
        using var sha = SHA256.Create();
        using var file = File.OpenRead(path);
        return Convert.ToHexString(sha.ComputeHash(file));
    }
}
