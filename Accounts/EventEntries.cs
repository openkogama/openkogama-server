using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using OpenKogama.World;

namespace OpenKogama.Accounts;

public sealed partial class EventEntries(string folder, AccountStore accounts, Func<string, int, TimeSpan, bool> allow)
{
    const string FeedPath = "/event";
    const string EntryPath = "/event/entry";
    const string Feed = "event.json";
    internal const string Info = "info.json";
    internal const string Picture = "picture.jpg";
    const string Plugins = "plugins.zip";
    const string Bearer = "Bearer ";
    const long MaxMap = 50L * 1024 * 1024;
    const long MaxZip = 100L * 1024 * 1024;
    const long MaxPicture = 5L * 1024 * 1024;
    const long MaxPlugins = 50L * 1024 * 1024;
    const long MaxInfo = 4096;
    const long MinFree = 2L * 1024 * 1024 * 1024;
    const int HeadSize = 64 * 1024;
    const int PartsPerHour = 60;
    static readonly TimeSpan Hour = TimeSpan.FromHours(1);
    static readonly byte[] Zip = [0x50, 0x4B, 0x03, 0x04];
    static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF];
    internal static readonly string[] Maps = ["map.kgmap", "map.kgm", "map.zip"];
    static readonly string[] Parts = [.. Maps, Picture, Plugins, Info];
    static readonly (string Key, int Max)[] Fields = [("name", 100), ("about", 1000), ("team", 100), ("built", 100), ("players", 20)];

    readonly object _sync = new();

    [GeneratedRegex("^[a-z0-9-]{1,48}$")]
    private static partial Regex IdPattern();

    public static bool Handles(string path) => path is FeedPath or EntryPath;

    public async Task<Reply> ServeAsync(HttpListenerRequest request, string path, string source) => (request.HttpMethod, path) switch
    {
        ("GET", FeedPath) => Current() is JsonObject feed ? new Reply(200, feed) : Error(404, "there is no event right now"),
        ("POST", EntryPath) => await EnterAsync(request, source),
        _ => Error(404, "not found"),
    };

    internal string FolderOf(string id) => Path.Combine(folder, id);

    internal JsonObject? Current()
    {
        string file = Path.Combine(folder, Feed);
        if (!File.Exists(file)) return null;
        try
        {
            if (JsonNode.Parse(File.ReadAllText(file)) is not JsonObject feed || Text(feed, "id") is not string id || !IdPattern().IsMatch(id) || Text(feed, "title") is null)
            {
                Console.WriteLine($"event: {file} needs a title and an id of lowercase letters, digits and -");
                return null;
            }
            bool open = feed["open"] is not JsonValue value || !value.TryGetValue(out bool given) || given;
            if (Time(feed, "ends") is DateTime ends && DateTime.UtcNow >= ends) open = false;
            feed["open"] = open;
            return feed;
        }
        catch (Exception error) when (error is JsonException or IOException)
        {
            Console.WriteLine($"event: cannot read {file}: {error.Message}");
            return null;
        }
    }

    async Task<Reply> EnterAsync(HttpListenerRequest request, string source)
    {
        if (Current() is not JsonObject feed || feed["open"]?.GetValue<bool>() != true) return Error(403, "the contest no longer takes entries");
        if (TokenOf(request) is not string token || accounts.Session(token) is not Account account) return Error(401, "sign in again");
        if (!allow("event " + account.Id, PartsPerHour, Hour) || !allow("event " + source, PartsPerHour, Hour)) return Error(429, "too many tries, wait a bit");
        string part = request.QueryString["part"] ?? "";
        long limit = part switch { "map" => MaxZip, "picture" => MaxPicture, "plugins" => MaxPlugins, "info" => MaxInfo, _ => 0 };
        if (limit == 0) return Error(400, "bad request");
        if (request.ContentLength64 > limit) return Error(413, "this file is too big");

        string entry = Path.Combine(FolderOf(Text(feed, "id")!), account.Id.ToString(CultureInfo.InvariantCulture));
        Directory.CreateDirectory(entry);
        if (new DriveInfo(Path.GetFullPath(entry)).AvailableFreeSpace < MinFree + Math.Max(0, request.ContentLength64))
            return Error(507, "there is no room for new maps right now, try again later");
        if (part != "map" && !Maps.Any(map => File.Exists(Path.Combine(entry, map)))) return Error(409, "send the map first");

        string temp = Path.Combine(entry, Guid.NewGuid().ToString("N") + ".part");
        try
        {
            long size = await SaveAsync(request.InputStream, temp, limit);
            if (size < 0) return Error(413, "this file is too big");
            if (size == 0 || Kind(part, temp, size, account) is not string name) return Error(400, "this file is not what the launcher sends");
            lock (_sync)
            {
                if (part == "map")
                    foreach (string old in Parts) File.Delete(Path.Combine(entry, old));
                File.Move(temp, Path.Combine(entry, name), true);
            }
            Console.WriteLine($"event: {account.Name} sent {name}, {size} bytes, from {source}");
            return new Reply(200, new JsonObject());
        }
        finally
        {
            File.Delete(temp);
        }
    }

    static string? Kind(string part, string file, long size, Account account)
    {
        byte[] head = Head(file);
        return part switch
        {
            "map" when head.AsSpan().StartsWith(Zip) => "map.zip",
            "map" when size <= MaxMap && KgmapFile.Recognized(head) => "map.kgmap",
            "map" when size <= MaxMap && WorldSerializer.LooksLikeSnapshot(head) => "map.kgm",
            "picture" when head.AsSpan().StartsWith(Jpeg) => Picture,
            "plugins" when head.AsSpan().StartsWith(Zip) => Plugins,
            "info" when WriteInfo(file, account) => Info,
            _ => null,
        };
    }

    static bool WriteInfo(string file, Account account)
    {
        if (JsonNode.Parse(File.ReadAllText(file)) is not JsonObject sent) return false;
        var info = new JsonObject();
        foreach ((string key, int max) in Fields) info[key] = Clean(Text(sent, key), max, key == "about");
        if (string.IsNullOrEmpty(Text(info, "name"))) return false;
        info["account"] = account.Name;
        info["accountId"] = account.Id;
        info["at"] = DateTime.UtcNow;
        File.WriteAllText(file, info.ToJsonString());
        return true;
    }

    static byte[] Head(string file)
    {
        using FileStream stream = File.OpenRead(file);
        var head = new byte[Math.Min(HeadSize, stream.Length)];
        stream.ReadExactly(head);
        return head;
    }

    static async Task<long> SaveAsync(Stream input, string path, long limit)
    {
        await using FileStream output = File.Create(path);
        var buffer = new byte[81920];
        long size = 0;
        for (int read; (read = await input.ReadAsync(buffer)) > 0;)
        {
            size += read;
            if (size > limit) return -1;
            await output.WriteAsync(buffer.AsMemory(0, read));
        }
        return size;
    }

    static string Clean(string? text, int max, bool lines)
    {
        string cleaned = new string([.. (text ?? "").Where(c => !char.IsControl(c) || lines && c == '\n')]).Trim();
        return cleaned.Length > max ? cleaned[..max] : cleaned;
    }

    internal static DateTime? Time(JsonObject body, string key) =>
        DateTime.TryParse(Text(body, key), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out DateTime time) ? time : null;

    internal static string? Text(JsonObject body, string key) => body[key] is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    internal static string? TokenOf(HttpListenerRequest request) =>
        request.Headers["Authorization"] is string header && header.StartsWith(Bearer, StringComparison.Ordinal) ? header[Bearer.Length..] : null;

    static Reply Error(int status, string message) => new(status, new JsonObject { ["error"] = message });
}
