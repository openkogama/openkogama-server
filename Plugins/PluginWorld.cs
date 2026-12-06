using System.Numerics;
using OpenKogama.Api;
using OpenKogama.Game;
using OpenKogama.Storage;

namespace OpenKogama.Plugins;

sealed class PluginWorld(Session session) : IWorld
{
    readonly WorldEditor _editor = new(session.World, session);

    public int Id => session.WorldId ?? 0;
    public string Name => session.Name;
    public bool Play => session.Play;

    public bool Platformer
    {
        get => session.WorldId is int id && Stores.Worlds.Platformer(id);
        set
        {
            if (session.WorldId is int id)
                Stores.Worlds.SetPlatformer(id, value);
        }
    }

    public bool KeepOpen
    {
        get => session.Held;
        set => PluginHost.Hold(session, value);
    }

    public IReadOnlyList<IPlayer> Players => [.. session.Players.Select(player => PluginHost.PlayerOf(session, player))];
    public IReadOnlyList<INpc> Npcs => [.. session.Npcs.Select(npc => new PluginNpc(session, npc))];
    public IWorldTheme Theme { get; } = new PluginWorldTheme(session);
    public IReadOnlyList<IWorldObject> Objects => _editor.Objects;
    public IReadOnlyList<WorldLink> Links => _editor.Links;
    public IReadOnlyList<WorldLink> ObjectLinks => _editor.ObjectLinks;
    public ITerrain Terrain => _editor.Terrain;

    public ICubeModel? Model(int objectId) => _editor.Model(objectId);

    public IWorldObject? Find(int id) => _editor.Find(id);

    public IReadOnlyList<IWorldObject> Markers(string name) => _editor.Markers(name);

    public IWorldObject Add(string type, Vector3 position, IReadOnlyDictionary<string, object>? data = null, Quaternion? rotation = null, Vector3? scale = null, int? parentId = null) =>
        _editor.Add(type, position, data, rotation, scale, parentId);

    public IWorldObject? AddItem(string name, Vector3 position, Quaternion? rotation = null, int? parentId = null) =>
        _editor.AddItem(name, position, rotation, parentId);

    public IWorldObject AddModel(Vector3 position, float cubeSize = 1f, Quaternion? rotation = null, int? parentId = null) =>
        _editor.AddModel(position, cubeSize, rotation, parentId);

    public IWorldObject? Clone(int id) => _editor.Clone(id);

    public bool SetParent(int id, int parentId) => _editor.SetParent(id, parentId);

    public bool Remove(int id) => _editor.Remove(id);

    public bool Link(int from, int to) => _editor.Link(from, to);

    public bool Unlink(int from, int to) => _editor.Unlink(from, to);

    public bool LinkObjects(int from, int to) => _editor.LinkObjects(from, to);

    public bool UnlinkObjects(int from, int to) => _editor.UnlinkObjects(from, to);

    public bool? Powered(int id) => session.Logic.Powered(id);

    public bool Move(int id, Vector3 position, Quaternion? rotation = null, float seconds = 0) => _editor.Move(id, position, rotation, seconds);

    public bool SetData(int id, string key, object value) => _editor.SetData(id, key, value);

    public bool SetData(int id, IReadOnlyDictionary<string, object> values) => _editor.SetData(id, values);

    public bool SetSound(int id, ISound sound) => _editor.SetSound(id, sound);

    public INpc SpawnNpc(string name, Vector3 position, float yaw = 0, IPlayer? skinOf = null) =>
        SpawnNpc(name, position, yaw, skinOf?.Skin);

    public INpc SpawnNpc(string name, Vector3 position, float yaw, AvatarSkin? skin, float size = 1f, int level = 1)
    {
        List<AvatarPart>? parts = skin?.Parts.Select(part => new AvatarPart { Bone = part.Bone, Scale = part.Scale, Cubes = part.Cubes }).ToList();
        List<WornAccessory>? accessories = skin?.Accessories.Select(worn => new WornAccessory(worn.Item, worn.Slot, worn.Offset, worn.Scale)).ToList();
        return new PluginNpc(session, session.AddNpc(name, [position.X, position.Y, position.Z], yaw, parts, accessories, size, level));
    }

    public bool LineOfSight(Vector3 from, Vector3 to) => session.LineOfSight(from, to);

    public bool? Toggled(int id) => session.Logic.Toggled(id);

    public float? Cast(Vector3 origin, Vector3 direction, float distance, float radius = 0.1f) => session.Cast(origin, direction, distance, radius);

    public bool? PickupReady(int id) =>
        session.World.Find(id) is { Type: World.WorldObjectType.PickupItemSpawner or World.WorldObjectType.PickupCubeGun } ? session.PickupReady(id) : null;

    public bool SetToggled(int id, bool on) => session.Logic.SetToggled(id, on);

    public bool Press(int id) => session.Logic.Press(id);

    public void Announce(string text, string? icon = null) => session.Announce(text, icon, session.Players);

    public void Notify(string text, bool brief = false)
    {
        foreach (Player player in session.Players)
            ServerChat.Notify(player, text, brief);
    }

    public void Broadcast(string text, string? color = null)
    {
        foreach (Player player in session.Players)
            ServerChat.Message(player, text, color);
    }
}
