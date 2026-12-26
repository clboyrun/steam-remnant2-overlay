using lib.remnant2.analyzer;
using lib.remnant2.analyzer.Enums;
using lib.remnant2.analyzer.Model;

namespace Remnant2Overlay.SaveReader;

/// <summary>The area the character starts from when the save is loaded. The save doesn't hold where exactly the player
/// stands, only the last world stone, checkpoint or entrance used.</summary>
public sealed record RunArea(string World, string Location, string Checkpoint);

/// <summary>Something an item needs, whether the character has it (null when it can't be told), and where in the run
/// to get it when the run has it.</summary>
public sealed record AreaNeed(string Name, bool? Met, string? Where);

/// <summary>A tracked item found in the area.</summary>
public sealed record AreaItem(ItemInfo Item, string Source, IReadOnlyList<AreaNeed> Needs);

/// <summary>A quest item or material to pick up in the area, with the tracked items it's needed for.</summary>
public sealed record AreaKeyItem(string Id, string Name, string Source, bool Taken, IReadOnlyList<ItemInfo> For);

/// <summary>What there is to get in one area of a run, and what's needed for it.</summary>
public sealed record AreaGuide(IReadOnlyList<AreaItem> Items, IReadOnlyList<AreaKeyItem> KeyItems)
{
    public static AreaGuide For(ItemDatabase db, CharacterRuns character, RunInfo run, RunLocation location)
    {
        var tracked = db.Items.ToDictionary(i => i.Id, StringComparer.Ordinal);
        var items = new List<AreaItem>();
        var keyItems = new List<AreaKeyItem>();
        foreach (var source in location.Sources)
        foreach (var item in source.Items)
        {
            if (tracked.TryGetValue(item.Id, out var info))
            {
                if (items.All(i => i.Item.Id != info.Id)) items.Add(new AreaItem(info, source.Name, NeedsOf(info, character, run)));
                continue;
            }

            var usedFor = db.Items.Where(i => Ids(i.Prerequisite).Concat(Ids(i.Material)).Contains(item.Id)).ToList();
            if (item.Type == "quest_item" || usedFor.Count > 0)
                keyItems.Add(new AreaKeyItem(item.Id, item.Name, source.Name,
                    item.Status == RunItemStatus.MissedThisRun || RunAnalysis.CheckPrerequisites(item.Id, character, run)[0].Met == true, usedFor));
        }
        return new AreaGuide(items, keyItems.DistinctBy(k => k.Name).ToList());
    }

    /// <summary>Finds the area of a respawn point among the run's locations.</summary>
    public static RunArea? AreaOf(RespawnPoint? point, IReadOnlyList<RunZone> zones)
    {
        if (point is null) return null;
        var all = zones.SelectMany(z => z.Locations.Select(l => (z.World, Location: l)));
        var (world, location) = point.Type switch
        {
            RespawnPointType.WorldStone => all.FirstOrDefault(l => l.Location.WorldStones.Contains(point.Name)),
            RespawnPointType.Checkpoint => all.FirstOrDefault(l => l.Location.Name == point.Name),
            // "Area/Area it leads to". Area names can have a slash too, so the longest match is the area.
            RespawnPointType.ZoneTransition => all.Where(l => point.Name.StartsWith(l.Location.Name + "/", StringComparison.Ordinal))
                .OrderByDescending(l => l.Location.Name.Length).FirstOrDefault(),
            _ => default,
        };
        if (location is null) return null;
        return new RunArea(world, location.Name, point.Type switch
        {
            RespawnPointType.WorldStone => $"world stone {point.Name}",
            RespawnPointType.ZoneTransition => $"entrance to {point.Name[(location.Name.Length + 1)..]}",
            _ => "checkpoint",
        });
    }

    private static List<AreaNeed> NeedsOf(ItemInfo item, CharacterRuns character, RunInfo run) =>
        new[] { item.Prerequisite, item.Material }.OfType<string>().SelectMany(p => p.Split(','))
            .Where(group => Ids(group).Any())
            .Select(group => new AreaNeed(
                RunAnalysis.CheckPrerequisites(group, character, run)[0].Label,
                RunAnalysis.CheckPrerequisites(group, character, run)[0].Met,
                WhereInRun(Ids(group).ToHashSet(StringComparer.Ordinal), run)))
            .ToList();

    /// <summary>Where in the run one of these still is, or null.</summary>
    public static string? WhereInRun(HashSet<string> ids, RunInfo run) =>
        (from zone in run.Zones
         from location in zone.Locations
         from source in location.Sources
         where source.Items.Any(i => ids.Contains(i.Id) && i.Status != RunItemStatus.MissedThisRun)
         select source.Name == location.Name ? $"{zone.World} › {location.Name}" : $"{zone.World} › {location.Name} › {source.Name}")
        .FirstOrDefault();

    // "A, B" needs all of them and "A | B" any of them.
    private static IEnumerable<string> Ids(string? requirement) =>
        requirement?.Split(',', '|').Select(id => id.Trim()).Where(id => id.Length > 0) ?? [];
}
