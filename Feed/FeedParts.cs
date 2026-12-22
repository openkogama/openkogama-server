using System.Numerics;
using OpenKogama.Game;
using OpenKogama.World;

namespace OpenKogama.Feed;

[Flags]
enum FeedPort : byte
{
    None = 0,
    In = 1,
    Out = 2,
    Model = 4,
}

static class FeedParts
{
    const WorldObjectType Fire = (WorldObjectType)25;
    const WorldObjectType Smoke = (WorldObjectType)26;
    const WorldObjectType Goal = (WorldObjectType)29;
    const WorldObjectType PathNode = (WorldObjectType)50;
    const WorldObjectType Fan = (WorldObjectType)170;
    const WorldObjectType WideSound = (WorldObjectType)171;

    static readonly HashSet<WorldObjectType> Wholes =
    [
        WorldObjectType.Blueprint, WorldObjectType.BlueprintDoor, WorldObjectType.BlueprintMeleeWeapon, WorldObjectType.BlueprintCostume, WorldObjectType.BlueprintCustomGun,
        WorldObjectType.WorldObjectSpawnerVehicle, WorldObjectType.WorldObjectSpawnerVehicleEnergy, WorldObjectType.VehicleEnergy,
        WorldObjectType.HoverCraft, WorldObjectType.MonoPlane, WorldObjectType.JetPack, WorldObjectType.HamsterWheel,
        WorldObjectType.AdvancedGhost, WorldObjectType.AvatarSpawnRoleCreator,
        WorldObjectType.CollectTheItemCollectable, WorldObjectType.CollectTheItemCollectableInstance, WorldObjectType.CollectTheItemDropOff,
    ];

    static readonly HashSet<WorldObjectType> Halves =
        [WorldObjectType.Teleporter, PathNode, WorldObjectType.CollectTheItemCollectable, WorldObjectType.CollectTheItemDropOff];

    static readonly HashSet<WorldObjectType> Single =
    [
        WorldObjectType.CameraSettings, WorldObjectType.GravityCube, WorldObjectType.KillLimit, WorldObjectType.OculusKillLimit,
        WorldObjectType.RoundCube, WorldObjectType.WaterPlane, WideSound,
    ];

    static readonly HashSet<WorldObjectType> Fixed =
        [WorldObjectType.CubeModelPrototypeTerrain, WorldObjectType.CubeModelTerrainFineGrained, WorldObjectType.Avatar, WorldObjectType.BuildModeAvatar];

    static readonly Vector3 Left = -Vector3.UnitX;
    static readonly Vector3 Right = Vector3.UnitX;

    static readonly Dictionary<WorldObjectType, (FeedPort Ports, Vector3 In, Vector3 Out)> Ports = new()
    {
        [WorldObjectType.Negate] = (FeedPort.In | FeedPort.Out, Left, Right),
        [WorldObjectType.And] = (FeedPort.In | FeedPort.Out, Left, Right),
        [WorldObjectType.PulseBox] = (FeedPort.In | FeedPort.Out, Left, Right),
        [WorldObjectType.RandomBox] = (FeedPort.In | FeedPort.Out, Left, Right),
        [WorldObjectType.TimeTrigger] = (FeedPort.In | FeedPort.Out, Left, Right),
        [WorldObjectType.ToggleBox] = (FeedPort.In | FeedPort.Out, Left, Right),
        [WorldObjectType.CountingCube] = (FeedPort.In | FeedPort.Out, new(-1.5f, 0f, 0f), new(1.5f, 0f, 0f)),
        [WorldObjectType.Battery] = (FeedPort.Out, default, Right),
        [WorldObjectType.TriggerBox] = (FeedPort.Out, default, new(2f, 0f, 0f)),
        [WorldObjectType.TriggerCube] = (FeedPort.Out, default, new(2f, 0f, 0f)),
        [WorldObjectType.PressurePlate] = (FeedPort.Out, default, new(2f, 0.25f, 0f)),
        [WorldObjectType.ShootableButton] = (FeedPort.Out, default, new(1.6f, 0f, 0f)),
        [WorldObjectType.UseLever] = (FeedPort.Out, default, new(1.2f, 0f, 0f)),
        [WorldObjectType.CollectTheItemDropOff] = (FeedPort.Out, default, new(3.5f, 0f, 0f)),
        [WorldObjectType.ModelToggle] = (FeedPort.In | FeedPort.Model, Left, -Vector3.UnitZ),
        [WorldObjectType.ModelTransparency] = (FeedPort.In | FeedPort.Model, Left, -Vector3.UnitZ),
        [WorldObjectType.Skybox] = (FeedPort.In, Left, default),
        [WorldObjectType.TextMsg] = (FeedPort.In, Left, default),
        [WorldObjectType.SoundEmitter] = (FeedPort.In, Left, default),
        [WorldObjectType.PointLight] = (FeedPort.In, Left, default),
        [WorldObjectType.Explosives] = (FeedPort.In, Left, default),
        [WorldObjectType.SentryGun] = (FeedPort.In, new(-2f, 0f, 0f), default),
        [WorldObjectType.Door] = (FeedPort.In, new(-2.5f, 0f, 0f), default),
        [Goal] = (FeedPort.In, Left, default),
        [Fire] = (FeedPort.In, Left, default),
        [Smoke] = (FeedPort.In, Left, default),
        [Fan] = (FeedPort.In, new(-1.55f, 0f, 0f), default),
    };

    public static bool IsSingle(WorldObjectType type) => Single.Contains(type);

    public static bool IsFixed(WorldObject obj) => Fixed.Contains(obj.Type) || obj.ParentId == -1;

    public static bool IsPart(WorldObject obj, GameWorld world) =>
        !Halves.Contains(obj.Type) && world.Find(obj.ParentId) is { } parent && Wholes.Contains(parent.Type);

    public static WorldObject Top(WorldObject obj, GameWorld world)
    {
        while (IsPart(obj, world) && world.Find(obj.ParentId) is { } parent) obj = parent;
        return obj;
    }

    public static WorldObject Whole(WorldObject obj, GameWorld world)
    {
        WorldObject top = Top(obj, world);
        return Halves.Contains(top.Type) && world.Find(top.ParentId) is { Type: WorldObjectType.Blueprint or WorldObjectType.CollectTheItem } pair ? Top(pair, world) : top;
    }

    public static List<WorldObject> Of(WorldObject top, GameWorld world)
    {
        List<WorldObject> parts = [top];
        var ids = new HashSet<int> { top.Id };
        foreach (WorldObject obj in world.Subtree(top.Id))
            if (ids.Contains(obj.ParentId) && IsPart(obj, world) && ids.Add(obj.Id)) parts.Add(obj);
        return parts;
    }

    public static (FeedPort Ports, Vector3 In, Vector3 Out) PortsOf(WorldObject obj) =>
        !Ports.TryGetValue(obj.Type, out (FeedPort Ports, Vector3 In, Vector3 Out) ports) ? default
        : obj.Type == WorldObjectType.TriggerCube ? ports with { Out = new(1f + FeedThings.Number(obj.Data, "scaleX", 1f) / 2f, 0f, 0f) }
        : ports;

    public static WorldObject? WithPort(WorldObject obj, FeedPort port, GameWorld world) =>
        Of(obj, world).Find(part => (PortsOf(part).Ports & port) != 0);

    public static Vector3 Middle(WorldObject root, GameWorld world)
    {
        List<WorldObject> halves = [.. world.Subtree(root.Id).Where(obj => obj.ParentId == root.Id && Halves.Contains(obj.Type))];
        if (halves.Count == 0) return Vector3.Zero;
        if (FeedMovers.First(root, world) is { } first) return FeedThings.ToVector(first.Position);
        return halves.Aggregate(Vector3.Zero, (sum, half) => sum + FeedThings.ToVector(half.Position)) / halves.Count;
    }
}
