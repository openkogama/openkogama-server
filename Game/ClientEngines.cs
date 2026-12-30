using System.Collections.Concurrent;

namespace OpenKogama.Game;

public static class ClientEngines
{
    static readonly ConcurrentDictionary<int, string> Launched = new();
    static readonly ConcurrentDictionary<int, string> Releases = new();
    static readonly Version FirstWithTintBox = new(0, 0, 13);
    static readonly Version FirstWithUploads = new(0, 0, 16);
    static readonly Version FirstWithStones = new(0, 0, 16);

    public static void Remember(int profile, string? unity, string? regama = null)
    {
        if (string.IsNullOrEmpty(regama)) Releases.TryRemove(profile, out _);
        else Releases[profile] = regama;
        if (string.IsNullOrEmpty(unity)) Launched.TryRemove(profile, out _);
        else Launched[profile] = unity;
    }

    public static string? Of(int profile) => Launched.GetValueOrDefault(profile);

    public static bool RecentRegama(int profile) => Since(profile, FirstWithTintBox);

    public static bool UploadsSounds(int profile) => Since(profile, FirstWithUploads);

    public static bool DrawsStones(int profile) => Since(profile, FirstWithStones);

    static bool Since(int profile, Version first) => Version.TryParse(Releases.GetValueOrDefault(profile), out Version? release) && release >= first;

    public static bool Regama(string? build, string? unity) =>
        Version.TryParse(build, out Version? client) && client.Major == 1 && client.Minor == 25
        && int.TryParse(unity?.Split('.')[0], out int major) && major >= 6000;

    public static string? Engine(string? unity)
    {
        if (unity is null) return null;
        string[] parts = unity.Split('.');
        if (parts.Length < 2 || !int.TryParse(parts[0], out int major)) return null;
        return major < 2017 ? "5" : $"{major}.{parts[1]}";
    }
}
