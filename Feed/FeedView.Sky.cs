using OpenKogama.Game;
using OpenKogama.Mods.Patches;
using OpenKogama.World;

namespace OpenKogama.Feed;

sealed partial class FeedView
{
    const uint DefaultSky = 0x5FB4FE;
    const float DefaultSun = 80f;
    const float HazeStarts = 0.44f;
    const float HazeEnds = 3.46f;
    const float NearestHaze = 24f;
    const float LeastHaze = 60f;
    const float UsualIntensity = 0.618f;
    const float UsualContrast = 0.5f;
    const float TintShare = 0.6f;
    const float PalerShare = 0.4f;
    static readonly float[] UsualTint = [1f, 0.74f, 0.46f];

    enum SkyKind : byte { Plain, Still, Passing, Own, None }

    byte[]? _sky;
    (int Version, int[] Ids, HashSet<int> Joined) _skies = (-1, [], []);

    public void Sky()
    {
        FeedMood? own = FeedMood.Kept(session.Mood);
        FeedMood? kept = own is null || Lit() ? null : own;
        byte[] sky = kept is not null ? Written(SkyKind.Own, kept, "") : own is null && session.Theme.Settings is { } settings ? Themed(settings) : Plain(own);
        if (_sky is not null && _sky.AsSpan().SequenceEqual(sky)) return;
        _sky = sky;
        send(kept is { Day: > 0f } && session.Play ? Written(SkyKind.Own, kept.After(Environment.TickCount64 - session.Since), "") : sky);
    }

    public void Believe(FeedMood? mood) => _sky = mood is null ? null : Written(SkyKind.Own, mood, "");

    public void SkyAgain()
    {
        _sky = null;
        Sky();
    }

    WorldObject[] Skies()
    {
        int version = session.World.LogicVersion;
        if (_skies.Version != version)
        {
            int[] ids = [.. session.World.FindAll(WorldObjectType.Skybox).Select(sky => sky.Id)];
            _skies = (version, ids, ids.Length == 0 ? [] : [.. session.World.LinksOf(false).Select(link => link.To)]);
        }
        return [.. _skies.Ids.Where(id => Building || !_unpowered.Contains(id)).Select(session.World.Find).OfType<WorldObject>()];
    }

    bool Lit() => !Building && Skies().Any(sky => _skies.Joined.Contains(sky.Id));

    byte[] Themed(Dictionary<string, object> settings)
    {
        ThemeEntry? theme = session.Theme.Current;
        ThemeSkybox.Look look = ThemeSkybox.LookOf(settings, session.Theme.Time, theme?.Cycle);
        uint Shown(float[] color) => FeedThings.Rgb(color.Select(channel => channel * look.Exposure).ToArray()) ?? DefaultSky;
        float Value(string key, float usual) => settings.GetValueOrDefault(key) as float? ?? usual;
        float[] tint = settings.GetValueOrDefault("sunTint") as float[] is { Length: >= 3 } told ? told : UsualTint;
        float[] light = [.. UsualTint.Select((usual, channel) => tint[channel] / usual)];
        float brightest = MathF.Max(light.Max(), 0.01f);
        FeedMood day = Hazy(new FeedMood(), look.Fog);
        return Written(settings.GetValueOrDefault(ThemeKeys.DayNightCycle) is true ? SkyKind.Passing : SkyKind.Still, day with
        {
            Top = Shown(look.Top),
            Horizon = Shown(look.Bottom),
            Hours = look.Hours,
            Light = FeedThings.Rgb(light.Select(channel => 1f - TintShare * (1f - channel / brightest)).ToArray()) ?? 0xFFFFFF,
            Sun = day.Sun * Math.Clamp(MathF.Sqrt(Value("sunLightIntensity", UsualIntensity) / UsualIntensity), 0.4f, 1.6f),
            Shade = day.Shade * Math.Clamp(1f + 0.8f * (UsualContrast - Value("sunLightContrast", UsualContrast)), 0.5f, 1.5f),
        }, theme?.Name.ToLowerInvariant() ?? "");
    }

    byte[] Plain(FeedMood? own)
    {
        WorldObject[] skies = Skies();
        if (skies.Length == 0) return Written(SkyKind.None, new FeedMood(), "");
        float[][] colors = [.. skies.Select(sky => FeedThings.Value(sky.Data, "color") as float[]).OfType<float[]>().Where(color => color.Length >= 3)];
        uint color = colors.Length == 0 ? DefaultSky : FeedThings.Rgb(new[] { 0, 1, 2 }.Select(channel => colors.Average(sky => sky[channel])).ToArray()) ?? DefaultSky;
        return Written(own is null ? SkyKind.Plain : SkyKind.Own, Hazy(own ?? new FeedMood(), skies.Average(sky => FeedThings.Number(sky.Data, "fogDensity", ThemeSkybox.ClassicFog))) with
        {
            Top = color,
            Horizon = Paler(color),
            Hours = ThemeSkybox.HoursOf(skies.Average(sky => FeedThings.Number(sky.Data, "sunAngle", DefaultSun))),
            Day = 0f,
        }, "");
    }

    static uint Paler(uint color)
    {
        float[] channels = [.. new[] { 16, 8, 0 }.Select(shift => (color >> shift & 255) / 255f)];
        float share = PalerShare * channels.Max();
        return FeedThings.Rgb(channels.Select(channel => channel + (1f - channel) * share).ToArray()) ?? color;
    }

    static FeedMood Hazy(FeedMood mood, float? fog)
    {
        if (fog is not > 0f) return mood with { HazeFrom = 0f, HazeTo = 0f };
        float from = MathF.Max(HazeStarts / fog.Value, NearestHaze);
        return mood with { HazeFrom = from, HazeTo = MathF.Max(HazeEnds / fog.Value, from + LeastHaze) };
    }

    static byte[] Written(SkyKind kind, FeedMood mood, string key)
    {
        using var writer = new FeedWriter(FeedMessage.Sky);
        writer.Write((byte)kind);
        mood.WriteSky(writer);
        writer.Text(key);
        mood.WriteLight(writer);
        return writer.ToArray();
    }
}
