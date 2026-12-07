using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace Bs1.AP.Client;

public static class BugReport
{
    public sealed record Snapshot(
        string Server,
        string Slot,
        bool Connected,
        string Seed,
        int SlotNumber,
        string GameLine,
        string Log,
        IReadOnlyList<string> Items,
        int ChecksDone,
        int ChecksTotal,
        bool Goal,
        int ScoutsKnown,
        int ChecksOpen,
        bool ShowRadar);

    /* Doit rester = PROTO dans mod_src/bs1live.c. */
    const int ModProto = 5;

    public static ReportEntry Create(Snapshot shot, UserReport user)
    {
        var now = DateTime.Now;
        var id = "BS1-" + now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..4];
        var slot = string.IsNullOrWhiteSpace(shot.Slot) ? "sans-session" : shot.Slot.Trim();
        var name = id + "-" + slot + ".zip";
        foreach (var c in Path.GetInvalidFileNameChars())
            name = name.Replace(c, '_');
        var path = Path.Combine(ReportStore.Folder, name);

        PipeReply poll;
        try { poll = GamePipe.Poll(); }
        catch (Exception ex) { poll = PipeReply.Fail(ex.Message); }

        var liveLog = ReadLiveLog();
        var analysis = LogAnalysis.Run(liveLog);
        var issues = Diagnose(shot, poll, liveLog, analysis);
        var summary = Describe(id, user, shot, poll, issues);

        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            AddText(zip, "00-RAPPORT-JOUEUR.txt", summary);
            AddText(zip, "00-PROBLEMES.txt", FormatIssues(issues, shot, poll));
            AddText(zip, "01-resume.txt", Summary(shot, poll, issues.Count));
            AddText(zip, "02-etat-jeu.txt", FormatPoll(poll));
            AddText(zip, "03-client-log.txt", shot.Log);
            if (liveLog.Length > 0)
                AddText(zip, "04-bs1live.log", liveLog);
            if (liveLog.Length > 0)
                AddText(zip, "06-analyse-journal.txt", analysis.Format());
            var folder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "bs1ap");
            if (Directory.Exists(folder))
            {
                foreach (var file in Directory.EnumerateFiles(folder, "*.json"))
                    AddFile(zip, file, "bs1ap/" + Path.GetFileName(file), stripSecrets: true);
            }
            if (File.Exists(ReportStore.CrashLog))
                AddText(zip, "05-client-crash.log", File.ReadAllText(ReportStore.CrashLog));
            var n = 0;
            foreach (var file in user.Attachments)
                AddFile(zip, file, "pieces-jointes/" + ++n + "-" + Path.GetFileName(file), stripSecrets: false, whole: true);
        }
        return new ReportEntry
        {
            Id = id,
            Title = user.Title,
            Category = user.Category,
            Date = now,
            File = name,
            Summary = summary,
        };
    }

    static string Describe(string id, UserReport user, Snapshot shot, PipeReply poll, List<Issue> issues)
    {
        var t = new StringBuilder();
        t.AppendLine("**[" + id + "] " + user.Title + "**");
        t.AppendLine("Type : " + user.Category + " · Fréquence : " + user.Frequency + " · Niveau : " + user.Level);
        t.AppendLine("Client : " + PatchUpdater.CurrentLabel + " · Mod proto : " + (poll.Ok ? poll.Proto.ToString() : "pas de réponse")
            + " · Map : " + (poll.Ok && poll.Map.Length > 0 ? poll.Map : "?"));
        t.AppendLine();
        t.AppendLine("Description :");
        t.AppendLine(user.Description);
        if (user.Steps.Length > 0)
        {
            t.AppendLine();
            t.AppendLine("Reproduction :");
            t.AppendLine(user.Steps);
        }
        var codes = issues.Where(i => i.Level is "CRITIQUE" or "WARN").Select(i => i.Code).ToList();
        t.AppendLine();
        t.AppendLine("Diagnostic auto : " + (codes.Count == 0 ? "rien" : string.Join(", ", codes)));
        return t.ToString();
    }

    sealed record Issue(string Level, string Code, string Title, string Detail);

    static List<Issue> Diagnose(Snapshot shot, PipeReply poll, string liveLog, LogAnalysis analysis)
    {
        var list = new List<Issue>();
        var log = shot.Log + "\n" + liveLog;
        var exe = GamePaths.Exe();
        var dllPath = exe == null ? null : Path.Combine(Path.GetDirectoryName(exe)!, "dinput8.dll");
        if (!shot.Connected)
            list.Add(new("CRITIQUE", "AP_OFF",
                "Client non connecté à Archipelago",
                "Sans room AP : pas de LocationChecks, pas de ReceivedItems, pas de scouts. Connecte-toi avant de jouer."));

        if (!GamePaths.IsRunning())
            list.Add(new("CRITIQUE", "GAME_OFF",
                "BioShock n'est pas lancé",
                "Le mod (dinput8.dll) ne tourne que dans le jeu. Lance BioShock Remastered puis refais le rapport."));
        else if (!poll.Ok)
            list.Add(new("CRITIQUE", "PIPE_FAIL",
                "Pont jeu HS : " + (poll.Error.Length == 0 ? "pas de réponse" : poll.Error),
                "dinput8.dll absente, ancienne ou bloquée. Réinstalle le mod depuis le client puis relance le jeu."));

        if (poll.Ok && poll.Proto < ModProto)
            list.Add(new("CRITIQUE", "DLL_OLD",
                "DLL trop ancienne (proto " + poll.Proto + ")",
                "Le client attend proto " + ModProto + ". Réinstalle le mod depuis le client (jeu fermé)."));

        if (exe != null && (dllPath == null || !File.Exists(dllPath)))
            list.Add(new("CRITIQUE", "DLL_MISSING",
                "dinput8.dll absente à côté du jeu",
                "Sans DLL : pas de checks Use, pas de grant inventaire, pas de radar."));

        if (poll.Ok && poll.Scan != "ok" && poll.Scan.Length > 0)
            list.Add(new("WARN", "SCAN",
                "Scan mémoire pas prêt : " + poll.Scan,
                "Charge une partie et attends quelques secondes. Si ça persiste, ta version du jeu n'est pas reconnue."));

        if (poll.Ok && poll.GiveFail > 0)
            list.Add(new("CRITIQUE", "GRANT_FAIL",
                "Grants inventaire en échec : give_fail=" + poll.GiveFail + " (ok=" + poll.GiveOk + ")",
                "Des objets reçus n'ont pas pu être donnés (classe absente dans ce niveau ou joueur pas prêt). Voir les lignes « give miss » de 04-bs1live.log."));

        if (Count(log, "Check inconnu") > 0)
            list.Add(new("WARN", "CHECK_UNKNOWN",
                "Checks inconnus du catalog (" + Count(log, "Check inconnu") + ")",
                "Le mod a vu un emplacement absent du catalogue : joindre les lignes « Check inconnu » (niveau + nom)."));

        if (shot.Connected && shot.ChecksOpen > 0 && shot.ScoutsKnown == 0)
            list.Add(new("WARN", "SCOUT_ZERO",
                "Aucun scout en cache alors que des checks sont ouverts",
                "Le serveur n'a pas encore indiqué le contenu des emplacements : le radar n'affiche pas les noms d'objets."));

        if (shot.Connected && shot.ChecksOpen > 8 && shot.ScoutsKnown > 0
            && shot.ScoutsKnown < shot.ChecksOpen / 4)
            list.Add(new("WARN", "SCOUT_PARTIAL",
                "Scouts partiels : " + shot.ScoutsKnown + " / ~" + shot.ChecksOpen + " ouverts",
                "Beaucoup de spots sans info item/joueur — labels radar incomplets."));

        if (Count(log, "Envoi check échoué") > 0)
            list.Add(new("CRITIQUE", "CHECK_SEND",
                "Échec d'envoi LocationChecks",
                "Room coupée ou paquet refusé. Les checks restent en attente et sont renvoyés à la reconnexion."));

        var undeliverable = Count(log, "non grantable") + Count(log, "not grantable")
            + Count(log, "classe absente") + Count(log, "class missing");
        if (undeliverable > 0)
            list.Add(new("WARN", "GRANT_MAP",
                "Items AP non injectables (" + undeliverable + ")",
                "Objets reçus de la room mais impossibles à donner en jeu : voir les lignes ATTENTION du log client."));

        if (Count(log, "LocationScouts échoué") + Count(log, "LocationScouts failed") > 0)
            list.Add(new("WARN", "SCOUT_FAIL",
                "LocationScouts a échoué",
                "Le serveur n'a pas répondu à la demande de contenu des emplacements."));

        if (shot.ShowRadar && poll.Ok && poll.Markers.Count == 0 && poll.Player && poll.Pickups > 0 && poll.Scan == "ok")
            list.Add(new("WARN", "RADAR_EMPTY",
                "Radar vide alors que des pickups existent (" + poll.Pickups + ")",
                "Aucun marqueur à proximité : emplacements déjà faits, hors portée ou hors de la portée de la seed."));

        if (shot.Connected && shot.Items.Count == 0 && shot.ChecksDone > 0)
            list.Add(new("WARN", "ITEMS_EMPTY",
                "Checks faits mais aucun item listé côté client",
                "ReceivedItems pas arrivés ou sync index cassé. Regarde le log AP / Sync."));

        if (analysis.Unknown.Count > 0)
            list.Add(new("WARN", "LOG_UNKNOWN",
                "Emplacements vus par le mod mais absents du catalogue : " + analysis.Unknown.Count,
                "Par niveau : " + string.Join(", ", analysis.Unknown.GroupBy(u => u.Map).Select(g => g.Key + " (" + g.Count() + ")"))
                + ". Fouiller ces endroits n'envoie peut-être aucun check. Liste dans 06-analyse-journal.txt."));

        if (analysis.GiveMisses.Count > 0)
            list.Add(new("WARN", "GIVE_MISS",
                "Dons refusés par le mod dans le journal : " + analysis.GiveMisses.Count,
                "Objets : " + string.Join(", ", analysis.GiveMisses.Distinct().Take(10)) + "."));

        if (list.Count == 0)
            list.Add(new("OK", "NONE",
                "Aucun problème automatique détecté",
                "État cohérent au moment du rapport. Décris le bug à la main si besoin."));

        return list;
    }

    static string FormatIssues(List<Issue> issues, Snapshot shot, PipeReply poll)
    {
        var t = new StringBuilder();
        t.AppendLine("=== DIAGNOSTIC MOD BIOSHOCK REMASTERED AP ===");
        t.AppendLine("Date : " + DateTime.Now.ToString("u"));
        t.AppendLine("Client : " + PatchUpdater.CurrentLabel);
        t.AppendLine();
        var bad = issues.Count(i => i.Level is "CRITIQUE" or "WARN");
        t.AppendLine("Problèmes détectés : " + bad + " (sur " + issues.Count + " lignes)");
        t.AppendLine();
        foreach (var issue in issues.OrderBy(i => i.Level switch
        {
            "CRITIQUE" => 0,
            "WARN" => 1,
            "INFO" => 2,
            _ => 3,
        }))
        {
            t.AppendLine("[" + issue.Level + "] " + issue.Code + " — " + issue.Title);
            t.AppendLine("  → " + issue.Detail);
            t.AppendLine();
        }
        t.AppendLine("--- Contexte rapide ---");
        t.AppendLine("AP : " + (shot.Connected ? "connecté" : "non") + " · seed " + (shot.Seed.Length == 0 ? "?" : shot.Seed));
        t.AppendLine("Checks : " + shot.ChecksDone + "/" + shot.ChecksTotal + " · scouts " + shot.ScoutsKnown);
        t.AppendLine("Pipe : " + (poll.Ok ? "ok proto=" + poll.Proto + " map=" + poll.Map : "KO " + poll.Error));
        if (poll.Ok)
            t.AppendLine("Grants give_ok=" + poll.GiveOk + " give_fail=" + poll.GiveFail);
        t.AppendLine();
        t.AppendLine("Fichiers dans le zip :");
        t.AppendLine("  00-RAPPORT-JOUEUR.txt  ← lire en premier");
        t.AppendLine("  00-PROBLEMES.txt");
        t.AppendLine("  01-resume.txt");
        t.AppendLine("  02-etat-jeu.txt");
        t.AppendLine("  03-client-log.txt");
        t.AppendLine("  04-bs1live.log (si présent)");
        t.AppendLine("  06-analyse-journal.txt (si bs1live.log présent)");
        return t.ToString();
    }

    static string Summary(Snapshot shot, PipeReply poll, int issueCount)
    {
        var exe = GamePaths.Exe();
        var text = new StringBuilder();
        text.AppendLine("BioShock Archipelago — rapport " + PatchUpdater.CurrentLabel);
        text.AppendLine("Date : " + DateTime.Now.ToString("u"));
        text.AppendLine("Issues auto : " + issueCount + " (voir 00-PROBLEMES.txt)");
        text.AppendLine("Room : " + shot.Slot + " @ " + shot.Server);
        text.AppendLine("Connecté : " + (shot.Connected ? "oui" : "non"));
        if (shot.Seed.Length > 0)
            text.AppendLine("Seed : " + shot.Seed + "  slot " + shot.SlotNumber);
        text.AppendLine("Jeu UI : " + shot.GameLine);
        text.AppendLine("Exe : " + (exe ?? "introuvable"));
        if (exe != null)
        {
            var dll = Path.Combine(Path.GetDirectoryName(exe)!, "dinput8.dll");
            if (File.Exists(dll))
            {
                var fi = new FileInfo(dll);
                text.AppendLine("DLL : présente · " + fi.Length + " o · " + fi.LastWriteTime.ToString("u"));
            }
            else
                text.AppendLine("DLL : absente");
        }
        text.AppendLine("Radar UI : " + (shot.ShowRadar ? "oui" : "non"));
        text.AppendLine("Checks : " + shot.ChecksDone + " / " + shot.ChecksTotal);
        text.AppendLine("Scouts connus : " + shot.ScoutsKnown + " (ouverts listés ~" + shot.ChecksOpen + ")");
        text.AppendLine("Objectif : " + (shot.Goal ? "atteint" : "en cours"));
        text.AppendLine("Objets reçus (UI) : " + shot.Items.Count);
        foreach (var item in shot.Items.Take(40))
            text.AppendLine("  " + item);
        if (shot.Items.Count > 40)
            text.AppendLine("  … +" + (shot.Items.Count - 40));
        text.AppendLine("Mot de passe : non inclus.");
        return text.ToString();
    }

    static string FormatPoll(PipeReply poll)
    {
        var t = new StringBuilder();
        if (!poll.Ok)
        {
            t.AppendLine("POLL KO : " + poll.Error);
            return t.ToString();
        }
        t.AppendLine("ok=true proto=" + poll.Proto);
        t.AppendLine("scan=" + poll.Scan + " map=" + poll.Map + " joueur=" + (poll.Player ? "oui" : "non") + " suivis=" + poll.Pickups);
        t.AppendLine("player xyz=(" + poll.PlayerX + ", " + poll.PlayerY + ", " + poll.PlayerZ + ") yaw=" + poll.PlayerYaw);
        t.AppendLine("give_ok=" + poll.GiveOk + " give_fail=" + poll.GiveFail);
        t.AppendLine("markers=" + poll.Markers.Count + " checks_queue=" + poll.Checks.Count);
        foreach (var m in poll.Markers.Take(40))
            t.AppendLine("  " + m.Map + " | " + m.Path + " | " + m.Kind + " @ " + m.X + "," + m.Y + "," + m.Z);
        if (poll.Markers.Count > 40)
            t.AppendLine("  … +" + (poll.Markers.Count - 40));
        return t.ToString();
    }

    static string ReadLiveLog()
    {
        try
        {
            var exe = GamePaths.Exe();
            if (exe == null)
                return "";
            var path = Path.Combine(Path.GetDirectoryName(exe)!, "bs1live.log");
            if (!File.Exists(path))
                return "";
            using var src = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (src.Length > 512 * 1024)
                src.Seek(-512 * 1024, SeekOrigin.End);
            using var reader = new StreamReader(src, Encoding.UTF8);
            return reader.ReadToEnd();
        }
        catch
        {
            return "";
        }
    }

    static int Count(string text, string needle)
    {
        if (text.Length == 0 || needle.Length == 0)
            return 0;
        var n = 0;
        var i = 0;
        while ((i = text.IndexOf(needle, i, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            n++;
            i += needle.Length;
        }
        return n;
    }

    static void AddFile(ZipArchive zip, string file, string entry, bool stripSecrets, bool whole = false)
    {
        if (!File.Exists(file))
            return;
        try
        {
            using var src = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (!whole && src.Length > 8 * 1024 * 1024)
            {
                src.Seek(-1024 * 1024, SeekOrigin.End);
                using var tail = new StreamReader(src, Encoding.UTF8);
                AddText(zip, entry, tail.ReadToEnd());
                return;
            }
            var bytes = new byte[src.Length];
            src.ReadExactly(bytes);
            if (stripSecrets)
                bytes = Encoding.UTF8.GetBytes(Anonymous(WithoutSecrets(Encoding.UTF8.GetString(bytes))));
            using var dst = zip.CreateEntry(entry).Open();
            dst.Write(bytes);
        }
        catch (IOException)
        {
        }
    }

    static string WithoutSecrets(string json)
    {
        try
        {
            var root = JsonNode.Parse(json);
            RemovePasswords(root);
            return root?.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) ?? "";
        }
        catch (Exception)
        {
            return "(fichier illisible : non inclus)";
        }
    }

    static void RemovePasswords(JsonNode? node)
    {
        if (node is JsonObject obj)
        {
            foreach (var key in obj.Select(p => p.Key).ToList())
            {
                if (key.Contains("password", StringComparison.OrdinalIgnoreCase))
                    obj.Remove(key);
                else
                    RemovePasswords(obj[key]);
            }
        }
        else if (node is JsonArray array)
        {
            foreach (var child in array)
                RemovePasswords(child);
        }
    }

    /* Les chemins contiennent le nom du compte Windows : inutile au développeur. */
    static string Anonymous(string text)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (home.Length == 0)
            return text;
        foreach (var form in new[] { home, home.Replace("\\", "\\\\"), home.Replace('\\', '/') })
            text = text.Replace(form, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        return text;
    }

    static void AddText(ZipArchive zip, string entry, string text)
    {
        using var writer = new StreamWriter(zip.CreateEntry(entry).Open(), new UTF8Encoding(false));
        writer.Write(Anonymous(text));
    }
}
