using System.Collections.Concurrent;
using System.Collections.Specialized;
using OpenKogama.Kogama.Protocols;
using OpenKogama.Storage;

namespace OpenKogama.Web;

public static class SessionLocator
{
    static readonly ConcurrentDictionary<int, string> Tunneled = new();
    static readonly ConcurrentDictionary<int, int> Locals = new();
    const int FirstRedirectingEngine = 2017;

    public static string GameServer { get; set; } = "127.0.0.1";
    public static string? GameServer2012 { get; set; }
    public static string PublicUrl { get; set; } = "http://127.0.0.1:8080";
    public static Func<int> EntryWorld { get; set; } = () => 0;

    public static void Remember(int profile, string? via, int local = 0)
    {
        if (via is null) Tunneled.TryRemove(profile, out _);
        else Tunneled[profile] = via;
        if (via is not null && local > 0) Locals[profile] = local;
        else Locals.TryRemove(profile, out _);
    }

    public static string BundlesFor(int profile, string? unity = null)
    {
        if (!Locals.TryGetValue(profile, out int local)) return PublicUrl;
        return Redirects(unity) && Tunneled.TryGetValue(profile, out string? via) ? $"http://{via}/local/{local}" : $"http://127.0.0.1:{local}";
    }

    static bool Redirects(string? unity) =>
        int.TryParse(unity?.Split('.')[0], out int major) && major >= FirstRedirectingEngine;

    public static string UrlFor(int profile) => Tunneled.TryGetValue(profile, out string? via) ? "http://" + via : PublicUrl;

    public static string FixedPortHost(string? via) => via is null ? GameServer2012 ?? GameServer : P2p.Tunnel.Address2012.ToString();

    public static bool AddsPort(string? client) =>
        client is not null && ProtocolTable.Resolve(client) is string table && ProtocolTable.For(table).Content.FixedPort == true;

    public static string? Answer(string path, NameValueCollection query, string? via = null)
    {
        bool edit = path.EndsWith("/PHP/EditSessionLocator.php", StringComparison.OrdinalIgnoreCase);
        if (!edit && !path.EndsWith("/PHP/GameSessionLocator.php", StringComparison.OrdinalIgnoreCase)) return null;

        string planet = query["PlanetName"] ?? "";
        bool parsed = int.TryParse(planet, out int id);
        if (parsed && id == 0 && !edit) id = EntryWorld();
        bool found = parsed && Stores.Worlds.World(id) is not null;
        Console.WriteLine($"session locator: {(edit ? "edit" : "play")} planet '{planet}' {(found ? "found" : "missing")}");

        if (!found) return "STATUS:'1' GAMESERVERIP:'' GAMENAME:''";
        string server = FixedPortHost(via);
        return edit ? $"STATUS:'3' GAMESERVERIP:'{server}'" : $"STATUS:'2' GAMESERVERIP:'{server}' GAMENAME:'{id}'";
    }
}
