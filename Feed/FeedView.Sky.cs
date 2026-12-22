using OpenKogama.Game;
using OpenKogama.Mods.Patches;
using OpenKogama.World;

namespace OpenKogama.Feed;

sealed partial class FeedView
{
    const uint DefaultSky = 0x5FB4FE;
    const float DefaultSun = 80f;
    const float FogStarts = 0.22f;
    const float FogEnds = 1.73f;

    enum SkyKind : byte { Plain, Still, Passing }

    byte[]? _sky;

    public void Sky()
    {
        byte[] sky = session.Theme.Settings is { } settings ? Themed(settings) : Plain();
        if (_sky is not null && _sky.AsSpan().SequenceEqual(sky)) return;
        _sky = sky;
        send(sky);
    }

    byte[] Themed(Dictionary<string, object> settings)
    {
        ThemeEntry? theme = session.Theme.Current;
        ThemeSkybox.Look look = ThemeSkybox.LookOf(settings, session.Theme.Time, theme?.Cycle);
        uint Shown(float[] color) => FeedThings.Rgb(color.Select(channel => channel * look.Exposure).ToArray()) ?? DefaultSky;
        return Written(settings.GetValueOrDefault(ThemeKeys.DayNightCycle) is true ? SkyKind.Passing : SkyKind.Still, Shown(look.Top), Shown(look.Bottom), look.Fog, look.Hours, theme?.Name.ToLowerInvariant() ?? "");
    }

    byte[] Plain()
    {
        WorldObject[] skies = [.. session.World.FindAll(WorldObjectType.Skybox).Where(sky => Building || !_unpowered.Contains(sky.Id))];
        if (skies.Length == 0) return Written(SkyKind.Plain, DefaultSky, DefaultSky, ThemeSkybox.ClassicFog, ThemeSkybox.HoursOf(DefaultSun), "");
        float[][] colors = [.. skies.Select(sky => FeedThings.Value(sky.Data, "color") as float[]).OfType<float[]>().Where(color => color.Length >= 3)];
        uint color = colors.Length == 0 ? DefaultSky : FeedThings.Rgb(new[] { 0, 1, 2 }.Select(channel => colors.Average(sky => sky[channel])).ToArray()) ?? DefaultSky;
        return Written(SkyKind.Plain, color, color, skies.Average(sky => FeedThings.Number(sky.Data, "fogDensity", ThemeSkybox.ClassicFog)),
            ThemeSkybox.HoursOf(skies.Average(sky => FeedThings.Number(sky.Data, "sunAngle", DefaultSun))), "");
    }

    static byte[] Written(SkyKind kind, uint top, uint horizon, float? fog, float hours, string key)
    {
        using var writer = new FeedWriter(FeedMessage.Sky);
        writer.Write((byte)kind);
        writer.Color(top);
        writer.Color(horizon);
        writer.Write(fog is > 0f and float near ? FogStarts / near : 0f);
        writer.Write(fog is > 0f and float far ? FogEnds / far : 0f);
        writer.Write(MathF.Round(hours, 2));
        writer.Text(key);
        return writer.ToArray();
    }
}
