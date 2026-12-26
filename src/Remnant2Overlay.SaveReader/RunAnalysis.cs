using lib.remnant2.analyzer;
using lib.remnant2.analyzer.Enums;
using lib.remnant2.analyzer.Model;

namespace Remnant2Overlay.SaveReader;

/// <summary>Where a collectible stands for one character in one run (campaign or adventure).</summary>
public enum RunItemStatus
{
    /// <summary>Already in the character's inventory.</summary>
    Owned,
    /// <summary>Rolled in this run and obtainable now.</summary>
    Available,
    /// <summary>Rolled in this run, but needs a quest item, unlock or other prerequisite first.</summary>
    NeedsPrerequisite,
    /// <summary>Rolled in this run, but already taken here or skipped (for example the alternate boss reward).</summary>
    MissedThisRun,
    /// <summary>The item's world is in this run, but the location/event that drops it did not roll.</summary>
    NotRolled,
    /// <summary>The item's world is not part of this run at all.</summary>
    WorldNotInRun,
    /// <summary>Not tied to a rolled location (crafted, account award, global drop and so on).</summary>
    Unknown,
}

/// <summary>Whether an item is in the rolled run, whatever the character owns.</summary>
public enum RollPresence
{
    /// <summary>In this run: the save names it, or the place that always has it rolled.</summary>
    Present,
    /// <summary>Was in this run, but already picked up or skipped.</summary>
    Taken,
    /// <summary>Cass may have it. The save doesn't record her stock.</summary>
    RandomStock,
    /// <summary>A random drop of a world in this run that didn't come up in this roll.</summary>
    PossibleNotRolled,
    /// <summary>From an event, dungeon or location of a world in this run, but that place didn't roll.</summary>
    PlaceNotRolled,
    /// <summary>Only found in worlds that aren't part of this run.</summary>
    WorldNotInRun,
    /// <summary>Doesn't depend on the roll: Ward 13 vendors, crafting, rewards.</summary>
    NotFromRoll,
}

public sealed record RunItem(
    string Id,
    string Name,
    string Type,
    RunItemStatus Status,
    string? Prerequisite,
    bool HasRequiredMaterial);

/// <summary>A boss, miniboss, injectable, dungeon, vendor, world drop or location's free loot.</summary>
public sealed record RunSource(string Name, string Kind, IReadOnlyList<RunItem> Items);

/// <param name="Connections">Names of the areas its doors and portals lead to.</param>
/// <param name="Plan">Its floor plan, once the character has been there.</param>
public sealed record RunLocation(
    string Name,
    IReadOnlyList<string> WorldStones,
    IReadOnlyList<RunSource> Sources,
    IReadOnlyList<string>? Connections = null,
    AreaPlan? Plan = null);

public sealed record RunZone(string World, string Story, bool StoryFinished, IReadOnlyList<RunLocation> Locations);

public sealed record RunInfo(
    WorldSlot Slot,
    string Difficulty,
    string? RespawnPoint,
    IReadOnlyList<RunZone> Zones,
    IReadOnlyList<string> QuestItems,
    IReadOnlySet<string>? QuestItemIds = null,
    RunArea? Area = null)
{
    public IEnumerable<RunItem> AllItems => Zones.SelectMany(z => z.Locations).SelectMany(l => l.Sources).SelectMany(s => s.Items);
}

public sealed record CharacterRuns(
    int Index,
    string Description,
    IReadOnlySet<string> OwnedProfileIds,
    WorldSlot ActiveSlot,
    RunInfo Campaign,
    RunInfo? Adventure,
    IReadOnlyList<string> CompletedQuests,
    IReadOnlySet<string>? CompletedQuestIds = null,
    IReadOnlySet<string>? AccountAwards = null,
    IReadOnlySet<string>? AccountArchetypes = null)
{
    /// <summary>True for an archetype that counts as owned only because it's unlocked on the account.</summary>
    public bool UnlockedOnAccount(ItemInfo item) => AccountArchetypes?.Contains(item.AssetName) == true;

    public RunInfo? Get(WorldSlot slot) => slot == WorldSlot.Campaign ? Campaign : Adventure;
}

/// <summary>One requirement of an item and whether this character/run meets it (null when it can't be told).</summary>
public sealed record RequirementCheck(string Label, bool? Met);

/// <summary>Per-item status in a run, with a short human-readable reason.</summary>
public sealed record ItemRunStatus(ItemInfo Item, RunItemStatus Status, string Reason, string? Where, RollPresence Roll);

/// <summary>
/// Reads the rolled worlds (campaign and adventure) for each character using lib.remnant2.analyzer,
/// and works out per item whether it can be collected in the run.
/// </summary>
public static class RunAnalysis
{
    // Collectible types we track; anything else (traits, quest items, engrams…) is shown as context only.
    private static readonly HashSet<string> TrackedTypes = ["weapon", "armor", "ring", "amulet", "mutator", "mod", "relic", "trait", "engram", "fragment"];

    private static readonly Dictionary<string, string> WorldIdToName = new()
    {
        ["World_Fae"] = "Losomn",
        ["World_DLC1"] = "Losomn",
        ["World_Jungle"] = "Yaesha",
        ["World_DLC2"] = "Yaesha",
        ["World_Nerud"] = "N'Erud",
        ["World_DLC3"] = "N'Erud",
        ["World_Root"] = "Root Earth",
        ["World_Labyrinth"] = "Labyrinth",
    };

    /// <summary>Analyzes a save folder (the one holding profile.sav and save_N.sav).</summary>
    public static IReadOnlyList<CharacterRuns> Analyze(string saveFolder)
    {
        Dataset dataset = Analyzer.Analyze(saveFolder);
        var db = ItemDatabase.LoadEmbedded();
        return dataset.Characters.Select(c => WithArchetypes(db, [c.Profile.Archetype, c.Profile.SecondaryArchetype], new CharacterRuns(
            c.Index,
            c.Profile.ProfileString,
            c.Profile.Inventory.Where(i => i.Quantity is not 0).Select(i => i.ProfileId).ToHashSet(StringComparer.OrdinalIgnoreCase),
            c.ActiveWorldSlot,
            Convert(WorldSlot.Campaign, c.Save.Campaign, PlansOf(c.WorldSaveFile, WorldSlot.Campaign)),
            c.Save.Adventure is { } adventure ? Convert(WorldSlot.Adventure, adventure, PlansOf(c.WorldSaveFile, WorldSlot.Adventure)) : null,
            c.Save.QuestCompletedLog.Select(q => ItemDb.GetItemByIdOrDefault(q)?.Name ?? q).ToList(),
            c.Save.QuestCompletedLog.ToHashSet(StringComparer.Ordinal),
            dataset.AccountAwards.ToHashSet(StringComparer.Ordinal)))).ToList();
    }

    /// <summary>
    /// Adds the archetypes the inventory alone doesn't show to what the character owns: the ones equipped, and the
    /// ones unlocked on the account (<see cref="CharacterRuns.AccountArchetypes"/>).
    /// </summary>
    public static CharacterRuns WithArchetypes(ItemDatabase db, IEnumerable<string?> equipped, CharacterRuns character)
    {
        var owned = character.OwnedProfileIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string name in equipped.OfType<string>().Where(n => n.Length > 0))
            if (db.Find(ArchetypeUnlocks.EngramOf(name)) is { } engram)
                owned.Add(engram.ProfileId);

        // Add is false for engrams the character has itself; only the rest come from the account.
        var fromAccount = ArchetypeUnlocks.FromAwards(character.AccountAwards ?? new HashSet<string>(), db)
            .Where(asset => owned.Add(db.Find(asset)!.ProfileId))
            .ToHashSet(StringComparer.Ordinal);
        return character with { OwnedProfileIds = owned, AccountArchetypes = fromAccount };
    }

    /// <summary>The floor plans of a run. They're an extra, so a save they can't be read from still shows everything else.</summary>
    private static IReadOnlyDictionary<string, AreaPlan> PlansOf(lib.remnant2.saves.Model.SaveFile? save, WorldSlot slot)
    {
        try
        {
            if (save is not null) return AreaPlan.Read(save, slot);
        }
        catch (Exception e)
        {
            System.Diagnostics.Trace.WriteLine($"No floor plans: {e}");
        }
        return new Dictionary<string, AreaPlan>();
    }

    private static RunInfo Convert(WorldSlot slot, RolledWorld world, IReadOnlyDictionary<string, AreaPlan> plans)
    {
        var zones = world.AllZones.Select(z => new RunZone(
            z.Name,
            z.Story,
            z.Finished,
            z.Locations.Select(l => new RunLocation(
                l.Name,
                l.WorldStones,
                l.LootGroups.Select(g => new RunSource(
                    g.Name ?? l.Name,
                    g.Type,
                    g.Items.Select(ConvertItem).ToList())).ToList(),
                l.Connections,
                plans.GetValueOrDefault(l.Name))).ToList())).ToList();
        return new RunInfo(
            slot,
            world.Difficulty,
            world.RespawnPoint?.ToString(),
            zones,
            world.QuestInventory.Select(q => q.LootItem?.Name ?? q.ProfileId).ToList(),
            world.QuestInventory.Select(q => q.LootItem?.Id).OfType<string>().ToHashSet(StringComparer.Ordinal),
            AreaGuide.AreaOf(world.RespawnPoint, zones));
    }

    private static RunItem ConvertItem(LootItemExtended item) => new(
        item.Id,
        item.Name,
        item.Type,
        item.IsLooted ? RunItemStatus.MissedThisRun
            : item.IsPrerequisiteMissing ? RunItemStatus.NeedsPrerequisite
            : RunItemStatus.Available,
        item.Properties.TryGetValue("Prerequisite", out string? prerequisite) ? DescribePrerequisite(prerequisite) : null,
        item.HasRequiredMaterial);

    /// <summary>Turns "Engram_Challenger, Amulet_RedDoeSigil" into "Challenger, Red Doe Sigil".</summary>
    public static string DescribePrerequisite(string prerequisite)
    {
        static string Name(string id) => ItemDb.GetItemByIdOrDefault(id.Trim())?.Name ?? id.Trim();
        return string.Join(", ", prerequisite.Split(',').Select(all =>
            string.Join(" or ", all.Split('|').Select(Name))));
    }

    /// <summary>Human-readable name for a database id (item, quest, event, award), or the id itself.</summary>
    public static string NameOf(string id) => ItemDb.GetItemByIdOrDefault(id.Trim())?.Name ?? id.Trim();

    /// <summary>
    /// Splits a prerequisite ("A, B" = all of; "A | B" = any of) into checks against what the character owns,
    /// the run's quest items, completed quests and account awards.
    /// </summary>
    public static IReadOnlyList<RequirementCheck> CheckPrerequisites(string? prerequisite, CharacterRuns? character, RunInfo? run)
    {
        if (string.IsNullOrWhiteSpace(prerequisite)) return [];

        bool? Has(string id)
        {
            id = id.Trim();
            if (character is null) return null;
            if (ItemDb.GetItemByIdOrDefault(id) is not { } item) return null; // e.g. raw GUIDs
            if (item.Properties.TryGetValue("ProfileId", out string? profileId) && character.OwnedProfileIds.Contains(profileId)) return true;
            if (run?.QuestItemIds?.Contains(id) == true) return true;
            if (character.CompletedQuestIds?.Contains(id) == true) return true;
            if (character.AccountAwards?.Contains(id) == true) return true;
            // Unlocked archetypes are already among the owned ids (see WithArchetypes); this is for other account awards.
            if (item.Type != "engram" && item.Properties.TryGetValue("AccountAwardAward", out string? award) && character.AccountAwards?.Contains(award) == true) return true;
            return false;
        }

        return prerequisite.Split(',').Select(group =>
        {
            var options = group.Split('|').Select(o => o.Trim()).Where(o => o.Length > 0).ToList();
            var results = options.Select(Has).ToList();
            bool? met = results.Any(r => r == true) ? true : results.All(r => r == false) ? false : null;
            return new RequirementCheck(string.Join(" or ", options.Select(NameOf)), met);
        }).ToList();
    }

    /// <summary>Requirements the save shows the character doesn't have; unknown ones (null) aren't counted.</summary>
    public static IReadOnlyList<string> MissingRequirements(string? prerequisite, CharacterRuns? character, RunInfo? run) =>
        CheckPrerequisites(prerequisite, character, run).Where(r => r.Met == false).Select(r => r.Label).ToList();

    /// <summary>Whether the item is found in this world, by its name in a run (Losomn).</summary>
    public static bool IsFoundIn(ItemInfo item, string worldName) =>
        WorldIdToName.GetValueOrDefault(item.RandomDropWorldId ?? item.World ?? "") == worldName;

    /// <summary>Status of every tracked item for one character in one run.</summary>
    public static IReadOnlyList<ItemRunStatus> Evaluate(ItemDatabase db, CharacterRuns character, RunInfo run)
    {
        // Best occurrence of each item in the run: Available beats NeedsPrerequisite beats MissedThisRun.
        var best = new Dictionary<string, (RunItem Item, string Where, string World)>(StringComparer.Ordinal);
        foreach (var zone in run.Zones)
        foreach (var location in zone.Locations)
        foreach (var source in location.Sources)
        foreach (var item in source.Items)
        {
            if (!TrackedTypes.Contains(item.Type)) continue;
            string where = source.Kind == "World Drop" ? $"{zone.World} › {location.Name} (random drop)"
                : source.Name == location.Name
                ? $"{zone.World} › {location.Name}"
                : $"{zone.World} › {location.Name} › {source.Name} ({source.Kind})";
            if (!best.TryGetValue(item.Id, out var current) || item.Status < current.Item.Status)
                best[item.Id] = (item, where, zone.World);
        }

        var worldsInRun = run.Zones.Select(z => z.World).ToHashSet();

        return db.Items.Select(info =>
        {
            // The world the item is found in, null when it isn't tied to a rolled one.
            string? worldName = WorldIdToName.GetValueOrDefault(info.RandomDropWorldId ?? info.World ?? "");
            var roll = best.TryGetValue(info.Id, out var hit)
                ? info.IsRandomStock ? RollPresence.RandomStock
                    : hit.World == "Ward 13" ? RollPresence.NotFromRoll
                    : hit.Item.Status == RunItemStatus.MissedThisRun ? RollPresence.Taken
                    : RollPresence.Present
                : worldName is null ? RollPresence.NotFromRoll
                : !worldsInRun.Contains(worldName) ? RollPresence.WorldNotInRun
                : info.RandomDropWorld is not null ? RollPresence.PossibleNotRolled
                : RollPresence.PlaceNotRolled;

            if (character.OwnedProfileIds.Contains(info.ProfileId))
                return new ItemRunStatus(info, RunItemStatus.Owned,
                    character.UnlockedOnAccount(info) ? ArchetypeUnlocks.WallaceNote : "Owned", hit.Where, roll);

            // Requirements the save shows you don't have yet (quest items, unlocks, archetypes, awards).
            var missing = MissingRequirements(info.Prerequisite, character, run);

            if (hit.Item is not null)
            {
                // The analyzer may call it available; still flag it so the player can review what's missing.
                // For gated items, name only what's missing rather than every requirement.
                if (hit.Item.Status is RunItemStatus.Available or RunItemStatus.NeedsPrerequisite && missing.Count > 0)
                    return new ItemRunStatus(info, RunItemStatus.NeedsPrerequisite,
                        $"Rolled, but you don't have: {string.Join(", ", missing)}", hit.Where, roll);

                string reason = hit.Item.Status switch
                {
                    RunItemStatus.Available when info.IsRandomStock => "Possible: Cass sells it some of the time. The save doesn't show her stock, so check her in Ward 13",
                    RunItemStatus.Available when info.RandomDropWorld is not null => "In this run: a random drop, on a corpse in this location",
                    RunItemStatus.Available => hit.Item.HasRequiredMaterial ? "Available now (you have the material)" : "Available in this run",
                    RunItemStatus.NeedsPrerequisite => $"Rolled, but needs: {hit.Item.Prerequisite ?? "a quest step"}",
                    RunItemStatus.MissedThisRun => "Rolled, but already taken or skipped in this run",
                    _ => hit.Item.Status.ToString(),
                };
                return new ItemRunStatus(info, hit.Item.Status, reason, hit.Where, roll);
            }

            if (worldName is not null)
            {
                return worldsInRun.Contains(worldName)
                    ? new ItemRunStatus(info, RunItemStatus.NotRolled, info.RandomDropWorld is null
                        ? $"{worldName} is in this run, but this drop didn't roll"
                        : $"Possible in {worldName}, but it isn't one of the random drops in this run", null, roll)
                    : new ItemRunStatus(info, RunItemStatus.WorldNotInRun, $"{worldName} isn't in this run", null, roll);
            }

            if (missing.Count > 0)
                return new ItemRunStatus(info, RunItemStatus.NeedsPrerequisite, $"Needs: {string.Join(", ", missing)}", null, roll);

            string source = info.DropType is null ? "Not tied to a location" : $"{info.DropType}: {info.DropReference}";
            return new ItemRunStatus(info, RunItemStatus.Unknown,
                info.Category == ItemCategory.Archetype ? "Not unlocked yet" : source, null, roll);
        }).ToList();
    }
}
