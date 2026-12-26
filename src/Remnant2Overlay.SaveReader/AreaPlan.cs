using System.Globalization;
using System.Text;
using lib.remnant2.analyzer;
using lib.remnant2.analyzer.Enums;
using lib.remnant2.saves.Model;
using lib.remnant2.saves.Model.Memory;
using lib.remnant2.saves.Model.Properties;

namespace Remnant2Overlay.SaveReader;

/// <summary>A room of an area, a square in m, with the world stone or doors in it.</summary>
public sealed record PlanRoom(double X, double Y, double Size, IReadOnlyList<string> Labels);

/// <summary>An item lying in the area, at its exact spot in m. The id is null for things the item list doesn't have.</summary>
public sealed record PlanItem(string? Id, string Name, double X, double Y);

/// <summary>
/// The floor plan of an area the character has been in, from the save: how its rooms rolled, where the character walked,
/// and where items that weren't picked up lie. In m from the top left, north up.
/// </summary>
/// <param name="Trail">Where the character walked, in the path notation that both WPF and SVG read.</param>
/// <param name="LatestX">Where the character last came to a spot for the first time. The save doesn't say where they are now.</param>
public sealed record AreaPlan(double Width, double Height, IReadOnlyList<PlanRoom> Rooms, string Trail, IReadOnlyList<PlanItem> Items,
    double? LatestX, double? LatestY)
{
    private const double Margin = 10; // m

    /// <summary>The plans of a run's areas by area name. Areas the character hasn't been in have none: the game rolls their
    /// rooms when they're entered.</summary>
    public static IReadOnlyDictionary<string, AreaPlan> Read(lib.remnant2.saves.Model.SaveFile save, WorldSlot slot)
    {
        var levels = new Dictionary<string, PersistenceContainer>(StringComparer.Ordinal);
        foreach (var o in save.SaveData.Objects)
            if (o.KeySelector is { } key && Get(o.Properties, "Blob") is PersistenceContainer level) levels[key] = level;

        // The run's quest holds its id, and that names the level with its areas and events.
        string run = slot == WorldSlot.Campaign ? "Quest_Campaign" : "Quest_AdventureMode";
        if (levels.GetValueOrDefault("/Game/Maps/Main.Main:PersistentLevel")?.Actors.Select(a => a.Value)
                .LastOrDefault(a => a.ToString()?.StartsWith(run, StringComparison.Ordinal) == true) is not { } quest
            || Get(quest.Archive.Objects[0].Properties, "ID") is not { } id
            || !levels.TryGetValue($"/Game/Quest_{id}_Container.Quest_Container:PersistentLevel", out var container)) return new Dictionary<string, AreaPlan>();

        var actors = container.Actors.Select(a => a.Value.Archive.Objects[0]).ToList();
        var zones = actors.Where(o => o.Name == "ZoneActor" && o.Properties is not null).ToList();
        var names = zones.Where(z => Text(z.Properties, "NameID") is not null)
            .GroupBy(z => Text(z.Properties, "NameID")!).ToDictionary(g => g.Key, g => Text(g.First().Properties, "Label") ?? "");
        var items = ItemsByZone(actors, levels);

        var plans = new Dictionary<string, AreaPlan>(StringComparer.Ordinal);
        foreach (var zone in zones)
            if (Text(zone.Properties, "Label") is { Length: > 0 } label
                && Of(zone, names, items[Text(zone.Properties, "ID") ?? ""].ToList()) is { } plan) plans.TryAdd(label, plan);
        return plans;
    }

    private static AreaPlan? Of(UObject zone, Dictionary<string, string> zoneNames, List<(string? Id, string Name, FVector At)> items)
    {
        if (zone.ZoneActorExtraData is not { VisitedCoordinates.Count: > 0 } walked) return null;
        var tiles = Structs(zone.Components?.FirstOrDefault(c => c.ComponentKey == "MapGen")?.Properties, "TilesBase");
        double size = TileSize(Text(zone.Properties, "TileSet"));

        // The game's x points north and its y east, in cm. Here x goes right and y down, in m.
        static (double X, double Y) Flat(double x, double y) => (y / 100, -x / 100);

        var labels = Structs(zone.Properties, "ZoneLinks").Select(l => (Tile: Text(l, "TileID"), Label: LinkLabel(l, zoneNames)))
            .Where(l => l.Label is not null).ToLookup(l => l.Tile, l => l.Label!);
        var rooms = new List<PlanRoom>();
        foreach (var tile in tiles)
        {
            if (Get(tile, "Coord") is not PropertyBag at || Text(tile, "Tag") == "VistaNear") continue; // scenery outside the area
            int cx = Number(at, "X"), cy = Number(at, "Y");
            if (cx <= -1000) continue; // the area's fixed part, which has no place on the grid
            var (x, y) = Flat(cx * size + size / 2, cy * size - size / 2);
            rooms.Add(new PlanRoom(x, y, size / 100, labels[Text(tile, "TileID")].Distinct().ToList()));
        }

        var origin = walked.GridOrigin;
        var spots = walked.VisitedCoordinates
            .Select(c => Flat((c.X + 0.5) * walked.GridResolution + origin.X, (c.Y + 0.5) * walked.GridResolution + origin.Y)).ToList();
        var lying = items.Select(i => (i.Id, i.Name, At: Flat(i.At.X, i.At.Y))).ToList();

        double left = spots.Select(s => s.X).Concat(rooms.Select(r => r.X)).Concat(lying.Select(i => i.At.X)).Min() - Margin;
        double top = spots.Select(s => s.Y).Concat(rooms.Select(r => r.Y)).Concat(lying.Select(i => i.At.Y)).Min() - Margin;
        double right = spots.Select(s => s.X).Concat(rooms.Select(r => r.X + r.Size)).Concat(lying.Select(i => i.At.X)).Max() + Margin;
        double bottom = spots.Select(s => s.Y).Concat(rooms.Select(r => r.Y + r.Size)).Concat(lying.Select(i => i.At.Y)).Max() + Margin;
        return new AreaPlan(Math.Round(right - left), Math.Round(bottom - top),
            rooms.Select(r => r with { X = Math.Round(r.X - left, 1), Y = Math.Round(r.Y - top, 1) }).ToList(),
            TrailOf(spots.Select(s => (s.X - left, s.Y - top)).ToList()),
            lying.Select(i => new PlanItem(i.Id, i.Name, Math.Round(i.At.X - left, 1), Math.Round(i.At.Y - top, 1))).ToList(),
            Math.Round(spots[^1].X - left, 1), Math.Round(spots[^1].Y - top, 1));
    }

    /// <summary>The spots as lines. The save lists each spot once, in the order they were reached, so a jump means the
    /// character went back over known ground.</summary>
    private static string TrailOf(IReadOnlyList<(double X, double Y)> spots)
    {
        const double jump = 2.5, precision = 0.6; // m
        var path = new StringBuilder();
        for (int start = 0, end; start < spots.Count; start = end)
        {
            for (end = start + 1; end < spots.Count && Distance(spots[end - 1], spots[end]) <= jump; end++) { }
            var line = Simplify(spots, start, end - 1, precision);
            for (int i = 0; i < line.Count; i++)
                path.Append(CultureInfo.InvariantCulture, $"{(i == 0 ? "M" : "L")}{spots[line[i]].X:0.#},{spots[line[i]].Y:0.#} ");
            // A line of one spot still shows as a dot.
            if (line.Count == 1) path.Append(CultureInfo.InvariantCulture, $"L{spots[line[0]].X + 0.1:0.#},{spots[line[0]].Y:0.#} ");
        }
        return path.ToString().TrimEnd();
    }

    // Leaves out points that are on the way between their neighbors (Douglas-Peucker).
    private static List<int> Simplify(IReadOnlyList<(double X, double Y)> spots, int first, int last, double precision)
    {
        var keep = new SortedSet<int> { first, last };
        var parts = new Stack<(int, int)>([(first, last)]);
        while (parts.TryPop(out var part))
        {
            var (from, to) = part;
            int far = -1;
            double most = precision;
            for (int i = from + 1; i < to; i++)
            {
                double off = Off(spots[i], spots[from], spots[to]);
                if (off > most) (far, most) = (i, off);
            }
            if (far < 0) continue;
            keep.Add(far);
            parts.Push((from, far));
            parts.Push((far, to));
        }
        return [.. keep];
    }

    private static double Distance((double X, double Y) a, (double X, double Y) b) => Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2));

    private static double Off((double X, double Y) p, (double X, double Y) a, (double X, double Y) b)
    {
        double length = Math.Pow(b.X - a.X, 2) + Math.Pow(b.Y - a.Y, 2);
        double t = length == 0 ? 0 : Math.Clamp(((p.X - a.X) * (b.X - a.X) + (p.Y - a.Y) * (b.Y - a.Y)) / length, 0, 1);
        return Distance(p, (a.X + t * (b.X - a.X), a.Y + t * (b.Y - a.Y)));
    }

    /// <summary>Items the run's events put in each area that are still there, by area id.</summary>
    private static ILookup<string, (string? Id, string Name, FVector At)> ItemsByZone(IEnumerable<UObject> events, Dictionary<string, PersistenceContainer> levels)
    {
        var found = new List<(string Zone, (string?, string, FVector) Item)>();
        foreach (var spawn in events.Where(e => e.Name != "ZoneActor").SelectMany(e => e.Components ?? []).SelectMany(c => Structs(c.Properties, "Spawns")))
        {
            if (Get(spawn, "Key") is not PropertyBag key || Get(spawn, "SpawnEntry") is not PropertyBag entry
                || Text(entry, "Type") != "ESpawnType::Item" || Text(spawn, "Destroyed") == "1"
                || Text(key, "ContainerKey") is not { } level || !level.StartsWith("/Game/Zone_", StringComparison.Ordinal)
                || !levels.TryGetValue(level, out var container) || NameOf(Text(entry, "ActorBP")) is not { } item) continue;
            ulong id = System.Convert.ToUInt64(Get(key, "PersistentID"), CultureInfo.InvariantCulture);
            var actor = container.Actors.FirstOrDefault(a => a.Key == id).Value;
            if ((actor?.DynamicData?.Transform ?? actor?.Transform) is { } place)
                found.Add((level["/Game/Zone_".Length..].Split('_')[0], (item.Id, item.Name, place.Position)));
        }
        return found.ToLookup(f => f.Zone, f => f.Item);
    }

    /// <summary>The item of a blueprint such as "/Game/…/Ring_SpiritStone.Ring_SpiritStone_C"; null for one that isn't worth showing.</summary>
    public static (string? Id, string Name)? NameOf(string? blueprint)
    {
        string name = (blueprint ?? "").Split('.')[^1];
        if (name.EndsWith("_C", StringComparison.Ordinal)) name = name[..^2];
        foreach (string prefix in new[] { "", "Item_HiddenContainer_Material_", "Item_HiddenContainer_", "Material_" })
            if (name.StartsWith(prefix, StringComparison.Ordinal) && ItemDb.GetItemByIdOrDefault(name[prefix.Length..]) is { } item)
                return (item.Id, item.Name);
        return name switch
        {
            "Material_TomeOfKnowledge" => (null, "Tome of Knowledge"),
            "Material_Simulacrum" => (null, "Simulacrum"),
            _ => null,
        };
    }

    private static string? LinkLabel(PropertyBag link, Dictionary<string, string> zoneNames) => Text(link, "Type") switch
    {
        "EZoneLinkType::Waypoint" => $"World stone: {Text(link, "Label")}",
        "EZoneLinkType::Link" when Text(link, "DestinationZone") is { } zone && zoneNames.TryGetValue(zone, out string? name) && name.Length > 0 => $"→ {name}",
        _ => null,
    };

    /// <summary>The side in cm of a square on the grid that the game rolls an area's rooms on.</summary>
    private static double TileSize(string? tileSet) => (tileSet ?? "").Split('.')[^1].ToUpperInvariant() switch
    {
        "TILESET_TOWER" => 12_000,
        "TILESET_GOLDENHALLS" or "TILESET_SHAED" or "TILESET_SEWER" or "TILESET_CRYPT" or "TILESET_ZIGGURAT" or "TILESET_STASIS"
            or "TILESET_INFECTED" or "TILESET_UNDERWORLD" or "TILESET_DLC1_WORLDBOSS" or "TILESET_DLC2_WORLDBOSS" or "TILESET_DLC3_WORLDBOSS" => 4_000,
        _ => 8_000,
    };

    private static object? Get(PropertyBag? bag, string name)
    {
        if (bag is null || !bag.Contains(name)) return null;
        object? value = bag[name].Value;
        return value is StructProperty s ? s.Value : value;
    }

    private static string? Text(PropertyBag? bag, string name) => Get(bag, name)?.ToString() is { } text && text != "None" ? text : null;

    private static int Number(PropertyBag bag, string name) => int.TryParse(Text(bag, name), out int value) ? value : 0;

    private static IEnumerable<PropertyBag> Structs(PropertyBag? bag, string name) =>
        Get(bag, name) is ArrayStructProperty array ? array.Items.OfType<PropertyBag>() : [];
}
