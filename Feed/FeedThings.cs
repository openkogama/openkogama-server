using System.Numerics;
using OpenKogama.Content;
using OpenKogama.Game;
using OpenKogama.Kogama;
using OpenKogama.World;

namespace OpenKogama.Feed;

using Pairs = List<(string Key, PackedType Type, object Value)>;

sealed record FeedThing(int Parent, int Model, Vector3 Position, Quaternion Turn, Vector3 Scale, List<(FeedTrait Trait, byte[] Data)> Traits)
{
    public bool SameThing(FeedThing other) => Parent == other.Parent && Model == other.Model;
    public bool SamePlace(FeedThing other) => Position == other.Position && Turn == other.Turn && Scale == other.Scale;
}

static class FeedThings
{
    const WorldObjectType Fire = (WorldObjectType)25;
    const WorldObjectType Smoke = (WorldObjectType)26;
    const WorldObjectType Goal = (WorldObjectType)29;
    const WorldObjectType PathNode = (WorldObjectType)50;
    const WorldObjectType Ghost = (WorldObjectType)53;
    const WorldObjectType Checkpoint = (WorldObjectType)55;
    const WorldObjectType Coin = (WorldObjectType)148;
    const WorldObjectType CoinChest = (WorldObjectType)149;
    const WorldObjectType TeamNames = (WorldObjectType)161;
    const WorldObjectType Fan = (WorldObjectType)170;
    const WorldObjectType WideSound = (WorldObjectType)171;
    const WorldObjectType TimeFlag = (WorldObjectType)180;

    const int PlatformGroup = 12;
    const int Rotator = 13;
    const float PadReach = 1.25f;
    const float PadHeight = 1.75f;
    const float PlateReach = 0.5f;
    const float DefaultTextSize = 0.2f;
    const float LineHeight = 3f;
    const string AnyPickup = "item";
    const string SoundPrefix = "kgm_amb_";
    const string SoundFile = "file:";

    static readonly float[] Reaches = [14f, 30f, 65f];

    static readonly HashSet<WorldObjectType> Silent =
        [WorldObjectType.GamePassProgressionDataObject, WorldObjectType.GameBoosterDataObject, WorldObjectType.Theme, TeamNames];

    static readonly HashSet<WorldObjectType> Models = [WorldObjectType.CubeModel, WorldObjectType.CubeModelPrototypeTerrain, WorldObjectType.CubeModelTerrainFineGrained];

    static readonly Dictionary<WorldObjectType, string> Kinds = new()
    {
        [WorldObjectType.CubeModelPrototypeTerrain] = "terrain",
        [WorldObjectType.CubeModelTerrainFineGrained] = "rubble",
        [WorldObjectType.TriggerBox] = "trigger",
        [WorldObjectType.Mover] = "mover",
        [WorldObjectType.Path] = "path",
        [WorldObjectType.PathNode] = "path.node",
        [WorldObjectType.SoundEmitter] = "sound",
        [WorldObjectType.Flag] = "flag",
        [WorldObjectType.Battery] = "battery",
        [WorldObjectType.ToggleBox] = "toggle",
        [WorldObjectType.Negate] = "not",
        [WorldObjectType.And] = "and",
        [WorldObjectType.Explosives] = "explosive",
        [Fire] = "fire",
        [Smoke] = "smoke",
        [WorldObjectType.TimeTrigger] = "timer",
        [WorldObjectType.Teleporter] = "teleporter",
        [Goal] = "flag",
        [WorldObjectType.PressurePlate] = "plate",
        [WorldObjectType.Skybox] = "sky",
        [WorldObjectType.ModelToggle] = "hider",
        [WorldObjectType.PulseBox] = "pulse",
        [WorldObjectType.RandomBox] = "random",
        [WorldObjectType.SentryGun] = "sentry",
        [PathNode] = "path.node",
        [Ghost] = "ghost",
        [Checkpoint] = "checkpoint",
        [WorldObjectType.WorldObjectSpawnerVehicle] = "vehicle.spawn",
        [WorldObjectType.RoundCube] = "round",
        [WorldObjectType.AdvancedGhost] = "ghost.hunter",
        [WorldObjectType.KillLimit] = "limit.kills",
        [WorldObjectType.OculusKillLimit] = "limit.ghosts",
        [WorldObjectType.CountingCube] = "counter",
        [WorldObjectType.VehicleEnergy] = "fuel",
        [WorldObjectType.WorldObjectSpawnerVehicleEnergy] = "fuel.spawn",
        [WorldObjectType.AvatarSpawnRoleCreator] = "class",
        [WorldObjectType.ModelTransparency] = "fader",
        [WorldObjectType.CameraSettings] = "camera",
        [WorldObjectType.GravityCube] = "gravity",
        [WorldObjectType.GodzillaTrigger] = "giant",
        [WorldObjectType.Door] = "door",
        [WorldObjectType.TriggerCube] = "trigger",
        [WorldObjectType.CollectTheItemDropOff] = "drop",
        [Fan] = "fan",
        [WideSound] = "sound",
        [TimeFlag] = "flag",
    };

    static readonly Dictionary<WorldObjectType, string> Built = new()
    {
        [WorldObjectType.PointLight] = "light",
        [WorldObjectType.TextMsg] = "text",
        [WorldObjectType.WaterPlane] = "water",
        [WorldObjectType.SpawnPoint] = "spawn",
        [WorldObjectType.SpawnPointBlue] = "spawn.blue",
        [WorldObjectType.SpawnPointRed] = "spawn.red",
        [WorldObjectType.SpawnPointGreen] = "spawn.green",
        [WorldObjectType.SpawnPointYellow] = "spawn.yellow",
        [WorldObjectType.ShootableButton] = "button",
        [WorldObjectType.UseLever] = "lever",
    };

    static readonly Dictionary<WorldObjectType, string> Collected = new()
    {
        [WorldObjectType.CollectibleItem] = "collectible",
        [WorldObjectType.GamePoint] = "point",
        [WorldObjectType.GamePointChest] = "point.chest",
        [Coin] = "coin",
        [CoinChest] = "coin.chest",
        [WorldObjectType.CollectTheItemCollectableInstance] = "quest",
        [WorldObjectType.PickupItemHealthPack] = "health",
        [WorldObjectType.PickupItemCenterGun] = "gun",
        [WorldObjectType.PickupMeleeWeapon] = "sword.custom",
        [WorldObjectType.PickupCostume] = "costume",
        [WorldObjectType.PickupCustomGun] = "gun.custom",
        [WorldObjectType.PickupCubeGun] = "gun.cube",
    };

    static readonly Dictionary<int, string> Items = new()
    {
        [(int)AvatarItemType.CenterGun] = "gun",
        [(int)AvatarItemType.ImpulseGun] = "gun.impulse",
        [(int)AvatarItemType.Health] = "health",
        [(int)AvatarItemType.Bazooka] = "launcher",
        [(int)AvatarItemType.RailGun] = "gun.rail",
        [(int)AvatarItemType.Mutant] = "mutant",
        [(int)AvatarItemType.Sword] = "sword",
        [(int)AvatarItemType.Shotgun] = "shotgun",
        [(int)AvatarItemType.Flamethrower] = "flamethrower",
        [(int)AvatarItemType.CubeGun] = "gun.cube",
        [(int)AvatarItemType.SixShooter] = "revolver",
        [(int)AvatarItemType.DoubleSixShooter] = "revolver.double",
        [(int)AvatarItemType.NinjaRun] = "speed",
        [(int)AvatarItemType.CustomGun] = "gun.custom",
        [45] = "star",
        [46] = "star.triple",
        [59] = "costume",
        [60] = "gun.shrink",
        [62] = "gun.grow",
        [63] = "shrink",
        [64] = "grow",
        [65] = "gun.slap",
        [(int)AvatarItemType.HealRay] = "gun.heal",
    };

    static readonly Dictionary<WorldObjectType, string> Vehicles = new()
    {
        [WorldObjectType.HoverCraft] = "car.hover",
        [WorldObjectType.MonoPlane] = "plane",
        [WorldObjectType.JetPack] = "jetpack",
        [WorldObjectType.HamsterWheel] = "wheel",
    };

    const float Whirling = 745f;

    const float WindHalf = 1f;
    const float WindFrom = 0.5f;
    const float WindPush = 7f;
    const float WindThick = 2f;

    static readonly Dictionary<WorldObjectType, (Vector3 Half, Vector3 Middle, bool Round)> Shells = new()
    {
        [WorldObjectType.PressurePlate] = (new(1f, 0.05f, 1f), new(0f, -0.055f, 0f), false),
        [WorldObjectType.SentryGun] = (new(1.5f), default, true),
        [WorldObjectType.CountingCube] = (new(1f, 0.595f, 0.056f), default, false),
        [WorldObjectType.AvatarSpawnRoleCreator] = (new(0.7f, 0.1f, 0.7f), default, false),
        [CoinChest] = (new(0.65f, 0.4f, 0.8f), new(0f, -0.55f, 0f), false),
    };

    static readonly Dictionary<WorldObjectType, byte> Spawns = new()
    {
        [WorldObjectType.SpawnPoint] = 1,
        [WorldObjectType.SpawnPointBlue] = 1,
        [WorldObjectType.SpawnPointRed] = 2,
        [WorldObjectType.SpawnPointGreen] = 3,
        [WorldObjectType.SpawnPointYellow] = 4,
    };

    public static bool Shown(WorldObject obj) => !Silent.Contains(obj.Type);

    public static bool IsPlayer(WorldObject obj) => obj.Type is WorldObjectType.Avatar or WorldObjectType.BuildModeAvatar;

    public static bool IsModel(WorldObject obj) => Models.Contains(obj.Type);

    public static Team? TeamOf(WorldObject spawn) =>
        Spawns.TryGetValue(spawn.Type, out byte team) ? (Team)(team - 1)
        : spawn.Type == WorldObjectType.AvatarSpawnRoleCreator && Value(spawn.Data, "team") is int side && Enum.IsDefined((Team)side) ? (Team)side : null;

    public static bool IsStand(WorldObject obj) => obj.Type == WorldObjectType.WorldObjectSpawnerVehicle;

    public static bool IsCoin(WorldObject obj) => obj.Type is Coin or CoinChest;

    public static bool TakenOnce(WorldObject obj) => IsCoin(obj) || obj.Type is WorldObjectType.GamePoint or WorldObjectType.GamePointChest;

    public static IEnumerable<WorldObjectType> SpawnTypes => Spawns.Keys;

    public static FeedThing Of(WorldObject obj, GameWorld world, bool off, bool hidden, bool ready, int seated, int level, Foe? foe, bool build)
    {
        int model = IsModel(obj) && obj.PrototypeId is int prototype ? prototype : 0;
        (Vector3 position, Quaternion turn, Vector3 scale) = Placed(obj, world);
        return new FeedThing(world.Find(obj.ParentId) is null ? 0 : obj.ParentId, model, position, turn, scale, Traits(obj, world, off, hidden, ready, seated, level, foe, build));
    }

    public static (Vector3 Position, Quaternion Turn, Vector3 Scale) Placed(WorldObject obj, GameWorld world)
    {
        Vector3 scale = IsModel(obj) && obj.PrototypeId is int id && world.FindPrototype(id) is { } prototype ? new Vector3(prototype.Scale) : ToVector(obj.Scale);
        if (world.Find(obj.ParentId) is { Type: WorldObjectType.Blueprint } parent && FeedBodies.PartOf(parent, obj.Id) is int bone)
            return FeedBodies.Standing(bone, scale);
        if (FeedMovers.Start(obj, world) is (Vector3 start, Quaternion facing)) return (start, facing, scale);
        var turn = new Quaternion(obj.Rotation[0], obj.Rotation[1], obj.Rotation[2], obj.Rotation[3]);
        turn = turn.LengthSquared() > 0f ? Quaternion.Normalize(turn) : Quaternion.Identity;
        return (ToVector(obj.Position) + Raised(obj, world), obj.Type == Fan ? Tipped(turn, Number(obj.Data, "windPitch", 0f)) : turn, scale);
    }

    public static Vector3 Raised(WorldObject obj, GameWorld world) =>
        IsModel(obj) && world.Find(obj.ParentId) is { } holder && Vehicles.ContainsKey(holder.Type) ? new Vector3(0f, FeedDrive.Of(holder).Hull, 0f) : default;

    public static Quaternion Untipped(WorldObjectType type, Quaternion turn)
    {
        if (type != Fan) return turn;
        Vector3 right = Vector3.Transform(Vector3.UnitX, turn), up = Vector3.Transform(Vector3.UnitY, turn), back = Vector3.Transform(-Vector3.UnitZ, turn);
        bool upright = MathF.Abs(up.Y) < 0.999f;
        float yaw = upright ? MathF.Atan2(up.X, up.Z) : MathF.Atan2(-right.Z, right.X), roll = upright ? MathF.Atan2(right.Y, back.Y) : 0f;
        return Quaternion.CreateFromYawPitchRoll(yaw, 0f, roll);
    }

    static Quaternion Tipped(Quaternion turn, float pitch)
    {
        Vector3 right = Vector3.Transform(Vector3.UnitX, turn), up = Vector3.Transform(Vector3.UnitY, turn), front = Vector3.Transform(Vector3.UnitZ, turn);
        bool upright = MathF.Abs(front.Y) < 0.999f;
        float yaw = upright ? MathF.Atan2(front.X, front.Z) : MathF.Atan2(-right.Z, right.X), roll = upright ? MathF.Atan2(right.Y, up.Y) : 0f;
        const float quarter = MathF.PI / 2f;
        return Quaternion.CreateFromYawPitchRoll(yaw, pitch * MathF.PI / 180f - quarter, roll) * Quaternion.CreateFromAxisAngle(Vector3.UnitX, quarter);
    }

    static List<(FeedTrait, byte[])> Traits(WorldObject obj, GameWorld world, bool off, bool hidden, bool ready, int seated, int level, Foe? foe, bool build)
    {
        var traits = new List<(FeedTrait, byte[])>();
        void Add(FeedTrait trait, Action<FeedWriter>? write = null)
        {
            using var writer = new FeedWriter();
            write?.Invoke(writer);
            traits.Add((trait, writer.ToArray()));
        }
        void Zone(FeedZone zone, Vector3 half) => Add(FeedTrait.Zone, writer =>
        {
            writer.Size(half);
            writer.Write((byte)zone);
        });

        bool part = foe is not null && foe.Id != obj.Id, tower = obj.Type == WorldObjectType.SentryGun;
        if (foe is { Mood: FoeMood.Down } && !tower) hidden = true;
        if (hidden || part) Add(FeedTrait.Ghost);
        if (hidden) Add(FeedTrait.Hidden);
        if (foe is not null && !part)
            Add(FeedTrait.Foe, writer =>
            {
                writer.Write((byte)foe.Mood);
                writer.Write((byte)MathF.Ceiling(Math.Clamp(foe.Health, 0f, 1f) * byte.MaxValue));
                writer.Write((byte)(foe.Team is Team team ? (int)team + 1 : 0));
            });
        else if (part) Add(FeedTrait.Spin, writer => writer.Size(new Vector3(0f, -Whirl(foe!.Mood), 0f)));
        if (!build && FeedMovers.Slide(obj, world) is { } slide) Add(FeedTrait.Slide, writer => FeedMovers.Write(writer, slide));
        if (!build && FeedMovers.Spin(obj, world) is Vector3 spin) Add(FeedTrait.Spin, writer => writer.Size(new Vector3(-spin.X, -spin.Y, spin.Z)));
        if (Spawns.TryGetValue(obj.Type, out byte team)) Add(FeedTrait.Spawn, writer => writer.Write(team));
        if (Vehicles.TryGetValue(obj.Type, out string? vehicle))
            Add(FeedTrait.Vehicle, writer =>
            {
                writer.Text(vehicle);
                FeedDrive.Of(obj).Write(writer);
            });
        if (seated > 0) Add(FeedTrait.Seat, writer => writer.Write(seated));
        if (PickupOf(obj) is string pickup)
            Add(FeedTrait.Pickup, writer =>
            {
                writer.Text(pickup);
                writer.Write(ready);
            });
        int price = (int)PriceOf(obj);
        int needed = (int)MathF.Max(Number(obj.Data, "levelAmount", 0f) is float asked && asked > level ? asked : 0f, Number(obj.Data, "RequiredRank", 0f));
        int side = obj.Data.Find(pair => pair.Key == "team").Value is int owner && Enum.IsDefined((Team)owner) ? owner + 1 : 0;
        if (price > 0 || needed > 0 || side > 0 && foe is null && !Spawns.ContainsKey(obj.Type))
            Add(FeedTrait.Barred, writer =>
            {
                writer.Write((byte)side);
                writer.Write((ushort)Math.Min(price, ushort.MaxValue));
                writer.Write((ushort)Math.Min(needed, ushort.MaxValue));
            });
        if (Shells.TryGetValue(obj.Type, out (Vector3 Half, Vector3 Middle, bool Round) shell))
            Add(FeedTrait.Shell, writer =>
            {
                writer.Size(shell.Half);
                writer.Size(shell.Middle);
                writer.Write(shell.Round);
            });
        if ((build ? BuiltKind(obj) : Value(obj.Data, "hide") is true ? null : Kinds.GetValueOrDefault(obj.Type)) is string kind) Add(FeedTrait.Kind, writer => writer.Text(kind));
        if (build && FeedParts.PortsOf(obj) is { Ports: not FeedPort.None } ports)
            Add(FeedTrait.Ports, writer =>
            {
                writer.Write((byte)ports.Ports);
                writer.Point(ports.In);
                writer.Point(ports.Out);
            });
        if (build && FeedParts.IsPart(obj, world)) Add(FeedTrait.Part);

        switch (obj.Type)
        {
            case WorldObjectType.PointLight when !off:
                Add(FeedTrait.Light, writer =>
                {
                    writer.Color(Rgb(Value(obj.Data, "color")) ?? 0xFFFFFF);
                    writer.Write(Number(obj.Data, "range", 10f));
                    writer.Write(Number(obj.Data, "intensity", 1f));
                });
                break;

            case WorldObjectType.SoundEmitter or WideSound when !off && Value(obj.Data, "mute") is not true && SoundOf(obj) is string sound:
                Add(FeedTrait.Sound, writer =>
                {
                    writer.Text(sound);
                    writer.Write(obj.Type == WideSound ? 0f : Reaches[Math.Clamp((int)Number(obj.Data, "range", 1f), 0, Reaches.Length - 1)]);
                    writer.Write(Number(obj.Data, "volume", 1f));
                    writer.Write(Number(obj.Data, "pitch", 1f));
                    writer.Write(Value(obj.Data, "loop") is not false);
                });
                break;

            case WorldObjectType.TextMsg when !off && Value(obj.Data, "text") is string { Length: > 0 } text && Number(obj.Data, "textSize", DefaultTextSize) is > 0f and float size:
                Add(FeedTrait.Text, writer =>
                {
                    writer.Text(FeedTexts.Sizes(obj, AntiCheat.TextObject(text), size));
                    writer.Color(Rgb(Value(obj.Data, "textColor")) ?? 0xFFFFFF);
                    writer.Write(size * LineHeight);
                });
                Add(FeedTrait.Looks, writer => FeedTexts.Looks(writer, obj, text));
                break;

            case WorldObjectType.WaterPlane:
                Add(FeedTrait.Water, writer =>
                {
                    writer.Write(0f);
                    writer.Write(0f);
                    writer.Color(Rgb(Value(obj.Data, "waterColor")) ?? 0x1A3380);
                    writer.Write(Value(obj.Data, "lethal") is true);
                });
                break;

            case Fire:
                Add(FeedTrait.Fire, writer =>
                {
                    writer.Color(Rgb(Value(obj.Data, "C")) ?? 0xFFC882);
                    writer.Write(off ? 0f : Number(obj.Data, "I", 5f));
                });
                break;

            case Smoke:
                Add(FeedTrait.Smoke, writer =>
                {
                    float[] color = Value(obj.Data, "color") is float[] { Length: >= 4 } kept ? kept : [0.5f, 0.5f, 0.5f, 0.25f];
                    writer.Color(Rgb(color) ?? 0x808080);
                    writer.Write(off ? 0f : color[3]);
                    writer.Write(Number(obj.Data, "length", 6f));
                    writer.Write(Number(obj.Data, "wind", 0f));
                });
                break;

            case Fan when !off && Number(obj.Data, "windSize", 10f) is > 0f and float size:
                Add(FeedTrait.Wind, writer =>
                {
                    foreach (float number in (float[])[WindHalf, WindFrom, WindFrom + size, WindPush * size, MathF.Sqrt(20f * size), WindThick]) writer.Write(number);
                });
                break;

            case WorldObjectType.PressurePlate:
                Zone(FeedZone.Touch, new Vector3(PlateReach));
                break;

            case WorldObjectType.TriggerBox:
                Zone(FeedZone.Touch, new Vector3(0.5f));
                break;

            case WorldObjectType.TriggerCube:
                Zone(FeedZone.Touch, new Vector3(Number(obj.Data, "scaleX", 1f), Number(obj.Data, "scaleY", 1f), Number(obj.Data, "scaleZ", 1f)) / 2f);
                break;

            case WorldObjectType.Teleporter or WorldObjectType.CollectTheItemDropOff or WorldObjectType.GodzillaTrigger:
                Zone(FeedZone.Touch, new Vector3(PadReach, PadHeight, PadReach));
                break;

            case WorldObjectType.Flag or TimeFlag or Goal:
                Zone(FeedZone.Finish, new Vector3(PadReach, PadHeight, PadReach));
                break;

            case Checkpoint:
                Zone(FeedZone.Checkpoint, new Vector3(PadReach, PadHeight, PadReach));
                break;

            case WorldObjectType.ShootableButton:
                Add(FeedTrait.Use, writer => writer.Text("button"));
                break;

            case WorldObjectType.UseLever:
                Add(FeedTrait.Use, writer => writer.Text("lever"));
                break;

            case WorldObjectType.WorldObjectSpawnerVehicle when ready:
                Add(FeedTrait.Use, writer => writer.Text("vehicle"));
                break;

            case WorldObjectType.Door when Doors.Usable(obj):
                Add(FeedTrait.Use, writer => writer.Text("door"));
                break;

            case WorldObjectType.AvatarSpawnRoleCreator when build:
                Add(FeedTrait.Use, writer => writer.Text("class"));
                break;
        }
        return traits;
    }

    static float Whirl(FoeMood mood) => Whirling * mood switch { FoeMood.Angry => 1f, FoeMood.Alert => 0.7f, _ => 0.3f };

    static string? SoundOf(WorldObject obj)
    {
        if (Value(obj.Data, "url") is not string { Length: > 0 } url) return null;
        if (CustomContent.Sounds.All.FirstOrDefault(sound => sound.Url == url) is not { } custom) return SoundName(url);
        return custom.Format != CustomSound.Prebuilt && ClientScripts.AddFile(custom.Data) is string id ? SoundFile + id : null;
    }

    public static string SoundName(string url) => FeedSounds.Key(Path.GetFileNameWithoutExtension(url).ToLowerInvariant().Replace(SoundPrefix, "").Replace('_', '.'));

    static string? BuiltKind(WorldObject obj) =>
        obj.Type == WorldObjectType.Blueprint ? FeedMovers.KindOf(obj) switch { PlatformGroup => "platform", Rotator => "rotator", _ => null }
        : Built.GetValueOrDefault(obj.Type) ?? Kinds.GetValueOrDefault(obj.Type);

    public static float PriceOf(WorldObject obj) => IsCoin(obj) ? 0f : MathF.Max(Number(obj.Data, "gameCoinAmount", 0f), Number(obj.Data, "starAmount", 0f));

    public static string? PickupOf(WorldObject obj) =>
        Collected.TryGetValue(obj.Type, out string? collected) ? collected
        : obj.Type != WorldObjectType.PickupItemSpawner ? null
        : Value(obj.Data, "itemType") is int item && Items.TryGetValue(item, out string? key) ? key : AnyPickup;

    public static string HeldKey(int item) => FeedArm.Of(item) is null ? "" : Items.GetValueOrDefault(item, AnyPickup);

    public static object? Value(Pairs data, string key) => data.Find(pair => pair.Key == key).Value;

    public static float Number(Pairs data, string key, float fallback) => Value(data, key) switch
    {
        float value => value,
        int value => value,
        byte value => value,
        _ => fallback,
    };

    public static uint? Rgb(object? color) =>
        color is float[] { Length: >= 3 } channels ? (uint)(Channel(channels[0]) << 16 | Channel(channels[1]) << 8 | Channel(channels[2])) : null;

    static int Channel(float value) => (int)MathF.Round(Math.Clamp(value, 0f, 1f) * byte.MaxValue);

    public static Vector3 ToVector(float[] value) => new(value[0], value[1], value[2]);
}
