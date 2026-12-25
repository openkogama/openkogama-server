using System.Numerics;
using OpenKogama.Game;
using OpenKogama.Kogama;
using OpenKogama.Photon;
using OpenKogama.World;

namespace OpenKogama.Handlers.Operations;

public sealed class SpawnVehicleWithDriver(PhotonServer server, Session session) : IOperationHandler
{
    const byte Driver = 0;
    const byte Spawner = 1;
    const byte Vehicle = 3;
    const int UsualIntervalMs = 10_000;

    public byte Code => (byte)OperationCode.SpawnVehicleWithDriver;

    public void Handle(PhotonPeer peer, OperationRequest request)
    {
        var ids = PhotonValues.Table(request[(byte)ParameterKey.WorldObjectIDs]);
        int driverId = Convert.ToInt32(ids[Driver]);
        int spawnerId = Convert.ToInt32(ids[Spawner]);
        byte seat = Convert.ToByte(request[(byte)ParameterKey.SeatID]);
        Player? player = session.For(peer);

        WorldObject? spawner = session.World.Find(spawnerId);
        if (player is null || spawner is null || Spawn(session, player.Actor, driverId, spawner, seat, server.Now) is not int vehicleId)
        {
            Console.WriteLine($"peer {peer.Id}: cannot spawn vehicle from {spawnerId}");
            peer.Send(new OperationResponse(request) { ReturnCode = -1 });
            return;
        }

        peer.Send(new OperationResponse(request));
        Console.WriteLine($"peer {peer.Id}: spawned vehicle {vehicleId} from {spawnerId}");
    }

    public static int? Spawn(Session session, int actor, int driverId, WorldObject spawner, byte seat, int now)
    {
        if (TemplateOf(spawner) is not int templateId || session.World.CloneTree(templateId, out int firstLinkId, out int firstObjectLinkId) is not { } vehicle) return null;
        session.Logic.Settle(vehicle.Id);
        int spawnerId = spawner.Id;

        List<WorldObject> parts = session.World.Subtree(vehicle.Id);
        if (!session.World.SetParent(driverId, vehicle.Id))
        {
            session.World.Remove(vehicle.Id);
            return null;
        }
        foreach (WorldObject part in parts)
            session.World.Modify(part.Id, obj => obj.Owner = actor);
        bool placed = Matrix4x4.Decompose(session.World.WorldMatrix(templateId), out _, out Quaternion turn, out Vector3 position);
        session.World.Modify(vehicle.Id, obj =>
        {
            obj.Transient = true;
            if (!placed) return;
            obj.Position = [position.X, position.Y, position.Z];
            obj.Rotation = [turn.X, turn.Y, turn.Z, turn.W];
        });
        session.World.Modify(driverId, obj => obj.SetRuntime("seat", PackedType.Int32, (int)seat));
        session.World.Modify(spawnerId, obj => obj.SetRuntime("UseTime", PackedType.Int32, now));
        if (session.Play) session.MarkPickupTaken(spawnerId, session.NpcClock() + (Find(spawner.Data, "RespawnInterval") as int? ?? UsualIntervalMs));

        PhotonDictionary spawned = PhotonDictionary.Untyped();
        spawned.Add(Driver, driverId);
        spawned.Add(Spawner, spawnerId);
        spawned.Add(Vehicle, vehicle.Id);

        var evt = new EventData((byte)EventCode.SpawnVehicleWithDriver)
        {
            Parameters =
            {
                [(byte)ParameterKey.WorldObjectIDs] = spawned,
                [(byte)ParameterKey.ActorNr] = actor,
                [(byte)ParameterKey.Timestamp] = now,
                [(byte)ParameterKey.LinkID] = firstLinkId,
                [(byte)ParameterKey.ObjectLinkID] = firstObjectLinkId,
                [(byte)ParameterKey.SeatID] = seat,
            },
        };
        foreach (Player other in session.Players)
            other.Peer.Send(evt);
        return vehicle.Id;
    }

    static int? TemplateOf(WorldObject spawner) =>
        Find(spawner.Data, "BlueprintData") is List<(string, PackedType, object)> blueprint
        && Find(blueprint, "ChildrenMap") is List<(string, PackedType, object)> children
            ? Find(children, "spawnWorldObjectID") as int?
            : null;

    static object? Find(List<(string Key, PackedType Type, object Value)> pairs, string key) =>
        pairs.Find(pair => pair.Key == key).Value;
}
