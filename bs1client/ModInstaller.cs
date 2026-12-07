using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace Bs1.AP.Client;

static class ModInstaller
{
    const string DllName = "dinput8.dll";
    const string ModId = "Bs1AP";
    const string ClientExeName = "Bs1.AP.Client.exe";

    static readonly string[] PackFiles =
    [
        "Bs1.AP.Client.dll",
        "Bs1.AP.Client.deps.json",
        "Bs1.AP.Client.runtimeconfig.json",
        "catalog.json",
        "dinput8.dll",
        "bioshock.apworld",
        "Splicer.yaml",
        "client_version.json",
    ];

    public static string? GameDir()
    {
        var exe = GamePaths.Exe();
        return exe == null ? null : Path.GetDirectoryName(exe);
    }

    public static string? GameRoot()
    {
        var dir = GameDir();
        if (dir == null)
            return null;
        var build = Path.GetDirectoryName(dir);
        return build == null ? null : Path.GetDirectoryName(build);
    }

    public static string? InstalledPath()
    {
        var dir = GameDir();
        return dir == null ? null : Path.Combine(dir, DllName);
    }

    public static string? ModPackDir()
    {
        var dir = GameDir();
        return dir == null ? null : Path.Combine(dir, "Mods", ModId);
    }

    public static string? BundledPath()
    {
        var next = Path.Combine(AppContext.BaseDirectory, DllName);
        if (File.Exists(next))
            return next;
        var patch = Path.Combine(AppContext.BaseDirectory, "Patchs", DllName);
        return File.Exists(patch) ? patch : null;
    }

    public static bool IsInstalled()
    {
        var dll = InstalledPath();
        var pack = ModPackDir();
        if (dll == null || pack == null)
            return false;
        if (!File.Exists(dll))
            return false;
        return File.Exists(Path.Combine(pack, ClientExeName))
            || File.Exists(Path.Combine(pack, "mod.json"));
    }

    public static bool IsUpToDate()
    {
        if (!IsInstalled())
            return false;
        var installed = InstalledPath();
        var bundled = BundledPath();
        if (installed == null || bundled == null || !File.Exists(installed) || !File.Exists(bundled))
            return false;
        if (!SameFile(installed, bundled))
            return false;
        var pack = ModPackDir();
        if (pack == null)
            return false;
        var packDll = Path.Combine(pack, "Bs1.AP.Client.dll");
        var srcDll = Path.Combine(AppContext.BaseDirectory, "Bs1.AP.Client.dll");
        if (File.Exists(srcDll) && File.Exists(packDll) && !SameFile(srcDll, packDll))
            return false;
        return File.Exists(Path.Combine(pack, ClientExeName));
    }

    /* Installe le mod comme un vrai pack in-game (DLL + Mods\Bs1AP). */
    public static string Install()
    {
        var dir = GameDir();
        if (dir == null)
            return Lang.T("Jeu introuvable. Définis BS1_PATH.");
        var bundled = BundledPath();
        if (bundled == null)
            return Lang.T("dinput8.dll absente à côté du client.");
        try
        {
            DeployDll(dir, bundled);
            DeployPack(dir);
            return GameRunning()
                ? Lang.T("Mod installé. Relance BioShock Remastered pour charger la nouvelle DLL.")
                : Lang.T("Mod installé dans le jeu (dinput8 + Mods\\Bs1AP).");
        }
        catch (Exception ex)
        {
            return Lang.TF("Installation impossible : {0}", ex.Message);
        }
    }

    /* Garantit le pack avant lancement / au démarrage client. */
    public static string Ensure()
    {
        if (GameDir() == null)
            return Lang.T("Jeu introuvable. Définis BS1_PATH.");
        if (IsUpToDate())
            return Lang.T("Mod déjà à jour dans le jeu.");
        return Install();
    }

    /* Met a jour tout seul un mod deja installe, jeu ferme (la DLL est verrouillee sinon).
       Un mod jamais installe, ou retire par le joueur, n'est pas pose. Null : rien a faire. */
    public static string? AutoUpdate()
    {
        try
        {
            if (GameRunning() || !IsInstalled() || BundledPath() == null || IsUpToDate())
                return null;
            return Install();
        }
        catch (Exception ex)
        {
            return Lang.TF("Installation impossible : {0}", ex.Message);
        }
    }

    public static string Uninstall()
    {
        var dir = GameDir();
        if (dir == null)
            return Lang.T("Jeu introuvable. Définis BS1_PATH.");

        if (!IsInstalled() && !HasIntroStub())
            return Lang.T("Mod déjà retiré.");

        try
        {
            StopGame();

            TryDelete(Path.Combine(dir, DllName));
            TryDelete(Path.Combine(dir, "dinput8.dll.old"));
            TryDelete(Path.Combine(dir, "dinput8.dll.new"));
            TryDelete(Path.Combine(dir, "dinput8.dll.broken_boot"));
            TryDelete(Path.Combine(dir, "dinput8.dll.tcc_try"));
            TryDelete(Path.Combine(dir, "dinput8.ingame.dll"));
            TryDelete(Path.Combine(dir, "bs1live.log"));

            RestoreIntroBik();

            var pack = ModPackDir();
            var packLeft = false;
            if (pack != null && Directory.Exists(pack))
            {
                if (ClientRunsFrom(pack))
                {
                    ClearPackExceptRunningClient(pack);
                    SchedulePackDelete(pack);
                    packLeft = Directory.Exists(pack);
                }
                else
                {
                    TryDeleteDirectory(pack);
                    packLeft = Directory.Exists(pack);
                }
            }

            if (packLeft)
                return Lang.T("Mod retiré du jeu. Ferme ce client pour finir de supprimer Mods\\Bs1AP.");
            return Lang.T("Mod entièrement retiré du jeu.");
        }
        catch (Exception ex)
        {
            return Lang.TF("Retrait impossible : {0}", ex.Message);
        }
    }

    static void DeployDll(string gameDir, string bundled)
    {
        var dest = Path.Combine(gameDir, DllName);
        CopyReplace(bundled, dest);
        TryDelete(Path.Combine(gameDir, "dinput8.dll.old"));
        /* Si le fichier etait verrouille, la nouvelle DLL attend en .new : ne pas la supprimer. */
        if (!SameFile(bundled, dest))
            throw new IOException(Lang.T("DLL écrite en dinput8.dll.new (fichier verrouillé). "));
        TryDelete(Path.Combine(gameDir, "dinput8.dll.new"));
    }

    static void DeployPack(string gameDir)
    {
        var pack = Path.Combine(gameDir, "Mods", ModId);
        Directory.CreateDirectory(pack);
        var srcRoot = AppContext.BaseDirectory;
        var runningFromPack = ClientRunsFrom(pack);

        DeployClientExe(srcRoot, pack, runningFromPack);

        foreach (var name in PackFiles)
        {
            var src = Path.Combine(srcRoot, name);
            if (!File.Exists(src))
                continue;
            var dest = Path.Combine(pack, name);
            if (runningFromPack && SamePath(src, dest))
                continue;
            CopyReplace(src, dest);
        }

        var patchSrc = Path.Combine(srcRoot, "Patchs");
        if (Directory.Exists(patchSrc))
            CopyTree(patchSrc, Path.Combine(pack, "Patchs"), runningFromPack);

        WriteModJson(pack);
    }

    static void DeployClientExe(string srcRoot, string pack, bool runningFromPack)
    {
        var dest = Path.Combine(pack, ClientExeName);
        var preferred = Path.Combine(srcRoot, ClientExeName);
        var desktop = Path.Combine(srcRoot, "BioShock AP.exe");
        var alt = Path.Combine(srcRoot, "BioShock Remastered AP.exe");
        var src = File.Exists(preferred) ? preferred
            : File.Exists(desktop) ? desktop
            : File.Exists(alt) ? alt
            : Environment.ProcessPath; /* exe unique : l'apphost n'est pas dans le dossier extrait */
        if (src == null)
            return;
        if (runningFromPack && SamePath(src, dest))
            return;
        CopyReplace(src, dest);
    }

    static void WriteModJson(string pack)
    {
        var version = PatchUpdater.CurrentLabel;
        if (string.IsNullOrWhiteSpace(version))
            version = AppInfo.Version;
        var json = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["id"] = ModId,
            ["name"] = "BioShock Remastered Archipelago",
            ["version"] = version,
            ["world"] = AppInfo.WorldVersion,
            ["loader"] = "dinput8",
            ["client"] = ClientExeName,
            ["installed_by"] = "Bs1.AP.Client",
        }, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(Path.Combine(pack, "mod.json"), json);
    }

    static void CopyTree(string srcDir, string destDir, bool skipSelf)
    {
        Directory.CreateDirectory(destDir);
        foreach (var file in Directory.EnumerateFiles(srcDir, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(srcDir, file);
            var dest = Path.Combine(destDir, rel);
            if (skipSelf && SamePath(file, dest))
                continue;
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            CopyReplace(file, dest);
        }
    }

    static bool HasIntroStub()
    {
        var intro = IntroBikPath();
        var full = intro + ".full";
        return File.Exists(full);
    }

    static string? IntroBikPath()
    {
        var root = GameRoot();
        return root == null
            ? null
            : Path.Combine(root, "ContentBaked", "pc", "BinkMovies", "prelude_intro.bik");
    }

    static void RestoreIntroBik()
    {
        var intro = IntroBikPath();
        if (intro == null)
            return;
        var full = intro + ".full";
        if (!File.Exists(full))
            return;
        try
        {
            File.Copy(full, intro, true);
        }
        catch
        {
        }
    }

    static bool ClientRunsFrom(string packDir)
    {
        try
        {
            var baseDir = Path.GetFullPath(AppContext.BaseDirectory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var pack = Path.GetFullPath(packDir)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return baseDir.StartsWith(pack, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    static bool SamePath(string a, string b)
    {
        try
        {
            return string.Equals(
                Path.GetFullPath(a),
                Path.GetFullPath(b),
                StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    static void ClearPackExceptRunningClient(string packDir)
    {
        foreach (var file in Directory.EnumerateFiles(packDir, "*", SearchOption.AllDirectories))
        {
            var name = Path.GetFileName(file);
            if (name.StartsWith("Bs1.AP.Client", StringComparison.OrdinalIgnoreCase))
                continue;
            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                && name.Contains("Bs1", StringComparison.OrdinalIgnoreCase))
                continue;
            TryDelete(file);
        }
        foreach (var sub in Directory.EnumerateDirectories(packDir))
            TryDeleteDirectory(sub);
    }

    static void SchedulePackDelete(string packDir)
    {
        try
        {
            var cmd = "ping 127.0.0.1 -n 4 >nul & rmdir /s /q \"" + packDir + "\"";
            Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = "/c " + cmd,
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden,
            });
        }
        catch
        {
        }
    }

    static void StopGame()
    {
        try
        {
            foreach (var proc in Process.GetProcessesByName("BioshockHD"))
            {
                try
                {
                    proc.Kill(entireProcessTree: true);
                    proc.WaitForExit(8000);
                }
                catch
                {
                }
            }
        }
        catch
        {
        }
    }

    static bool GameRunning()
    {
        try
        {
            return Process.GetProcessesByName("BioshockHD").Length > 0;
        }
        catch
        {
            return false;
        }
    }

    static void CopyReplace(string src, string dest)
    {
        try
        {
            File.Copy(src, dest, true);
            return;
        }
        catch (IOException)
        {
        }
        var old = dest + ".old";
        TryDelete(old);
        if (File.Exists(dest))
        {
            try
            {
                File.Move(dest, old);
            }
            catch (IOException)
            {
                var neu = dest + ".new";
                File.Copy(src, neu, true);
                return;
            }
        }
        File.Copy(src, dest, true);
    }

    static bool SameFile(string a, string b)
    {
        var fa = new FileInfo(a);
        var fb = new FileInfo(b);
        if (fa.Length != fb.Length)
            return false;
        return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(a)))
            == Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(b)));
    }

    static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
        }
    }

    static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, true);
        }
        catch
        {
        }
    }
}
