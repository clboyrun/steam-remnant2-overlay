using System.Text.Json;

namespace Remnant2Overlay.SaveReader;

/// <summary>One line of a chain: an item, quest item, material or feat, and how deep in the chain it is.</summary>
/// <param name="Id">Its database id, or null for the line above a choice ("One of these").</param>
/// <param name="Met">Whether the character has it, null when it can't be told.</param>
/// <param name="Source">Where it comes from, e.g. "Timeless Horizon" or "from Nimue".</param>
public sealed record ChainStep(int Depth, string? Id, string Name, bool? Met, string? Source);

/// <summary>
/// Follows what items need: what an item needs, what that needs in turn and so on, and the other way round, what having
/// something opens up. The requirements come from the item list; steps that are only in an item's how-to note aren't in it.
/// </summary>
public sealed class UnlockChains
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private readonly Dictionary<string, Entry> _entries;
    private readonly ILookup<string, string> _usedBy;

    /// <summary>A quest item, material, award or event the item list refers to (Data/key-items.json).</summary>
    public sealed record KeyItem
    {
        public required string Id { get; init; }
        public string? Name { get; init; }
        public required string Type { get; init; }
        public string? DropType { get; init; }
        public string? DropReference { get; init; }
        public string? EventLocation { get; init; }
        public string? Prerequisite { get; init; }
        public string? Material { get; init; }
    }

    private sealed record Entry(string Name, string Type, string? DropType, string? DropReference, string? EventLocation, IReadOnlyList<string[]> Needs);

    public UnlockChains(IEnumerable<ItemInfo> items, IEnumerable<KeyItem> keyItems)
    {
        _entries = items
            .Select(i => (i.Id, Entry: new Entry(i.DisplayName, i.Type, i.DropType, i.DropReference, null, Groups(i.Prerequisite, i.Material))))
            .Concat(keyItems.Select(k => (k.Id, Entry: new Entry(k.Name ?? ItemInfo.NameFromId(k.Id), k.Type, k.DropType, k.DropReference, k.EventLocation, Groups(k.Prerequisite, k.Material)))))
            .DistinctBy(e => e.Id).ToDictionary(e => e.Id, e => e.Entry, StringComparer.Ordinal);
        _usedBy = _entries.SelectMany(e => e.Value.Needs.SelectMany(g => g).Distinct().Select(need => (Need: need, e.Key)))
            .ToLookup(x => x.Need, x => x.Key, StringComparer.Ordinal);
    }

    /// <summary>The chains of the bundled item list.</summary>
    public static UnlockChains Load(ItemDatabase db)
    {
        using var stream = typeof(UnlockChains).Assembly.GetManifestResourceStream("Remnant2Overlay.KeyItems.json")
            ?? throw new InvalidOperationException("Embedded key-items.json is missing.");
        return new UnlockChains(db.Items, JsonSerializer.Deserialize<List<KeyItem>>(stream, JsonOptions)!);
    }

    public string NameOf(string id) => _entries.TryGetValue(id, out var entry) ? entry.Name : ItemInfo.NameFromId(id);

    /// <summary>Quest items and materials by their display name, as a save's list of held quest items has them.</summary>
    public IReadOnlyList<string> FindKeyItems(string name) =>
        _entries.Where(e => e.Value.Type is "quest_item" or "material" && e.Value.Name == name).Select(e => e.Key).ToList();

    /// <summary>
    /// Everything the item needs, each followed by what it needs itself. Stops at what the character has, because the
    /// steps before it are done.
    /// </summary>
    public IReadOnlyList<ChainStep> NeedsOf(string id, Func<string, bool?> has)
    {
        var steps = new List<ChainStep>();
        AddNeeds(id, 0, [id]);
        return steps;

        void AddNeeds(string of, int depth, HashSet<string> above)
        {
            if (!_entries.TryGetValue(of, out var entry)) return;
            foreach (var group in entry.Needs)
            {
                int at = depth;
                if (group.Length > 1)
                {
                    steps.Add(new ChainStep(depth, null, "One of these", AnyMet(group, has), null));
                    at++;
                }
                foreach (string need in group)
                {
                    bool? met = has(need);
                    steps.Add(new ChainStep(at, need, NameOf(need), met, SourceOf(need)));
                    // Loops in the data end here.
                    if (met != true && above.Add(need))
                    {
                        AddNeeds(need, at + 1, above);
                        above.Remove(need);
                    }
                }
            }
        }
    }

    /// <summary>
    /// Everything that having this leads to: the items that need it, each followed by the items that need those. An item
    /// is listed once, where it first comes up. What else it needs is part of its source.
    /// </summary>
    public IReadOnlyList<ChainStep> OpensUp(string id, Func<string, bool?> has)
    {
        var steps = new List<ChainStep>();
        var listed = new HashSet<string>(StringComparer.Ordinal) { id };
        Add(id, 0);
        return steps;

        void Add(string need, int depth)
        {
            foreach (string item in _usedBy[need].Where(listed.Add).OrderBy(NameOf, StringComparer.Ordinal).ToList())
            {
                var others = _entries[item].Needs.Where(g => !g.Contains(need) && AnyMet(g, has) != true)
                    .Select(g => string.Join(" or ", g.Select(NameOf))).ToList();
                string? source = SourceOf(item);
                if (others.Count > 0) source = $"{(source is null ? "" : source + "; ")}also needs {string.Join(", ", others)}";
                steps.Add(new ChainStep(depth, item, NameOf(item), has(item), source));
                Add(item, depth + 1);
            }
        }
    }

    private string? SourceOf(string id)
    {
        if (!_entries.TryGetValue(id, out var entry)) return null;
        if (entry.Type is "award" or "challenge") return "account feat";
        if (entry.DropReference is not { } reference) return null;
        return entry.DropType switch
        {
            "Vendor" => $"from {reference}",
            "Location" => reference,
            "Event" => _entries.TryGetValue(reference, out var e) ? e.EventLocation is null ? e.Name
                : e.EventLocation == e.Name || e.Name == ItemInfo.NameFromId(reference) ? e.EventLocation
                : $"{e.Name}, {e.EventLocation}" : null,
            _ => null,
        };
    }

    private static bool? AnyMet(string[] group, Func<string, bool?> has)
    {
        var met = group.Select(has).ToList();
        return met.Any(m => m == true) ? true : met.All(m => m == false) ? false : null;
    }

    // "A, B" needs all of them and "A | B" any of them.
    private static List<string[]> Groups(params string?[] requirements) =>
        requirements.OfType<string>().SelectMany(r => r.Split(','))
            .Select(group => group.Split('|').Select(id => id.Trim()).Where(id => id.Length > 0).ToArray())
            .Where(group => group.Length > 0).ToList();
}
