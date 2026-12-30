using OpenKogama.Photon;

namespace OpenKogama.Game;

public sealed class Player(PhotonPeer peer, int actor, int avatarId)
{
    public PhotonPeer Peer => peer;
    public int Actor => actor;
    public int AvatarId { get; set; } = avatarId;
    public int BuildAvatarId { get; set; } = -1;
    public HashSet<int> DressedBodies { get; } = [];
    public Dictionary<int, int> ClassAvatars { get; } = [];
    public int ActiveSpawnRole { get; set; } = avatarId;
    public float[]? LastPosition { get; set; }
    public int ClassicAvatarId { get; set; } = -1;
    public float[]? LastRotation { get; set; }
    public bool InWorld { get; set; }
    public string ClientVersion { get; set; } = Kogama.Protocols.ClientProtocols.ServerVersion;
    public GameMode Mode { get; set; } = GameMode.Edit;
    public string Build { get; set; } = Kogama.Protocols.ClientProtocols.ServerVersion;
    public string? Unity { get; set; }
    public bool Regama => ClientEngines.Regama(Build, Unity);
    public bool RecentRegama { get; set; }
    public bool UploadsSounds { get; set; }
    public bool DrawsStones { get; set; }
    public IReadOnlyList<Item> RegamaItems => Regama ? Items.ForRegama(RecentRegama) : [];
    public bool Browser => peer.IsWebSocket && !Reauths.Desktop(Token);

    public int ProfileId { get; set; } = actor;
    public Team Team { get; set; }
    public int Level => Leveling.LevelOf(ProfileId);
    public byte BuildTarget { get; set; } = 1;
    public DateTime? BoostSince { get; set; }
    public long? NextFreeSpin { get; set; }
    public int? PendingReward { get; set; }
    public int? SoundEmitter { get; set; }
    public float[]? PlacementScale { get; set; }
    public string? Nickname { get; set; }
    public string? Account { get; set; }
    public string? Token { get; set; }
    public string? Language { get; set; }
    public int? ReauthTries { get; set; }
    public bool ReportsTeleporters { get; set; }
    public string Username => Nickname ?? $"Player{actor}";
    public string Region => "en_US";

    const int MaxUpload = 16 * 1024 * 1024;

    readonly HashSet<int> _seen = [];
    readonly MemoryStream _upload = new();
    int _uploadId = -1;

    public void Receive(int id, byte[] chunk)
    {
        lock (_upload)
        {
            if (id != _uploadId || _upload.Length + chunk.Length > MaxUpload)
            {
                _upload.SetLength(0);
                _uploadId = id;
            }
            _upload.Write(chunk);
        }
    }

    public byte[]? TakeUpload()
    {
        lock (_upload)
        {
            byte[]? data = _upload.Length > 0 ? _upload.ToArray() : null;
            _upload.SetLength(0);
            _uploadId = -1;
            return data;
        }
    }

    public void Sees(int other)
    {
        lock (_seen) _seen.Add(other);
    }

    public bool Saw(int other)
    {
        lock (_seen) return _seen.Contains(other);
    }

    public IEnumerable<(Kogama.ParameterKey Key, object Value)> Info() =>
    [
        (Kogama.ParameterKey.ProfileID, ProfileId),
        (Kogama.ParameterKey.Username, Username),
        (Kogama.ParameterKey.RegionCode, Region),
        (Kogama.ParameterKey.TeamID, (int)Team),
        (Kogama.ParameterKey.Level, Level),
        (Kogama.ParameterKey.ClientBuildTarget, BuildTarget),
        (Kogama.ParameterKey.IsActorReady, Ready),
        (Kogama.ParameterKey.AvatarStatus, (byte)Kogama.PlayerGameState.Normal),
        (Kogama.ParameterKey.UserProfileData, ProfileData()),
        (Kogama.ParameterKey.PlayerPlanetData, PlanetSummary),
    ];

    public string PlanetSummary { get; set; } = """{"highScoreGamePoints":0,"gamePassTier":0}""";

    public string ProfileData() => System.Text.Json.JsonSerializer.Serialize(new
    {
        IsAdmin = false,
        UserName = Username,
        Gold = Storage.Stores.Profiles.Gold(ProfileId),
        SubscriptionData = new { SubscriptionType = 0 },
    });

    public bool LinkState => NativeSince(LinkStateVersion) && !NativeSince(StatelessLinksVersion);
    public bool LogicFrames => peer.Translator is Kogama.Protocols.OperationRemap remap && remap.Knows(Kogama.EventCode.LogicFrame);
    public bool LogicSteps => LogicFrames && NativeSince(LogicStepsVersion);
    public bool ObjectLinkState => NativeSince(ObjectLinkStateVersion) && !NativeSince(StatelessLinksVersion);
    public bool LinkEvents => NativeSince(StatelessLinksVersion);
    public bool Ready { get; set; }
    public Api.Overhead Overhead { get; set; } = Api.Overhead.All;
    public bool AdminMessages => NativeSince(AdminMessagesVersion);
    public bool ChatKinds => NativeSince(ChatKindsVersion);
    public bool AccessoryQueries => NativeSince(AccessoryQueriesVersion);
    public bool WaitsForQueryReady => !NativeSince(ImmediateQueriesVersion);
    public bool ModernAccessories => peer.Translator is Kogama.Protocols.OperationRemap remap && remap.Knows(Kogama.OperationCode.RequestAccessoryData);
    public bool Legacy => peer.Translator is Kogama.Protocols.LegacyTranslator;
    public static Func<int, string?> ActorName { get; set; } = _ => null;
    public bool RichText => peer.Protocol != PhotonProtocol.Protocol15 && peer.Translator is not Kogama.Protocols.LegacyTranslator;
    public bool Notifications => peer.Translator is Kogama.Protocols.OperationRemap remap && remap.Knows(Kogama.EventCode.NotificationEvent);
    public bool SeesNpcs => peer.Protocol != PhotonProtocol.Protocol15 && peer.Translator is not Kogama.Protocols.LegacyTranslator;
    public bool ShortRoundStates => peer.Translator is Kogama.Protocols.OperationRemap remap && remap.ShortStates;
    public bool ReadyEvents => peer.Translator is Kogama.Protocols.OperationRemap remap && remap.Knows(Kogama.ParameterKey.IsActorReady);
    public bool ServerExperience => peer.Translator is Kogama.Protocols.OperationRemap remap && remap.Knows(Kogama.EventCode.XPReward);
    public bool SpawnRoles => peer.Translator is Kogama.Protocols.OperationRemap remap && remap.Knows(Kogama.EventCode.SetupUserPlayMode);
    public DateTime? PlayingSince { get; set; }
    public HashSet<int>? JoinedOn { get; set; }

    public StreamingAssetCatalog Streaming => ClientContent.Streaming(peer, this);

    public object WorldFormat => (LinkState, ObjectLinkState, ModernAccessories, SpawnRoles, Streaming, Regama);

    public bool Silver => peer.Translator is not Kogama.Protocols.OperationRemap remap || remap.Knows(Kogama.ParameterKey.SilverAmount);

    public string SpawnRoleData() => System.Text.Json.JsonSerializer.Serialize(new
    {
        activeSpawnRole = ActiveSpawnRole,
        spawnRoleAvatarIds = (Mode == GameMode.CharacterEditor ? new[] { BuildAvatarId } : new[] { AvatarId, BuildAvatarId }).Where(id => id >= 0).Concat(ClassAvatars.Values),
    });

    public bool ExtraRole(int id) => id == BuildAvatarId || ClassAvatars.ContainsValue(id);

    public int PlayAvatar => ClassAvatars.ContainsValue(ActiveSpawnRole) ? ActiveSpawnRole : AvatarId;

    public bool Owns(int avatar) => avatar == AvatarId || ClassAvatars.ContainsValue(avatar);

    public string SpawnRoleMetaData()
    {
        var roles = new Dictionary<string, int>();
        if (Mode != GameMode.CharacterEditor) roles["DefaultPlayModeSpawnRole"] = AvatarId;
        if (Mode != GameMode.Play) roles["BuildModeSpawnRole"] = BuildAvatarId >= 0 ? BuildAvatarId : AvatarId;
        return System.Text.Json.JsonSerializer.Serialize(new { spawnRolesDefaultTypeWoIDMap = roles });
    }

    static readonly Version LinkStateVersion = new(1, 30);
    static readonly Version ObjectLinkStateVersion = new(1, 32, 4);
    static readonly Version StatelessLinksVersion = new(1, 42, 6);
    static readonly Version LogicStepsVersion = new(1, 42, 10);
    static readonly Version AdminMessagesVersion = new(1, 33);
    static readonly Version ChatKindsVersion = new(1, 81, 2);
    static readonly Version AccessoryQueriesVersion = new(2, 3);
    static readonly Version ImmediateQueriesVersion = new(1, 34);
    const string HealRayTarget = "S";
    const int NoHealRayTarget = -1;

    bool NativeSince(Version since) => peer.Translator is not Kogama.Protocols.LegacyTranslator && Version.TryParse(ClientVersion, out Version? version) && version >= since;

    public byte[] WorldData(World.Snapshot snapshot, bool package = false)
    {
        if (!SpawnRoles) snapshot = Without(Without(snapshot, obj => obj.Type == World.WorldObjectType.BuildModeAvatar), obj => obj.Type == World.WorldObjectType.Avatar && obj.Transient);
        else if (Mode == GameMode.CharacterEditor) snapshot = Without(snapshot, obj => obj.Type == World.WorldObjectType.Avatar);
        else snapshot = snapshot with { Objects = [.. snapshot.Objects.Select(WithoutLaser)] };
        snapshot = snapshot with { Objects = [.. snapshot.Objects.Select(obj => AntiCheat.TextObject(SoundEmitters.For(this, AvatarModifiers.For(this, Accessories.For(this, WithoutIdleHealRay(obj))))))] };
        if (Legacy) snapshot = snapshot with { Objects = [.. snapshot.Objects.Select(Named)] };
        if (peer.Translator is Kogama.Protocols.OperationRemap && Kogama.Protocols.ProtocolTable.For(ClientVersion).StateTypes is { Count: > 0 } types)
            snapshot = snapshot with { Objects = [.. snapshot.Objects.Select(obj => World.LegacyWorld.Retyped(obj, types))] };
        if (peer.Translator is RegamaTranslator) snapshot = RegamaTranslator.ForClient(snapshot);
        return World.WorldSerializer.Write(snapshot, linkState: LinkState, objectLinkState: ObjectLinkState, events: !package);
    }

    static bool Holds(IEnumerable<(string Key, World.PackedType Type, object Value)> item, Kogama.AvatarItemType held) =>
        item.FirstOrDefault(pair => pair.Key == "type").Value is { } type && Convert.ToInt32(type) == (int)held;

    static World.WorldObject Named(World.WorldObject obj)
    {
        if (obj.Type != World.WorldObjectType.Avatar || obj.Owner is not int actor || ActorName(actor) is not string name
            || obj.Data.Any(pair => pair.Key == "ownerUserName"))
            return obj;

        return new World.WorldObject
        {
            Id = obj.Id,
            ParentId = obj.ParentId,
            ItemId = obj.ItemId,
            Type = obj.Type,
            Position = obj.Position,
            Rotation = obj.Rotation,
            Scale = obj.Scale,
            Data = [.. obj.Data, ("ownerUserName", World.PackedType.String, name), ("actorNr", World.PackedType.Int32, actor)],
            Owner = obj.Owner,
            PreviewOwner = obj.PreviewOwner,
            Runtime = obj.Runtime,
            Transient = obj.Transient,
        };
    }

    static List<(string Key, World.PackedType Type, object Value)>? CurrentItem(World.WorldObject obj) =>
        obj.Runtime.Find(pair => pair.Key == "currentItem").Value as List<(string Key, World.PackedType Type, object Value)>;

    static World.WorldObject WithoutLaser(World.WorldObject obj) =>
        obj.Type == World.WorldObjectType.Avatar && CurrentItem(obj) is { } item && Holds(item, Kogama.AvatarItemType.LaserPointer)
            ? WithItem(obj, [("type", World.PackedType.Int32, (int)Kogama.AvatarItemType.Hand)])
            : obj;

    static World.WorldObject WithoutIdleHealRay(World.WorldObject obj) =>
        CurrentItem(obj) is { } item && Holds(item, Kogama.AvatarItemType.HealRay)
            && item.Any(pair => pair.Key == HealRayTarget && pair.Value is NoHealRayTarget)
            ? WithItem(obj, [.. item.Where(pair => pair.Key != HealRayTarget)])
            : obj;

    static World.WorldObject WithItem(World.WorldObject obj, List<(string Key, World.PackedType Type, object Value)> item) => new()
    {
        Id = obj.Id,
        ParentId = obj.ParentId,
        ItemId = obj.ItemId,
        Type = obj.Type,
        Position = obj.Position,
        Rotation = obj.Rotation,
        Scale = obj.Scale,
        Data = obj.Data,
        Owner = obj.Owner,
        PreviewOwner = obj.PreviewOwner,
        Runtime = [.. obj.Runtime.Where(pair => pair.Key != "currentItem"), ("currentItem", World.PackedType.Hashtable, item)],
        Transient = obj.Transient,
    };

    static World.Snapshot Without(World.Snapshot snapshot, Func<World.WorldObject, bool> hide)
    {
        var hidden = snapshot.Objects.Where(hide).Select(obj => obj.Id).ToHashSet();
        if (hidden.Count == 0) return snapshot;
        int count;
        do
        {
            count = hidden.Count;
            foreach (World.WorldObject obj in snapshot.Objects)
                if (hidden.Contains(obj.ParentId)) hidden.Add(obj.Id);
        }
        while (hidden.Count != count);
        return snapshot with { Objects = [.. snapshot.Objects.Where(obj => !hidden.Contains(obj.Id))] };
    }

    public bool Knows(World.Snapshot snapshot)
    {
        return peer.Translator is Kogama.Protocols.LegacyTranslator || snapshot.Objects.All(Knows);
    }

    public bool Knows(World.WorldObject obj) =>
        Regama && RecentRegama && obj.Type == World.WorldObjectType.ModelTransparency || Items.KnownBy(obj, Kogama.Protocols.ProtocolTable.For(ClientVersion));
}
