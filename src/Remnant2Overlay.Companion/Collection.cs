using Remnant2Overlay.SaveReader;
using Remnant2Overlay.Sync;

namespace Remnant2Overlay.Companion;

/// <summary>One character's items in one run, after the manual marks: what the overlay's tiles show.</summary>
public sealed class Collection(ItemDatabase db, CharacterSnapshot? character, RunSnapshot? run, IReadOnlyDictionary<string, bool> marks)
{
    private readonly HashSet<string> _owned = character?.Owned.ToHashSet(StringComparer.Ordinal) ?? [];
    private readonly Dictionary<string, ItemInfo> _byId = db.Items.ToDictionary(i => i.Id);
    // The planner's ids come from another project and sometimes differ in case (Ring_AtaeriiBooster).
    private readonly Dictionary<string, ItemInfo> _byAsset = db.Items.ToDictionary(i => i.AssetName, StringComparer.OrdinalIgnoreCase);

    public ItemDatabase Db => db;
    public ItemInfo? ById(string id) => _byId.GetValueOrDefault(id);
    public ItemInfo? ByAsset(string assetName) => _byAsset.GetValueOrDefault(assetName);
    public RunSnapshot? Run => run;

    public bool OwnedInSave(ItemInfo item) => _owned.Contains(item.AssetName);

    public bool? Mark(ItemInfo item) => marks.TryGetValue(item.AssetName, out bool owned) ? owned : null;

    public bool Owned(ItemInfo item) => Mark(item) ?? OwnedInSave(item);

    /// <summary>Whether the character has something an item needs. The phone knows the tracked items and the quest items
    /// held in the run; null for the rest.</summary>
    public bool? Has(string id)
    {
        if (ById(id) is { } item) return Owned(item);
        return run?.QuestItems.Contains(db.Chains.NameOf(id)) == true ? true : null;
    }

    /// <summary>What to know about an owned item, e.g. an archetype this character still has to buy from Wallace.</summary>
    public string? OwnedNote(ItemInfo item) =>
        Owned(item) && character?.AccountArchetypes.Contains(item.AssetName) == true ? ArchetypeUnlocks.WallaceNote : null;

    public string Status(ItemInfo item) =>
        Owned(item) ? "Owned" : run?.Items.GetValueOrDefault(item.AssetName)?.Status ?? "Unknown";

    public ItemStatusSnapshot? Detail(ItemInfo item) => run?.Items.GetValueOrDefault(item.AssetName);

    /// <summary>Whether a ring is in the run (Remnant2Overlay.SaveReader.RollPresence), null without that info.</summary>
    public RollSnapshot? Roll(ItemInfo item) => run?.Rings?.GetValueOrDefault(item.AssetName);

    /// <summary>A run-map item the character still wants: not owned and rolled in this run.</summary>
    public bool Wanted(RunItemSnapshot item) =>
        Labels.Collectable.Contains(item.Status)
        && _byId.TryGetValue(item.Id, out var info)
        && !Owned(info);
}
