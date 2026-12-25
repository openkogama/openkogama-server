using System.Globalization;
using System.Numerics;
using OpenKogama.Content;
using OpenKogama.Game;
using OpenKogama.World;

namespace OpenKogama.Feed;

using Pairs = List<(string Key, PackedType Type, object Value)>;

enum FeedInput : byte
{
    Switch = 0,
    Number = 1,
    Text = 2,
    Colour = 3,
    Choice = 4,
}

sealed record FeedSetting(string Key, FeedInput Input, string Data)
{
    public string? Under { get; init; }
    public object Fallback { get; init; } = 0f;
    public float Least { get; init; }
    public float Most { get; init; }
    public float Step { get; init; }
    public float Times { get; init; } = 1f;
    public bool Whole { get; init; }
    public float? Absent { get; init; }
    public Func<Player, float>? Limit { get; init; }
    public Func<List<(string Name, object Value)>>? Choices { get; init; }

    public void Write(FeedWriter writer, WorldObject obj, Player me)
    {
        object? value = Now(obj);
        writer.Text(Key);
        writer.Write((byte)Input);
        switch (Input)
        {
            case FeedInput.Switch:
                writer.Write((value ?? Fallback) is true);
                break;

            case FeedInput.Number:
                float now = Number(value);
                writer.Write(now);
                writer.Write(MathF.Min(Least, now));
                writer.Write(MathF.Max(Limit?.Invoke(me) ?? Most, now));
                writer.Write(Step);
                break;

            case FeedInput.Text:
                writer.Text(value as string ?? "");
                writer.Write((ushort)Most);
                break;

            case FeedInput.Colour:
                writer.Color(FeedThings.Rgb(value) ?? FeedThings.Rgb(Fallback) ?? 0xFFFFFF);
                break;

            case FeedInput.Choice:
                List<(string Name, object Value)> choices = Choices!();
                writer.Text(choices.Find(choice => choice.Value.Equals(value)).Name ?? (value is string other ? FeedThings.SoundName(other) : Fallback as string) ?? "");
                writer.Write((byte)Math.Min(choices.Count, byte.MaxValue));
                foreach ((string name, _) in choices.Take(byte.MaxValue)) writer.Text(name);
                break;
        }
    }

    public Dictionary<object, object?>? Read(FeedReader reader, WorldObject obj, Player me, out bool removes)
    {
        removes = false;
        object? value = Now(obj);
        object? next = null;
        switch (Input)
        {
            case FeedInput.Switch:
                next = reader.Byte() != 0;
                break;

            case FeedInput.Number:
                float asked = Math.Clamp(reader.Single(), Least, Limit?.Invoke(me) ?? Most);
                removes = asked == Absent;
                next = removes ? value : Kept(value, asked);
                break;

            case FeedInput.Text:
                string text = reader.Text();
                next = text.Length > (int)Most ? text[..(int)Most] : text;
                break;

            case FeedInput.Colour:
                float[] color = [.. Enumerable.Range(0, 3).Select(_ => reader.Byte() / (float)byte.MaxValue)];
                next = value is float[] { Length: 4 } or null && Fallback is float[] { Length: 4 } ? [.. color, (value as float[] ?? (float[])Fallback)[3]] : color;
                break;

            case FeedInput.Choice:
                string name = reader.Text();
                next = Choices!().Find(choice => choice.Name == name).Value;
                break;
        }
        if (next is null) return null;
        var table = new Dictionary<object, object?> { [Data] = next };
        return Under is null ? table : new() { [Under] = table };
    }

    public object? Now(WorldObject obj) => FeedThings.Value(Holder(obj), Data);

    Pairs Holder(WorldObject obj) => Under is null ? obj.Data : FeedThings.Value(obj.Data, Under) as Pairs ?? [];

    float Number(object? value) => value switch
    {
        float number => number,
        int number => number * Times,
        float[] { Length: 4 } color => color[3],
        string text => FeedMovers.Vector(text).Length(),
        null when Absent is float absent => absent,
        _ => Number(Fallback),
    };

    object Kept(object? value, float asked) => (value ?? Fallback) switch
    {
        float[] { Length: 4 } color => new[] { color[0], color[1], color[2], asked },
        string text => FeedMovers.Text((FeedMovers.Vector(text) is var way && way != Vector3.Zero ? Vector3.Normalize(way) : Vector3.UnitZ) * asked),
        int => (int)MathF.Round(asked / Times),
        float when !Whole => asked,
        _ => Whole ? (int)MathF.Round(asked / Times) : asked,
    };
}

static class FeedSettings
{
    const WorldObjectType Fire = (WorldObjectType)25;
    const WorldObjectType Smoke = (WorldObjectType)26;
    const WorldObjectType Checkpoint = (WorldObjectType)55;
    const WorldObjectType Coin = (WorldObjectType)148;
    const WorldObjectType CoinChest = (WorldObjectType)149;
    const WorldObjectType Fan = (WorldObjectType)170;
    const WorldObjectType WideSound = (WorldObjectType)171;
    const WorldObjectType TimeFlag = (WorldObjectType)180;
    const string Blueprint = "BlueprintData";
    const int Platform = 11;
    const int Rotator = 13;
    const int AmbientSound = 1;
    const int NoTeam = 5;
    const float LongestText = 500f;
    const float Seconds = 0.001f;
    static readonly float[] Grey = [0.5f, 0.5f, 0.5f, 0.25f];

    static readonly FeedSetting Coins = Whole("bar.coins", "gameCoinAmount", 0f, 10000f, 10f);
    static readonly FeedSetting Level = Whole("bar.level", "levelAmount", 0f, 0f) with { Limit = player => player.Level };
    static readonly FeedSetting Rank = Whole("bar.rank", "RequiredRank", 0f, 3f);
    static readonly FeedSetting Side = new("bar.side", FeedInput.Choice, "team")
    {
        Fallback = "any",
        Choices = () => [("any", NoTeam), .. Enum.GetValues<Team>().Select(team => (team.ToString().ToLowerInvariant(), (object)(int)team))],
    };
    static readonly FeedSetting Sound = new("sound", FeedInput.Choice, "url") { Fallback = "", Choices = Sounds };
    static readonly FeedSetting Volume = Number("sound.volume", "volume", 0f, 1f, 0.05f) with { Fallback = 1f };
    static readonly FeedSetting Pitch = Number("sound.pitch", "pitch", 0.5f, 2f, 0.05f) with { Fallback = 1f };
    static readonly FeedSetting Outline = Switch("outline", "showOutline") with { Fallback = true };
    static readonly FeedSetting Again = Whole("respawn", "respawnTime", 0f, 1800f, 30f) with { Absent = 0f };
    static readonly FeedSetting Limit = Whole("limit", "killLimit", 1f, 200f) with { Fallback = 20 };

    static readonly Dictionary<WorldObjectType, FeedSetting[]> Table = new()
    {
        [WorldObjectType.PointLight] =
        [
            Colour("light.colour", "color"),
            Number("light.reach", "range", 1f, 15f, 0.5f) with { Fallback = 10f },
            Number("light.strength", "intensity", 1f, 20f, 0.5f) with { Fallback = 1f },
        ],
        [Fan] = [Number("wind.tilt", "windPitch", 0f, 180f, 1f), Number("wind.size", "windSize", 1f, 20f, 1f) with { Fallback = 10f }],
        [WorldObjectType.Skybox] =
        [
            Colour("sky.colour", "color"),
            Number("sky.sun", "sunAngle", 0f, 360f, 1f) with { Fallback = 80f },
            Number("sky.fog", "fogDensity", 0.005f, 0.05f, 0.001f) with { Fallback = 0.007f },
        ],
        [WorldObjectType.PressurePlate] = [Switch("plate.hidden", "hide"), Coins, Level, Rank, Side],
        [WorldObjectType.Teleporter] = [Coins, Level, Rank, Side],
        [Checkpoint] = [Coins, Level],
        [WorldObjectType.Flag] = [Coins, Side],
        [TimeFlag] = [Coins, Side],
        [WorldObjectType.PulseBox] =
            [Number("pulse.on", "intervalOn", 0.1f, 1000f, 0.1f) with { Fallback = 0.5f }, Number("pulse.off", "intervalOff", 0.1f, 1000f, 0.1f) with { Fallback = 0.5f }],
        [WorldObjectType.TimeTrigger] = [Number("timer.wait", "time", 0f, 1000f, 0.1f), Number("timer.hold", "duration", 0.1f, 1000f, 0.1f) with { Fallback = 0.1f }],
        [WorldObjectType.ToggleBox] = [Switch("once", "once")],
        [WorldObjectType.CountingCube] = [Whole("counter.from", "startingValue", 1f, 99f) with { Fallback = 5 }, Switch("counter.again", "reset")],
        [WorldObjectType.ModelToggle] = [Outline],
        [WorldObjectType.ModelTransparency] = [Number("fader.solid", "alpha", 0f, 1f, 0.05f) with { Fallback = 0.9f }, Outline],
        [WorldObjectType.UseLever] = [Switch("lever.on", "beginActivated"), Coins, Level, Rank],
        [WorldObjectType.ShootableButton] = [Number("button.hold", "duration", 0.5f, 30f, 0.5f) with { Fallback = 15f }],
        [WorldObjectType.TriggerCube] =
        [
            Number("zone.x", "scaleX", 0.5f, 20f, 0.5f) with { Fallback = 1f },
            Number("zone.y", "scaleY", 0.5f, 20f, 0.5f) with { Fallback = 1f },
            Number("zone.z", "scaleZ", 0.5f, 20f, 0.5f) with { Fallback = 1f },
            Side,
        ],
        [WorldObjectType.CameraSettings] = [Number("camera.back", "distanceToAvatar", 3f, 10f, 0.5f) with { Fallback = 10f }],
        [WorldObjectType.GravityCube] = [Number("gravity", "gravity", 1f, 100f, 1f) with { Fallback = 30f }],
        [WorldObjectType.WaterPlane] = [Colour("water.colour", "waterColor"), Switch("water.deadly", "lethal")],
        [WorldObjectType.RoundCube] = [Whole("round.seconds", "interval", 30f, 3600f, 30f) with { Fallback = 60 }],
        [WorldObjectType.KillLimit] = [Limit],
        [WorldObjectType.OculusKillLimit] = [Limit],
        [WorldObjectType.PickupItemSpawner] = [Coins, Level, Rank],
        [WorldObjectType.PickupCubeGun] = [new("gun.material", FeedInput.Choice, "material") { Under = "itemData", Fallback = "", Choices = () => FeedMaterials.Choices }, Coins, Level, Rank],
        [WorldObjectType.PickupMeleeWeapon] = [Coins, Level, Rank],
        [WorldObjectType.PickupCostume] = [Coins, Level, Rank],
        [WorldObjectType.PickupCustomGun] = [Coins, Level, Rank],
        [WorldObjectType.GodzillaTrigger] = [Whole("giant.size", "size", 0f, Colossus.Biggest) with { Fallback = 1 }],
        [WorldObjectType.WorldObjectSpawnerVehicle] = [Whole("vehicle.again", "RespawnInterval", 1f, 600f, 1f) with { Times = Seconds, Fallback = 10000 }, Coins, Level, Rank],
        [WorldObjectType.WorldObjectSpawnerVehicleEnergy] = [Whole("vehicle.again", "RespawnInterval", 1f, 600f, 1f) with { Under = Blueprint, Times = Seconds, Fallback = 15000 }],
        [Fire] = [Colour("fire.colour", "C") with { Fallback = new[] { 1f, 0.784f, 0.51f } }, Number("fire.size", "I", 1f, 20f, 0.5f) with { Fallback = 5f }],
        [Smoke] =
        [
            Colour("smoke.colour", "color") with { Fallback = Grey },
            Number("smoke.thick", "color", 0.1f, 1f, 0.05f) with { Fallback = Grey },
            Number("smoke.length", "length", 1f, 12f, 0.5f) with { Fallback = 6f },
            Number("smoke.wind", "wind", 0f, 0.6f, 0.05f),
        ],
        [WorldObjectType.SoundEmitter] =
        [
            Sound,
            new("sound.reach", FeedInput.Choice, "range") { Fallback = "middle", Choices = () => [("near", 0), ("middle", 1), ("far", 2)] },
            Volume,
            Pitch,
            Switch("sound.loops", "loop") with { Fallback = true },
        ],
        [WideSound] = [Sound, Volume, Pitch],
        [WorldObjectType.TextMsg] =
        [
            new("text", FeedInput.Text, "text") { Most = LongestText },
            Number("text.size", "textSize", 0.1f, 0.4f, 0.1f) with { Fallback = 0.2f },
            Colour("text.colour", "textColor") with { Fallback = new[] { 1f, 1f, 1f, 1f } },
        ],
        [WorldObjectType.AdvancedGhost] =
        [
            Number("ghost.reach", "Radius", 5f, 40f, 0.5f) with { Fallback = 10f },
            Number("ghost.speed", "Speed", 10f, 50f, 0.5f) with { Fallback = 10f },
            Whole("ghost.lives", "Lives", 1f, 100f) with { Absent = 100f },
            Side,
        ],
        [Coin] = [Level],
        [CoinChest] = [Whole("chest.coins", "gameCoinAmount", 250f, 5000f, 50f) with { Fallback = 1000 }, Level],
        [WorldObjectType.GamePoint] = [Again],
        [WorldObjectType.GamePointChest] = [Whole("chest.points", "gamePointAmount", 2f, 100f) with { Fallback = 30 }, Again],
        [WorldObjectType.AvatarSpawnRoleCreator] = [Side, Rank],
        [WorldObjectType.CollectTheItemDropOff] = [Switch("once", "doOnce") with { Under = Blueprint }],
        [WorldObjectType.CollectTheItemCollectableInstance] = [Switch("quest.marked", "hasIndicator") with { Under = Blueprint }],
        [WorldObjectType.Door] =
        [
            Switch("door.open", "BeginOpen"),
            Switch("door.players", "PlayersCanOpen"),
            Switch("door.reversed", "ReverseOpenDirection"),
            Number("door.to", "OpenAt", -180f, 180f, 5f) with { Fallback = 90f },
            Number("door.from", "CloseAt", -180f, 180f, 5f),
            Number("door.seconds", "ToggleTime", 0f, 10f, 0.1f) with { Fallback = 0.5f },
        ],
    };

    static readonly Dictionary<int, FeedSetting[]> Movers = new()
    {
        [Platform] = [Number("move.speed", "Velocity", 0.3f, 3f, 0.1f) with { Under = Blueprint, Fallback = "0 0 3" }],
        [Rotator] = [Number("turn.speed", "AngularSpeed", 0f, 5f, 0.1f) with { Under = Blueprint }],
    };

    static readonly FeedSetting[] Slides =
        [.. Table[WorldObjectType.Door].Select(setting => setting.Data is "OpenAt" or "CloseAt" ? setting with { Least = -20f, Most = 20f, Step = 0.25f } : setting)];

    public static List<(WorldObject Part, FeedSetting Setting)> Of(WorldObject thing, GameWorld world) =>
        [.. FeedParts.Of(FeedParts.Top(thing, world), world).SelectMany(part => For(part).Select(setting => (Part: part, Setting: setting))).DistinctBy(entry => entry.Setting.Key)];

    static FeedSetting[] For(WorldObject obj) =>
        obj.Type == WorldObjectType.Blueprint ? Movers.GetValueOrDefault(FeedMovers.KindOf(obj), [])
        : obj.Type == WorldObjectType.Door && Doors.Slides(obj) ? Slides
        : Table.GetValueOrDefault(obj.Type, []);

    static FeedSetting Switch(string key, string data) => new(key, FeedInput.Switch, data) { Fallback = false };

    static FeedSetting Number(string key, string data, float least, float most, float step) => new(key, FeedInput.Number, data) { Least = least, Most = most, Step = step };

    static FeedSetting Whole(string key, string data, float least, float most, float step = 1f) => Number(key, data, least, most, step) with { Whole = true, Fallback = 0 };

    static FeedSetting Colour(string key, string data) => new(key, FeedInput.Colour, data) { Fallback = new[] { 1f, 1f, 1f } };

    static List<(string Name, object Value)> Sounds() =>
    [
        .. StreamingAssets.For("2015").Assets.Where(asset => asset.Type == AmbientSound).Select(asset => (Name: FeedThings.SoundName(asset.Path), (object)asset.Path)).Where(sound => sound.Name.Length > 0),
        .. CustomContent.Sounds.All.Where(sound => sound.Format != CustomSound.Prebuilt).Select(sound => (sound.Name, (object)sound.Url)),
    ];
}
