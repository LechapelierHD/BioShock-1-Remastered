using System.IO;

namespace Bs1.AP.Client;

/* Fin d'un multimonde : sort du jeu les sauvegardes de la seed. Rien n'est détruit,
   tout est déplacé dans %LOCALAPPDATA%\bs1ap\archive. */
static class SeedCleanup
{
    /* Session enregistrée avant l'ajout de StartedUtc : tout ce qui date d'avant le
       premier client Archipelago est une sauvegarde perso et reste en place. */
    static readonly DateTime FirstClientUtc = new(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc);

    public static (int Moved, int Failed, string Folder) Run(SessionRecord session)
    {
        var local = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "bs1ap");
        var seed = Clean(session.Seed);
        var folder = Path.Combine(local, "archive",
            DateTime.Now.ToString("yyyyMMdd-HHmmss") + (seed.Length == 0 ? "" : "-" + seed));
        var since = session.StartedUtc ?? FirstClientUtc;
        var moved = 0;
        var failed = 0;

        void Move(string dir, string pattern, string target, Func<string, bool> wanted)
        {
            if (!Directory.Exists(dir))
                return;
            foreach (var file in Directory.GetFiles(dir, pattern))
            {
                try
                {
                    if (!wanted(file))
                        continue;
                    var into = Path.Combine(folder, target);
                    Directory.CreateDirectory(into);
                    File.Move(file, Path.Combine(into, Path.GetFileName(file)));
                    moved++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    failed++;
                }
            }
        }

        bool Recent(string file) => File.GetLastWriteTimeUtc(file) >= since;

        Move(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "BioshockHD", "BioShock", "SaveGames"), "*.bsb", "SaveGames", Recent);
        /* Niveaux de la partie en cours. */
        Move(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "BioshockHD", "Bioshock", "MEMORY", "CurrentGame"), "*.bsg", "CurrentGame", Recent);
        if (seed.Length > 0)
        {
            Move(local, seed + "-*.json*", "client", _ => true);
            /* anti-duplicate state and visited levels of this seed */
            Move(local, "ap_state_" + string.Concat(session.Seed.Where(char.IsLetterOrDigit).Take(40)) + "_*.json",
                "client", _ => true);
        }

        return (moved, failed, folder);
    }

    /* Même nettoyage de nom que Session.ProgressPath. */
    static string Clean(string seed) => new(seed
        .Select(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' ? ch : '_')
        .Take(40)
        .ToArray());
}
