using Remnant2Overlay.SaveReader;
using Remnant2Overlay.Sync;

namespace Remnant2Overlay.App;

/// <summary>Turns what the overlay read from the save into the phone sync file's save snapshot.</summary>
public static class SyncSnapshot
{
    public static SaveSnapshot FromRuns(ItemDatabase db, IReadOnlyList<CharacterRuns> characters, DateTimeOffset readAt, string? status) => new()
    {
        ReadAt = readAt,
        Reader = SaveSnapshot.CurrentReader,
        Status = status,
        Characters = characters.Select(c => new CharacterSnapshot
        {
            Index = c.Index,
            Description = c.Description,
            Owned = db.Items.Where(i => c.OwnedProfileIds.Contains(i.ProfileId)).Select(i => i.AssetName).ToList(),
            AccountArchetypes = [.. c.AccountArchetypes ?? new HashSet<string>()],
            ActiveSlot = c.ActiveSlot.ToString(),
            Runs = new[] { c.Campaign, c.Adventure }.OfType<RunInfo>().Select(run => FromRun(db, c, run)).ToList(),
            CompletedQuests = [.. c.CompletedQuests],
        }).ToList(),
    };

    /// <summary>Inventory-only snapshot, when the overlay fell back to the simple profile reader.</summary>
    public static SaveSnapshot FromInventories(ItemDatabase db, IReadOnlyList<CharacterInventory> inventories, DateTimeOffset readAt, string? status) => new()
    {
        ReadAt = readAt,
        Reader = SaveSnapshot.CurrentReader,
        Status = status,
        Characters = inventories.Select(c => new CharacterSnapshot
        {
            Index = c.Index,
            Description = $"Character {c.Index + 1}",
            Owned = c.Items.Select(i => i.AssetName).Where(a => db.Find(a) is not null).Distinct().ToList(),
            AccountArchetypes = c.Items.Where(i => i.FromAccount).Select(i => i.AssetName).ToList(),
        }).ToList(),
    };

    private static PlanSnapshot PlanOf(AreaPlan plan) => new(plan.Width, plan.Height,
        plan.Rooms.Select(r => new PlanRoomSnapshot(r.X, r.Y, r.Size, [.. r.Labels])).ToList(), plan.Trail,
        plan.Items.Select(i => new PlanItemSnapshot(i.Id, i.Name, i.X, i.Y)).ToList(), plan.LatestX, plan.LatestY);

    private static RunSnapshot FromRun(ItemDatabase db, CharacterRuns character, RunInfo run)
    {
        var statuses = RunAnalysis.Evaluate(db, character, run);
        return new RunSnapshot
        {
            Slot = run.Slot.ToString(),
            Difficulty = run.Difficulty,
            RespawnPoint = run.RespawnPoint,
            QuestItems = [.. run.QuestItems],
            Zones = run.Zones.Select(z => new ZoneSnapshot(z.World, z.Story, z.StoryFinished,
                z.Locations.Select(l => new LocationSnapshot(l.Name, [.. l.WorldStones],
                    l.Sources.Select(s => new SourceSnapshot(s.Name, s.Kind,
                        s.Items.Select(i => new RunItemSnapshot(i.Id, i.Name, i.Type, i.Status.ToString(), i.Prerequisite, i.HasRequiredMaterial))
                            .ToList())).ToList(),
                    [.. l.Connections ?? []], run.Area is { } area && area.World == z.World && area.Location == l.Name,
                    l.Plan is null ? null : PlanOf(l.Plan))).ToList())).ToList(),
            // Owned items are already in the character's Owned list; leaving them out keeps the file small.
            Items = statuses
                .Where(s => s.Status != RunItemStatus.Owned)
                .ToDictionary(s => s.Item.AssetName, s => new ItemStatusSnapshot(s.Status.ToString(), s.Reason, s.Where)),
            Rings = statuses
                .Where(s => s.Item.Category == ItemCategory.Ring)
                .ToDictionary(s => s.Item.AssetName, s => new RollSnapshot(s.Roll.ToString(), s.Where)),
        };
    }
}
