using System.Globalization;
using System.Numerics;
using OpenKogama.World;

namespace OpenKogama.Feed;

using Pairs = List<(string Key, PackedType Type, object Value)>;

static class FeedMovers
{
    const int Movable = 7;
    const int Platform = 11;
    const int PlatformGroup = 12;
    const int Rotator = 13;
    const float DegreesPerRadian = 180f / MathF.PI;
    const float DefaultDistance = 5f;
    const float SlowestMove = 0.001f;
    const byte ThereAndBack = 1;

    public static int KindOf(WorldObject obj) => Convert.ToInt32(FeedThings.Value(Blueprint(obj), "ClientSideType") ?? 0);

    public static bool Carries(WorldObject parent) => parent.Type == WorldObjectType.Blueprint && KindOf(parent) is Movable or Platform or Rotator;

    public static Vector3? Spin(WorldObject obj, GameWorld world)
    {
        if (world.Find(obj.ParentId) is not { } parent || !Carries(parent)) return null;
        Vector3 turning = Vector(Blueprint(parent), "AngularDirection") * FeedThings.Number(Blueprint(parent), "AngularSpeed", 0f) * DegreesPerRadian;
        return turning == Vector3.Zero ? null : turning;
    }

    public static (Vector3 From, Vector3 To, float Seconds)? Slide(WorldObject obj, GameWorld world)
    {
        if (world.Find(obj.ParentId) is not { } parent) return null;
        if (Nodes(obj, parent, world) is (WorldObject start, WorldObject end))
            return Timed(FeedThings.ToVector(start.Position), FeedThings.ToVector(end.Position), Vector(Blueprint(obj), "Velocity").Length());
        if (parent.Type != WorldObjectType.Blueprint || KindOf(parent) != Movable) return null;
        Vector3 velocity = Vector(Blueprint(parent), "Velocity");
        return velocity == Vector3.Zero ? null
            : Timed(Vector3.Zero, Vector3.Normalize(velocity) * FeedThings.Number(Blueprint(parent), "Distance", DefaultDistance), velocity.Length());
    }

    public static (Vector3 Position, Quaternion Turn)? Start(WorldObject obj, GameWorld world)
    {
        if (world.Find(obj.ParentId) is not { } parent) return null;
        if (Carries(parent)) return (Vector3.Zero, Quaternion.Identity);
        if (Nodes(obj, parent, world) is not (WorldObject start, WorldObject end)) return null;
        Matrix4x4 group = world.WorldMatrix(parent.Id);
        Vector3 along = Vector3.TransformNormal(FeedThings.ToVector(end.Position) - FeedThings.ToVector(start.Position), group) with { Y = 0f };
        Quaternion facing = along.Length() > SlowestMove ? Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(along.X, along.Z)) : Quaternion.Identity;
        return (FeedThings.ToVector(start.Position), Matrix4x4.Decompose(group, out _, out Quaternion turned, out _) ? Quaternion.Normalize(Quaternion.Inverse(turned) * facing) : facing);
    }

    public static WorldObject? First(WorldObject group, GameWorld world) =>
        KindOf(group) == PlatformGroup && FeedThings.Value(Blueprint(group), "ChildrenMap") is Pairs children && FeedThings.Value(Blueprint(group), "StartNode") is int first
            && FeedThings.Value(children, first.ToString()) is int id ? world.Find(id) : null;

    public static void Write(FeedWriter writer, (Vector3 From, Vector3 To, float Seconds) slide)
    {
        writer.Write(ThereAndBack);
        writer.Write(slide.Seconds);
        writer.Write((ushort)2);
        writer.Point(slide.From);
        writer.Point(slide.To);
        writer.Write(0f);
    }

    static (Vector3, Vector3, float)? Timed(Vector3 from, Vector3 to, float speed) =>
        speed > SlowestMove && Vector3.Distance(from, to) is > SlowestMove and float distance ? (from, to, distance / speed) : null;

    static (WorldObject Start, WorldObject End)? Nodes(WorldObject obj, WorldObject parent, GameWorld world)
    {
        if (obj.Type != WorldObjectType.Blueprint || parent.Type != WorldObjectType.Blueprint || KindOf(obj) != Platform || KindOf(parent) != PlatformGroup) return null;
        Pairs group = Blueprint(parent);
        if (FeedThings.Value(group, "ChildrenMap") is not Pairs children || FeedThings.Value(group, "NextNodeMap") is not Pairs next
            || FeedThings.Value(group, "StartNode") is not int first || FeedThings.Value(next, first.ToString()) is not int second) return null;
        return FeedThings.Value(children, first.ToString()) is int from && FeedThings.Value(children, second.ToString()) is int to
            && world.Find(from) is { } start && world.Find(to) is { } end ? (start, end) : null;
    }

    static Pairs Blueprint(WorldObject obj) => FeedThings.Value(obj.Data, "BlueprintData") as Pairs ?? [];

    public static string Text(Vector3 way) => string.Create(CultureInfo.InvariantCulture, $"{way.X} {way.Y} {way.Z}");

    static Vector3 Vector(Pairs data, string key) => FeedThings.Value(data, key) is string text ? Vector(text) : Vector3.Zero;

    public static Vector3 Vector(string text) =>
        text.Split(' ') is [var x, var y, var z] && Number(x) is float a && Number(y) is float b && Number(z) is float c
            ? new Vector3(a, b, c) : Vector3.Zero;

    static float? Number(string text) => float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) && float.IsFinite(value) ? value : null;
}
