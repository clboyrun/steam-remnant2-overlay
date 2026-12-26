using lib.remnant2.analyzer.Enums;
using lib.remnant2.saves.Model;
using lib.remnant2.saves.Model.Memory;
using lib.remnant2.saves.Model.Parts;
using lib.remnant2.saves.Model.Properties;

namespace Remnant2Overlay.SaveReader.Tests;

/// <summary>Floor plans from a made-up save: one crypt with two rooms, a walk through them and two items.</summary>
public class AreaPlanTests
{
    private const string Level = "/Game/Zone_7_1_Gen.Room:PersistentLevel";

    private static FName Name(string name) => new() { Name = name, Index = 0, Number = null };

    private static PropertyBag Bag(params (string Name, object? Value)[] values)
    {
        var bag = new PropertyBag { Properties = values.Select(v => KeyValuePair.Create(v.Name, new Property { Name = Name(v.Name), Value = v.Value })).ToList() };
        bag.RefreshLookup();
        return bag;
    }

    private static StructProperty Struct(object value) => new() { Type = Name("X"), Guid = default, HasPropertyGuid = 0, Value = value };

    private static ArrayStructProperty List(params PropertyBag[] items) => new()
    {
        HasPropertyGuid = 0, OuterElementType = Name("X"), NameIndex = 0, TypeIndex = 0, Size = 0, Index = 0, Count = (uint)items.Length,
        ElementType = Name("X"), Guid = default, InnerHasPropertyGuid = 0, Items = [.. items],
    };

    private static UObject Object(string? name, PropertyBag properties, params (string Key, PropertyBag Properties)[] parts) => new()
    {
        ObjectPath = name,
        LoadedData = name is null ? null : new UObjectLoadedData { Name = Name(name), OuterId = 0 },
        Properties = properties,
        Components = parts.Select(p => new Component(p.Key) { Properties = p.Properties }).ToList(),
    };

    private static Actor Actor(UObject o, FVector? at = null, string type = "Thing") => new()
    {
        HasTransform = 0,
        Archive = new SaveData { Objects = [o], NameTableOffset = 0, Version = 0, ObjectsOffset = 0, NamesTable = [] },
        DynamicData = new ActorDynamicData
        {
            UniqueId = 0, ClassPath = new FTopLevelAssetPath { Path = "", Name = type },
            Transform = new FTransform { Position = at ?? default },
        },
    };

    private static UObject LevelObject(string key, params (ulong Id, Actor Actor)[] actors) => Object(null, Bag(("Key", key), ("Blob", Struct(new PersistenceContainer
    {
        Version = 0, Destroyed = [], Actors = actors.Select(a => KeyValuePair.Create(a.Id, a.Actor)).ToList(),
    }))));

    private static PropertyBag Spawn(string blueprint, ulong id, int destroyed) => Bag(
        ("SpawnEntry", Struct(Bag(("Type", "ESpawnType::Item"), ("ActorBP", blueprint)))),
        ("Key", Struct(Bag(("ContainerKey", Level), ("PersistentID", id)))), ("Destroyed", destroyed));

    private static PropertyBag Tile(int id, int x, int y, string tag = "None") => Bag(("TileID", id), ("Tag", tag), ("Coord", Struct(Bag(("X", x), ("Y", y), ("Z", 0)))));

    private static lib.remnant2.saves.Model.SaveFile Save()
    {
        var zone = Object("ZoneActor", Bag(("ID", 7), ("NameID", "7_Zone"), ("Label", "Test Crypt"), ("TileSet", "/Game/X/TileSet_Crypt.TileSet_Crypt"),
                ("ZoneLinks", List(
                    Bag(("Type", "EZoneLinkType::Waypoint"), ("Label", "Test Stone"), ("TileID", 3), ("DestinationZone", "None")),
                    Bag(("Type", "EZoneLinkType::Link"), ("Label", "Test Crypt"), ("TileID", 3), ("DestinationZone", "8_Zone"))))),
            ("MapGen", Bag(("TilesBase", List(Tile(2, -1000, -1000), Tile(3, 0, 0), Tile(4, 1, 0), Tile(5, 5, 5, "VistaNear"))))));
        // From the first room's middle 12 m north, then a jump back.
        zone.ZoneActorExtraData = new ZoneActorExtraData
        {
            GridResolution = 50, GridOrigin = new FVector { X = 1000, Y = 0, Z = 0 },
            VisitedCoordinates = [.. Enumerable.Range(0, 25).Select(i => new FIntVector16 { X = (short)(i - 20) }), new FIntVector16 { X = -20, Y = 20 }],
        };
        var unvisited = Object("ZoneActor", Bag(("ID", 8), ("NameID", "8_Zone"), ("Label", "Test Canopy"), ("ZoneLinks", List())));
        var ring = Object("Quest_Event_Ring_C", Bag(("ID", 9)), ("Loot", Bag(("Spawns", List(
            Spawn("/Game/X/Ring_SpiritStone.Ring_SpiritStone_C", 1, 0), Spawn("/Game/X/Ring_HeartOfTheWolf.Ring_HeartOfTheWolf_C", 2, 1),
            Spawn("/Game/X/Prop_Barrel.Prop_Barrel_C", 3, 0))))));

        return new lib.remnant2.saves.Model.SaveFile
        {
            FileHeader = default,
            SaveData = new SaveData
            {
                NameTableOffset = 0, Version = 0, ObjectsOffset = 0, NamesTable = [],
                Objects =
                [
                    LevelObject("/Game/Maps/Main.Main:PersistentLevel", (1, Actor(Object("Quest_AdventureMode_X_C", Bag(("ID", 5))), type: "Quest_AdventureMode_X_C"))),
                    LevelObject("/Game/Quest_5_Container.Quest_Container:PersistentLevel", (1, Actor(zone)), (2, Actor(unvisited)), (3, Actor(ring))),
                    LevelObject(Level, (1, Actor(Object("Ring", Bag()), new FVector { X = 4500, Y = -300, Z = 0 }))),
                ],
            },
        };
    }

    [Fact]
    public void AVisitedAreaHasItsRoomsWalkAndItems()
    {
        var plans = AreaPlan.Read(Save(), WorldSlot.Adventure);

        var plan = Assert.Single(plans).Value;
        Assert.Equal("Test Crypt", plans.Keys.Single());
        // Two 40 m rooms, the second one north of the first, with a margin of 10 m around.
        Assert.Equal((60, 100), (plan.Width, plan.Height));
        Assert.Equal([(10, 50, 40), (10, 10, 40)], plan.Rooms.Select(r => (r.X, r.Y, r.Size)));
        Assert.Equal(["World stone: Test Stone", "→ Test Canopy"], plan.Rooms[0].Labels);
        // The spirit stone lies there; the other ring was picked up, and a barrel isn't an item.
        Assert.Equal([new PlanItem("Ring_SpiritStone", "Spirit Stone", 27, 25)], plan.Items);
        // Straight ahead is one line, and the jump starts a new one.
        Assert.Equal("M30.3,69.8 L30.3,57.8 M40.3,69.8 L40.4,69.8", plan.Trail);
        Assert.Equal((40.2, 69.8), (plan.LatestX, plan.LatestY));
    }

    [Fact]
    public void ASaveWithoutTheRunHasNoPlans() => Assert.Empty(AreaPlan.Read(Save(), WorldSlot.Campaign));

    [Theory]
    [InlineData("/Game/A/Item_HiddenContainer_Material_Engram_Invoker.Item_HiddenContainer_Material_Engram_Invoker_C", true)]
    [InlineData("/Game/A/Material_TomeOfKnowledge.Material_TomeOfKnowledge_C", true)]
    [InlineData("/Game/A/Prop_Barrel.Prop_Barrel_C", false)]
    [InlineData(null, false)]
    public void OnlyThingsWorthFindingAreShown(string? blueprint, bool shown) => Assert.Equal(shown, AreaPlan.NameOf(blueprint) is not null);
}
