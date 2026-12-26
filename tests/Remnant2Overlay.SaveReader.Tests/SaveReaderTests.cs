using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Remnant2Overlay.SaveReader;

namespace Remnant2Overlay.SaveReader.Tests;

public class SaveReaderTests
{
    private const string CharacterPath =
        "/Game/Characters/Player/Base/Character_Master_Player.Character_Master_Player_C";

    [Fact]
    public void Decompress_JoinsAllChunks()
    {
        byte[] payload = Enumerable.Range(0, 300_000).Select(i => (byte)(i % 251)).ToArray();

        byte[] result = SaveFile.Decompress(BuildSave(payload, chunkSize: 131_072));

        Assert.Equal(payload, result);
    }

    [Fact]
    public void Decompress_RejectsMissingChunkTag()
    {
        byte[] save = BuildSave(new byte[100], chunkSize: 131_072);
        save[SaveFile.FileHeaderSize] ^= 0xFF;

        Assert.Throws<InvalidDataException>(() => SaveFile.Decompress(save));
    }

    [Fact]
    public void Read_FindsItemsPerCharacter()
    {
        byte[] data = Concat(
            FString("/Game/World_Base/Items/Weapons/Before/Weapon_Ignored.Weapon_Ignored_C"),
            Character(
                "/Game/World_Base/Items/Weapons/HandGuns/Standard/SMG/Weapon_SMG.Weapon_SMG_C",
                "/Game/World_Base/Items/Trinkets/Rings/AkariWarBand/Ring_AkariWarBand.Ring_AkariWarBand_C",
                "/Game/World_Base/Items/Gems/Mutators/Resentment/MetaGem_Resentment.MetaGem_Resentment_C",
                "/Game/World_Base/Items/Trinkets/Rings/AkariWarBand/Ring_AkariWarBand.Ring_AkariWarBand_C",
                "/Game/World_Base/Items/Materials/Scraps/Material_Scraps.Material_Scraps_C"),
            Character(
                "/Game/World_Base/Items/Armor/Void/Armor_Body_Void.Armor_Body_Void_C"));

        var characters = ProfileReader.Read(data);

        Assert.Equal(2, characters.Count);
        Assert.Equal(
            ["Weapon_SMG", "Ring_AkariWarBand", "MetaGem_Resentment"],
            characters[0].Items.Select(i => i.AssetName));
        Assert.Equal(ItemCategory.Mutator, characters[0].Items[2].Category);
        var body = Assert.Single(characters[1].Items);
        Assert.Equal(ItemCategory.Body, body.Category);
    }

    [Fact]
    public void Read_FindsArchetypesAndRelicFragments()
    {
        byte[] data = Character(
            "/Game/World_Base/Items/Archetypes/Hunter/Engram_Hunter.Engram_Hunter_C",
            "/Game/World_Base/Items/Archetypes/Hunter/Archetype_Hunter.Archetype_Hunter_C",
            "/Game/World_Base/Items/Gems/Ranged/Power/RelicFragment_RangedDamage.RelicFragment_RangedDamage_C");

        var items = Assert.Single(ProfileReader.Read(data)).Items;

        Assert.Equal(["Engram_Hunter", "RelicFragment_RangedDamage"], items.Select(i => i.AssetName));
        Assert.Equal([ItemCategory.Archetype, ItemCategory.RelicFragment], items.Select(i => i.Category));
    }

    [Fact]
    public void Read_CountsArchetypesUnlockedOnTheAccountForEveryCharacter()
    {
        const string engram = "/Game/World_Base/Items/Archetypes/Hunter/Engram_Hunter.Engram_Hunter_C";
        byte[] data = Concat(
            FString("/Game/_Core/AccountAwards/Archetypes/Award_Hunter.Award_Hunter_C"),
            FString("/Game/_Core/AccountAwards/Archetypes/Award_Arcanist.Award_Arcanist_C"),
            FString("/Game/_Core/AccountAwards/AdventureMode/Award_AdventureMode_Fae.Award_AdventureMode_Fae_C"),
            Character(engram),
            Character("/Game/World_Base/Items/Armor/Void/Armor_Body_Void.Armor_Body_Void_C"));

        var characters = ProfileReader.Read(data);

        // The first has the engram itself; the award only adds what a character doesn't have.
        Assert.Equal([("Engram_Hunter", false), ("Engram_Archon", true)], characters[0].Items.Select(i => (i.AssetName, i.FromAccount)));
        Assert.Equal([("Engram_Hunter", true), ("Engram_Archon", true)],
            characters[1].InCategory(ItemCategory.Archetype).Select(i => (i.AssetName, i.FromAccount)));
    }

    [Fact]
    public void Read_RealProfile_WhenAvailable()
    {
        // Set REMNANT2_PROFILE to a copy of a real profile.sav to run this against real data.
        string? path = Environment.GetEnvironmentVariable("REMNANT2_PROFILE");
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;

        var characters = ProfileReader.ReadFile(path);

        Assert.NotEmpty(characters);
        Assert.All(characters, c => Assert.Contains(c.Items, i => i.Category == ItemCategory.Weapon));
        Assert.Contains(characters[0].Items, i => i.Category == ItemCategory.Archetype);
        Assert.Contains(characters[0].Items, i => i.Category == ItemCategory.RelicFragment);
    }

    private static byte[] Character(params string[] itemPaths) =>
        Concat([FString(CharacterPath), .. itemPaths.Select(FString), FString("Character_Master_Player_C")]);

    private static byte[] FString(string s)
    {
        byte[] text = Encoding.ASCII.GetBytes(s + "\0");
        var result = new byte[4 + text.Length];
        BinaryPrimitives.WriteInt32LittleEndian(result, text.Length);
        text.CopyTo(result, 4);
        return result;
    }

    private static byte[] Concat(params byte[][] parts) => parts.SelectMany(p => p).ToArray();

    private static byte[] BuildSave(byte[] payload, int chunkSize)
    {
        using var output = new MemoryStream();
        output.Write(new byte[SaveFile.FileHeaderSize]);

        for (int offset = 0; offset < payload.Length; offset += chunkSize)
        {
            var chunk = payload.AsSpan(offset, Math.Min(chunkSize, payload.Length - offset));
            using var compressed = new MemoryStream();
            using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
                zlib.Write(chunk);

            var header = new byte[SaveFile.ChunkHeaderSize];
            BinaryPrimitives.WriteUInt64LittleEndian(header, SaveFile.ChunkTag);
            BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(8), chunkSize);
            header[16] = 3;
            for (int i = 0; i < 2; i++)
            {
                BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(17 + i * 16), compressed.Length);
                BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(25 + i * 16), chunk.Length);
            }

            output.Write(header);
            output.Write(compressed.ToArray());
        }

        return output.ToArray();
    }
}

public class ItemDatabaseTests
{
    [Fact]
    public void LoadEmbedded_CategorizesEveryItem()
    {
        var db = ItemDatabase.LoadEmbedded();

        Assert.True(db.Items.Count > 600);
        foreach (var category in Enum.GetValues<ItemCategory>())
            Assert.Contains(db.Items, i => i.Category == category);
        Assert.Equal("Akari War Band", db.Find("Ring_AkariWarBand")?.DisplayName);
        Assert.Equal("Bruiser Bodyplate", db.Find("Armor_Body_Challenger")?.DisplayName);
        Assert.Equal("Hunter", db.Find("Engram_Hunter")?.DisplayName);
        Assert.Equal("Ranged Damage", db.Find("RelicFragment_RangedDamage")?.DisplayName);
    }

    [Fact]
    public void RandomDrops_SayWhichWorldAndHow()
    {
        var db = ItemDatabase.LoadEmbedded();

        Assert.All(db.Items.Where(i => i.DropType == "World"), i => Assert.Contains(i.RandomDropWorld, new[] { "Losomn", "Yaesha", "N'Erud" }));
        var ring = db.Find("Ring_BrawlersPride")!;
        Assert.Equal("Yaesha", ring.RandomDropWorld);
        Assert.True(ring.IsFrom("World_Jungle") && ring.IsFrom("World_DLC1") && !ring.IsFrom("World_Fae"));
        Assert.Contains("The Awakened King DLC", ring.HowToGet);
        Assert.True(db.Find("Ring_BlessedRing")!.IsRandomStock);
        Assert.False(db.Find("Ring_FireStone")!.IsRandomStock);
        Assert.All(db.Items.Where(i => i.Category == ItemCategory.Ring), i => Assert.False(string.IsNullOrEmpty(i.HowToGet)));
    }

    [Fact]
    public void Compare_MarksOwnedItems()
    {
        var db = ItemDatabase.LoadEmbedded();
        var character = new CharacterInventory(0,
            [new OwnedItem("Ring_AkariWarBand", "", ItemCategory.Ring)]);

        var entries = db.Compare(character);

        Assert.Equal(db.Items.Count, entries.Count);
        Assert.Single(entries, e => e.Owned);
        Assert.True(entries.Single(e => e.Item.AssetName == "Ring_AkariWarBand").Owned);
    }
}

public class RunAnalysisTests
{
    private static readonly ItemDatabase Db = ItemDatabase.LoadEmbedded();

    private static RunItem Item(string id, RunItemStatus status, string? prerequisite = null) =>
        new(id, id, Db.Items.First(i => i.Id == id).Type, status, prerequisite, false);

    private static CharacterRuns Character(RunInfo run, params string[] ownedIds) => new(
        0, "Test", Db.Items.Where(i => ownedIds.Contains(i.Id)).Select(i => i.ProfileId).ToHashSet(),
        lib.remnant2.analyzer.Enums.WorldSlot.Adventure, run, run, []);

    private static RunInfo Run(params RunItem[] items) => new(
        lib.remnant2.analyzer.Enums.WorldSlot.Adventure, "Survivor", null,
        [new RunZone("Losomn", "The One True King", false,
            [new RunLocation("Forlorn Coast", [], [new RunSource("Forlorn Coast", "Location", items)])])],
        []);

    [Fact]
    public void Evaluate_ClassifiesEachItem()
    {
        var run = Run(
            Item("Ring_AkariWarBand", RunItemStatus.Available),
            Item("Weapon_Monarch", RunItemStatus.NeedsPrerequisite, "Crown of the Red Prince"),
            Item("Weapon_Wrathbringer", RunItemStatus.MissedThisRun));
        var character = Character(run, "Ring_AkariWarBand");

        var statuses = RunAnalysis.Evaluate(Db, character, run).ToDictionary(s => s.Item.Id);

        Assert.Equal(RunItemStatus.Owned, statuses["Ring_AkariWarBand"].Status);
        Assert.Equal(RunItemStatus.NeedsPrerequisite, statuses["Weapon_Monarch"].Status);
        Assert.Contains("Crown of the Red Prince", statuses["Weapon_Monarch"].Reason);
        Assert.Equal(RunItemStatus.MissedThisRun, statuses["Weapon_Wrathbringer"].Status);

        // Losomn is in the run, so a Losomn item that isn't listed simply didn't roll.
        var otherLosomn = statuses.Values.First(s => s.Item.World == "World_Fae" && s.Status != RunItemStatus.Owned
                                                     && s.Item.Id is not ("Weapon_Monarch" or "Weapon_Wrathbringer"));
        Assert.Equal(RunItemStatus.NotRolled, otherLosomn.Status);
        Assert.Contains(statuses.Values, s => s.Item.World == "World_Jungle" && s.Status == RunItemStatus.WorldNotInRun);
    }

    [Fact]
    public void Evaluate_PrefersAvailableOccurrence()
    {
        var run = Run(Item("Ring_AkariWarBand", RunItemStatus.MissedThisRun), Item("Ring_AkariWarBand", RunItemStatus.Available));

        var status = RunAnalysis.Evaluate(Db, Character(run), run).Single(s => s.Item.Id == "Ring_AkariWarBand");

        Assert.Equal(RunItemStatus.Available, status.Status);
    }

    [Fact]
    public void Evaluate_FlagsAvailableItemWhoseQuestItemIsMissing()
    {
        // Cervine Keepsake needs the Red Doe Sigil amulet.
        var run = Run(Item("Amulet_CervineKeepsake", RunItemStatus.Available));

        var without = RunAnalysis.Evaluate(Db, Character(run), run).Single(s => s.Item.Id == "Amulet_CervineKeepsake");
        var with = RunAnalysis.Evaluate(Db, Character(run, "Amulet_RedDoeSigil"), run).Single(s => s.Item.Id == "Amulet_CervineKeepsake");

        Assert.Equal(RunItemStatus.NeedsPrerequisite, without.Status);
        Assert.Contains("Red Doe Sigil", without.Reason);
        Assert.Equal(RunItemStatus.Available, with.Status);
    }

    [Fact]
    public void Evaluate_FlagsUnlockGatedVendorItem()
    {
        // Butcher's Fetish is sold in Ward 13 after finishing the campaign on Veteran.
        var run = Run();

        var status = RunAnalysis.Evaluate(Db, Character(run), run).Single(s => s.Item.Id == "Amulet_ButchersFetish");

        Assert.Equal(RunItemStatus.NeedsPrerequisite, status.Status);
        Assert.Contains("Veteran", status.Reason);
    }

    [Fact]
    public void WithArchetypes_CountsEquippedAndAccountUnlocks()
    {
        var run = Run();
        // Medic, Summoner and Invoker are the ones the analyzer's own award list swaps around.
        var character = Character(run, "Engram_Hunter") with { AccountAwards = new HashSet<string> { "Award_Hunter", "Award_Medic", "Award_AdventureMode_Fae" } };

        character = RunAnalysis.WithArchetypes(Db, ["Challenger", ""], character);
        var statuses = RunAnalysis.Evaluate(Db, character, run).Where(s => s.Item.Category == ItemCategory.Archetype).ToDictionary(s => s.Item.Id);

        Assert.Equal(["Engram_Challenger", "Engram_Hunter", "Engram_Medic"],
            statuses.Values.Where(s => s.Status == RunItemStatus.Owned).Select(s => s.Item.Id).Order());
        Assert.Equal(["Engram_Medic"], character.AccountArchetypes!);
        Assert.Contains("Wallace", statuses["Engram_Medic"].Reason);
        Assert.Equal("Owned", statuses["Engram_Hunter"].Reason);
        Assert.Equal("Not unlocked yet", statuses["Engram_Gunslinger"].Reason);
    }

    [Fact]
    public void WithArchetypes_KnowsEveryArchetypeAward()
    {
        string[] awards = ["Alchemist", "Arcanist", "Challenger", "Engineer", "Explorer", "Gunslinger", "Handler", "Hunter",
            "Invader", "Invoker", "Medic", "Ritualist", "Summoner", "Warden"];

        var engrams = ArchetypeUnlocks.FromAwards(awards.Select(a => "Award_" + a), Db).ToHashSet();

        Assert.Equal(Db.Items.Where(i => i.Category == ItemCategory.Archetype).Select(i => i.AssetName).ToHashSet(), engrams);
    }

    [Fact]
    public void AreaGuide_ShowsItemsWithWhatTheyNeedAndWhere()
    {
        const string anklet = "Quest_Item_CharnelHouse_Anklet";
        var house = new RunLocation("Charnel House", [], [new RunSource("Dria", "Event",
            [Item("Ring_RingOfRetribution", RunItemStatus.Available), new RunItem("Material_Scraps", "Scraps", "material", RunItemStatus.Available, null, false)])]);
        var parish = new RunLocation("Morrow Parish", [], [new RunSource("Morrow Parish", "Location",
            [new RunItem(anklet, "Dria's Anklet", "quest_item", RunItemStatus.Available, null, false)])]);
        var run = new RunInfo(lib.remnant2.analyzer.Enums.WorldSlot.Adventure, "Survivor", null,
            [new RunZone("Losomn", "The One True King", false, [house, parish])], []);

        var need = Assert.Single(Assert.Single(AreaGuide.For(Db, Character(run), run, house).Items).Needs);
        Assert.Equal(("Dria's Anklet", false, "Losomn › Morrow Parish"), (need.Name, need.Met, need.Where));
        // Everyday materials aren't worth a line.
        Assert.Empty(AreaGuide.For(Db, Character(run), run, house).KeyItems);

        var key = Assert.Single(AreaGuide.For(Db, Character(run), run, parish).KeyItems);
        Assert.False(key.Taken);
        Assert.Equal("Ring_RingOfRetribution", Assert.Single(key.For).Id);
        var holding = run with { QuestItemIds = new HashSet<string> { anklet } };
        Assert.True(Assert.Single(AreaGuide.For(Db, Character(holding), holding, parish).KeyItems).Taken);
        Assert.True(Assert.Single(Assert.Single(AreaGuide.For(Db, Character(holding), holding, house).Items).Needs).Met);
    }

    [Fact]
    public void AreaGuide_HandlesEveryItem()
    {
        var run = Run(Db.Items.Select(i => Item(i.Id, RunItemStatus.Available)).ToArray());

        Assert.Equal(Db.Items.Count, AreaGuide.For(Db, Character(run), run, run.Zones[0].Locations[0]).Items.Count);
    }

    [Fact]
    public void AreaGuide_FindsTheAreaOfTheLastCheckpoint()
    {
        RunZone[] zones =
        [
            new("Yaesha", "The Red Throne", false,
                [new RunLocation("Ancient Canopy", [], []), new RunLocation("Ancient Canopy/Luminous Vale", ["Walt's Camp"], [])]),
        ];
        RunArea? AreaOf(string name, lib.remnant2.analyzer.Enums.RespawnPointType type) =>
            AreaGuide.AreaOf(new lib.remnant2.analyzer.Model.RespawnPoint(name, type), zones);

        Assert.Equal(new RunArea("Yaesha", "Ancient Canopy/Luminous Vale", "world stone Walt's Camp"),
            AreaOf("Walt's Camp", lib.remnant2.analyzer.Enums.RespawnPointType.WorldStone));
        Assert.Equal(new RunArea("Yaesha", "Ancient Canopy", "checkpoint"),
            AreaOf("Ancient Canopy", lib.remnant2.analyzer.Enums.RespawnPointType.Checkpoint));
        Assert.Equal(new RunArea("Yaesha", "Ancient Canopy/Luminous Vale", "entrance to Endaira's End"),
            AreaOf("Ancient Canopy/Luminous Vale/Endaira's End", lib.remnant2.analyzer.Enums.RespawnPointType.ZoneTransition));
        Assert.Null(AreaOf("Somewhere", lib.remnant2.analyzer.Enums.RespawnPointType.Checkpoint));
        Assert.Null(AreaGuide.AreaOf(null, zones));
    }

    [Fact]
    public void Evaluate_TellsRolledRingsFromPossibleOnes()
    {
        var run = new RunInfo(lib.remnant2.analyzer.Enums.WorldSlot.Adventure, "Survivor", null,
            [
                new RunZone("Losomn", "The One True King", false,
                    [new RunLocation("Morrow Parish", [], [new RunSource("Alchemy Stone", "World Drop", [Item("Ring_AlchemyStone", RunItemStatus.Available)])]),
                     new RunLocation("Ironborough", [], [new RunSource("Dread Font", "World Drop", [Item("Ring_DreadFont", RunItemStatus.MissedThisRun)])])]),
                new RunZone("Ward 13", "Ward 13", false,
                    [new RunLocation("Ward 13", [], [new RunSource("Cass", "Vendor", [Item("Ring_BlessedRing", RunItemStatus.Available)]),
                                                     new RunSource("Reggie", "Vendor", [Item("Ring_FireStone", RunItemStatus.Available)])])]),
            ], []);

        var rings = RunAnalysis.Evaluate(Db, Character(run, "Ring_AlchemyStone"), run).Where(s => s.Item.Category == ItemCategory.Ring).ToDictionary(s => s.Item.Id);

        // Owned or not, it's in the run, and the location is the save's.
        Assert.Equal((RunItemStatus.Owned, RollPresence.Present), (rings["Ring_AlchemyStone"].Status, rings["Ring_AlchemyStone"].Roll));
        Assert.Equal("Losomn › Morrow Parish (random drop)", rings["Ring_AlchemyStone"].Where);
        Assert.Equal(RollPresence.Taken, rings["Ring_DreadFont"].Roll);
        Assert.Equal(RollPresence.PossibleNotRolled, rings["Ring_BoosterRing"].Roll);
        // DLC items drop in the world the item list says, not the one their DLC is set in.
        Assert.Equal(RollPresence.PossibleNotRolled, rings["Ring_BlackSpinel"].Roll); // DLC 2, drops in Losomn
        Assert.Equal(RollPresence.WorldNotInRun, rings["Ring_BrawlersPride"].Roll); // DLC 1, drops in Yaesha
        Assert.Contains("Yaesha", rings["Ring_BrawlersPride"].Reason);
        // Fixed rings need their place to roll.
        Assert.Equal(RollPresence.PlaceNotRolled, rings["Ring_SingedRing"].Roll);
        // Cass's stock isn't in the save, so it's never more than possible.
        Assert.Equal(RollPresence.RandomStock, rings["Ring_BlessedRing"].Roll);
        Assert.StartsWith("Possible", rings["Ring_BlessedRing"].Reason);
        Assert.Equal(RollPresence.NotFromRoll, rings["Ring_FireStone"].Roll);
    }

    [Fact]
    public void Analyze_RealSaves_WhenAvailable()
    {
        // Set REMNANT2_PROFILE to a copy of profile.sav with its save_N.sav files next to it.
        string? path = Environment.GetEnvironmentVariable("REMNANT2_PROFILE");
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;

        var characters = RunAnalysis.Analyze(Path.GetDirectoryName(Path.GetFullPath(path))!);

        Assert.NotEmpty(characters);
        var run = characters[0].Get(characters[0].ActiveSlot)!;
        Assert.Contains(run.Zones, z => z.World != "Ward 13");
        var statuses = RunAnalysis.Evaluate(Db, characters[0], run);
        Assert.Contains(statuses, s => s.Status == RunItemStatus.Available);
        // Traits are unlockables too: the save lists the ones the character has.
        Assert.Contains(statuses, s => s.Item.Category == ItemCategory.Trait && s.Status == RunItemStatus.Owned);

        // Every item with a prerequisite gets one check per comma-separated group, with readable names.
        foreach (var item in Db.Items.Where(i => i.Prerequisite is not null))
        {
            var checks = RunAnalysis.CheckPrerequisites(item.Prerequisite, characters[0], run);
            Assert.Equal(item.Prerequisite!.Split(',').Length, checks.Count);
            Assert.All(checks, c => Assert.False(string.IsNullOrWhiteSpace(c.Label)));
        }
    }

    [Fact]
    public void CheckPrerequisites_SplitsAllOfAndAnyOf()
    {
        var checks = RunAnalysis.CheckPrerequisites("Amulet_RedDoeSigil, Quest_Item_Train_AICore | Quest_Item_Extermination_AICore", null, null);

        Assert.Equal(2, checks.Count);
        Assert.Contains(" or ", checks[1].Label);
        Assert.All(checks, c => Assert.Null(c.Met)); // no character loaded: unknown, not "missing"
        Assert.Empty(RunAnalysis.CheckPrerequisites(null, null, null));
    }
}

public class IconCacheTests
{
    [Fact]
    public void ItemsToExtract_SkipsCachedAndKnownMissing_UntilGameFilesChange()
    {
        string dir = Path.Combine(Path.GetTempPath(), "r2o-icons-" + Guid.NewGuid());
        try
        {
            var db = ItemDatabase.LoadEmbedded();
            var items = db.Items.Take(3).ToList();
            var cache = new Remnant2Overlay.Icons.IconCache(dir);
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(cache.PathFor(items[0].AssetName), [1]);
            var index = new Remnant2Overlay.Icons.IconIndex { PaksSignature = "v1", Missing = [items[1].AssetName] };

            Assert.Equal([items[2]], cache.ItemsToExtract(items, index, "v1"));
            Assert.Equal([items[1], items[2]], cache.ItemsToExtract(items, index, "v2"));

            cache.SaveIndex(index);
            Assert.Contains(items[1].AssetName, cache.LoadIndex().Missing);
            cache.Clear();
            Assert.Equal(items, cache.ItemsToExtract(items, cache.LoadIndex(), "v1"));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }
}

public class UnlockChainTests
{
    private const string Pin = "Quest_Item_Core_OverridePin", Tormented = "Relic_Consumable_TormentedHeart", Tranquil = "Relic_Consumable_TranquilHeart";
    private static readonly ItemDatabase Db = ItemDatabase.LoadEmbedded();

    private static string Text(IEnumerable<ChainStep> steps) =>
        string.Join("\n", steps.Select(s => $"{new string(' ', s.Depth)}{(s.Met == true ? "+" : s.Met == false ? "-" : "?")}{s.Name}"));

    private static UnlockChains Chains(params (string Id, string Needs)[] items) => new([],
        items.Select(i => new UnlockChains.KeyItem { Id = i.Id, Name = i.Id, Type = "quest_item", Prerequisite = i.Needs.Length == 0 ? null : i.Needs }));

    [Fact]
    public void TheOverridePinOpensUpBothHearts()
    {
        var needs = Db.Chains.NeedsOf(Tranquil, _ => false);
        Assert.Equal("-Tormented Heart\n -Override Pin", Text(needs));
        Assert.Equal(["The Tormented Asylum", "Timeless Horizon"], needs.Select(s => s.Source));

        var opens = Db.Chains.OpensUp(Pin, _ => false);
        Assert.Contains("-Tormented Heart\n -Tranquil Heart", Text(opens));
        Assert.Equal("from Nimue", opens.Single(s => s.Id == Tranquil).Source);
    }

    [Fact]
    public void NeedsStopAtWhatYouHave()
    {
        Assert.Equal("+Tormented Heart", Text(Db.Chains.NeedsOf(Tranquil, id => id == Tormented)));
        Assert.Equal("-Tormented Heart\n +Override Pin", Text(Db.Chains.NeedsOf(Tranquil, id => id == Pin)));
    }

    [Fact]
    public void ChoicesAndSharedNeedsAreSpelledOut()
    {
        var chains = Chains(("A", ""), ("B", ""), ("C", "A | B"), ("D", "A, C"));

        Assert.Equal("-A\n-C\n -One of these\n  -A\n  -B", Text(chains.NeedsOf("D", _ => false)));
        Assert.Equal("-A\n-C\n +One of these\n  -A\n  +B", Text(chains.NeedsOf("D", id => id == "B")));
        // D also needs A, but A is what we started from; from B it's still missing.
        Assert.Equal([null, null], chains.OpensUp("A", _ => false).Select(s => s.Source is { } x && x.Contains("also needs B") ? x : null));
        Assert.Contains("also needs A", chains.OpensUp("B", _ => false).Single(s => s.Id == "D").Source);
    }

    [Fact]
    public void LoopsInTheDataEnd()
    {
        var chains = Chains(("A", "B"), ("B", "C"), ("C", "A"), ("Self", "Self"));

        Assert.Equal("-B\n -C\n  -A", Text(chains.NeedsOf("A", _ => false)));
        Assert.Equal("-C\n -B", Text(chains.OpensUp("A", _ => false)));
        Assert.Equal("-Self", Text(chains.NeedsOf("Self", _ => false)));
        Assert.Empty(chains.OpensUp("Self", _ => false));
    }

    [Fact]
    public void EveryItemHasAChainThatEnds()
    {
        foreach (var item in Db.Items)
        {
            Assert.InRange(Db.Chains.NeedsOf(item.Id, _ => null).Count, item.Prerequisite is null && item.Material is null ? 0 : 1, 100);
            Assert.True(Db.Chains.OpensUp(item.Id, _ => null).Count < 500);
        }
    }
}

public class AreaLayoutTests
{
    private static AreaLayout Of(params (string Name, string[] To)[] areas) =>
        AreaLayout.Of(areas.Select((a, i) => new AreaNode(a.Name, a.To, 60 + i * 30)).ToList());

    private static void NoOverlap(AreaLayout layout)
    {
        foreach (var (a, i) in layout.Boxes.Select((b, i) => (b, i)))
        {
            Assert.InRange(a.X, 0, layout.Width - a.Width);
            Assert.InRange(a.Y, 0, layout.Height - a.Height);
            foreach (var b in layout.Boxes.Skip(i + 1))
                Assert.True(a.X + a.Width <= b.X || b.X + b.Width <= a.X || a.Y + a.Height <= b.Y || b.Y + b.Height <= a.Y);
        }
    }

    [Fact]
    public void AreasGoBelowTheOneThatLeadsToThem()
    {
        // Two ways out of the start, a double door, and a link that only one side names.
        var layout = Of(("Start", ["Left", "Right x2"]), ("Left", ["Start", "Boss"]), ("Right", ["Start"]), ("Boss", []));

        NoOverlap(layout);
        Assert.Equal(layout.Boxes[1].Y, layout.Boxes[2].Y);
        Assert.True(layout.Boxes[0].Y < layout.Boxes[1].Y && layout.Boxes[1].Y < layout.Boxes[3].Y);
        Assert.Equal([(0, 1), (0, 2), (1, 3)], layout.Links.Select(l => (l.From, l.To)).Order());
        Assert.StartsWith("M ", layout.Links[0].Path);
    }

    [Fact]
    public void LoopsUnknownNamesAndLooseAreasAreFine()
    {
        var layout = Of(("A", ["B", "C", "A", "Nowhere"]), ("B", ["A", "C"]), ("C", ["B", "A"]), ("Alone", []), ("Pair 1", ["Pair 2"]), ("Pair 2", ["Pair 1"]));

        NoOverlap(layout);
        Assert.Equal([(0, 1), (0, 2), (1, 2), (4, 5)], layout.Links.Select(l => (l.From, l.To)).Order());
        Assert.Empty(AreaLayout.Of([]).Boxes);
        Assert.Equal(["The Labyrinth"], AreaLayout.LeadsOut(["B x2", "The Labyrinth", "C"], ["A", "B", "C"]));
    }
}
