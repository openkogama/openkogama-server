using System.Numerics;
using OpenKogama.Game;
using OpenKogama.World;

namespace OpenKogama.Feed;

sealed record FeedKind(string Key, string Group, int Item, WorldObjectType Type, Vector3 Half, Vector3 Middle);

static class FeedCatalogue
{
    public const string Model = "model";
    const WorldObjectType Goal = (WorldObjectType)29;
    const WorldObjectType PathNode = (WorldObjectType)50;
    const WorldObjectType Ghost = (WorldObjectType)53;
    const WorldObjectType Checkpoint = (WorldObjectType)55;
    const WorldObjectType Coin = (WorldObjectType)148;
    const WorldObjectType CoinChest = (WorldObjectType)149;
    const WorldObjectType Fan = (WorldObjectType)170;
    const WorldObjectType WideSound = (WorldObjectType)171;
    const WorldObjectType TimeFlag = (WorldObjectType)180;
    const float CubeReach = 0.5f;

    static readonly Dictionary<string, (string Group, int Item)> Items = new()
    {
        ["spawn.blue"] = ("start", 602),
        ["spawn.red"] = ("start", 603),
        ["spawn.green"] = ("start", 604),
        ["spawn.yellow"] = ("start", 605),
        ["checkpoint"] = ("start", 614),
        ["class"] = ("start", 9272265),
        ["flag"] = ("goal", 606),
        ["flag.time"] = ("goal", 8250560),
        ["round"] = ("goal", 615),
        ["limit.kills"] = ("goal", 616),
        ["limit.ghosts"] = ("goal", 617),
        ["collectible"] = ("goal", 711),
        ["quest"] = ("goal", 6225654),
        ["point"] = ("goal", 8880186),
        ["point.chest"] = ("goal", 8880187),
        ["coin"] = ("goal", 714),
        ["coin.chest"] = ("goal", 715),
        ["plate"] = ("signals", 1005),
        ["button"] = ("signals", 4113945),
        ["lever"] = ("signals", 4113944),
        ["trigger"] = ("signals", 9016174),
        ["trigger.small"] = ("signals", 1009),
        ["battery"] = ("signals", 1010),
        ["timer"] = ("signals", 1001),
        ["pulse"] = ("signals", 1007),
        ["toggle"] = ("signals", 1002),
        ["not"] = ("signals", 1003),
        ["and"] = ("signals", 1004),
        ["random"] = ("signals", 1008),
        ["counter"] = ("signals", 5435011),
        ["hider"] = ("signals", 1006),
        ["fader"] = ("signals", 12532422),
        ["teleporter"] = ("movers", 801),
        ["platform"] = ("movers", 805),
        ["rotator"] = ("movers", 806),
        ["rotator.upright"] = ("movers", 807),
        ["door"] = ("movers", 12305637),
        ["door.sliding"] = ("movers", 12324723),
        ["door.trap"] = ("movers", 12339395),
        ["fan"] = ("movers", 3785730),
        ["health"] = ("pickups", 701),
        ["speed"] = ("pickups", 1165831),
        ["grow"] = ("pickups", 3785732),
        ["shrink"] = ("pickups", 3785734),
        ["mutant"] = ("pickups", 707),
        ["giant"] = ("pickups", 621),
        ["costume"] = ("pickups", 12496365),
        ["gun"] = ("weapons", 702),
        ["gun.impulse"] = ("weapons", 703),
        ["launcher"] = ("weapons", 704),
        ["gun.rail"] = ("weapons", 705),
        ["shotgun"] = ("weapons", 709),
        ["revolver"] = ("weapons", 712),
        ["revolver.double"] = ("weapons", 713),
        ["flamethrower"] = ("weapons", 708),
        ["gun.cube"] = ("weapons", 710),
        ["gun.grow"] = ("weapons", 3785733),
        ["gun.shrink"] = ("weapons", 3785736),
        ["gun.heal"] = ("weapons", 7690141),
        ["gun.custom"] = ("weapons", 12730220),
        ["sword"] = ("weapons", 706),
        ["sword.custom"] = ("weapons", 12435368),
        ["star"] = ("weapons", 1165835),
        ["star.triple"] = ("weapons", 1165838),
        ["car.hover"] = ("vehicles", 808),
        ["jetpack"] = ("vehicles", 809),
        ["jetpack.large"] = ("vehicles", 810),
        ["wheel"] = ("vehicles", 812),
        ["fuel.spawn"] = ("vehicles", 12226728),
        ["light"] = ("effects", 601),
        ["fire"] = ("effects", 608),
        ["smoke"] = ("effects", 609),
        ["explosive"] = ("effects", 607),
        ["sound"] = ("effects", 613),
        ["sound.wide"] = ("effects", 7690139),
        ["text"] = ("effects", 610),
        ["sentry"] = ("effects", 802),
        ["sentry.ice"] = ("effects", 804),
        ["ghost"] = ("effects", 803),
        ["ghost.hunter"] = ("effects", 811),
        ["sky"] = ("world", 611),
        ["water"] = ("world", 612),
        ["gravity"] = ("world", 619),
        ["camera"] = ("world", 618),
    };

    static readonly Dictionary<WorldObjectType, (Vector3 Half, Vector3 Middle)> Sizes = new()
    {
        [WorldObjectType.SpawnPoint] = (new(0.5f, 1f, 0.5f), default),
        [WorldObjectType.SpawnPointBlue] = (new(0.5f, 1f, 0.5f), default),
        [WorldObjectType.SpawnPointRed] = (new(0.5f, 1f, 0.5f), default),
        [WorldObjectType.SpawnPointGreen] = (new(0.5f, 1f, 0.5f), default),
        [WorldObjectType.SpawnPointYellow] = (new(0.5f, 1f, 0.5f), default),
        [WorldObjectType.AvatarSpawnRoleCreator] = (new(0.7f, 0.1f, 0.7f), default),
        [Checkpoint] = (new(0.5f, 1.5f, 0.5f), new(0f, -0.5f, 0f)),
        [WorldObjectType.Flag] = (new(0.5f, 2f, 0.5f), default),
        [TimeFlag] = (new(0.5f, 2f, 0.5f), default),
        [Goal] = (new(0.5f), default),
        [WorldObjectType.CollectibleItem] = (new(1f), default),
        [WorldObjectType.CollectTheItemCollectableInstance] = (new(1f), default),
        [WorldObjectType.CollectTheItemDropOff] = (new(2f), default),
        [WorldObjectType.GamePoint] = (new(1f), default),
        [WorldObjectType.GamePointChest] = (new(1.56f, 2.36f, 1.56f), new(0f, 2.26f, 0f)),
        [Coin] = (new(1f), default),
        [CoinChest] = (new(0.65f, 0.4f, 0.8f), new(0f, -0.55f, 0f)),
        [WorldObjectType.PressurePlate] = (new(1f, 0.05f, 1f), new(0f, -0.055f, 0f)),
        [WorldObjectType.ShootableButton] = (new(1f, 1f, 0.35f), new(0f, 0f, -0.18f)),
        [WorldObjectType.UseLever] = (new(1f, 1f, 0.16f), new(0f, 0f, 0.1f)),
        [WorldObjectType.TriggerBox] = (new(1f), default),
        [WorldObjectType.CountingCube] = (new(1f, 0.595f, 0.056f), default),
        [WorldObjectType.Teleporter] = (new(1f), default),
        [Fan] = (new(1f), new(0f, 0.25f, 0f)),
        [WorldObjectType.PickupItemSpawner] = (new(1f), default),
        [WorldObjectType.PickupCubeGun] = (new(1f), default),
        [WorldObjectType.PickupMeleeWeapon] = (new(1f), default),
        [WorldObjectType.PickupCostume] = (new(1f), default),
        [WorldObjectType.PickupCustomGun] = (new(1f), default),
        [WorldObjectType.GodzillaTrigger] = (new(1f), default),
        [WorldObjectType.HoverCraft] = (new(1f, 0.85f, 1.75f), new(0f, -0.21f, 0.5f)),
        [WorldObjectType.JetPack] = (new(0.5f, 0.9f, 0.5f), default),
        [WorldObjectType.HamsterWheel] = (new(1.25f), new(0f, 0.8f, 0f)),
        [WorldObjectType.VehicleEnergy] = (new(0.5f, 0.9f, 0.5f), default),
        [WorldObjectType.SoundEmitter] = (new(0.69f, 1f, 0.69f), new(0f, 0.85f, 0f)),
        [WideSound] = (new(0.69f, 1f, 0.69f), new(0f, 0.85f, 0f)),
        [WorldObjectType.SentryGun] = (new(1.55f), default),
        [Ghost] = (new(0.74f, 0.64f, 0.84f), new(0f, 0.78f, 0f)),
        [WorldObjectType.AdvancedGhost] = (new(1f), new(0f, 1f, 0f)),
        [WorldObjectType.Door] = (new(1.5f, 2f, 0.125f), default),
    };

    static readonly HashSet<WorldObjectType> Hollow =
    [
        WorldObjectType.Group, WorldObjectType.Blueprint, WorldObjectType.BlueprintDoor, WorldObjectType.BlueprintMeleeWeapon, WorldObjectType.BlueprintCostume, WorldObjectType.BlueprintCustomGun,
        WorldObjectType.WorldObjectSpawnerVehicle, WorldObjectType.WorldObjectSpawnerVehicleEnergy, WorldObjectType.CollectTheItem, WorldObjectType.CollectTheItemCollectable, PathNode,
    ];

    static readonly Dictionary<string, FeedKind?> Known = [];

    static readonly FeedKind Cubes = new(Model, "cubes", 0, WorldObjectType.CubeModel, new Vector3(CubeReach), Vector3.Zero);

    public static List<FeedKind> For(int profile, string version) => [Cubes, .. Items.Keys.Select(key => Find(key, profile, version)).OfType<FeedKind>()];

    public static FeedKind? Find(string key, int profile, string version) =>
        key == Model ? Cubes
        : Items.TryGetValue(key, out (string Group, int Item) entry) && Inventories.Find(profile, entry.Item, version) is { } item ? Kind(key, entry.Group, item) : null;

    static FeedKind? Kind(string key, string group, Item item)
    {
        lock (Known)
        {
            if (Known.TryGetValue(key, out FeedKind? known)) return known;
            var world = new GameWorld();
            world.Add(new WorldObject { Id = 1, Type = WorldObjectType.Group });
            Snapshot template = WorldSerializer.Read(item.Bytes, runtime: false);
            WorldObject top = template.Objects.First(obj => obj.ParentId == -1);
            (top.Position, top.Rotation) = ([0f, 0f, 0f], [0f, 0f, 0f, 1f]);
            WorldObject root = world.Insert(template, 1).Objects[0];
            List<(Vector3 Low, Vector3 High)> boxes = [.. world.Subtree(root.Id).Select(obj => Box(obj, world)).OfType<(Vector3, Vector3)>()];
            if (boxes.Count == 0) return Known[key] = null;
            Vector3 low = boxes.Select(box => box.Low).Aggregate(Vector3.Min), high = boxes.Select(box => box.High).Aggregate(Vector3.Max);
            return Known[key] = new FeedKind(key, group, item.Id, root.Type, (high - low) / 2f, (low + high) / 2f - FeedParts.Middle(root, world));
        }
    }

    static (Vector3 Low, Vector3 High)? Box(WorldObject obj, GameWorld world)
    {
        if (Reach(obj, world) is not (Vector3 low, Vector3 high)) return null;
        Matrix4x4 place = Matrix4x4.Identity;
        for (WorldObject? part = obj; part is not null; part = world.Find(part.ParentId))
        {
            (Vector3 position, Quaternion turn, Vector3 scale) = FeedThings.Placed(part, world);
            place *= Matrix4x4.CreateScale(scale) * Matrix4x4.CreateFromQuaternion(turn) * Matrix4x4.CreateTranslation(position);
        }
        List<Vector3> corners = [.. Enumerable.Range(0, 8).Select(corner => Vector3.Transform(
            new Vector3((corner & 1) == 0 ? low.X : high.X, (corner & 2) == 0 ? low.Y : high.Y, (corner & 4) == 0 ? low.Z : high.Z), place))];
        return (corners.Aggregate(Vector3.Min), corners.Aggregate(Vector3.Max));
    }

    static (Vector3 Low, Vector3 High)? Reach(WorldObject obj, GameWorld world)
    {
        if (!FeedThings.IsModel(obj))
        {
            if (Hollow.Contains(obj.Type)) return null;
            (Vector3 half, Vector3 middle) = obj.Type == WorldObjectType.TriggerCube
                ? (new Vector3(FeedThings.Number(obj.Data, "scaleX", 1f), FeedThings.Number(obj.Data, "scaleY", 1f), FeedThings.Number(obj.Data, "scaleZ", 1f)) / 2f, Vector3.Zero)
                : Sizes.GetValueOrDefault(obj.Type, (new Vector3(CubeReach), Vector3.Zero));
            return (middle - half, middle + half);
        }
        if (obj.PrototypeId is not int id || world.FindPrototype(id)?.Cubes.Bounds() is not var (min, max)) return null;
        return (new Vector3(min.X, min.Y, min.Z) - new Vector3(CubeReach), new Vector3(max.X, max.Y, max.Z) + new Vector3(CubeReach));
    }
}
