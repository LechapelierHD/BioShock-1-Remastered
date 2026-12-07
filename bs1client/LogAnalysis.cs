using System.Text;
using System.Text.RegularExpressions;

namespace Bs1.AP.Client;

/// <summary>Compare les checks et les dons écrits dans bs1live.log avec le catalogue.</summary>
sealed class LogAnalysis
{
    public int Seen { get; private set; }
    public int Known { get; private set; }
    public int Twins { get; private set; }
    public List<(string Map, string Path, string Kind)> Unknown { get; } = [];
    public List<string> GiveMisses { get; } = [];
    public string Error { get; private set; } = "";

    public static LogAnalysis Run(string liveLog)
    {
        var result = new LogAnalysis();
        result.GiveMisses.AddRange(Regex.Matches(liveLog, @"^give miss ([^\r\n]*)", RegexOptions.Multiline)
            .Select(m => m.Groups[1].Value.Trim()));
        var checks = Regex.Matches(liveLog, @"^check (\S+) (\S+) \((\w+)\)", RegexOptions.Multiline)
            .Select(m => (Map: m.Groups[1].Value, Path: m.Groups[2].Value, Kind: m.Groups[3].Value))
            .Distinct()
            .ToList();
        result.Seen = checks.Count;
        if (checks.Count == 0)
            return result;
        Catalog catalog;
        try { catalog = Catalog.Load(); }
        catch (Exception ex)
        {
            result.Error = ex.Message;
            return result;
        }
        var known = checks.Where(c => catalog.TryPlaceStrict(c.Map, c.Path, out _)).ToHashSet();
        result.Known = known.Count;
        /* Sous-objet déjà envoyé : après un rechargement, seul le meuble est réécrit ; la ligne
           « fouille » donne encore le sous-objet. */
        var searched = Regex.Matches(liveLog, @"^fouille (\S+) (\S+) ", RegexOptions.Multiline)
            .Select(m => (Map: m.Groups[1].Value, Path: m.Groups[2].Value))
            .Distinct()
            .Where(f => f.Path.Contains('.') && catalog.TryPlaceStrict(f.Map, f.Path, out _))
            .Select(f => (f.Map, Parent: f.Path[..f.Path.LastIndexOf('.')]))
            .ToHashSet();
        foreach (var check in checks.Where(c => !known.Contains(c)))
        {
            /* Le mod émet souvent le meuble ET son conteneur : un seul des deux est au catalogue. */
            var twin = searched.Contains((check.Map, check.Path)) || known.Any(k => k.Map == check.Map
                && (k.Path.StartsWith(check.Path + ".", StringComparison.Ordinal)
                    || check.Path.StartsWith(k.Path + ".", StringComparison.Ordinal)));
            if (twin)
                result.Twins++;
            else
                result.Unknown.Add(check);
        }
        return result;
    }

    public string Format()
    {
        var t = new StringBuilder();
        t.AppendLine("=== ANALYSE DE bs1live.log ===");
        t.AppendLine("Le journal peut couvrir plusieurs parties.");
        if (Error.Length > 0)
            t.AppendLine("Catalogue illisible : " + Error);
        t.AppendLine("Checks différents : " + Seen);
        if (Error.Length == 0)
        {
            t.AppendLine("  reconnus : " + Known);
            t.AppendLine("  doublons d'un check reconnu (normal) : " + Twins);
            t.AppendLine("  non reconnus : " + Unknown.Count);
        }
        foreach (var level in Unknown.GroupBy(u => u.Map).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            t.AppendLine();
            t.AppendLine("[" + level.Key + "] " + level.Count() + " non reconnu(s)");
            foreach (var check in level)
                t.AppendLine("  " + check.Path + " (" + check.Kind + ")");
        }
        t.AppendLine();
        t.AppendLine("Dons en échec (give miss) : " + GiveMisses.Count);
        foreach (var group in GiveMisses.GroupBy(n => n))
            t.AppendLine("  " + group.Key + " x" + group.Count());
        return t.ToString();
    }
}
