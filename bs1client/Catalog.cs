using System.IO;
using System.Text.Json;

namespace Bs1.AP.Client;

sealed class Catalog
{
    public string Game { get; }
    public string Goal { get; }
    public IReadOnlyList<string> Regions { get; }
    public IReadOnlyList<Place> Places { get; }

    readonly Dictionary<long, Item> _items;
    readonly Dictionary<string, long> _placeIds;
    readonly Dictionary<long, string> _placeNames;
    readonly Dictionary<long, (string Map, string Path)> _placeKeys;

    Catalog(string game, string goal, IReadOnlyList<string> regions, IReadOnlyList<Place> places, Dictionary<long, Item> items)
    {
        Game = game;
        Goal = goal;
        Regions = regions;
        Places = places;
        _items = items;
        _placeIds = new Dictionary<string, long>(places.Count, StringComparer.Ordinal);
        _placeNames = new Dictionary<long, string>(places.Count);
        _placeKeys = new Dictionary<long, (string, string)>(places.Count);
        foreach (var place in places)
        {
            _placeNames[place.Id] = place.Name;
            var map = place.Map;
            var path = place.Path;
            if (string.IsNullOrEmpty(map) || string.IsNullOrEmpty(path))
            {
                var cut = place.Name.IndexOf(" - ", StringComparison.Ordinal);
                if (cut < 0)
                    continue;
                map = place.Name[..cut];
                path = place.Name[(cut + 3)..];
            }
            _placeKeys[place.Id] = (map, path);
            _placeIds[map + " - " + path] = place.Id;
        }
    }

    public static Catalog Load()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "catalog.json");
        if (!File.Exists(path))
            throw new FileNotFoundException("catalog.json introuvable à côté du client.", path);

        var dto = JsonSerializer.Deserialize<FileDto>(File.ReadAllText(path), JsonOpts)
                  ?? throw new InvalidDataException("catalog.json vide.");
        var items = new Dictionary<long, Item>(dto.Items.Count);
        foreach (var item in dto.Items)
            items[item.Id] = new Item(item.Id, item.Name, item.Kind);
        var places = dto.Locations
            .Where(row => !IsTemplate(row.Path ?? ""))
            .Select(row => new Place(row.Id, row.Name, row.Region, Short(row.Name), row.Map ?? "", row.Path ?? ""))
            .ToList();
        return new Catalog(dto.Game, dto.Goal, dto.Regions, places, items);
    }

    /* Modèles internes jamais validables en jeu (même filtre que Locations.py). */
    static bool IsTemplate(string path)
        => path.StartsWith("Script_", StringComparison.Ordinal)
            || path.StartsWith("SpawningManager", StringComparison.Ordinal)
            || path.StartsWith("SecurityCameraSpawner", StringComparison.Ordinal)
            || path.StartsWith("ShockDesignerClasses.", StringComparison.Ordinal);

    public bool TryPlaceStrict(string map, string path, out long id)
    {
        id = 0;
        if (_placeIds.TryGetValue(map + " - " + path, out id))
            return true;
        var norm = NormPath(path);
        return norm != path && _placeIds.TryGetValue(map + " - " + norm, out id);
    }

    static string NormPath(string path)
    {
        var i = path.Length - 1;
        while (i >= 0 && path[i] >= '0' && path[i] <= '9')
            i--;
        if (i < 0 || i == path.Length - 1)
            return path;
        var stem = path[..(i + 1)].TrimEnd('_');
        if (!int.TryParse(path[(i + 1)..], out var n))
            return path;
        return n == 0 ? stem : stem + "_" + n;
    }

    public Item? Find(long id) => _items.TryGetValue(id, out var item) ? item : null;

    public bool IsGoal(long id) => _items.TryGetValue(id, out var item) && item.Name == Goal;

    public string ItemName(long id) => _items.TryGetValue(id, out var item) ? item.Name : "";

    public string Kind(long id) => _items.TryGetValue(id, out var item) ? item.Kind : "";

    public string PlaceName(long id) => _placeNames.TryGetValue(id, out var name) ? name : "";

    public bool TryMapPath(long id, out string map, out string path)
    {
        map = "";
        path = "";
        if (_placeKeys.TryGetValue(id, out var key))
        {
            map = key.Map;
            path = key.Path;
            return map.Length > 0 && path.Length > 0;
        }
        if (!_placeNames.TryGetValue(id, out var name))
            return false;
        var cut = name.IndexOf(" - ", StringComparison.Ordinal);
        if (cut < 0)
            return false;
        map = name[..cut];
        path = name[(cut + 3)..];
        return map.Length > 0 && path.Length > 0;
    }

    static string Short(string name)
    {
        var cut = name.IndexOf(" - ", StringComparison.Ordinal);
        return cut < 0 ? name : name[(cut + 3)..];
    }

    static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    sealed class FileDto
    {
        public string Game { get; set; } = "";
        public string Goal { get; set; } = "";
        public List<string> Regions { get; set; } = [];
        public List<PlaceDto> Locations { get; set; } = [];
        public List<ItemDto> Items { get; set; } = [];
    }

    sealed class PlaceDto
    {
        public long Id { get; set; }
        public string Name { get; set; } = "";
        public string Region { get; set; } = "";
        public string? Map { get; set; }
        public string? Path { get; set; }
    }

    sealed class ItemDto
    {
        public long Id { get; set; }
        public string Name { get; set; } = "";
        public string Kind { get; set; } = "";
    }
}

sealed record Place(long Id, string Name, string Region, string Short, string Map, string Path);

sealed record Item(long Id, string Name, string Kind);
