using OpenKogama.Kogama;
using OpenKogama.Photon;
using OpenKogama.Storage;
using OpenKogama.World;

namespace OpenKogama.Game;

public sealed partial class Session
{
    const string LegacyPath = "worlds/default.kgmap";
    static readonly string TemplatePath = Templates.DefaultPath;
    static readonly string EditorPath = Path.Combine(AppContext.BaseDirectory, "data", "maps", "avatar-editor.kgmap");
    const long PlaySaveInterval = 60_000;

    readonly List<Player> _players = [];
    readonly int[] _avatarPrototypes;
    readonly int? _worldId;
    long _playSavedAt = Environment.TickCount64;
    const int SaveCostShare = 10;
    public static long QuietBeforeSave { get; set; } = 10_000;
    public static long LongestUnsaved { get; set; } = 60_000;
    long _editSavedAt;
    long _editSaveCost;
    const long WarnEveryMs = 60_000;
    const string WarnColor = "#FF6B6B";
    const string SavedColor = "#7BD88F";
    long _warnedAt = -WarnEveryMs;
    bool _saveFailing;
    byte[]? _mood;
    byte[]? _savedMood;

    public Session(GameWorld world, int? worldId, string name = "", bool play = false)
    {
        Play = play;
        World = world;
        _worldId = worldId;
        Name = name;
        if (worldId is int id) _mood = _savedMood = Stores.Worlds.Mood(id, play);
        foreach (WorldObject obj in World.ToSnapshot().Objects)
            World.Modify(obj.Id, RuntimeDefaults.Reset);
        AntiCheat.Disown(World);
        _avatarPrototypes = Avatar.AddPrototypes(World);
        AvatarClasses.AddPreviews(World);
        if (play) WorldMarkers.Hide(World);
        Logic = new Logic(this);
        Theme = new WorldTheme(this);
        Logic.ResetAll();
        Teams = new Teams(this);
        Foes = new Foes(this);
        Doors = new Doors(this);
        Round = new Round(this);
        GamePasses = new GamePasses(this, worldId is not null);
        if (worldId is not null && World.FindFirst(WorldObjectType.GameBoosterDataObject) is null)
            World.Add(new WorldObject { Id = World.NewObjectId(), ParentId = World.RootId, Type = WorldObjectType.GameBoosterDataObject, Owner = -1 });
        if (World.FindFirst(WorldObjectType.GameBoosterDataObject) is { } boosters)
            World.Modify(boosters.Id, DropEmptyBoosters);
    }

    static void DropEmptyBoosters(WorldObject boosters)
    {
        const string Prototypes = "GameBoosterPrototypeSetting";
        if (boosters.Data.Find(pair => pair.Key == Prototypes).Value is not List<(string Key, PackedType Type, object Value)> settings) return;
        settings.RemoveAll(pair => pair.Value is List<(string Key, PackedType Type, object Value)> booster && !booster.Exists(entry => entry.Key == "sk"));
        if (settings.Count == 0) boosters.Data.RemoveAll(pair => pair.Key == Prototypes);
    }

    public string Name { get; }
    public int? WorldId => _worldId;
    public bool Play { get; }
    public static bool KeepPlayChanges { get; set; }
    public bool Primary { get; set; } = true;
    public bool Held { get; set; }
    public bool Published => _worldId is int id && Stores.Worlds.Published(id) is not null;
    public long Since { get; } = Environment.TickCount64;

    public byte[]? Mood
    {
        get => _mood;
        set
        {
            _mood = value;
            World.MarkChanged();
        }
    }
    public Func<int> Clock { get; private set; } = () => Environment.TickCount;
    public Logic Logic { get; }
    public WorldTheme Theme { get; }
    public Teams Teams { get; }
    public Round Round { get; }
    public GamePasses GamePasses { get; }

    public GameWorld World { get; }
    public Triggers Triggers { get; } = new();
    public IReadOnlyList<Player> Players
    {
        get { lock (_players) return [.. _players]; }
    }

    public void Begin(Func<int> clock)
    {
        Clock = clock;
        if (Play && World.FindFirst(WorldObjectType.RoundCube) is not null) Round.Start();
    }

    public Player Add(PhotonPeer peer, bool buildAvatar = true)
    {
        int avatarId = -1;
        if (buildAvatar)
        {
            List<WorldObject> avatar = Avatar.Build(World, peer.Id, World.RootId, _avatarPrototypes);
            foreach (WorldObject obj in avatar) World.Add(obj);
            avatarId = avatar[0].Id;
        }

        Player player = new(peer, peer.Id, avatarId) { Team = Teams.Default };
        lock (_players) _players.Add(player);
        return player;
    }

    public void AddBuildAvatar(Player player)
    {
        if (Play || player.AvatarId < 0 || player.BuildAvatarId >= 0) return;

        List<WorldObject> avatar = Avatar.Build(World, player.Actor, World.RootId, _avatarPrototypes, WorldObjectType.BuildModeAvatar);
        foreach (WorldObject obj in avatar) World.Add(obj);
        player.BuildAvatarId = avatar[0].Id;
        player.ActiveSpawnRole = player.BuildAvatarId;
        World.Modify(player.AvatarId, obj => obj.SetRuntime("spawnRoleModeType", PackedType.Int32, Avatar.Hidden));
    }

    public List<Snapshot> AvatarSnapshots(Player player)
    {
        int[] roots = player.BuildAvatarId >= 0 ? [player.AvatarId, player.BuildAvatarId] : [player.AvatarId];
        return [.. roots.Select(World.SubtreeSnapshot).Select(avatar =>
            avatar with { Prototypes = [.. avatar.Prototypes.Where(prototype => !_avatarPrototypes.Contains(prototype.Id))] })];
    }

    public int BodyOf(int avatarId) =>
        World.Subtree(avatarId).Find(obj => obj.Type == WorldObjectType.Blueprint && obj.ParentId == avatarId)?.Id ?? -1;

    public void LoadAvatar(Player player)
    {
        if (Bodies.Count > 0) return;

        int avatar = Stores.Profiles.ActiveAvatar(player.ProfileId);
        foreach (int role in new[] { player.AvatarId, player.BuildAvatarId })
            if (BodyOf(role) is int body and >= 0 && player.DressedBodies.Add(body))
            {
                Dress(body, avatar);
                Avatar.OwnParts(World, body, _avatarPrototypes);
            }
    }

    void Dress(int bodyId, int avatar) => Avatar.Dress(World, bodyId, avatar);

    public void SaveEditedAvatar(Player player)
    {
        int saved = 0;
        foreach ((int bodyId, int avatar) in BodyAvatars)
        {
            List<AvatarPart> parts = Avatar.ReadParts(World, bodyId);
            if (StartParts.TryGetValue(bodyId, out List<AvatarPart>? start))
                parts = [.. parts.Where(part => !start.Exists(old => old.Bone == part.Bone && old.Scale == part.Scale && old.Cubes == part.Cubes))];
            if (parts.Count == 0) continue;
            Stores.Profiles.SaveAvatar(avatar, parts);
            saved++;
        }
        Console.WriteLine($"profile {player.ProfileId}: {saved} of {BodyAvatars.Count} avatars saved");
    }

    public int AvatarOfBody(int bodyId, int profile) =>
        BodyAvatars.TryGetValue(bodyId, out int avatar) ? avatar : Stores.Profiles.ActiveAvatar(profile);

    public Snapshot ResetEditorBody(int oldBodyId, int actor)
    {
        int avatar = BodyAvatars[oldBodyId];
        int bodyId;

        if (Stores.Profiles.AvatarSource(avatar) is int source && AvatarShop.Find(source) is { } original)
        {
            bodyId = World.Insert(original.Snapshot(actor), World.RootId).Objects.First(obj => obj.ParentId == World.RootId).Id;
        }
        else
        {
            List<WorldObject> body = Avatar.BuildBody(World, actor, World.RootId, Avatar.AddPrototypes(World));
            foreach (WorldObject obj in body) World.Add(obj);
            bodyId = body[0].Id;
        }

        Avatar.WearAccessories(World, bodyId, Stores.Profiles.Accessories(avatar));
        World.Remove(oldBodyId);
        BodyAvatars.Remove(oldBodyId);
        Bodies[Bodies.IndexOf(oldBodyId)] = bodyId;
        BodyAvatars[bodyId] = avatar;
        Stores.Profiles.SaveAvatar(avatar, Avatar.ReadParts(World, bodyId));
        return World.SubtreeSnapshot(bodyId);
    }

    public int AddEditorBody(Snapshot snapshot, int avatar)
    {
        Snapshot added = World.Insert(snapshot, World.RootId);
        int bodyId = added.Objects.First(obj => obj.ParentId == World.RootId).Id;
        Bodies.Add(bodyId);
        BodyAvatars[bodyId] = avatar;
        return bodyId;
    }

    public PlanetOwnership OwnershipOf(Player player)
    {
        if (_worldId is not int id) return PlanetOwnership.Owner;
        int owner = Stores.Worlds.World(id)?.Owner ?? 0;
        return owner == 0 || owner == player.ProfileId ? PlanetOwnership.Owner : PlanetOwnership.None;
    }

    public Player? For(PhotonPeer peer) => Players.FirstOrDefault(p => p.Peer == peer);

    public void Remove(Player player)
    {
        lock (_players) _players.Remove(player);
        World.Remove(player.AvatarId);
        if (player.BuildAvatarId >= 0) World.Remove(player.BuildAvatarId);
        foreach (int role in player.ClassAvatars.Values) World.Remove(role);
        foreach (WorldObject held in World.ToSnapshot().Objects.Where(obj => obj.Owner == player.Actor))
        {
            World.Modify(held.Id, obj => obj.Owner = null);
            var released = new EventData((byte)EventCode.TransferOwnership)
            {
                Parameters =
                {
                    [(byte)ParameterKey.WorldObjectID] = held.Id,
                    [(byte)ParameterKey.OwnerActorNr] = 0,
                    [(byte)ParameterKey.FinalizeTransform] = false,
                },
            };
            foreach (Player other in Players)
                if (other.InWorld) other.Peer.Send(released);
        }
    }

    public int[] AvatarPrototypes => _avatarPrototypes;

    public void ActivateRole(Player player, int role, float[]? position = null, float[]? rotation = null)
    {
        WorldObject? previous = World.Find(player.ActiveSpawnRole);
        position ??= player.LastPosition ?? previous?.Position ?? [.. World.Spawn];
        rotation ??= player.LastRotation ?? previous?.Rotation ?? [0f, 0f, 0f, 1f];
        player.ActiveSpawnRole = role;

        var activate = new EventData((byte)EventCode.SetActiveSpawnRole)
        {
            Parameters =
            {
                [(byte)ParameterKey.ActorNr] = player.Actor,
                [(byte)ParameterKey.Id] = role,
                [(byte)ParameterKey.PosX] = position[0],
                [(byte)ParameterKey.PosY] = position[1],
                [(byte)ParameterKey.PosZ] = position[2],
                [(byte)ParameterKey.RotX] = rotation[0],
                [(byte)ParameterKey.RotY] = rotation[1],
                [(byte)ParameterKey.RotZ] = rotation[2],
                [(byte)ParameterKey.RotW] = rotation[3],
            },
        };
        foreach (Player other in Players)
            if (other.SpawnRoles && (other == player || other.Saw(player.Actor)))
                other.Peer.Send(activate);
    }

    public static Session CharacterEditor(int actor, int profile)
    {
        GameWorld world = GameWorld.Load(EditorPath);
        var session = new Session(world, null);
        int[] prototypes = Avatar.AddPrototypes(world);

        Stores.Profiles.ActiveAvatar(profile);
        foreach (StoredAvatar avatar in Stores.Profiles.Avatars(profile).OrderByDescending(avatar => avatar.Active))
        {
            List<WorldObject> body = Avatar.BuildBody(world, actor, world.RootId, prototypes);
            foreach (WorldObject obj in body) world.Add(obj);
            session.Bodies.Add(body[0].Id);
            session.BodyAvatars[body[0].Id] = avatar.Id;
            session.Dress(body[0].Id, avatar.Id);
            session.StartParts[body[0].Id] = Avatar.ReadParts(world, body[0].Id);
        }

        return session;
    }

    public List<int> Bodies { get; } = [];
    public Dictionary<int, int> BodyAvatars { get; } = [];
    public Dictionary<int, List<AvatarPart>> StartParts { get; } = [];

    public bool SaveIfChanged(bool force = false)
    {
        if (_worldId is not int id) return true;
        if (Play)
        {
            if (!KeepPlayChanges || !Primary || !force && Environment.TickCount64 - _playSavedAt < PlaySaveInterval) return true;
            _playSavedAt = Environment.TickCount64;
        }
        else if (!force && !DueForSave()) return true;
        if (!World.TakeChanged()) return true;
        if (!World.HasRootGroup)
        {
            Console.WriteLine($"world {id}: not saved, it has no root group");
            return true;
        }

        try
        {
            if (Play)
            {
                byte[] data = World.ToPlayData();
                GameWorld.FromData(Name, null, [data], runtimeEvents: true);
                Stores.Worlds.SavePlayState(id, data);
                Console.WriteLine($"world {id} play changes saved");
            }
            else
            {
                long started = Environment.TickCount64;
                BytePackerWriter data = World.PackData();
                Stores.Worlds.SaveWorld(id, Name, 0, data);
                if (_mood is var mood && mood != _savedMood)
                {
                    Stores.Worlds.SetMood(id, mood);
                    _savedMood = mood;
                }
                WorldBackups.Keep(id, data);
                _editSavedAt = Environment.TickCount64;
                _editSaveCost = _editSavedAt - started;
                Console.WriteLine($"world {id} saved in {_editSaveCost} ms");
            }
            if (_saveFailing) TellAdmins($"World {id} is saved again.", SavedColor, force: true);
            _saveFailing = false;
            return true;
        }
        catch (Exception error)
        {
            World.MarkChanged();
            _saveFailing = true;
            Console.WriteLine($"world {id}: save failed, {error.Message}");
            TellAdmins($"World {id} could not be saved ({error.Message}). The changes stay on the server and it keeps trying, do not shut it down.", WarnColor);
            return false;
        }
    }

    bool DueForSave()
    {
        long now = Environment.TickCount64;
        if (now - _editSavedAt < _editSaveCost * SaveCostShare) return false;
        return now - World.ChangedAt >= QuietBeforeSave || now - World.DirtySince >= LongestUnsaved;
    }

    void TellAdmins(string text, string color, bool force = false)
    {
        if (!force && Environment.TickCount64 - _warnedAt < WarnEveryMs) return;
        _warnedAt = Environment.TickCount64;
        foreach (Player player in Players)
            if (Plugins.PluginHost.Admin(player)) ServerChat.Message(player, text, color);
    }

    public static Session? Open(int id, bool play)
    {
        if (Stores.Worlds.World(id) is not { } stored) return null;

        Stores.Worlds.MarkPlayed(id);
        if (play && KeepPlayChanges)
            foreach (byte[] saved in Stores.Worlds.PlayStates(id))
            {
                try
                {
                    GameWorld world = GameWorld.FromData(stored.Name, null, [saved], runtimeEvents: true);
                    if (world.HasRootGroup) return new Session(world, id, stored.Name, play);
                    Console.WriteLine($"world {id}: saved play changes have no root group, skipped");
                }
                catch (Exception error)
                {
                    Console.WriteLine($"world {id}: saved play changes unreadable, {error.Message}");
                }
            }

        byte[] data = play ? Stores.Worlds.Published(id) ?? stored.Data : stored.Data;
        return new Session(GameWorld.FromData(stored.Name, null, [data]), id, stored.Name, play);
    }

    public void Publish()
    {
        if (Play || _worldId is not int id || !World.HasRootGroup) return;
        SaveIfChanged(force: true);
        Stores.Worlds.Publish(id, World.ToData());
        Console.WriteLine($"world {id} published");
    }

    public static int CreateWorld(string name, string? template = null) =>
        Stores.Worlds.Create(name, 0, Templates.Create(template).ToData());

    public static int ImportWorld(string name, byte[] file, string? client = null)
    {
        if (RegamaFile.Read(file, RegamaFile.Planet) is (var title, Snapshot planet)
            && planet.Objects.Any(obj => obj.ParentId == -1 && obj.Type == WorldObjectType.Group))
            (name, file) = (title ?? name, WorldSerializer.Write(planet));

        GameWorld world = WorldConverter.Import(file, client, out Dictionary<int, int> dropped);
        int id = Stores.Worlds.Create(KgmapFile.Title(file) ?? name, 0, world.ToData());

        string skipped = string.Join(", ", dropped.Select(pair => $"type {pair.Key} x{pair.Value}"));
        Console.WriteLine($"world {id} imported for {client ?? "2015"}: {world.ToSnapshot().Objects.Count} objects" + (skipped.Length > 0 ? $", dropped {skipped}" : ""));
        return id;
    }

    public static void EnsureDefaultWorld()
    {
        if (Stores.Worlds.List().Count > 0) return;

        GameWorld world = WorldConverter.LoadMap(File.Exists(LegacyPath) ? LegacyPath : TemplatePath);
        Stores.Worlds.Create("My World", 0, world.ToData());
    }
}
