using System.Numerics;
using OpenKogama.Game;
using OpenKogama.Kogama;
using OpenKogama.Photon;
using OpenKogama.World;

namespace OpenKogama.Feed;

sealed partial class FeedView(Session session, Player me, FeedSelf self, Action<byte[]> send)
{
    public void Open(Snapshot world, HashSet<int> unpowered)
    {
        _unpowered = unpowered;
        Welcome();
        send(FeedMaterials.Message);
        Add(world);
        Meet();
        Vitals();
    }

    public void Translate(EventData data)
    {
        switch ((EventCode)data.Code)
        {
            case EventCode.Join:
                Arrived(data);
                break;

            case EventCode.Leave:
                Left(Number(data, ParameterKey.ActorNr));
                break;

            case EventCode.SetTeam:
                Teamed(Number(data, ParameterKey.ActorNr), Number(data, ParameterKey.TeamID));
                break;

            case EventCode.AddTeam or EventCode.RemoveTeam:
                foreach ((int actor, Other other) in _others) Joined(actor, other);
                break;

            case EventCode.SetActiveSpawnRole:
                Role(Number(data, ParameterKey.ActorNr), Number(data, ParameterKey.Id));
                break;

            case EventCode.UpdateWorldObject when Owner(Number(data, ParameterKey.WorldObjectID)) is (int actor, Other other):
                Moved(actor, other, data);
                break;

            case EventCode.UpdateWorldObjectRunTimeData when Owner(Number(data, ParameterKey.WorldObjectID)) is (int actor, Other other):
                Changed(actor, other, Number(data, ParameterKey.WorldObjectID), Table(data, ParameterKey.WorldObjectRunTimeData));
                break;

            case EventCode.PostGameMsg:
                Line(Number(data, ParameterKey.GameMsgType), Table(data, ParameterKey.GameMsgData));
                break;

            case EventCode.NotificationEvent:
                Notified(Number(data, ParameterKey.NotificationType), Table(data, ParameterKey.NotificationData));
                break;
        }
    }

    void Welcome()
    {
        (Vector3 feet, float yaw) = Spawn();
        self.Expect(feet);
        using var writer = new FeedWriter(FeedMessage.Welcome);
        writer.Write((ushort)FeedServer.Protocol);
        writer.Write(me.Actor);
        writer.Write(me.Mode == GameMode.Edit);
        writer.Text(session.Name);
        writer.Write(session.World.FindFirst(WorldObjectType.GravityCube) is { } gravity
            ? FeedThings.Number(gravity.Data, "gravity", Physics.CollisionWorld.DefaultGravity) : Physics.CollisionWorld.DefaultGravity);
        writer.Point(feet);
        writer.Write(yaw);
        writer.Write(session.Floor);
        writer.Write(0);
        send(writer.ToArray());
    }

    (Vector3 Feet, float Yaw) Spawn()
    {
        WorldObject[] spawns = [.. FeedThings.SpawnTypes.SelectMany(session.World.FindAll)];
        WorldObject[] own = [.. spawns.Where(spawn => FeedThings.TeamOf(spawn) == me.Team)];
        if (own.Length == 0) own = spawns;
        return own.Length > 0 ? Standing(own[Random.Shared.Next(own.Length)].Id) : (FeedThings.ToVector(session.World.Spawn), 0f);
    }

    (Vector3 Feet, float Yaw) Standing(int id)
    {
        Matrix4x4 place = session.World.WorldMatrix(id);
        Vector3 forward = Vector3.TransformNormal(Vector3.UnitZ, place);
        return (place.Translation, -MathF.Atan2(forward.X, forward.Z));
    }
}
