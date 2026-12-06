using System.Numerics;
using OpenKogama.Api;
using OpenKogama.Game;
using OpenKogama.Storage;

namespace OpenKogama.Plugins;

sealed class PluginWorld : IWorld
{
    Session? _session;
    WorldEditor? _editor;
    IWorldTheme _theme;
    readonly int _id;
    readonly string _name;
    readonly bool _play;

    public PluginWorld(Session session)
    {
        _session = session;
        _editor = new WorldEditor(session.World, session);
        _theme = new PluginWorldTheme(session);
        _id = session.WorldId ?? 0;
        _name = session.Name;
        _play = session.Play;
    }

    public void Detach()
    {
        _session = null;
        _editor = null;
        _theme = DetachedTheme.Instance;
    }

    public int Id => _id;
    public string Name => _name;
    public bool Play => _play;

    public bool Platformer
    {
        get => _session?.WorldId is int id && Stores.Worlds.Platformer(id);
        set
        {
            if (_session?.WorldId is int id)
                Stores.Worlds.SetPlatformer(id, value);
        }
    }

    public bool KeepOpen
    {
        get => _session?.Held == true;
        set
        {
            if (_session is { } session)
                PluginHost.Hold(session, value);
        }
    }

    public IReadOnlyList<IPlayer> Players => _session is { } session ? [.. session.Players.Select(player => PluginHost.PlayerOf(session, player))] : [];
    public IReadOnlyList<INpc> Npcs => _session is { } session ? [.. session.Npcs.Select(npc => new PluginNpc(session, npc))] : [];
    public IWorldTheme Theme => _theme;
    public IReadOnlyList<IWorldObject> Objects => _editor?.Objects ?? [];
    public IReadOnlyList<WorldLink> Links => _editor?.Links ?? [];
    public IReadOnlyList<WorldLink> ObjectLinks => _editor?.ObjectLinks ?? [];
    public ITerrain Terrain => _editor?.Terrain ?? DetachedTerrain.Instance;

    public ICubeModel? Model(int objectId) => _editor?.Model(objectId);

    public IWorldObject? Find(int id) => _editor?.Find(id);

    public IReadOnlyList<IWorldObject> Markers(string name) => _editor?.Markers(name) ?? [];

    public IWorldObject Add(string type, Vector3 position, IReadOnlyDictionary<string, object>? data = null, Quaternion? rotation = null, Vector3? scale = null, int? parentId = null) =>
        Editor.Add(type, position, data, rotation, scale, parentId);

    public IWorldObject? AddItem(string name, Vector3 position, Quaternion? rotation = null, int? parentId = null) =>
        _editor?.AddItem(name, position, rotation, parentId);

    public IWorldObject AddModel(Vector3 position, float cubeSize = 1f, Quaternion? rotation = null, int? parentId = null) =>
        Editor.AddModel(position, cubeSize, rotation, parentId);

    public IWorldObject? Clone(int id) => _editor?.Clone(id);

    public bool SetParent(int id, int parentId) => _editor?.SetParent(id, parentId) == true;

    public bool Remove(int id) => _editor?.Remove(id) == true;

    public bool Link(int from, int to) => _editor?.Link(from, to) == true;

    public bool Unlink(int from, int to) => _editor?.Unlink(from, to) == true;

    public bool LinkObjects(int from, int to) => _editor?.LinkObjects(from, to) == true;

    public bool UnlinkObjects(int from, int to) => _editor?.UnlinkObjects(from, to) == true;

    public bool? Powered(int id) => _session?.Logic.Powered(id);

    public bool Move(int id, Vector3 position, Quaternion? rotation = null, float seconds = 0) => _editor?.Move(id, position, rotation, seconds) == true;
    public bool Move(int id, Vector3 position, Quaternion? rotation, float seconds, bool save) => _editor?.Move(id, position, rotation, seconds, save) == true;
    public bool Glide(int id, Vector3 position, Quaternion rotation) => _editor?.Glide(id, position, rotation) == true;

    public bool SetData(int id, string key, object value) => _editor?.SetData(id, key, value) == true;

    public bool SetData(int id, IReadOnlyDictionary<string, object> values) => _editor?.SetData(id, values) == true;

    public bool SetSound(int id, ISound sound) => _editor?.SetSound(id, sound) == true;

    public INpc SpawnNpc(string name, Vector3 position, float yaw = 0, IPlayer? skinOf = null) =>
        SpawnNpc(name, position, yaw, skinOf?.Skin);

    public INpc SpawnNpc(string name, Vector3 position, float yaw, AvatarSkin? skin, float size = 1f, int level = 1)
    {
        Session session = Session;
        List<AvatarPart>? parts = skin?.Parts.Select(part => new AvatarPart { Bone = part.Bone, Scale = part.Scale, Cubes = part.Cubes }).ToList();
        List<WornAccessory>? accessories = skin?.Accessories.Select(worn => new WornAccessory(worn.Item, worn.Slot, worn.Offset, worn.Scale)).ToList();
        return new PluginNpc(session, session.AddNpc(name, [position.X, position.Y, position.Z], yaw, parts, accessories, size, level));
    }

    public bool LineOfSight(Vector3 from, Vector3 to) => _session?.LineOfSight(from, to) ?? true;

    public RayHit? Raycast(Vector3 from, Vector3 to) => _session is { } session ? Hit(session.Raycast(from, to)) : null;

    public RayHit? Raycast(Vector3 from, Vector3 to, IReadOnlyCollection<int> ignore) => _session is { } session ? Hit(session.Raycast(from, to, ignore)) : null;

    public bool IsSolid(int id) => _session?.IsSolid(id) ?? true;

    public bool SetSolid(int id, bool solid) => _session is { } session && session.World.Find(id) is not null && session.SetSolid(id, solid);

    public float? Cast(Vector3 origin, Vector3 direction, float distance, float radius = 0.1f) => _session?.Cast(origin, direction, distance, radius);

    public bool? PickupReady(int id) =>
        _session is { } session && session.World.Find(id) is { Type: World.WorldObjectType.PickupItemSpawner or World.WorldObjectType.PickupCubeGun } ? session.PickupReady(id) : null;

    static RayHit? Hit((Vector3 Point, Vector3 Normal, float Distance, int ObjectId, byte Material)? hit) =>
        hit is { } found ? new RayHit(found.Point, found.Normal, found.Distance, found.ObjectId, (Api.Material)found.Material) : null;

    public bool? Toggled(int id) => _session?.Logic.Toggled(id);

    public bool SetToggled(int id, bool on) => _session?.Logic.SetToggled(id, on) == true;

    public bool Press(int id) => _session?.Logic.Press(id) == true;

    public void Announce(string text, string? icon = null)
    {
        if (_session is { } session)
            session.Announce(text, icon, session.Players);
    }

    public void Notify(string text, bool brief = false)
    {
        foreach (Player player in _session?.Players ?? Array.Empty<Player>())
            ServerChat.Notify(player, text, brief);
    }

    public void Broadcast(string text, string? color = null)
    {
        foreach (Player player in _session?.Players ?? Array.Empty<Player>())
            ServerChat.Message(player, text, color);
    }

    Session Session => _session ?? throw new InvalidOperationException($"world {_id} is closed");

    WorldEditor Editor => _editor ?? throw new InvalidOperationException($"world {_id} is closed");

    sealed class DetachedTheme : IWorldTheme
    {
        public static readonly DetachedTheme Instance = new();

        public ITheme? Current => null;
        public ThemeSettings? Settings => null;
        public int? ObjectId => null;

        public float Time
        {
            get => 0f;
            set { }
        }

        public bool Set(GameTheme theme, ThemeSettings settings) => false;
        public bool Set(ITheme theme, ThemeSettings settings) => false;
        public bool Change(ThemeSettings settings) => false;
        public bool Remove() => false;
    }

    sealed class DetachedTerrain : ITerrain, ICubeEdit
    {
        public static readonly DetachedTerrain Instance = new();

        public int Count => 0;
        public Api.Cube? Get(int x, int y, int z) => null;
        public IReadOnlyList<(int X, int Y, int Z)> Positions() => [];
        public void Set(int x, int y, int z, byte material) { }
        public void Set(int x, int y, int z, Api.Material material) { }
        public void Set(int x, int y, int z, Api.Cube cube) { }
        public void Remove(int x, int y, int z) { }
        public int Fill(int x1, int y1, int z1, int x2, int y2, int z2, byte material) => 0;
        public void Clear() { }
        public ICubeEdit Edit() => this;
        public (int X, int Y, int Z) CubeAt(Vector3 position) => ((int)MathF.Floor(position.X), (int)MathF.Floor(position.Y), (int)MathF.Floor(position.Z));
        public void Dispose() { }
    }
}
