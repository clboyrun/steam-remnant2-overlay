namespace Remnant2Overlay.SaveReader;

/// <summary>
/// Matches the archetypes a save shows as unlocked with their engram, the item the item list tracks (Engram_Hunter).
/// A character has an archetype when its engram is in the inventory or the archetype is equipped. An archetype unlocked
/// by any character is also in the save's account awards (Award_Hunter); from then on Wallace sells its engram to
/// every character.
/// </summary>
public static class ArchetypeUnlocks
{
    public const string WallaceNote = "Unlocked on your account. If this character doesn't have the engram yet, buy it from Wallace in Ward 13.";

    private const string AwardPrefix = "Award_", EngramPrefix = "Engram_";

    // The game's name for the award where it isn't the archetype's own name.
    private static readonly Dictionary<string, string> InternalNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Arcanist"] = "Archon",
    };

    /// <summary>Engram_Hunter for "Hunter" (the archetype equipped, as the save names it).</summary>
    public static string EngramOf(string archetype) => EngramPrefix + InternalNames.GetValueOrDefault(archetype, archetype);

    /// <summary>
    /// Engram asset names for the archetypes among the account awards. By name, because the analyzer's own
    /// award-to-engram list has Medic, Summoner and Invoker swapped around. Other awards are left out.
    /// </summary>
    public static IEnumerable<string> FromAwards(IEnumerable<string> awards, ItemDatabase db) =>
        awards.Where(a => a.StartsWith(AwardPrefix, StringComparison.Ordinal))
            .Select(a => EngramOf(a[AwardPrefix.Length..]))
            .Where(engram => db.Find(engram) is not null)
            .Distinct();
}
