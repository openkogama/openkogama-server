using System.Numerics;
using OpenKogama.Game;
using OpenKogama.Kogama;
using OpenKogama.Photon;
using OpenKogama.World;

namespace OpenKogama.Feed;

sealed partial class FeedView(Session session, Player me, Action<byte[]> send)
{
    public void Open(Snapshot world, HashSet<int> unpowered)
    {
        _unpowered = unpowered;
        Welcome(world);
        send(FeedMaterials.Message);
        Add(world);
    }

    public void Translate(EventData data)
    {
        switch ((EventCode)data.Code)
        {
        }
    }

    void Welcome(Snapshot world)
    {
        (Vector3 feet, float yaw) = Spawn(world);
        using var writer = new FeedWriter(FeedMessage.Welcome);
        writer.Write((ushort)FeedServer.Protocol);
        writer.Write(me.Actor);
        writer.Write(me.Mode == GameMode.Edit);
        writer.Text(session.Name);
        writer.Write(world.Objects.FirstOrDefault(obj => obj.Type == WorldObjectType.GravityCube) is { } gravity
            ? FeedThings.Number(gravity.Data, "gravity", Physics.CollisionWorld.DefaultGravity) : Physics.CollisionWorld.DefaultGravity);
        writer.Point(feet);
        writer.Write(yaw);
        writer.Write(session.Floor);
        writer.Write(0);
        send(writer.ToArray());
    }

    (Vector3 Feet, float Yaw) Spawn(Snapshot world)
    {
        WorldObject[] spawns = [.. world.Objects.Where(FeedThings.IsSpawn)];
        WorldObject[] own = [.. spawns.Where(spawn => FeedThings.TeamOf(spawn) == me.Team)];
        if (own.Length == 0) own = spawns;
        if (own.Length == 0) return (FeedThings.ToVector(session.World.Spawn), 0f);
        Matrix4x4 place = session.World.WorldMatrix(own[Random.Shared.Next(own.Length)].Id);
        Vector3 forward = Vector3.TransformNormal(Vector3.UnitZ, place);
        return (place.Translation, -MathF.Atan2(forward.X, forward.Z));
    }
}
