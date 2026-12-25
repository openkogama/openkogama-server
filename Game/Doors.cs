using System.Numerics;
using OpenKogama.World;

namespace OpenKogama.Game;

public sealed class Doors(Session session)
{
    const string LogicPart = "DoorLogic";
    const string ModelPart = "DoorCubeModel";
    const int Hinged = 0;
    const int Sliding = 1;
    const float RestingAt = -1.5f;
    static readonly Vector3 Hinge = new(-1.5f, -2f, 0f);

    sealed record Swing(float From, float To, long Start, int Ms)
    {
        public float At(long now) => Ms <= 0 ? To : float.Lerp(From, To, Math.Clamp((now - Start) / (float)Ms, 0f, 1f));

        public bool Done(long now) => now >= Start + Ms;
    }

    readonly object _sync = new();
    readonly Dictionary<int, Swing> _swings = [];
    readonly HashSet<int> _hot = [];

    public static bool Usable(WorldObject door) => Flag(door, "PlayersCanOpen");

    public static bool Slides(WorldObject door) => (int)Number(door, "DoorType", Hinged) == Sliding;

    public bool Rests(WorldObject door)
    {
        lock (_sync) return Flag(door, "BeginOpen") != _hot.Contains(door.Id);
    }

    public bool IsOpen(WorldObject door) => session.Triggers.IsOn(door.Id, Rests(door));

    public static WorldObject? Of(WorldObject model, GameWorld world) =>
        world.Find(model.ParentId) is { Type: WorldObjectType.BlueprintDoor } frame && Part(frame, ModelPart) == model.Id && Part(frame, LogicPart) is int logic ? world.Find(logic) : null;

    public (Vector3 Position, Quaternion Turn) Placed(WorldObject door, Vector3 position, Quaternion turn)
    {
        float at;
        lock (_sync) at = _swings.TryGetValue(door.Id, out Swing? swing) ? swing.At(Environment.TickCount64) : Wanted(door);
        int kind = (int)Number(door, "DoorType", Hinged);
        if (kind == Sliding) return (position + Vector3.UnitX * (at - RestingAt), turn);
        Quaternion swung = Quaternion.CreateFromAxisAngle(kind == Hinged ? Vector3.UnitY : Vector3.UnitZ, at * MathF.PI / 180f);
        return (Hinge + Vector3.Transform(position - Hinge, swung), swung * turn);
    }

    public List<int> Tick(IReadOnlySet<int> unpowered)
    {
        List<int> moved = [];
        long now = Environment.TickCount64;
        foreach (WorldObject door in session.World.FindAll(WorldObjectType.Door))
        {
            bool hot = session.Logic.Wired(door.Id) && !unpowered.Contains(door.Id);
            lock (_sync)
            {
                if (hot ? _hot.Add(door.Id) : _hot.Remove(door.Id)) session.Triggers.Switch(door.Id, hot != Flag(door, "BeginOpen"), !hot != Flag(door, "BeginOpen"));
                float to = Wanted(door);
                if (!_swings.TryGetValue(door.Id, out Swing? swing)) _swings[door.Id] = new Swing(to, to, now, 0);
                else if (swing.To != to) _swings[door.Id] = new Swing(swing.At(now), to, now, (int)(MathF.Max(0f, Number(door, "ToggleTime", 0.5f)) * 1000));
                else if (swing.Ms == 0) continue;
                else if (swing.Done(now)) _swings[door.Id] = new Swing(to, to, now, 0);
                if (session.World.Find(door.ParentId) is { } frame && Part(frame, ModelPart) is int model) moved.Add(model);
            }
        }
        return moved;
    }

    float Wanted(WorldObject door)
    {
        bool sliding = Slides(door);
        float open = Number(door, "OpenAt", sliding ? -5f : 90f), closed = Number(door, "CloseAt", sliding ? RestingAt : 0f);
        if (!session.Triggers.IsOn(door.Id, Flag(door, "BeginOpen") != _hot.Contains(door.Id))) return closed;
        return Flag(door, "ReverseOpenDirection") ? 2f * closed - open : open;
    }

    static int? Part(WorldObject frame, string name) =>
        frame.Data.Find(pair => pair.Key == "BlueprintData").Value is List<(string Key, PackedType Type, object Value)> blueprint
        && blueprint.Find(pair => pair.Key == "ChildrenMap").Value is List<(string Key, PackedType Type, object Value)> parts
        && parts.Find(pair => pair.Key == name).Value is int id ? id : null;

    static bool Flag(WorldObject obj, string key) => obj.Data.Find(pair => pair.Key == key).Value is true;

    static float Number(WorldObject obj, string key, float fallback) => obj.Data.Find(pair => pair.Key == key).Value switch
    {
        float value => value,
        int value => value,
        _ => fallback,
    };
}
