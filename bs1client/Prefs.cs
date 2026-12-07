using System.IO;
using System.Text.Json;

namespace Bs1.AP.Client;

sealed class SessionRecord
{
    public string Server { get; set; } = "";
    public string Slot { get; set; } = "";
    public string Password { get; set; } = "";
    public string Seed { get; set; } = "";
    public int DoneChecks { get; set; }
    public int TotalChecks { get; set; }
    public DateTime? StartedUtc { get; set; }
}

sealed class Prefs
{
    public string Server { get; set; } = "localhost";
    public string Slot { get; set; } = "Splicer";
    public string Uuid { get; set; } = "";
    public string Language { get; set; } = "fr";
    public string LocationScope { get; set; } = "key_resources";
    public bool LittleSisters { get; set; }
    public int ContainerPercentage { get; set; } = 100;
    public int EnemyCorpses { get; set; }
    public int ShopChecks { get; set; } = 3;
    public int ShopPriceMin { get; set; } = 10;
    public int ShopPriceMax { get; set; } = 60;
    public int ShopInflation { get; set; } = 15;
    public bool ProgressionInMachines { get; set; } = true;
    public string StartingKit { get; set; } = "full";
    public bool StripVanilla { get; set; } = true;
    public int TrapPercentage { get; set; }
    public bool LevelKeys { get; set; }
    public bool KeysElsewhere { get; set; }
    public string Balancing { get; set; } = "normal";
    public string Accessibility { get; set; } = "full";
    public string LastYamlPath { get; set; } = "";
    public string ArchipelagoPath { get; set; } = "";
    public string PatchSource { get; set; } = "";
    public int HostStep { get; set; }
    public List<string> HostYamls { get; set; } = [];
    public string LastGeneratedZip { get; set; } = "";
    public bool ShowRadar { get; set; } = true;
    public int MarkerRangeM { get; set; } = 40;
    public int MarkerMax { get; set; } = 16;
    public int MarkerAngle { get; set; } = 90;
    public int MarkerOpacity { get; set; } = 100;
    public int MarkerFov { get; set; } = 90;
    public bool MarkerEdgeHints { get; set; } = true;
    public bool AutoSave { get; set; } = true;
    public bool AutoResync { get; set; } = true;
    public bool SendForgottenChecks { get; set; }
    public SessionRecord? Session { get; set; }

    public void AddYaml(string path)
    {
        HostYamls.RemoveAll(item => string.Equals(item, path, StringComparison.OrdinalIgnoreCase));
        HostYamls.Add(path);
    }

    public void RememberYaml(string path)
    {
        AddYaml(path);
        LastYamlPath = path;
    }

    static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "bs1ap",
        "client.json");

    public static Prefs Load()
    {
        try
        {
            if (!File.Exists(FilePath))
                return new Prefs();
            return JsonSerializer.Deserialize<Prefs>(File.ReadAllText(FilePath)) ?? new Prefs();
        }
        catch (Exception)
        {
            return new Prefs();
        }
    }

    public void Save()
    {
        var dir = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        if (string.IsNullOrWhiteSpace(Uuid))
            Uuid = Guid.NewGuid().ToString("N");
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}
