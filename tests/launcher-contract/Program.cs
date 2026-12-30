using System.Collections.Specialized;
using System.Security.Cryptography;
using System.Text.Json;
using OpenKogama.Accounts;
using OpenKogama.Game;
using OpenKogama.Storage;
using OpenKogama.Web;

int checks = 0;
void Check(bool condition, string description)
{
    if (!condition) throw new Exception(description);
    checks++;
    Console.WriteLine("PASS " + description);
}

ApiRequest Get(string path, params (string Key, string Value)[] parameters)
{
    var query = new NameValueCollection();
    foreach (var (key, value) in parameters) query[key] = value;
    return new ApiRequest("GET", path, query, null, [], false);
}

var worlds = new TestWorlds();
Stores.Worlds = worlds;
Stores.Images = new TestImages();
string image = Path.Combine(Path.GetTempPath(), "openkogama-contract-" + Guid.NewGuid() + ".png");
string music = Path.Combine(Path.GetTempPath(), "openkogama-contract-" + Guid.NewGuid());
string accounts = Path.Combine(Path.GetTempPath(), "openkogama-contract-" + Guid.NewGuid() + ".db");
try
{
    File.WriteAllBytes(image, [137, 80, 78, 71]);
    var info = new ServerInfo { Title = new string('X', 60), Thumbnail = image, JoinWorld = 7 };
    int selectedWorld = -1;
    GameMode selectedMode = GameMode.Edit;
    var api = new WebApi {
        ServerInfo = info,
        SessionJson = (_, mode, world, _, _) => {
            selectedWorld = world;
            selectedMode = mode;
            return "{}";
        },
    };
    var metadata = api.Route(Get("/api/server"));
    using (var json = JsonDocument.Parse(metadata.Body))
    {
        Check(metadata.Status == 200 && json.RootElement.EnumerateObject().Count() == 9,
            "launcher metadata exposes only its tile fields, address and features");
        Check(json.RootElement.GetProperty("url").ValueKind == JsonValueKind.Null, "a local server gives no address of its own");
        Check(json.RootElement.GetProperty("clients").GetArrayLength() == 0, "every version is accepted when clients is not set");
        Check(json.RootElement.GetProperty("title").GetString()!.Length == 40, "title has a 40-character limit");
        Check(json.RootElement.GetProperty("thumbnail").GetString() == "/api/server/thumbnail", "thumbnail uses the fixed endpoint");
    }
    Check(worlds.Reads == 0, "metadata does not read world lists");
    Check(api.Route(Get("/api/server/thumbnail")).Status == 200, "configured thumbnail is served");
    File.WriteAllBytes(image, new byte[256 * 1024 + 1]);
    Check(api.Route(Get("/api/server/thumbnail")).Status == 404, "oversized thumbnail is rejected");
    api.Route(Get("/session", ("mode", "play")));
    Check(selectedWorld == 7 && selectedMode == GameMode.Play, "Join selects the configured entry world in play mode");
    api.Route(Get("/session", ("mode", "play"), ("world", "3")));
    Check(selectedWorld == 3, "explicit local world selection remains supported");
    api.Route(Get("/session", ("mode", "edit")));
    Check(selectedWorld == 0 && selectedMode == GameMode.Edit, "entry world does not override editor requests");
    Check(new ServerInfo().EntryWorld() == 9, "default entry uses the first saved world");
    var builder = new WebApi
    {
        ServerInfo = new ServerInfo { JoinWorld = 7, JoinMode = "build" },
        SessionJson = (_, mode, world, _, _) =>
        {
            selectedWorld = world;
            selectedMode = mode;
            return "{}";
        },
    };
    builder.Route(Get("/session", ("mode", "play")));
    Check(selectedWorld == 7 && selectedMode == GameMode.Play, "joinMode build leaves the local player's own choice alone");
    SessionLocator.EntryWorld = info.EntryWorld;
    SessionLocator.GameServer = "example.com";
    string? legacy = SessionLocator.Answer("/PHP/GameSessionLocator.php", Get("/", ("PlanetName", "0")).Query);
    Check(legacy is not null && legacy.Contains("GAMENAME:'7'") && legacy.Contains("GAMESERVERIP:'example.com'"),
        "2012 Join uses the entry world and public game hostname");
    var unicode = new ServerInfo { Title = string.Concat(Enumerable.Repeat("😀", 45)) };
    Check(unicode.DisplayTitle.EnumerateRunes().Count() == 40, "title limit preserves Unicode characters");
    var filtered = new ServerInfo { Clients = ["3.5.20", "1.25.12.280-1.32.10.547"] };
    Check(filtered.Allows("3.5.20") && filtered.Allows("1.30.0.391") && !filtered.Allows("3.5.25") && !filtered.Allows(null),
        "clients accepts exact versions and inclusive ranges only");
    var gated = new WebApi { ServerInfo = filtered, SessionJson = (_, _, _, _, _) => "{}" };
    Check(gated.Route(Get("/session", ("mode", "play"), ("client", "3.5.25"))).Status == 403, "session refuses versions outside clients");
    using (JsonDocument server = JsonDocument.Parse(api.Route(Get("/api/server")).Body))
        Check(server.RootElement.GetProperty("features").EnumerateArray().Select(feature => feature.GetString()).ToHashSet()
            .SetEquals(["player", "player-deflate", "content", "tcp", "low-latency", "regama"]), "the server lists what newer launchers may use");
    Check(api.Route(Get("/session", ("mode", "play"), ("ticket", "from-a-newer-launcher"), ("future", "1"))).Status == 200,
        "session ignores parameters it does not know, so newer launchers still get in");
    string issued = SessionTokens.Issue(4, " nightus ");
    Check(SessionTokens.Find(issued) == (4, "nightus") && SessionTokens.Find("4") == (0, null) && SessionTokens.Find("4-6E69676874757573") == (0, null),
        "session tokens are random, carry the nickname and cannot be forged from a profile number");
    Check(SessionTokens.Find(SessionTokens.Issue(5, "<size=1>Rev>")).Name == "Rev>", "nicknames cannot carry rich text tags");
    var reauthing = new WebApi
    {
        ServerInfo = new ServerInfo(),
        SessionJson = (profile, mode, world, client, _) =>
            JsonSerializer.Serialize(new { serverIP = "127.0.0.1:5055", profileID = profile, planetID = world, gameMode = (int)mode, planetName = client }),
    };
    JsonElement Session(ApiResponse response) => JsonDocument.Parse(response.Body).RootElement.Clone();
    ApiResponse Reauth(string token) => reauthing.Route(Get("/session/reauth", ("token", token)));
    JsonElement booted = Session(reauthing.Route(Get("/session", ("mode", "play"), ("world", "7"), ("client", "1.81.7"))));
    string bootToken = booted.GetProperty("token").GetString()!;
    Check(booted.GetProperty("reauthURL").GetString() == $"{SessionLocator.PublicUrl}/session/reauth?token={bootToken}",
        "every session tells the client where to reauthenticate");
    JsonElement again = Session(Reauth(bootToken));
    string againToken = again.GetProperty("token").GetString()!;
    Check(again.GetProperty("planetID").GetInt32() == 7 && againToken != bootToken && SessionTokens.Find(againToken) == SessionTokens.Find(bootToken)
        && again.GetProperty("reauthURL").GetString()!.EndsWith(againToken), "a reauth without a plan rejoins the same world with a fresh token");
    Check(Reauth(bootToken).Status == 404 && Reauth("made-up").Status == 404, "a reauth address works once and cannot be guessed");
    Check(Reauths.Schedule(againToken, new Reauths.Plan(9, GameMode.Edit, new Dictionary<string, object?> { ["language"] = "pl_PL", ["planetName"] = null })),
        "a plugin can plan where the next reauth goes");
    Check(!Reauths.Schedule(againToken, new Reauths.Plan(7, null, new Dictionary<string, object?>())), "a second plan waits until the first one is used");
    JsonElement moved = Session(Reauth(againToken));
    Check(moved.GetProperty("planetID").GetInt32() == 9 && moved.GetProperty("gameMode").GetInt32() == (int)GameMode.Edit
        && moved.GetProperty("language").GetString() == "pl_PL" && !moved.TryGetProperty("planetName", out _),
        "a planned reauth moves the client and a plugin can set or drop any session field");
    string Launched(params (string Key, string Value)[] parameters) => Session(reauthing.Route(Get("/session", [("mode", "play"), ("world", "7"), .. parameters]))).GetProperty("token").GetString()!;
    Check(!Reauths.Desktop(Launched(("transport", "ws"))) && Reauths.Desktop(Launched(("transport", "ws"), ("platform", "windows"))),
        "a windows game that joins through websockets is told apart from one in a browser");
    Check(ClientEngines.Regama("1.25.12.280", "6000.4.10f1") && !ClientEngines.Regama("1.25.12.280", "5.1.1f1")
        && !ClientEngines.Regama("3.5.25", "6000.2.7f2") && !ClientEngines.Regama("1.25.12.280", null), "regama's new client is told apart from kogama");
    Check(ClientContent.Regama(true, true).Select(material => (int)RegamaTranslator.ToClient((byte)material.Id)).SequenceEqual(Enumerable.Range(0, 63)),
        "regama's client gets its own 63 materials, which it numbers by their order");
    Check(Enumerable.Range(0, 63).All(material => RegamaTranslator.ToClient(RegamaTranslator.FromClient((byte)material)) == material)
        && Enumerable.Range(59, 14).All(material => RegamaTranslator.ToClient((byte)material) < 63), "every material of a world has one that regama can draw");
    var regamaEdit = new List<byte>();
    CubeModel.AppendDeleted(regamaEdit, 1, 1, 1);
    CubeModel.AppendAdded(regamaEdit, 2, 0, 0, 60);
    CubeModel.AppendAdded(regamaEdit, 3, 0, 0, [0, 0, 0, 0, 0, 0, 0, 0], [59, 1, 2, 3, 4, 60]);
    var regamaCubes = CubeModel.Changes(CubeModel.WithMaterials([.. regamaEdit], RegamaTranslator.FromClient));
    Check(regamaCubes is [{ Cube: null }, { X: 2, Cube: { } one }, { X: 3, Cube: { } six }] && CubeModel.Materials(one).SequenceEqual(new byte[] { 70 })
        && CubeModel.Materials(six).SequenceEqual(new byte[] { 69, 1, 2, 3, 4, 70 }), "cubes that regama places keep their material in the world");
    Check(ClientContent.Regama(true, true).Any(material => material.Path.EndsWith("func_lava02")) && !ClientContent.Regama(false, false).Any(material => material.Path.EndsWith("func_lava02")),
        "a regama release without the texture of instant death gets another one");
    Check(ClientContent.Regama(true, true).Count(material => material.Path is "Cube/Materials/GoldTexture" or "Cube/Materials/PavementTexture") == 2
        && ClientContent.Regama(true, false).Select(material => material.Id).SequenceEqual(ClientContent.Regama(true, true).Select(material => material.Id))
        && !ClientContent.Regama(true, false).Any(material => material.Path is "Cube/Materials/GoldTexture" or "Cube/Materials/PavementTexture"),
        "regama's cobblestone and green pavement reach the releases that have them, older ones get another texture");
    Check(Items.Regama.Items.Count > 0 && Items.ForRegama(false).All(item => Items.SupportedBy(item, "1.25.12.280")) && Items.Regama.Items.All(item => Items.Catalog.Find(item.Id) is null),
        "regama's own items are known to its client and have numbers of their own");
    OpenKogama.World.WorldObject Tint(params (string Key, OpenKogama.World.PackedType Type, object Value)[] data)
    {
        var tint = new OpenKogama.World.WorldObject { Type = OpenKogama.World.WorldObjectType.ModelTransparency, Data = [.. data] };
        OpenKogama.World.TintBox.Complete(tint);
        return tint;
    }
    object Of(OpenKogama.World.WorldObject tint, string key) => tint.Data.Find(pair => pair.Key == key).Value;
    var fromRegama = Tint(("color", OpenKogama.World.PackedType.SingleArray, new[] { 1f, 0f, 0f, 0.5f }));
    var fromKogama = Tint(("alpha", OpenKogama.World.PackedType.Single, 0.25f));
    Check(Of(fromRegama, "alpha") is 0.5f && Of(fromRegama, "tintRgb") is true && Of(fromKogama, "color") is float[] and [1f, 1f, 1f, 0.25f] && Of(fromKogama, "tintRgb") is false,
        "the tint box of regama and the model transparency of kogama are one object with the settings of both");
    var tintEdit = new Dictionary<object, object?> { ["alpha"] = 0.75f };
    OpenKogama.World.TintBox.Edited(fromRegama, tintEdit);
    Check(tintEdit["color"] is float[] and [1f, 0f, 0f, 0.75f] && tintEdit["tintRgb"] is true, "changing the transparency in kogama keeps the color from regama");
    Check(StreamingAssets.Regama.Assets is { Count: 60 } rebuilt && rebuilt.All(asset => asset.Path.EndsWith("-u6.unity3d") && BundleSets.FromRegama(asset.Path) == StreamingAssets.For("2015").Assets.Find(known => known.Id == asset.Id)?.Path)
        && BundleSets.Url("1.25.12.280", false, "6000.4.10f1", "http://a").TrimEnd('/') == "http://a/bundles-regama",
        "regama's client gets the hats and sounds that exist for its engine, from a folder of their own");
    Check(BundleSets.Installed("1.25.12.280@6000.4.10f1") is ["regama", "2015"] && BundleSets.Installed("1.25.12.280@5.1.1f1") is ["2015"]
        && File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "data", "streaming", "manifests", "regama.json")) is string listed
        && StreamingAssets.Regama.Assets.All(asset => listed.Contains($"\"{BundleSets.RegamaFile(asset.Path)}\":")),
        "what is downloaded before a game offline has the hats and sounds of regama's client");
    Check(StreamingAssets.Regama.Assets.All(asset => Of(new OpenKogama.World.WorldObject { Data = (List<(string, OpenKogama.World.PackedType, object)>)Accessories.Entry(asset, 1, 0f, 1f).Value }, "4") is string worn
            && worn == BundleSets.FromRegama(asset.Path)),
        "a hat put on in regama's client is kept under the name that every client knows");
    var speaker = new OpenKogama.World.WorldObject { Id = 1, ParentId = -1, Type = OpenKogama.World.WorldObjectType.SoundEmitter,
        Data = [("url", OpenKogama.World.PackedType.String, "ambientAudio/nature/kgm_amb_forest.unity3d")] };
    byte[] speakers = JsonSerializer.SerializeToUtf8Bytes(new { name = "speaker", playBuffer = OpenKogama.World.WorldSerializer.Write(new OpenKogama.World.Snapshot([], [speaker], [], []), runtime: false) });
    Check(OpenKogama.World.RegamaFile.Read(speakers, OpenKogama.World.RegamaFile.Model) is (_, { Objects: [var imported0] }) && Of(imported0, "url") is "AmbientAudio/Nature/kgm_amb_forest.unity3d",
        "a sound of a regama map is found under the name it has here");
    const string Forest = "AmbientAudio/Nature/kgm_amb_forest.unity3d", RebuiltForest = "AmbientAudio/Nature/kgm_amb_forest-u6.unity3d";
    var toldRegama = new RegamaTranslator().Outgoing(new OpenKogama.Photon.EventData((byte)OpenKogama.Kogama.EventCode.UpdateWorldObjectData)
    { Parameters = { [(byte)OpenKogama.Kogama.ParameterKey.WorldObjectData] = new Dictionary<object, object?> { ["url"] = Forest, ["name"] = "Forest" } } });
    var fromRegamaClient = new OpenKogama.Photon.OperationRequest
    { OperationCode = (byte)OpenKogama.Kogama.OperationCode.UpdateWorldObjectData, Parameters = { [(byte)OpenKogama.Kogama.ParameterKey.WorldObjectData] = new Dictionary<object, object?> { ["url"] = RebuiltForest } } };
    new RegamaTranslator().Incoming(fromRegamaClient);
    object? Told(Dictionary<byte, object?> parameters, string key) => (parameters[(byte)OpenKogama.Kogama.ParameterKey.WorldObjectData] as Dictionary<object, object?>)?[key];
    Check(Told(toldRegama.Parameters, "url") is RebuiltForest && Told(toldRegama.Parameters, "name") is "Forest" && Told(fromRegamaClient.Parameters, "url") is Forest
        && RegamaTranslator.ForClient(new OpenKogama.World.Snapshot([], [new() { Data = [("url", OpenKogama.World.PackedType.String, Forest)] }], [], [])).Objects[0].Data[0].Value is RebuiltForest,
        "a world keeps the usual name of a sound while regama's client sees that of its own file");
    PlayerSounds.Load(music);
    using (var photon = new OpenKogama.Photon.PhotonServer(0))
    {
        var answers = new List<byte[]>();
        var musician = (OpenKogama.Photon.PhotonPeer)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(OpenKogama.Photon.PhotonPeer));
        typeof(OpenKogama.Photon.PhotonPeer).GetField("Sender", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(musician, (Action<byte[]>)answers.Add);
        var studio = new Session(new OpenKogama.World.GameWorld(), 7);
        Player author = studio.Add(musician, buildAvatar: false);
        author.UploadsSounds = true;
        var uploads = new OpenKogama.Handlers.Operations.UploadSound(studio, new OpenKogama.Handlers.Operations.DBQuery(OpenKogama.Kogama.OperationCode.GetItemCategories, OpenKogama.Kogama.DBQueryType.RequestItemCategories));
        short Upload(string name, byte[] data)
        {
            answers.Clear();
            uploads.Handle(musician, new OpenKogama.Photon.OperationRequest { OperationCode = 87, Parameters = { [0] = name, [1] = data, [2] = 5, [3] = true } });
            return System.Buffers.Binary.BinaryPrimitives.ReadInt16BigEndian(answers.Single().AsSpan(3));
        }
        byte[] song = [.. "ID3"u8, .. new byte[3000]];
        Check(Upload("C:\\music\\My song.mp3", song) == 0 && PlayerSounds.Listed(author, null).Single() is { Name: "My song", Category: 10, Type: 1 } heard
            && api.Stream(Get("/" + heard.Path)) is { ContentType: "audio/mpeg", Path: string stored } && File.ReadAllBytes(stored).SequenceEqual(song),
            "music that a player of regama sends is kept, listed for that player and served at the address that the client asks for");
        Check(Upload("song.mp3", "MZ not a song"u8.ToArray()) == -1 && Upload("song.exe", song) == -1 && Upload("song.mp3", new byte[6 << 20]) == -1 && PlayerSounds.Listed(author, null).Count() == 1,
            "a file that is no music or too large is refused");
        PlayerSounds.Load(music);
        Check(PlayerSounds.Listed(author, null).Count() == 1 && api.Stream(Get("/generated/audio/../sounds.json")) is null, "music is still there after a restart and nothing else in its folder is served");
        for (int i = 0; i < 19; i++) Upload("more.mp3", song);
        Check(Upload("one too many.mp3", song) == -1 && PlayerSounds.Listed(author, null).Select(sound => sound.Id).Distinct().Count() == 20, "a player keeps at most 20 sounds");
        author.UploadsSounds = false;
        Check(!PlayerSounds.Listed(author, null).Any(), "older clients do not hear of a kind of sound that they do not know");
        answers.Clear();
        uploads.Handle(musician, new OpenKogama.Photon.OperationRequest { OperationCode = 87 });
        Check(answers.Count == 1, "asking for the item categories still works");
        PlayerSounds.On = false;
        Check(Upload("song.mp3", song) == -1, "a server can refuse music");
        PlayerSounds.On = true;
    }
    var planks = new OpenKogama.World.Prototype(1, 1f, 0, CubeModel.SingleCube(59));
    byte[] exported = JsonSerializer.SerializeToUtf8Bytes(new { name = "planks", playBuffer = OpenKogama.World.WorldSerializer.Write(new OpenKogama.World.Snapshot([planks], [], [], []), runtime: false) });
    Check(OpenKogama.World.RegamaFile.Read(exported, OpenKogama.World.RegamaFile.Model) is (_, { Prototypes: [var imported] })
        && CubeModel.Materials(imported.Cubes.Get(0, 0, 0)!)[0] == 69, "materials of a regama file get the numbers of this server");
    Check(SessionLocator.AddsPort("1.8.0.2") && !SessionLocator.AddsPort("1.8.3.2") && !SessionLocator.AddsPort("1.25.12.280") && !SessionLocator.AddsPort(null),
        "only the client that puts the port on by itself gets an address without one");
    var january = OpenKogama.Kogama.Protocols.ProtocolTable.For("1.8.0.2");
    Check(OpenKogama.Kogama.Protocols.ProtocolTable.IsLegacy("1.8.0.2") && january.Nested.Count > 0 && january.Content is { FixedPort: true, Materials: 53, AsciiStrings: true }
        && january.DBQuery["RequestMaterials"] == 45 && OpenKogama.Kogama.Protocols.ProtocolTable.For("1.8.3.2").DBQuery["RequestMaterials"] == 43,
        "the january 2014 client has its own query numbers and takes the rest from 1.8.3.2");
    JsonElement launched = Session(reauthing.Route(Get("/session", ("mode", "play"), ("world", "7"), ("key", "launch-1"))));
    string launchToken = launched.GetProperty("token").GetString()!;
    Reauths.Schedule(launchToken, new Reauths.Plan(9, null, new Dictionary<string, object?>()));
    JsonElement restarted = Session(reauthing.Route(Get("/session", ("mode", "play"), ("world", "7"), ("key", "launch-1"))));
    Check(restarted.GetProperty("planetID").GetInt32() == 9 && SessionTokens.Find(restarted.GetProperty("token").GetString()) == SessionTokens.Find(launchToken),
        "a game that reloads itself asks again with its launch key and gets the planned world as the same player");
    Check(AntiCheat.Text("<quad size=-2147483648 width=2147483648>hi <b>bold</b> <color=#ff0000>red</color> <size=999>big</size>")
        == "hi <b>bold</b> <color=#ff0000>red</color> big", "chat keeps bold, italics and colors and drops every other rich text tag");
    Check(AntiCheat.Text("<<quad>quad size=9 width=9>") == "quad size=9 width=9" && AntiCheat.Text("i <3 you") == "i 3 you",
        "leftover angle brackets cannot rebuild a tag");
    Check(AntiCheat.Text(" \n<quad>\t ") is null && AntiCheat.Text(new string('x', 300))!.Length == 256, "chat drops empty lines and keeps 256 characters");
    Check(AntiCheat.TextObject("<size=50><color=#00000000>Hi</color></size><quad size=-2147483648 width=2147483648><size=-2147483648>x<size=2147483648>y<material=1>z</material>")
        == "<size=50><color=#00000000>Hi</color></size>xyz" && AntiCheat.TextObject("<<quad>quad size=9>") == "" && AntiCheat.TextObject("i <3 you") == "i <3 you",
        "text objects keep their formatting but lose quads, materials and broken sizes");
    Check(!AntiCheat.TextObject(string.Concat(Enumerable.Repeat("<", 20)) + string.Concat(Enumerable.Repeat("quad>", 20))).Contains('<'),
        "deeply nested tags in a text object end up without angle brackets");
    Check(AntiCheat.Name(">war4<") == ">war4<" && AntiCheat.Name("i <3 u") == "i <3 u" && AntiCheat.Name("<b>bo</b>b<quad") == "bobquad",
        "names keep lone angle brackets and lose only tags");
    var label = new OpenKogama.World.WorldObject { Type = OpenKogama.World.WorldObjectType.TextMsg, Data = [("text", OpenKogama.World.PackedType.String, "<quad>hi")] };
    var edit = new Dictionary<object, object?> { ["text"] = "<quad>hi" };
    AntiCheat.TextObject(label, edit);
    Check(AntiCheat.TextObject(label).Data[0].Value as string == "hi" && label.Data[0].Value as string == "<quad>hi" && edit["text"] as string == "hi",
        "players get text objects and their edits without crash tags");
    var terrain = new OpenKogama.World.GameWorld();
    var ground = new CubeModel();
    var groundCubes = new List<byte>();
    CubeModel.AppendAdded(groundCubes, 0, 0, 0, 56);
    CubeModel.AppendAdded(groundCubes, 1, 0, 0, 0);
    ground.Apply([.. groundCubes]);
    int fineId = terrain.NewPrototypeId(), coarseId = terrain.NewPrototypeId();
    terrain.Add(new OpenKogama.World.Prototype(fineId, 0.25f, 0, new CubeModel()));
    terrain.Add(new OpenKogama.World.Prototype(coarseId, 1f, 0, ground));
    OpenKogama.World.WorldObject Placed(OpenKogama.World.WorldObjectType type, List<(string Key, OpenKogama.World.PackedType Type, object Value)> data)
    {
        var placed = new OpenKogama.World.WorldObject { Id = terrain.NewObjectId(), Type = type, Data = data };
        terrain.Add(placed);
        return placed;
    }
    Placed(OpenKogama.World.WorldObjectType.CubeModelTerrainFineGrained, [("protoTypeID", OpenKogama.World.PackedType.Int32, fineId)]);
    Placed(OpenKogama.World.WorldObjectType.CubeModelPrototypeTerrain, [("protoTypeID", OpenKogama.World.PackedType.Int32, coarseId)]);
    Placed(OpenKogama.World.WorldObjectType.PickupCubeGun, [("itemData", OpenKogama.World.PackedType.Hashtable,
        new List<(string Key, OpenKogama.World.PackedType Type, object Value)> { ("material", OpenKogama.World.PackedType.Byte, (byte)57) })]);
    Placed(OpenKogama.World.WorldObjectType.PickupCubeGun, []);
    var claimed = Placed(OpenKogama.World.WorldObjectType.CubeModel, []);
    claimed.Owner = 3;
    var play = new Session(terrain, null, "anti-cheat", play: true);
    var build = new Session(new OpenKogama.World.GameWorld(), null, "anti-cheat");
    OpenKogama.Photon.OperationRequest Request(OpenKogama.Kogama.OperationCode code, params (OpenKogama.Kogama.ParameterKey Key, object Value)[] parameters)
    {
        var request = new OpenKogama.Photon.OperationRequest { OperationCode = (byte)code };
        foreach (var (key, value) in parameters) request.Parameters[(byte)key] = value;
        return request;
    }
    bool Event(params byte[] data)
    {
        bool allowed = AntiCheat.Allows(play, null, Request(OpenKogama.Kogama.OperationCode.RuntimeEvent, (OpenKogama.Kogama.ParameterKey.Data, data)));
        if (allowed) terrain.AddRuntimeEvent(data);
        return allowed;
    }
    Check(Event(2, 0, 1, 0, 1, 0, 1) && !Event(2, 0, 5, 0, 0, 0, 0) && !Event(2, 0, 40, 0, 0, 0, 0),
        "only destructible terrain can be destroyed");
    Check(Event(1, 57, 0, 9, 0, 9, 0, 9) && Event(5, 0, 9, 0, 9, 0, 9) && !Event(1, 58, 0, 8, 0, 8, 0, 8) && !Event(1, 0, 0, 8, 0, 8, 0, 8),
        "the cube gun adds only the destructible materials of the map's cube guns, and its cubes can be destroyed");
    Check(Event(3, 0, 0, 0, 0, 0, 0) && !Event(2, 0, 0) && !Event(99, 0, 0, 0, 0, 0, 0), "explosions pass, broken or unknown terrain events do not");
    byte[] Cubes(byte material)
    {
        var changes = new List<byte>();
        CubeModel.AppendAdded(changes, 3, 3, 3, material);
        return [.. changes];
    }
    bool Changes(int prototype, byte material) => AntiCheat.Allows(play, null, Request(OpenKogama.Kogama.OperationCode.UpdatePrototype,
        (OpenKogama.Kogama.ParameterKey.WorldInventoryID, prototype), (OpenKogama.Kogama.ParameterKey.WorldInventoryData, Cubes(material))));
    Check(Changes(fineId, 24) && !Changes(fineId, 0) && !Changes(coarseId, 24), "in play the cube gun builds only in its own terrain and with its own material");
    var register = Request(OpenKogama.Kogama.OperationCode.RegisterWorldObject);
    var remove = Request(OpenKogama.Kogama.OperationCode.UnregisterWorldObject, (OpenKogama.Kogama.ParameterKey.WorldObjectID, 1));
    Check(!AntiCheat.Allows(play, null, register) && !AntiCheat.Allows(play, null, remove) && AntiCheat.Allows(build, null, register),
        "a play session refuses what only the editor does");
    Check(terrain.Find(claimed.Id)?.Owner is null, "a play session starts with nobody owning what the editor left behind");
    var polish = System.Globalization.CultureInfo.GetCultureInfo("pl-PL");
    float[] Reads(string text, System.Globalization.CultureInfo culture) => [.. text.Split(' ').Select(part => float.Parse(part, culture))];
    string[] directions = ["0.04966207 0 2.999589", "0,04966207 0 2,999589", "-1.5E-05 -0.25 12", "1 0 0"];
    Check(directions.Select(text => OpenKogama.World.MoverText.Portable("Velocity", text)).All(text => text.IndexOfAny(['.', ',']) < 0 && Reads(text, polish).SequenceEqual(Reads(text, System.Globalization.CultureInfo.InvariantCulture)))
        && Reads(OpenKogama.World.MoverText.Portable("Velocity", directions[1]), polish).SequenceEqual([0.04966207f, 0f, 2.999589f])
        && Reads(OpenKogama.World.MoverText.Portable("Velocity", directions[2]), polish).SequenceEqual([-1.5E-05f, -0.25f, 12f])
        && OpenKogama.World.MoverText.Portable("text", "a, b. c") == "a, b. c", "the speed of a mover reads the same with a decimal comma and a decimal point");
    static IEnumerable<string> Texts(List<(string Key, OpenKogama.World.PackedType Type, object Value)> pairs) =>
        pairs.SelectMany(pair => pair.Value is List<(string, OpenKogama.World.PackedType, object)> inner ? Texts(inner) : pair is { Key: "Velocity", Value: string text } ? [text] : []);
    byte[] platform = Items.Catalog.Find(805)!.Bytes;
    Check(platform.AsSpan().IndexOf("0.04966207"u8) < 0 && OpenKogama.World.WorldSerializer.Read(platform, runtime: false).Objects.SelectMany(obj => Texts(obj.Data)).Any(text => Reads(text, polish)[2] == 2.999589f),
        "the movable platform of the inventory opens on every computer");
    var hand = (OpenKogama.Photon.PhotonPeer)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(OpenKogama.Photon.PhotonPeer));
    int Edits(Session session, int prototype) => Enumerable.Repeat(new Player(hand, 1, -1), 1000).Count(player => AntiCheat.Allows(session, player, Request(OpenKogama.Kogama.OperationCode.UpdatePrototype,
        (OpenKogama.Kogama.ParameterKey.WorldInventoryID, prototype), (OpenKogama.Kogama.ParameterKey.WorldInventoryData, Cubes(24)))));
    Check(Edits(build, fineId) == 1000 && Edits(play, fineId) == 300, "a big model imported in the editor keeps all its cubes, in play the cube gun cannot flood the terrain");
    var wired = new OpenKogama.World.GameWorld();
    int wiredRoot = wired.NewObjectId();
    wired.Add(new OpenKogama.World.WorldObject { Id = wiredRoot, Type = OpenKogama.World.WorldObjectType.Group });
    int Wire(OpenKogama.World.WorldObjectType type, int from, params (string Key, OpenKogama.World.PackedType Type, object Value)[] data)
    {
        var obj = new OpenKogama.World.WorldObject { Id = wired.NewObjectId(), ParentId = wiredRoot, Type = type, Data = [.. data] };
        wired.Add(obj);
        if (from >= 0) wired.AddLink(from, obj.Id, false);
        return obj.Id;
    }
    (string, OpenKogama.World.PackedType, object) Setting(string key, object value) =>
        (key, value is bool ? OpenKogama.World.PackedType.Bool : value is float ? OpenKogama.World.PackedType.Single : OpenKogama.World.PackedType.Int32, value);
    int lever = Wire(OpenKogama.World.WorldObjectType.UseLever, -1, Setting("beginActivated", false));
    int toggled = Wire(OpenKogama.World.WorldObjectType.ToggleBox, lever, Setting("state", false), Setting("once", false));
    int counting = Wire(OpenKogama.World.WorldObjectType.CountingCube, lever, Setting("startingValue", 5), Setting("reset", true));
    int timing = Wire(OpenKogama.World.WorldObjectType.TimeTrigger, lever, Setting("state", 0), Setting("time", 60f), Setting("duration", 1f), Setting("once", false));
    int shows = Wire(OpenKogama.World.WorldObjectType.ModelToggle, toggled);
    int hides = Wire(OpenKogama.World.WorldObjectType.ModelToggle, Wire(OpenKogama.World.WorldObjectType.Negate, toggled));
    int always = Wire(OpenKogama.World.WorldObjectType.ModelToggle, -1);
    var mechanism = new Session(wired, null, "logic", play: true);
    mechanism.Logic.Evaluate();
    Check(mechanism.Logic.HiddenModels().SequenceEqual([shows]) && mechanism.Logic.States()[toggled].Value is false && mechanism.Logic.States()[counting].Value is 5
        && mechanism.Logic.States()[timing].Value is -1 && mechanism.Logic.States()[lever].Value is false, "a mechanism that nobody touched starts the same for everyone");
    mechanism.Triggers.Switch(lever, true, false);
    mechanism.Logic.Evaluate();
    var pulled = mechanism.Logic.States();
    Check(pulled[lever].Value is true && pulled[toggled].Value is false && pulled[counting].Value is 5 && pulled[timing].Value is int counted and >= 0 and < 60000 && mechanism.Logic.HiddenModels().SequenceEqual([hides]),
        "who joins while a lever is on gets values that its first frame turns into the state of the others");
    mechanism.Triggers.Switch(lever, false, false);
    mechanism.Logic.Evaluate();
    Check(mechanism.Logic.States()[toggled].Value is true && mechanism.Logic.States()[counting].Value is 4 && mechanism.Logic.States()[lever].Value is false,
        "a toggle and a counter keep their state for those who join later");
    var tree = new OpenKogama.World.GameWorld();
    var top = new OpenKogama.World.WorldObject { Id = tree.NewObjectId(), Type = OpenKogama.World.WorldObjectType.Group };
    var group = new OpenKogama.World.WorldObject { Id = tree.NewObjectId(), ParentId = top.Id, Type = OpenKogama.World.WorldObjectType.Group };
    var light = new OpenKogama.World.WorldObject { Id = tree.NewObjectId(), ParentId = group.Id, Type = OpenKogama.World.WorldObjectType.PointLight };
    tree.Add(top);
    tree.Add(group);
    tree.Add(light);
    Check(!tree.SetParent(top.Id, light.Id) && !tree.SetParent(group.Id, light.Id) && tree.SetParent(light.Id, top.Id) && tree.HasRootGroup,
        "the root group never gets a parent and nothing moves under its own children");
    var looped = new OpenKogama.World.WorldObject { Id = tree.NewObjectId(), Type = OpenKogama.World.WorldObjectType.Group };
    looped.ParentId = looped.Id;
    tree.Add(looped);
    Check(tree.Subtree(looped.Id).Count == 1 && tree.Subtree(top.Id).Select(obj => obj.Id).SequenceEqual([top.Id, group.Id, light.Id]),
        "an object that is its own parent is walked once and a tree is walked parents first");
    OpenKogama.World.GameWorld started = OpenKogama.Game.Templates.Create(null);
    foreach (OpenKogama.World.WorldObject fine in started.FindAll(OpenKogama.World.WorldObjectType.CubeModelTerrainFineGrained)) started.Remove(fine.Id);
    OpenKogama.World.GameWorld healed = OpenKogama.World.GameWorld.FromData("regama", null, [started.ToData()]);
    OpenKogama.World.GameWorld reread = OpenKogama.World.GameWorld.FromData("regama", null, [healed.ToData()]);
    Check(started.FindFirst(OpenKogama.World.WorldObjectType.CubeModelTerrainFineGrained) is null
        && healed.FindAll(OpenKogama.World.WorldObjectType.CubeModelTerrainFineGrained) is [{ PrototypeId: int added } fineTerrain] && fineTerrain.ParentId == healed.RootId
        && healed.FindPrototype(added) is { Scale: 1f, Cubes.Count: 0 } && reread.FindAll(OpenKogama.World.WorldObjectType.CubeModelTerrainFineGrained).Count == 1,
        "a world saved without its fine terrain, like those of regama, gets an empty one");
    Check(!OpenKogama.World.GameWorld.FromData("wiped", null, [new byte[20]]).HasRootGroup, "an emptied world has no root group, so it is neither saved nor loaded");
    OpenKogama.World.WorldObject[] windy = [.. new[] { (int)OpenKogama.World.WorldObjectType.Group, (int)OpenKogama.World.WorldObjectType.PointLight, 170 }
        .Select((type, index) => new OpenKogama.World.WorldObject { Id = index + 1, ParentId = index == 0 ? 0 : 1, Type = (OpenKogama.World.WorldObjectType)type })];
    var converted = OpenKogama.World.WorldSerializer.Read(OpenKogama.World.LegacyWorld.Convert(OpenKogama.World.WorldSerializer.Write([], windy), january, runtime: true, out int left));
    Check(left == 1 && converted.Objects.Select(obj => obj.Id).SequenceEqual([1, 2]), "a 2014 client never gets an object from a later version that it cannot create");
    var seat = Request(OpenKogama.Kogama.OperationCode.AttachWorldObjectToSeat,
        (OpenKogama.Kogama.ParameterKey.WorldObjectIDs, new Dictionary<object, object?> { [(byte)0] = top.Id, [(byte)4] = group.Id }));
    var spawn = Request(OpenKogama.Kogama.OperationCode.SpawnVehicleWithDriver,
        (OpenKogama.Kogama.ParameterKey.WorldObjectIDs, new Dictionary<object, object?> { [(byte)0] = top.Id, [(byte)1] = group.Id }));
    var detach = Request(OpenKogama.Kogama.OperationCode.DetachWorldObjectFromVehicle, (OpenKogama.Kogama.ParameterKey.WorldObjectID, top.Id));
    Check(!AntiCheat.Allows(play, null, seat) && !AntiCheat.Allows(play, null, spawn) && !AntiCheat.Allows(play, null, detach) && AntiCheat.Allows(build, null, detach),
        "a play session seats, spawns and detaches only a player's own avatar");
    Check(!AntiCheat.Registers(play, new OpenKogama.World.WorldObject { Type = OpenKogama.World.WorldObjectType.PointLight })
        && AntiCheat.Registers(play, new OpenKogama.World.WorldObject { Type = OpenKogama.World.WorldObjectType.Avatar }),
        "2012 clients register only their avatar in a play session");
    AntiCheat.Crash = false;
    Check(AntiCheat.Text("<quad>") == "<quad>" && new ServerInfo().AntiCheatCrash, "antiCheatCrash is on by default and can be turned off");
    AntiCheat.Crash = true;
    var armCubes = new List<byte>();
    CubeModel.AppendAdded(armCubes, 0, 3, -2, 1);
    CubeModel.AppendAdded(armCubes, 0, 300, -2, 1);
    var arm = new CubeModel();
    arm.Apply([.. armCubes]);
    Check(AntiCheat.AvatarParts([new AvatarPart { Bone = "RArm", Scale = 50f, Cubes = Convert.ToBase64String(arm.ToBytes()) }])
        is [{ Scale: 0.125f } kept] && CubeModel.FromBytes(kept.CubeData).Count == 2,
        "an avatar part keeps the editor's cube size and every cube, also the ones a modified client put outside the editing box");
    Check(AntiCheat.AccessoryScale(1000f) == 1.25f && AntiCheat.AccessoryScale(float.NaN) == 1f && AntiCheat.AccessoryOffset(-50f) == -0.8f,
        "accessories stay within the editor's size and height sliders");
    var profiles = new SqliteProfileStore(new Database(accounts, writeAhead: false));
    int first = profiles.ForName("Nightus");
    Check(profiles.ForName("nightus") == first && profiles.ForName("Other") != first && profiles.Name(first) == "Nightus",
        "every nickname gets one profile, letter case aside");
    string backups = Path.Combine(Path.GetTempPath(), "openkogama-contract-backups-" + Guid.NewGuid());
    Backups.Make(accounts, backups);
    Backups.Make(accounts, backups);
    Check(Directory.GetFiles(backups, "server-*.db").Length == 1, "the database is copied once for every new server build");
    Directory.Delete(backups, true);
    Check(new ServerInfo { PublicUrl = "https://example.com" }.Shared && !new ServerInfo().Shared, "accounts only on a public server");
    Stores.Profiles = profiles;
    foreach (string path in new[] { "/api/xp_level/init_data/", "/api/xpLevel/initData/" })
        Check(Session(api.Route(Get(path, ("profile_id", "5"), ("profileId", "5")))).EnumerateObject().Any(), $"levels answer at {path}");
    Check(Session(api.Route(Get("/api/xpLevel/xpLimitsData/", ("level", "2")))).ToString() == Session(api.Route(Get("/api/xp_level/xp_limits_data/", ("level", "2")))).ToString(),
        "level limits are the same at both addresses");
    using var central = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    CentralKey.Current = central;
    WebApi Server(AccountMode mode) => new() { ServerInfo = new ServerInfo { PublicUrl = "https://Example.com/", Accounts = mode }, SessionJson = (_, _, _, _, _) => "{}" };
    (int Profile, string? Name) Joined(ApiResponse response) =>
        response.Status == 200 ? SessionTokens.Find(JsonDocument.Parse(response.Body).RootElement.GetProperty("token").GetString()) : (0, null);
    WebApi optional = Server(AccountMode.Optional);
    string ticket = Tickets.Issue(central, 77, "Nightus", "https://example.com");
    Check(Joined(optional.Route(Get("/session", ("mode", "play"), ("ticket", ticket)))) == (first, "Nightus"),
        "a ticket signs the account in and takes over the profile with its name");
    Check(optional.Route(Get("/session", ("mode", "play"), ("ticket", ticket))).Status == 403, "a ticket works only once");
    var hosting = new WebApi { ServerInfo = new ServerInfo { Accounts = AccountMode.Offline }, SessionJson = (_, _, _, _, _) => "{}" };
    ApiRequest host = Get("/api/tunnel/host", ("code", "JWXJFM"), ("ticket", ticket)) with { Method = "POST" };
    Check(hosting.Route(host with { Local = false }).Status == 403 && !FriendHints.Knows(1), "only this computer says which account hosts");
    Check(hosting.Route(host with { Local = true }).Status == 200 && FriendHints.Knows(1),
        "the host's account is known, so friend requests with guests reach the friends list");
    Check(optional.Route(Get("/session", ("mode", "play"), ("ticket", Tickets.Issue(central, 78, "Other", "https://evil.example")))).Status == 403,
        "a ticket made for another server does not work here");
    Check(optional.Route(Get("/session", ("mode", "play"), ("name", "nightus"))).Status == 403, "a name that belongs to an account needs that account");
    Check(Joined(optional.Route(Get("/session", ("mode", "play"), ("name", "Guest")))).Name == "Guest", "players without an account still get in with a free name");
    Check(optional.Route(Get("/session", ("mode", "play"))).Status == 403, "a remote player without a name never gets the owner's profile");
    Check(Server(AccountMode.Online).Route(Get("/session", ("mode", "play"), ("name", "Guest"))).Status == 403, "an online server needs an account");
    Check(Server(AccountMode.Offline).Route(Get("/session", ("mode", "play"), ("name", "nightus"))).Status == 200, "an offline server takes any name");
    bool Claimed(WebApi server, string name) => JsonDocument.Parse(server.Route(Get("/api/name", ("name", name))).Body).RootElement.GetProperty("claimed").GetBoolean();
    Check(Claimed(optional, "NIGHTUS") && !Claimed(optional, "Guest"), "launchers can ask whether a name belongs to an account");
    Check(!Claimed(optional, "Nobody123") && profiles.Named("Nobody123") is null, "asking about a name does not make a profile");
    Check(!Claimed(Server(AccountMode.Offline), "nightus"), "on an offline server no name is taken");
    using (JsonDocument online = JsonDocument.Parse(Server(AccountMode.Online).Route(Get("/api/server")).Body))
        Check(online.RootElement.GetProperty("features").EnumerateArray().Select(feature => feature.GetString()).Contains("accounts-required"),
            "an online server tells launchers that an account is required");
    System.Net.IPAddress stranger = System.Net.IPAddress.Parse("203.0.113.9"), neighbour = System.Net.IPAddress.Parse("198.51.100.4");
    Access.Shared = true;
    Access.RemoteEdit = false;
    GameMode publicMode = GameMode.Edit;
    var publicServer = new WebApi { ServerInfo = new ServerInfo { PublicUrl = "https://example.com", JoinWorld = 7 }, SessionJson = (_, mode, _, _, _) => { publicMode = mode; return "{}"; } };
    publicServer.Route(Get("/session", ("mode", "edit"), ("name", "Builder")) with { From = stranger });
    Check(publicMode == GameMode.Play, "a stranger asking a public server for the editor plays instead");
    Check(!Access.MayEdit(stranger, null) && Access.MayEdit(System.Net.IPAddress.Loopback, null), "only the server's own machine and its admins edit a public server");
    Check(publicServer.Route(Get("/api/worlds") with { From = stranger }).Status == 403, "a public server keeps world management from strangers without any proxy rule");
    Check(publicServer.Route(Get("/shutdown") with { From = stranger }).Status == 403, "a stranger cannot shut a public server down");
    Check(api.Route(Get("/api/worlds/delete", ("id", "7")) with { Method = "POST", Origin = "https://evil.example" }).Status == 403, "a web page cannot manage the local server");
    Check(!Access.MayClaim(first, stranger, null), "a stranger cannot take an account's profile by its number");
    Check(!Access.MayClaim(profiles.ForName("Other"), stranger, SessionTokens.Issue(profiles.ForName("Guest"), "Guest")), "a signed in player keeps the profile of the session");
    string owned = Tickets.Issue(central, 79, "Owner2", "https://example.com");
    int owner = Joined(publicServer.Route(Get("/session", ("mode", "play"), ("ticket", owned)) with { From = stranger })).Profile;
    Check(owner > 0 && Access.MayClaim(owner, stranger, null) && !Access.MayClaim(owner, neighbour, null),
        "an old client keeps the profile its session was issued to, and only from that address");
    Access.Shared = false;
    Access.RemoteEdit = true;
    string bundles = Path.Combine(Path.GetTempPath(), "openkogama-contract-" + Guid.NewGuid());
    AssetCache.Offline = true;
    var cache = new AssetCache("https://cdn.invalid/", bundles);
    Check(cache.Get("/etc/hostname") is null && cache.Get("a/../../x") is null && cache.Get("C:/Windows/win.ini") is null,
        "bundle paths never leave the bundle folder");
    AssetCache.Offline = false;
    CentralKey.Current = null;
    Console.WriteLine($"{checks} contract checks passed.");
}
finally
{
    if (Directory.Exists(music)) Directory.Delete(music, recursive: true);
    File.Delete(image);
    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    File.Delete(accounts);
}

sealed class TestWorlds : IWorldStore
{
    public int Reads;
    public List<WorldInfo> List() { Reads++; return [new WorldInfo(9, "Entry", 1, "", null, null)]; }
    public StoredWorld? World(int id) => id is 7 or 9 ? new StoredWorld(id, "Entry", 1, []) : null;
    public byte[]? Published(int id) => null;
    public List<byte[]> PlayStates(int id) => [];
    public int Create(string name, int owner, byte[] data) => throw new NotSupportedException();
    public void SaveWorld(StoredWorld world) => throw new NotSupportedException();
    public void Publish(int id, byte[] data) => throw new NotSupportedException();
    public void SavePlayState(int id, byte[] data) => throw new NotSupportedException();
    public void MarkPlayed(int id) => throw new NotSupportedException();
    public bool Rename(int id, string name) => false;
    public bool Platformer(int id) => false;
    public bool SetPlatformer(int id, bool platformer) => false;
    public bool Delete(int id) => false;
}

sealed class TestImages : IImageStore
{
    public byte[]? Image(int type, int id) => null;
    public void SaveImage(int type, int id, byte[] data) => throw new NotSupportedException();
    public void DeleteImage(int type, int id) => throw new NotSupportedException();
}
