using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace Bs1.AP.Client;

static class YamlFile
{
    public const string Game = "BioShock";
    public const string FallbackWorldVersion = "1.0.2";

    /* Memes noms que KEY_REGIONS de l'apworld, sans la cle donnee au depart. */
    static readonly string[] KeyLevels =
        ["Neptune's Bounty", "Smuggler's Hideout", "Arcadia", "Farmer's Market", "Fort Frolic",
         "Hephaestus", "Olympus Heights", "Apollo Square", "Point Prometheus"];

    public static string Build(Prefs prefs)
    {
        var name = string.IsNullOrWhiteSpace(prefs.Slot) ? "Splicer" : prefs.Slot.Trim();
        var world = ResolveWorldVersion();
        var scope = Pick(prefs.LocationScope, "key_resources",
            "key", "key_resources", "plus_safes", "plus_containers", "everything");
        var kit = Pick(prefs.StartingKit, "full", "none", "basic", "full");
        var bal = Pick(prefs.Balancing, "normal", "disabled", "normal", "extreme");
        var access = Pick(prefs.Accessibility, "full", "full", "minimal");

        var sb = new StringBuilder();
        sb.AppendLine("# BioShock Remastered — apworld " + world);
        sb.AppendLine();
        sb.AppendLine("name: " + Scalar(name));
        sb.AppendLine("description: BioShock Remastered player config");
        sb.AppendLine("game: " + Game);
        sb.AppendLine("requires:");
        sb.AppendLine("  version: 0.6.2");
        sb.AppendLine("  game:");
        sb.AppendLine("    " + Game + ": " + world);
        sb.AppendLine();
        sb.AppendLine(Game + ":");
        sb.AppendLine("  progression_balancing: " + bal);
        sb.AppendLine("  accessibility: " + access);
        sb.AppendLine("  location_scope: " + scope);
        sb.AppendLine("  container_percentage: " + Math.Clamp(prefs.ContainerPercentage, 0, 100));
        sb.AppendLine("  shop_checks: " + Math.Clamp(prefs.ShopChecks, 1, 3));
        sb.AppendLine("  shop_price_min: " + Math.Clamp(prefs.ShopPriceMin, 0, 500));
        sb.AppendLine("  shop_price_max: " + Math.Clamp(prefs.ShopPriceMax, 0, 500));
        sb.AppendLine("  shop_inflation: " + Math.Clamp(prefs.ShopInflation, 0, 100));
        sb.AppendLine("  progression_in_machines: " + (prefs.ProgressionInMachines ? "true" : "false"));
        sb.AppendLine("  little_sisters: " + (prefs.LittleSisters ? "true" : "false"));
        sb.AppendLine("  enemy_corpses: " + Math.Clamp(prefs.EnemyCorpses, 0, 10));
        sb.AppendLine("  starting_kit: " + kit);
        sb.AppendLine("  strip_vanilla: " + (prefs.StripVanilla ? "true" : "false"));
        sb.AppendLine("  level_keys: " + (prefs.LevelKeys ? "true" : "false"));
        sb.AppendLine("  trap_percentage: " + Math.Clamp(prefs.TrapPercentage, 0, 50));
        sb.AppendLine("  local_items: []");
        /* Cles de niveau forcees chez les autres joueurs (sans effet en solo). */
        if (prefs.LevelKeys && prefs.KeysElsewhere)
        {
            sb.AppendLine("  non_local_items:");
            foreach (var level in KeyLevels)
                sb.AppendLine("    - \"Access: " + level + "\"");
        }
        else
            sb.AppendLine("  non_local_items: []");
        sb.AppendLine("  start_inventory: {}");
        sb.AppendLine("  start_hints: []");
        sb.AppendLine("  start_location_hints: []");
        sb.AppendLine("  exclude_locations: []");
        sb.AppendLine("  priority_locations: []");
        sb.AppendLine("  item_links: []");
        sb.AppendLine("  plando_items: []");
        return sb.ToString().Replace("\n", Environment.NewLine);
    }

    public static string Save(Prefs prefs)
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "bs1ap",
            "yaml");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, FileName(prefs.Slot));
        Write(path, prefs);
        prefs.LastYamlPath = path;
        return path;
    }

    public static void Write(string path, Prefs prefs)
    {
        File.WriteAllText(path, Build(prefs), new UTF8Encoding(true));
    }

    public static string FileName(string slot)
    {
        var name = string.IsNullOrWhiteSpace(slot) ? "Splicer" : slot.Trim();
        foreach (var c in Path.GetInvalidFileNameChars())
            name = name.Replace(c, '_');
        return name + ".yaml";
    }

    public static string ResolveWorldVersion()
    {
        try
        {
            var apworld = Path.Combine(AppContext.BaseDirectory, "bioshock.apworld");
            if (!File.Exists(apworld))
                return FallbackWorldVersion;
            using var zip = ZipFile.OpenRead(apworld);
            var entry = zip.GetEntry("bioshock/archipelago.json")
                ?? zip.Entries.FirstOrDefault(e =>
                    e.FullName.EndsWith("archipelago.json", StringComparison.OrdinalIgnoreCase));
            if (entry == null)
                return FallbackWorldVersion;
            using var stream = entry.Open();
            using var doc = JsonDocument.Parse(stream);
            if (doc.RootElement.TryGetProperty("world_version", out var ver))
            {
                var text = ver.GetString();
                if (!string.IsNullOrWhiteSpace(text))
                    return text.Trim();
            }
        }
        catch (Exception)
        {
        }
        return FallbackWorldVersion;
    }

    static string Pick(string? chosen, string fallback, params string[] allowed)
    {
        if (!string.IsNullOrWhiteSpace(chosen))
        {
            foreach (var key in allowed)
            {
                if (string.Equals(chosen, key, StringComparison.OrdinalIgnoreCase))
                    return key;
            }
        }
        return fallback;
    }

    static string Scalar(string value)
    {
        if (value.IndexOfAny([':', '#', '[', ']', ',', '&', '*', '!', '|', '>', '%', '@', '`', '\\', '"', '\'']) >= 0
            || value is "true" or "false" or "yes" or "no" or "null" or "on" or "off")
            return "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        return value;
    }
}
