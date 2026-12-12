using OpenKogama.Game;
using OpenKogama.Kogama;
using OpenKogama.Photon;
using OpenKogama.World;

namespace OpenKogama.Handlers.Operations;

public sealed class AttachWorldObjectToSeat(Session session) : IOperationHandler
{
    const byte Driver = 0;
    const byte Vehicle = 4;

    public byte Code => (byte)OperationCode.AttachWorldObjectToSeat;

    public void Handle(PhotonPeer peer, OperationRequest request)
    {
        var ids = PhotonValues.Table(request[(byte)ParameterKey.WorldObjectIDs]);
        int driverId = Convert.ToInt32(ids[Driver]);
        int vehicleId = Convert.ToInt32(ids[Vehicle]);
        byte seat = Convert.ToByte(request[(byte)ParameterKey.SeatID]);
        Player? player = session.For(peer);

        if (player is null || !Own(player, driverId) || !Seat(session, player.Actor, driverId, vehicleId, seat))
        {
            Console.WriteLine($"peer {peer.Id}: cannot sit in {vehicleId}");
            peer.Send(new OperationResponse(request) { ReturnCode = -1 });
            return;
        }

        session.Commandeer(vehicleId, player.Actor);
        peer.Send(new OperationResponse(request));
    }

    bool Own(Player player, int driverId) =>
        session.World.Find(driverId) is { Type: WorldObjectType.Avatar or WorldObjectType.BuildModeAvatar } driver && driver.Owner == player.Actor;

    public static bool Seat(Session session, int actor, int driverId, int vehicleId, byte seat)
    {
        List<WorldObject> parts = session.World.Subtree(vehicleId);
        if (!session.World.SetParent(driverId, vehicleId)) return false;
        foreach (WorldObject part in parts)
            if (part.Type is not (WorldObjectType.Avatar or WorldObjectType.BuildModeAvatar))
                session.World.Modify(part.Id, obj => obj.Owner = actor);
        session.World.Modify(driverId, obj => obj.SetRuntime("seat", PackedType.Int32, (int)seat));

        PhotonDictionary seated = PhotonDictionary.Untyped();
        seated.Add(Driver, driverId);
        seated.Add(Vehicle, vehicleId);

        var evt = new EventData((byte)EventCode.AttachWorldObjectToSeat)
        {
            Parameters =
            {
                [(byte)ParameterKey.WorldObjectIDs] = seated,
                [(byte)ParameterKey.ActorNr] = actor,
                [(byte)ParameterKey.SeatID] = seat,
            },
        };
        foreach (Player other in session.Players)
            other.Peer.Send(evt);
        return true;
    }
}
