using System.Collections.Specialized;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Web;
using OpenKogama.Accounts;
using OpenKogama.Content;
using OpenKogama.Game;
using OpenKogama.Storage;

namespace OpenKogama.Web;

public sealed record ApiRequest(string Method, string Path, NameValueCollection Query, string? ContentType, byte[] Body, bool Local, string? Via = null, string? Encoding = null, System.Net.IPAddress? From = null,
    string? Origin = null);

public sealed record ApiResponse(int Status, string? ContentType, byte[] Body)
{
    public static readonly ApiResponse NotFound = new(404, null, []);

    public string? Location { get; init; }

    public static ApiResponse Json(string body, int status = 200) => new(status, "application/json", Encoding.UTF8.GetBytes(body));

    public static ApiResponse Redirect(string location) => new(302, null, []) { Location = location };
}

public sealed class WebApi
{
    static readonly JsonSerializerOptions WorldJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    const int PlanetImage = 0;
    const int AvatarImage = 1;
    const int MaxThumbnail = 2 * 1024 * 1024;
    const int SessionsPerMinute = 60;
    const int Host = 1;

    public Func<int, GameMode, int, string?, string?, string> SessionJson { get; set; } = (_, _, _, _, _) => "{}";
    public AssetCache? Assets { get; set; }
    public AssetCache? LegacyAssets { get; set; }
    public Dictionary<string, AssetCache> AssetSets { get; init; } = [];
    public Func<int, bool> DeleteWorld { get; set; } = _ => false;
    public Func<int, byte[]?> ExportWorld { get; set; } = _ => null;
    public Action? Shutdown { get; set; }
    public Func<int> Players { get; set; } = () => 0;
    public Func<IReadOnlyList<Session>> Sessions { get; set; } = () => [];
    public ServerInfo ServerInfo { get; init; } = new();
    public Task Ready { get; init; } = Task.CompletedTask;
    readonly object _routing = new();

    public Task<ApiResponse>? Waiting(ApiRequest request)
    {
        string path = Regex.Replace(request.Path, "/{2,}", "/").TrimEnd('/');
        if (path == "/api/scripts/poll")
            return ScriptMessages.Poll(Reauths.TokenOf(request.Query["key"])).ContinueWith(task =>
                task.Result is byte[] body ? new ApiResponse(200, "text/plain; charset=utf-8", body) : new ApiResponse(403, null, []));
        return Ready.IsCompleted || !NeedsPlugins(path, request.Method) ? null : Ready.ContinueWith(_ => Route(request));
    }

    public Download? Stream(ApiRequest request)
    {
        string path = Regex.Replace(request.Path, "/{2,}", "/");
        if (request.Method is "GET" or "HEAD" && PlayerSounds.FileAt(path) is string sound)
            return new Download(Path.GetFullPath(sound), null, new FileInfo(sound).Length, sound.EndsWith(".ogg", StringComparison.Ordinal) ? "audio/ogg" : "audio/mpeg");
        if (request.Method is not ("GET" or "HEAD") || !path.StartsWith("/api/scripts/") || Reauths.TokenOf(request.Query["key"]) is null) return null;
        string id = path["/api/scripts/".Length..];
        bool video = id.EndsWith(".mp4", StringComparison.Ordinal);
        if (video) id = id[..^4];
        string type = video ? "video/mp4" : "application/octet-stream";
        if (ClientScripts.FindDisk(id) is { } disk) return new Download(disk.Path, null, disk.Length, type);
        return video && ClientScripts.FindFile(id) is byte[] data ? new Download(null, data, data.Length, type) : null;
    }

    static bool NeedsPlugins(string path, string method) =>
        path is "" or "/session" or "/api/templates" or "/api/content" or "/api/scripts" or "/api/admin/plugins/reload"
        || (path == "/api/worlds" && method == "POST")
        || path.StartsWith("/api/scripts/") || path.StartsWith("/bundles") || path.StartsWith("/local/");

    public ApiResponse Route(ApiRequest request)
    {
        lock (_routing) return Answer(request);
    }

    ApiResponse Answer(ApiRequest request)
    {
        string path = Regex.Replace(request.Path, "/{2,}", "/");
        NameValueCollection query = request.Query;

        if (request.Via is not null && Managing(path))
            return new ApiResponse(403, null, []);

        if (request.Origin is not null && (Managing(path) || path.StartsWith("/api/tunnel/")))
            return new ApiResponse(403, null, []);

        if (ServerInfo.Shared && Managing(path) && !request.Local && !(request.From is System.Net.IPAddress manager && Access.Admin(manager, null)))
            return new ApiResponse(403, null, []);

        if (path.StartsWith("/api/admin/"))
            return request.Local && request.Via is null && !ServerInfo.Shared
                ? AdminApi.Route(path.TrimEnd('/'), request, Sessions())
                : new ApiResponse(403, null, []);

        if (path.TrimEnd('/') == "/api/server")
        {
            int world = WorldOf(query);
            string[] features = ServerInfo.FeaturesNow();
            int udp = ServerInfo.PhotonPort;
            if (request.Via is not null)
            {
                features = [.. features.Where(feature => feature is not ("tcp" or "regama" or "websocket"))];
                int colon = request.Via.LastIndexOf(':');
                if (colon > 0 && int.TryParse(request.Via.AsSpan(colon + 1), out int viaPort) && viaPort > 0)
                    udp = viaPort;
            }
            return ApiResponse.Json(JsonSerializer.Serialize(new {
                title = ServerInfo.DisplayTitle,
                thumbnail = Thumbnail(world) is not null ? "/api/server/thumbnail" + (world > 0 ? $"?world={world}" : "") : null,
                clients = ServerInfo.Clients ?? [],
                players = Players(),
                udp,
                @public = ServerInfo.Public,
                url = ServerInfo.Address,
                features,
                starting = !Ready.IsCompleted,
            }));
        }

        if (path.TrimEnd('/') == "/api/server/thumbnail")
            return Thumbnail(WorldOf(query)) is byte[] thumbnail
                ? new ApiResponse(200, "application/octet-stream", thumbnail)
                : ApiResponse.NotFound;

        if (path.TrimEnd('/') == "/api/server/rules")
            return ApiResponse.Json(JsonSerializer.Serialize(new { rules = ServerInfo.DisplayRules }));

        if (path.TrimEnd('/') == "/api/name")
            return ApiResponse.Json(JsonSerializer.Serialize(new { claimed = NameClaimed(SessionToken.Clean(query["name"])) }));

        if (SessionLocator.Answer(path, query, request.Via) is string located)
            return new ApiResponse(200, "text/html", Encoding.UTF8.GetBytes(located));

        if (path == "/crossdomain.xml")
            return new ApiResponse(200, "text/xml", Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><cross-domain-policy><allow-access-from domain=\"*\"/></cross-domain-policy>"));

        if (path is "/" or "/session")
        {
            if (!ServerInfo.Allows(query["client"]))
                return ApiResponse.Json(JsonSerializer.Serialize(new { error = $"This server accepts {string.Join(", ", ServerInfo.Clients)}" }), 403);
            bool remote = ServerInfo.Shared || request.Via is not null;
            if (remote && !request.Local && !Throttle.Allow("session " + SessionTokens.SourceOf(request.From, request.Via is not null), SessionsPerMinute, TimeSpan.FromMinutes(1)))
                return ApiResponse.Json(JsonSerializer.Serialize(new { error = "Too many tries, wait a minute" }), 429);
            if (Reauths.Resume(query["key"]) is { } resumed)
                return ApiResponse.Json(Reauthed(resumed));
            int profile = !remote && int.TryParse(query["profile"], out int requested) && requested > 0 ? requested : 1;
            string? nickname = SessionToken.Clean(query["name"]);
            string? account = null;
            string? problem = null;
            if (remote && ServerInfo.Accounts != AccountMode.Offline && AccountTickets.Accept(query["ticket"], ServerInfo.Accepts, out problem) is Ticket ticket)
            {
                profile = Stores.Profiles.ForAccount(ticket.Account, ticket.Name);
                nickname = ticket.Name;
                account = SessionToken.Clean(ticket.Name);
                FriendHints.Remember(profile, query["ticket"]!);
            }
            else if (remote && ServerInfo.Accounts == AccountMode.Online)
            {
                Console.WriteLine($"session refused for {nickname ?? "a player"}: {problem}");
                return Refused("This server needs an OpenKogama account, sign in with the launcher");
            }
            else if (remote && nickname is not null)
            {
                if (ServerInfo.Accounts != AccountMode.Offline && !string.IsNullOrEmpty(query["ticket"]))
                    Console.WriteLine($"ticket of {nickname} not taken, joins without the account: {problem}");
                profile = Stores.Profiles.ForName(nickname);
                if (ServerInfo.Accounts == AccountMode.Optional && Stores.Profiles.Claimed(profile))
                    return Refused("That name belongs to an OpenKogama account, sign in with the launcher to use it");
            }
            if (remote && !request.Local && profile == 1)
                return Refused("Pick a nickname in the launcher settings");
            if (remote && !request.Local && !Access.Admits(request.From, account))
                return Refused("This server only lets in invited players");
            SessionLocator.Remember(profile, request.Via, int.TryParse(query["local"], out int local) && local is > 0 and < 65536 ? local : 0);
            bool join = query["mode"] == "play";
            int world = int.TryParse(query["world"], out int chosen) ? chosen : 0;
            if (world == 0 && join) world = ServerInfo.EntryWorld();
            bool build = ServerInfo.BuildJoin && remote;
            GameMode mode = query["mode"] switch
            {
                "play" => build ? GameMode.Edit : GameMode.Play,
                "avatar" => GameMode.CharacterEditor,
                _ => GameMode.Edit,
            };
            if (mode == GameMode.Edit && !MayEdit(request, account))
            {
                Console.WriteLine($"profile {profile}: asked to edit, joins in play mode, only admins edit on this server");
                mode = GameMode.Play;
                if (world == 0) world = ServerInfo.EntryWorld();
            }
            ClientEngines.Remember(profile, query["unity"], query["regama"]);
            PlayerPackage? package = PlayerPackages.Find(query["key"]);
            ProfileSettings.Remember(profile, ServerInfo.PlayerSettings ? query["key"] : null, ServerInfo.PlayerSettings ? package?.Settings?.GetRawText() : null);
            if (package is not null && remote)
                PlayerPackages.Apply(profile, package, ServerInfo.PlayerAvatars, ServerInfo.PlayerInventory);
            if (Plugins.PluginHost.ForcedAvatar(nickname) is { } forced)
                PlayerPackages.Force(profile, forced);
            Console.WriteLine($"profile {profile}: joins world {world} in {mode.ToString().ToLowerInvariant()} mode");
            string[] patches = query["patches"]?.Split(',') ?? [];
            return ApiResponse.Json(Issue(new Reauths.Origin(profile, nickname, query["client"], request.Via, query["transport"] is "ws" or "web", world, mode, Key: query["key"],
                Reloads: patches.Contains("world-switch"), Language: ClientLanguages.Clean(query["language"]), Tcp: patches.Contains("tcp"),
                Themes: patches.Contains("themes") ? query["themes"] : null, Teleports: patches.Contains("teleport"), LowLatency: patches.Contains("low-latency"), Desktop: query["platform"] == "windows", Web: query["transport"] == "web" && request.Via is null,
                Source: SessionTokens.SourceOf(request.From, request.Via is not null))));
        }

        if (path.TrimEnd('/') == "/session/reauth")
            return Reauths.Take(query["token"]) is { } taken ? ApiResponse.Json(Reauthed(taken)) : ApiResponse.NotFound;

        if (path.TrimEnd('/') == "/api/tunnel/guest" && request.Method == "POST")
        {
            if (!request.Local || ServerInfo.Shared || !int.TryParse(query["port"], out int port) || port is <= 0 or > 65535
                || !System.Net.IPAddress.TryParse(query["ip"], out System.Net.IPAddress? address))
                return new ApiResponse(403, null, []);
            TunnelGuests.Report(port, address);
            GuestSeen(port);
            return ApiResponse.Json("{}");
        }

        if (path.TrimEnd('/') == "/api/tunnel/host" && request.Method == "POST")
        {
            if (!request.Local || ServerInfo.Shared || P2p.Tunnel.Normalize(query["code"]) is not string code)
                return new ApiResponse(403, null, []);
            TunnelGuests.Hosting(code);
            if (query["ticket"] is { Length: > 0 } host) FriendHints.Remember(Host, host);
            if (ServerInfo.Accounts != AccountMode.Offline) CentralKey.Start(ServerInfo.AccountsUrl, "accounts.pub");
            return ApiResponse.Json("{}");
        }

        if (request.Via is not null && LocalBundle(path) is (int localPort, string bundlePath))
            return Hosted(bundlePath) && Bundle(bundlePath) is byte[] hosted
                ? new ApiResponse(200, "application/octet-stream", hosted)
                : ApiResponse.Redirect($"http://127.0.0.1:{localPort}{bundlePath}");

        if (path.TrimEnd('/') == "/api/player" && request.Method == "POST")
            return !request.Local && !Throttle.Allow("player " + SessionTokens.SourceOf(request.From, request.Via is not null), SessionsPerMinute, TimeSpan.FromMinutes(1))
                ? ApiResponse.Json("{}", 429) : ApiResponse.Json("{}", PlayerPackages.Offer(query["key"], request.Body, request.Encoding) ? 200 : 400);

        if (path.TrimEnd('/') == "/api/profile/export")
            return request.Local && !ServerInfo.Shared ? ApiResponse.Json(PlayerPackages.Export(ProfileOf(query))) : new ApiResponse(403, null, []);

        if (path.TrimEnd('/') == "/api/settings")
            return ProfileSettings.ForKey(query["key"]) is string settings ? ApiResponse.Json(settings) : ApiResponse.NotFound;

        if (path.TrimEnd('/') == "/api/templates")
            return ApiResponse.Json(JsonSerializer.Serialize(Templates.All.Select(template => new { template.Id, template.Name }), WorldJson));

        if (path.TrimEnd('/') == "/api/worlds/revision")
            return ApiResponse.Json(JsonSerializer.Serialize(new { revision = Revision.Value }));

        if (path.TrimEnd('/') == "/api/worlds/delete" && request.Method == "POST")
        {
            bool deleted = int.TryParse(query["id"], out int id) && DeleteWorld(id);
            return ApiResponse.Json("{}", deleted ? 200 : 409);
        }

        if (path.TrimEnd('/') == "/api/worlds/rename" && request.Method == "POST")
        {
            bool renamed = int.TryParse(query["id"], out int id)
                && query["name"] is { Length: > 0 } name
                && Stores.Worlds.Rename(id, name.Trim());
            return ApiResponse.Json("{}", renamed ? 200 : 400);
        }

        if (path.TrimEnd('/') == "/api/worlds/platformer" && request.Method == "POST")
        {
            bool changed = int.TryParse(query["id"], out int id) && Stores.Worlds.SetPlatformer(id, query["on"] is "1" or "true");
            return ApiResponse.Json("{}", changed ? 200 : 400);
        }

        if (path.TrimEnd('/') == "/api/worlds/export")
        {
            return int.TryParse(query["id"], out int id) && ExportWorld(id) is byte[] file
                ? new ApiResponse(200, "application/octet-stream", file)
                : ApiResponse.NotFound;
        }

        if (path.TrimEnd('/') == "/api/worlds/import" && request.Method == "POST")
        {
            string name = query["name"] is { Length: > 0 } given ? given : "Imported World";
            return ApiResponse.Json(JsonSerializer.Serialize(new { id = Session.ImportWorld(name, request.Body, query["client"]) }));
        }

        if (path.TrimEnd('/') == "/api/worlds/thumbnail" && request.Method == "POST")
        {
            bool saved = int.TryParse(query["id"], out int id) && Stores.Worlds.World(id) is not null && IsPng(request.Body);
            if (saved) Stores.Images.SaveImage(PlanetImage, id, request.Body);
            return ApiResponse.Json("{}", saved ? 200 : 400);
        }

        if (path.TrimEnd('/') == "/api/inventory" || path.StartsWith("/api/inventory/"))
            return request.Local && !ServerInfo.Shared
                ? InventoryApi.Route(path.TrimEnd('/'), request, ProfileOf(query))
                : new ApiResponse(403, null, []);

        if (path.TrimEnd('/') == "/api/avatars")
        {
            int owner = ProfileOf(query);
            int active = Stores.Profiles.ActiveAvatar(owner);
            return ApiResponse.Json(JsonSerializer.Serialize(Stores.Profiles.Avatars(owner).Select(avatar => new { id = avatar.Id, name = avatar.Name, active = avatar.Id == active })));
        }

        if (path.TrimEnd('/') == "/api/avatars/active" && request.Method == "POST")
        {
            if (!int.TryParse(query["id"], out int id)) return ApiResponse.Json("{}", 400);
            Stores.Profiles.SetActiveAvatar(ProfileOf(query), id);
            return ApiResponse.Json("{}");
        }

        if (path.TrimEnd('/') == "/api/avatars/rename" && request.Method == "POST")
        {
            bool renamed = int.TryParse(query["id"], out int id)
                && query["name"] is { Length: > 0 } name
                && Stores.Profiles.RenameAvatar(ProfileOf(query), id, name.Trim());
            return ApiResponse.Json("{}", renamed ? 200 : 400);
        }

        if (path.TrimEnd('/') == "/api/avatars/delete" && request.Method == "POST")
        {
            if (!request.Local || ServerInfo.Shared) return new ApiResponse(403, null, []);
            bool deleted = int.TryParse(query["id"], out int id) && Stores.Profiles.DeleteAvatar(ProfileOf(query), id);
            if (deleted) Stores.Images.DeleteImage(AvatarImage, id);
            return ApiResponse.Json("{}", deleted ? 200 : 409);
        }

        if (path.TrimEnd('/') == "/api/avatars/export")
        {
            return int.TryParse(query["id"], out int id) && AvatarFiles.Whole(ProfileOf(query), id) is { } skin
                ? new ApiResponse(200, "application/json", Encoding.UTF8.GetBytes(skin.ToJson()))
                : ApiResponse.NotFound;
        }

        if (path.TrimEnd('/') == "/api/avatars/import" && request.Method == "POST")
        {
            return AvatarFiles.Import(ProfileOf(query), request.Body) is int id
                ? ApiResponse.Json(JsonSerializer.Serialize(new { id }))
                : ApiResponse.Json("{}", 400);
        }

        if (path.TrimEnd('/') == "/api/worlds")
        {
            if (request.Method != "POST")
                return ApiResponse.Json(JsonSerializer.Serialize(Stores.Worlds.List(), WorldJson));
            string name = query["name"] is { Length: > 0 } given ? given : "New World";
            int created = Session.CreateWorld(name, query["template"]);
            if (query["platformer"] is "1" or "true")
                Stores.Worlds.SetPlatformer(created, true);
            return ApiResponse.Json(JsonSerializer.Serialize(new { id = created }));
        }

        if (Bundle(path) is byte[] asset)
            return new ApiResponse(200, "application/octet-stream", asset);

        if (path is "/ping" or "/disconnect")
            return ApiResponse.Json("{}");

        if (path.TrimEnd('/') == "/api/content")
            return ApiResponse.Json(CustomContent.Json(query["client"]));

        if (path.TrimEnd('/') == "/api/scripts")
            return new ApiResponse(200, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes(ClientScripts.Manifest()));

        if (path.TrimEnd('/') == "/api/scripts/send" && request.Method == "POST")
            return ScriptMessages.Receive(Reauths.TokenOf(query["key"]), request.Body) ? new ApiResponse(204, null, []) : new ApiResponse(403, null, []);

        if (path.StartsWith("/api/scripts/") && ClientScripts.Find(path["/api/scripts/".Length..]) is byte[] script)
            return new ApiResponse(200, "application/octet-stream", script);

        if (path.StartsWith("/api/scripts/") && Reauths.TokenOf(query["key"]) is not null && ClientScripts.FindFile(path["/api/scripts/".Length..]) is byte[] fromPlugin)
            return new ApiResponse(200, "application/octet-stream", fromPlugin);

        if (path is "/reward")
            return ApiResponse.Json("""{"rewardEnabled":false,"timeInSeconds":0,"xp":0}""");

        if (path is "/shutdown" && request.Local && Shutdown is not null)
        {
            Shutdown();
            return ApiResponse.Json("{}");
        }

        if (path.StartsWith("/api/xp_level/") || path.StartsWith("/api/xpLevel/"))
        {
            int profile = int.TryParse(query["profile_id"] ?? query["profileId"], out int id) ? id : 0;
            switch (path[(path.IndexOf('/', "/api/".Length) + 1)..].TrimEnd('/'))
            {
                case "init_data" or "initData":
                    string root = request.Via is null ? ServerInfo.PublicUrl.TrimEnd('/') : "http://" + request.Via;
                    return ApiResponse.Json(Leveling.InitData(profile, root + "/badges/").ToJsonString());
                case "level":
                    return ApiResponse.Json(Leveling.LevelOf(profile).ToString());
                case "xp_limits_data" or "xpLimitsData":
                    return ApiResponse.Json(Leveling.Limits(int.TryParse(query["level"], out int level) ? level : 1).ToJsonString());
                case "xp":
                    NameValueCollection form = Form(request);
                    int formProfile = int.TryParse(form["profile_id"], out int p) ? p : 0;
                    int type = int.TryParse(form["xp_type_id"], out int t) ? t : 0;
                    bool granted = request.Local || !ServerInfo.Shared && request.Via is null
                        || SessionTokens.IssuedTo(formProfile, SessionTokens.SourceOf(request.From, request.Via is not null));
                    return ApiResponse.Json($$"""{"XP":{{(granted ? Leveling.Add(formProfile, type) : Leveling.XpOf(formProfile))}},"XPTypeID":{{type}}}""");
            }
        }

        if (path.StartsWith("/images/"))
        {
            string[] parts = path["/images/".Length..].Replace(".png", "").Split('/');
            if (parts.Length == 2 && int.TryParse(parts[0], out int type) && int.TryParse(parts[1], out int id)
                && Stores.Images.Image(type, id) is byte[] image)
                return new ApiResponse(200, "image/png", image);
        }

        if (path.StartsWith("/badges/custom/") && CustomBadges.Image(Uri.UnescapeDataString(Path.GetFileNameWithoutExtension(path))) is byte[] icon)
            return new ApiResponse(200, "image/png", icon);

        if (path.StartsWith("/badges/"))
        {
            string file = Path.Combine(AppContext.BaseDirectory, "data", "badges", Path.GetFileName(path));
            if (File.Exists(file))
                return new ApiResponse(200, "image/png", File.ReadAllBytes(file));
        }

        if (path.StartsWith("/api/"))
            return ApiResponse.Json("{}");

        return ApiResponse.NotFound;
    }

    string Reauthed((Reauths.Origin Origin, Reauths.Plan? Plan) taken)
    {
        (Reauths.Origin origin, Reauths.Plan? plan) = taken;
        Reauths.Origin next = origin with { World = plan?.World ?? origin.World, Mode = plan?.Mode ?? origin.Mode, Used = origin.Used + 1,
            Edit = plan?.Mode is GameMode planned ? planned == GameMode.Edit : origin.Edit };
        Console.WriteLine($"profile {next.Profile}: reauths into world {next.World} in {next.Mode.ToString().ToLowerInvariant()} mode");
        return Issue(next, plan?.Session);
    }

    string Issue(Reauths.Origin origin, IReadOnlyDictionary<string, object?>? overrides = null)
    {
        string session = SessionJson(origin.Profile, origin.Mode, origin.World, origin.Client, origin.Via);
        if (JsonNode.Parse(session) is not JsonObject issued) return session;
        string token = SessionTokens.Issue(origin.Profile, origin.Nickname, origin.Source);
        string root = origin.Via is null ? SessionLocator.PublicUrl : "http://" + origin.Via;
        issued["token"] = token;
        issued["reauthURL"] = $"{root}/session/reauth?token={token}";
        if (origin.Language is not null) issued["language"] = ClientLanguages.For(origin.Language, origin.Client);
        if (origin.Web) issued["serverIP"] = GameSocket.Address(root);
        else if (origin.WebSocket) issued["serverIP"] = "ws://" + issued["serverIP"]?.GetValue<string>();
        else if (origin.Via is null && origin.Tcp && ServerInfo.TcpPort is int tcp && tcp != ServerInfo.PhotonPort && issued["serverIP"]?.GetValue<string>() is string address)
            issued["serverIP"] = address[..(address.LastIndexOf(':') is int colon and > 0 ? colon : address.Length)] + ":" + tcp;
        foreach ((string key, object? value) in overrides ?? new Dictionary<string, object?>())
        {
            if (value is null) issued.Remove(key);
            else issued[key] = JsonSerializer.SerializeToNode(value, value.GetType());
        }
        Reauths.Remember(token, origin);
        return issued.ToJsonString();
    }

    byte[]? Thumbnail(int world) => ServerInfo.ThumbnailBytes() ?? Stores.Images.Image(PlanetImage, world > 0 ? world : ServerInfo.EntryWorld());

    static int WorldOf(NameValueCollection query) => int.TryParse(query["world"], out int world) && world > 0 ? world : 0;

    static bool IsPng(byte[] data) => data.Length <= MaxThumbnail && data.AsSpan().StartsWith(PngSignature);

    void GuestSeen(int port)
    {
        foreach (Player player in Sessions().SelectMany(session => session.Players.ToList()))
            if (player.Peer.EndPoint.Port == port && P2p.Tunnel.Carries(player.Peer.EndPoint.Address) && Bans.Holds(player))
            {
                Console.WriteLine($"peer {player.Peer.Id}: {player.Username} is banned");
                player.Peer.Disconnect();
            }
    }

    bool NameClaimed(string? name) =>
        name is not null && ServerInfo.Accounts == AccountMode.Optional && Stores.Profiles.Named(name) is int profile && Stores.Profiles.Claimed(profile);

    static ApiResponse Refused(string message) => ApiResponse.Json(JsonSerializer.Serialize(new { error = message }), 403);

    static bool MayEdit(ApiRequest request, string? account) =>
        request.Via is null && request.From is System.Net.IPAddress from ? Access.MayEdit(from, account) : Access.RemoteEdit;

    static bool Managing(string path) => path.TrimEnd('/') == "/shutdown"
        || new[] { "/api/worlds", "/api/avatars", "/api/inventory", "/api/templates", "/api/profile", "/api/admin" }.Any(area => path == area || path.StartsWith(area + "/"));

    static int ProfileOf(NameValueCollection query) =>
        int.TryParse(query["profile"], out int profile) && profile > 0 ? profile : 1;

    static NameValueCollection Form(ApiRequest request)
    {
        string body = Encoding.Latin1.GetString(request.Body);
        if (request.ContentType is not string type || !type.StartsWith("multipart/form-data")
            || Regex.Match(type, "boundary=\"?([^\";]+)") is not { Success: true } boundary)
            return HttpUtility.ParseQueryString(body);

        var form = new NameValueCollection();
        foreach (string part in body.Split("--" + boundary.Groups[1].Value))
        {
            int split = part.IndexOf("\r\n\r\n");
            if (split < 0 || Regex.Match(part[..split], "name=\"([^\"]*)\"") is not { Success: true } name) continue;
            string value = part[(split + 4)..];
            form[name.Groups[1].Value] = value.EndsWith("\r\n") ? value[..^2] : value;
        }
        return form;
    }

    byte[]? Bundle(string path)
    {
        if (path.StartsWith("/bundles/"))
        {
            string legacy = Uri.UnescapeDataString(path["/bundles/".Length..]);
            return CustomContent.Bundle(BundleSets.Legacy, legacy) ?? Assets?.Get(legacy);
        }
        if (BundleFile(path) is not var (set, file)) return null;
        if (CustomContent.Bundle(set, file, name => Original(set, name)) is { } custom) return custom;
        return Original(set, file) is { } original ? CustomContent.Replace(set, file, original) : null;
    }

    static (string Set, string File)? BundleFile(string path)
    {
        if (path.StartsWith("/bundles/")) return (BundleSets.Legacy, Uri.UnescapeDataString(path["/bundles/".Length..]));
        if (!path.StartsWith("/bundles-")) return null;
        int slash = path.IndexOf('/', "/bundles-".Length);
        if (slash < 0) return null;
        return (path["/bundles-".Length..slash], BundleSets.FileOf(Uri.UnescapeDataString(path[(slash + 1)..])));
    }

    static bool Hosted(string path) => BundleFile(path) is var (set, file) && CustomContent.Covers(set, file);

    static (int Port, string Path)? LocalBundle(string path)
    {
        if (!path.StartsWith("/local/")) return null;
        int slash = path.IndexOf('/', "/local/".Length);
        return slash > 0 && int.TryParse(path["/local/".Length..slash], out int port) && port is > 0 and < 65536 ? (port, path[slash..]) : null;
    }

    byte[]? Original(string set, string file)
    {
        if (set == "3x") return LegacyAssets?.Get(file);
        if (set == BundleSets.Regama) return BundleSets.RegamaFile(file) is string rebuilt ? AssetSets[set].Get(rebuilt) : null;
        if (!AssetSets.ContainsKey(set)) return null;

        foreach (string candidate in NearestSets(set))
            if (AssetSets[candidate].Get(file) is { } data)
                return data;
        return null;
    }

    IEnumerable<string> NearestSets(string set)
    {
        const int Neighbours = 6;
        bool webgl = set.EndsWith(BundleSets.WebGL);
        string engine = BundleSets.EngineOf(Base(set));
        List<string> ordered = [.. AssetSets.Keys
            .Where(name => name.EndsWith(BundleSets.WebGL) == webgl && BundleSets.EngineOf(Base(name)) == engine)
            .OrderBy(name => int.TryParse(Base(name).TrimStart('v'), out int number) ? number : 0)];
        int index = ordered.IndexOf(set);
        return ordered.Select((name, position) => (name, distance: Math.Abs(position - index)))
            .OrderBy(entry => entry.distance)
            .Take(Neighbours + 1)
            .Select(entry => entry.name);
    }

    static string Base(string set) => set.EndsWith(BundleSets.WebGL) ? set[..^BundleSets.WebGL.Length] : set;
}
