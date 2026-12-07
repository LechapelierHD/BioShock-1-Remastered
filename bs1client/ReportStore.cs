using System.IO;
using System.Text;
using System.Text.Json;

namespace Bs1.AP.Client;

/// <summary>Ce que le joueur écrit dans le formulaire.</summary>
public sealed record UserReport(
    string Title,
    string Category,
    string Frequency,
    string Level,
    string Description,
    string Steps,
    IReadOnlyList<string> Attachments);

public sealed class ReportEntry
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Category { get; set; } = "";
    public DateTime Date { get; set; }
    public string File { get; set; } = "";
    public string Summary { get; set; } = "";
    public bool Sent { get; set; }
}

/// <summary>Rapports gardés dans %LOCALAPPDATA%\bs1ap\reports (zip + index).</summary>
static class ReportStore
{
    public const long MaxAttachment = 20 * 1024 * 1024;

    public static string Folder
    {
        get
        {
            var dir = Path.Combine(AppInfo.DataDir, "reports");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string CrashLog => Path.Combine(AppInfo.DataDir, "crash.log");

    static string IndexPath => Path.Combine(Folder, "index.json");

    public static List<ReportEntry> Load()
    {
        try
        {
            if (!File.Exists(IndexPath))
                return [];
            var list = JsonSerializer.Deserialize<List<ReportEntry>>(File.ReadAllText(IndexPath)) ?? [];
            return list.Where(e => File.Exists(PathOf(e))).OrderByDescending(e => e.Date).ToList();
        }
        catch (Exception)
        {
            return [];
        }
    }

    public static string PathOf(ReportEntry entry) => Path.Combine(Folder, Path.GetFileName(entry.File));

    public static void Add(ReportEntry entry)
    {
        var list = Load();
        list.Insert(0, entry);
        Save(list);
    }

    public static void MarkSent(ReportEntry entry)
    {
        entry.Sent = true;
        var list = Load();
        foreach (var item in list.Where(e => e.Id == entry.Id))
            item.Sent = true;
        Save(list);
    }

    public static void Delete(ReportEntry entry)
    {
        var list = Load().Where(e => e.Id != entry.Id).ToList();
        File.Delete(PathOf(entry));
        Save(list);
    }

    static void Save(List<ReportEntry> list)
        => File.WriteAllText(IndexPath, JsonSerializer.Serialize(list, new JsonSerializerOptions { WriteIndented = true }));

    public static void LogCrash(Exception ex)
    {
        try
        {
            if (File.Exists(CrashLog) && new FileInfo(CrashLog).Length > 256 * 1024)
                File.Delete(CrashLog);
            File.AppendAllText(CrashLog, DateTime.Now.ToString("u") + " " + ex + Environment.NewLine, Encoding.UTF8);
        }
        catch (Exception)
        {
        }
    }
}
