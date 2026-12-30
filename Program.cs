using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json;
using OpenKogama.Content;
using OpenKogama.Game;
using OpenKogama.Hosting;
using OpenKogama.PublicList;
using OpenKogama.P2p;
using OpenKogama.Photon;
using OpenKogama.Plugins;
using OpenKogama.Storage;
using OpenKogama.Web;

const uint QuietErrors = 0x0001 | 0x0002 | 0x8000;
const int PortBusy = 3;
if (OperatingSystem.IsWindows()) SetErrorMode(QuietErrors);

[DllImport("kernel32.dll")]
static extern uint SetErrorMode(uint mode);

if (args is ["install", .. var sets])
{
    bool installed = true;
    foreach (string set in sets)
        installed &= await AssetCache.InstallAsync(set);
    return installed ? 0 : 1;
}
if (args is ["tunnel", .. var tunnel])
    return Tunnel.Run(tunnel);
if (args is ["rendezvous", .. var rendezvous])
    return Rendezvous.Run(rendezvous);
if (args is ["list", .. var list])
    return ServerList.Run(list);
if (args is ["accounts", "votes", .. var votes])
    return OpenKogama.Accounts.EventReport.Run(votes);
if (args is ["accounts", .. var accounts])
    return OpenKogama.Accounts.AccountService.Run(accounts);
if (args is ["client", "patch", .. var patch])
    return ClientPatch.Run(patch);
if (args is ["client", "fix", .. var fix])
    return ClientFix.Run(fix);

LogFile.Start("logs");
AppDomain.CurrentDomain.UnhandledException += (_, crash) => Console.WriteLine($"error {(crash.ExceptionObject as Exception)?.Message}");
bool feedOnly = args.Contains("--feed-only");
if (feedOnly) (Session.QuietBeforeSave, Session.LongestUnsaved) = (1_500, 10_000);
AssetCache.Offline = feedOnly || args.Contains("--offline");
AssetCache.Root = Tunnel.Option(args, "bundles") ?? AssetCache.Root;
var serverInfo = ServerInfo.Load("server.json");
if (serverInfo.Shared && serverInfo.Accounts != AccountMode.Offline)
    OpenKogama.Accounts.CentralKey.Start(serverInfo.AccountsUrl, "accounts.pub");
if (int.TryParse(Tunnel.Option(args, "http"), out int httpPort)) serverInfo.UseHttpPort(httpPort);
if (int.TryParse(Tunnel.Option(args, "photon"), out int photonPort)) serverInfo.PhotonPort = photonPort;
if (int.TryParse(Tunnel.Option(args, "tcp"), out int tcpPort)) serverInfo.TcpPort = tcpPort;
var publicUrl = new Uri(serverInfo.PublicUrl.TrimEnd('/'));
if (publicUrl.Scheme is not ("http" or "https") || publicUrl.AbsolutePath != "/"
    || !string.IsNullOrEmpty(publicUrl.Query) || !string.IsNullOrEmpty(publicUrl.Fragment)
    || !string.IsNullOrEmpty(publicUrl.UserInfo))
    throw new ArgumentException("server.json publicUrl must be an HTTP/HTTPS server address.");
string publicBase = publicUrl.GetLeftPart(UriPartial.Authority);
string photonHost = publicUrl.Host;
string photonAddress = (photonHost.Contains(':') ? $"[{photonHost.Trim('[', ']')}]" : photonHost) + $":{serverInfo.PhotonPort}";
SessionLocator.GameServer = photonHost;
SessionLocator.PublicUrl = publicBase;
SessionLocator.EntryWorld = serverInfo.EntryWorld;

Backups.Make("server.db", "backups");
var database = new Database("server.db");
Stores.Profiles = new SqliteProfileStore(database);
Stores.Worlds = new SqliteWorldStore(database);
Stores.Friends = new SqliteFriendStore(database);
Stores.Images = new SqliteImageStore(database);
Stores.Market = new SqliteMarketStore(database);
if (!feedOnly) Session.EnsureDefaultWorld();
Session.KeepPlayChanges = serverInfo.KeepPlayChanges;
AntiCheat.Crash = serverInfo.AntiCheatCrash;
AntiCheat.Spam = serverInfo.AntiCheatSpam;
AntiCheat.Spoof = serverInfo.AntiCheatSpoof;
AntiCheat.Build = serverInfo.AntiCheatBuild;

PhotonServer server;
try
{
    server = feedOnly ? new PhotonServer() { Log = Console.WriteLine } : new PhotonServer(serverInfo.PhotonPort) { Log = Console.WriteLine };
}
catch (SocketException error)
{
    Console.WriteLine($"error port {serverInfo.PhotonPort} is used by another program: {error.Message}");
    return PortBusy;
}
bool mixedClients = args.Contains("--mixed-clients") || serverInfo.MixedClients;
var host = new SessionHost(server, mixedClients) { EntryWorld = serverInfo.EntryWorld, Allows = serverInfo.Allows, Offers = serverInfo.Offers };
Player.ActorName = actor => host.Sessions().SelectMany(session => session.Players).FirstOrDefault(player => player.Actor == actor)?.Username;
PluginHost.Admins = [.. (serverInfo.Admins ?? []).Select(Access.Entry).OfType<string>()];
PluginHost.Rules = serverInfo.DisplayRules;
Access.Allow = [.. (serverInfo.Allow ?? []).Select(Access.Entry).OfType<string>()];
Access.Shared = serverInfo.Shared;
Access.RemoteEdit = serverInfo.BuildJoin;
Access.Online = serverInfo.Accounts == AccountMode.Online;

var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
void StartGame()
{
    PluginHost.LoadAll("plugins", host.Sessions, host.Open, host.Release);
    PluginHost.ListenToConsole();
    if (mixedClients) Console.WriteLine("mixed client versions enabled");

    server.Connected += peer => Console.WriteLine($"peer {peer.Id}: photon init done");
    server.Disconnected += (peer, reason) =>
    {
        Console.WriteLine($"peer {peer.Id}: gone ({reason})");
        host.Disconnect(peer);
    };
    server.Operation = host.Handle;

    if (!feedOnly) ListenToPhoton();

    _ = Task.Run(async () =>
    {
        while (true)
        {
            await Task.Delay(feedOnly ? 1000 : 5000);
            host.SaveAll();
        }
    });
    _ = Task.Run(async () =>
    {
        while (true)
        {
            await Task.Delay(50);
            TickErrors.Guard("server", host.Tick);
        }
    });

    if (serverInfo.Public && serverInfo.Shared)
    {
        Announcer.Start(serverInfo.List, () => new { url = publicBase }, () => new { url = publicBase, left = true });
        Console.WriteLine($"listed on {serverInfo.List}");
    }
    Console.WriteLine($"server ready in {(long)(DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime).TotalMilliseconds} ms");
    ready.SetResult();
}

void ListenToPhoton()
{
    _ = server.RunAsync();
    Console.WriteLine($"udp {serverInfo.PhotonPort}");
    IPAddress tcpHost = IPAddress.TryParse(serverInfo.ListenHost, out IPAddress? parsedHost) ? parsedHost : IPAddress.Any;
    foreach (int tcp in new[] { serverInfo.PhotonPort, serverInfo.TcpPort ?? serverInfo.PhotonPort }.Distinct())
    {
        _ = server.RunTcpAsync(new IPEndPoint(tcpHost, tcp)).ContinueWith(failed =>
            Console.WriteLine($"tcp {tcp} failed: {failed.Exception?.InnerException?.Message}"), TaskContinuationOptions.OnlyOnFaulted);
        Console.WriteLine($"tcp and websocket {tcp}");
    }
    if (publicUrl.IsLoopback && serverInfo.PhotonPort != Tunnel.Photon2012)
    {
        if (new Relay2012(serverInfo.PhotonPort).Start())
        {
            SessionLocator.GameServer2012 = Relay2012.Address.ToString();
            Console.WriteLine($"kogama 2012 {Relay2012.Address}:{Tunnel.Photon2012}");
        }
        else Console.WriteLine($"note {Relay2012.Address}:{Tunnel.Photon2012} is busy, so KoGaMa 2012 cannot join");
    }
}

int stopping = 0;
void SaveBeforeExit()
{
    if (Interlocked.Exchange(ref stopping, 1) == 1) return;
    Console.WriteLine("stopping, saving worlds");
    Announcer.Leave();
    PluginHost.Shutdown();
    host.SaveAll(force: true);
}
AppDomain.CurrentDomain.ProcessExit += (_, _) => SaveBeforeExit();
// started by a program that is to take it along when it ends
if (int.TryParse(Tunnel.Option(args, "parent"), out int parent))
    _ = Task.Run(async () =>
    {
        try { await System.Diagnostics.Process.GetProcessById(parent).WaitForExitAsync(); }
        catch (ArgumentException) { }
        Environment.Exit(0);
    });
using var sigterm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, _ => SaveBeforeExit());
using var sigint = PosixSignalRegistration.Create(PosixSignal.SIGINT, _ => SaveBeforeExit());
using var sighup = PosixSignalRegistration.Create(PosixSignal.SIGHUP, _ => SaveBeforeExit());

var jsonOptions = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
string SessionJson(int profile, GameMode mode, int world, string? client, string? via)
{
    string root = via is null ? publicBase : "http://" + via;
    return JsonSerializer.Serialize(
        new SessionData(via ?? photonAddress, profile, world, mode, "en_US", false, profile.ToString(),
            root + "/ping", root + "/disconnect", root + "/reward", client),
        jsonOptions);
}

StreamingAssetCatalog streaming = StreamingAssets.For("2015");
var assets = AssetCache.ForSet("2015", streaming.Root);
var legacyAssets = AssetCache.ForSet("3.x", StreamingAssets.For("3.x").Root);
var assetSets = BundleSets.Roots.ToDictionary(set => set.Key, set => AssetCache.ForSet(set.Key, set.Value));
foreach ((string set, string root) in BundleSets.Roots.Where(set => set.Value.Contains("/kogama_assets_u5/")))
    assetSets[set + BundleSets.WebGL] = AssetCache.ForSet(set + BundleSets.WebGL, BundleSets.WebGLRoot(root));
if (streaming.WebGLRoot is string legacyWebGL)
    assetSets[BundleSets.Legacy + BundleSets.WebGL] = AssetCache.ForSet(BundleSets.Legacy + BundleSets.WebGL, legacyWebGL);
_ = Task.Run(() => assets.PrefetchAsync(streaming.Assets.Select(asset => asset.Path)));

if (!feedOnly)
{
    foreach (int port in new[] { 843, 844, 845 })
        _ = new SocketPolicyServer(port).RunAsync();
    Console.WriteLine("policy 843-845");
}

if (publicUrl.IsLoopback && !feedOnly)
{
    _ = new NullProxy(8081).RunAsync();
    Console.WriteLine("proxy 8081");
}

var api = new WebApi
{
    SessionJson = SessionJson,
    ServerInfo = serverInfo,
    Assets = assets,
    LegacyAssets = legacyAssets,
    AssetSets = assetSets,
    DeleteWorld = host.DeleteWorld,
    ExportWorld = host.ExportWorld,
    Shutdown = () => _ = Task.Delay(100).ContinueWith(_ => Environment.Exit(0)),
    Players = () => host.Sessions().Sum(session => session.Players.Count),
    Sessions = host.Sessions,
    Ready = ready.Task,
};
var web = new HttpServer($"http://{serverInfo.ListenHost}:{serverInfo.HttpPort}/", api) { Players = server, Feed = new OpenKogama.Feed.FeedServer(server, host, api) };
try
{
    web.Start();
    Console.WriteLine($"http {serverInfo.HttpPort}");
    _ = Task.Run(StartGame).ContinueWith(failed =>
    {
        Console.WriteLine($"error {failed.Exception?.InnerException?.Message}");
        Environment.Exit(1);
    }, TaskContinuationOptions.OnlyOnFaulted);
    web.Run();
}
catch (HttpListenerException error)
{
    Console.WriteLine($"error port {serverInfo.HttpPort} is used by another program: {error.Message}");
    return PortBusy;
}
return 0;
