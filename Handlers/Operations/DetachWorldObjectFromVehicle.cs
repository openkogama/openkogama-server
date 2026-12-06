using OpenKogama.Game;
using OpenKogama.Kogama;
using OpenKogama.Photon;
using OpenKogama.World;

namespace OpenKogama.Handlers.Operations;

public sealed class DetachWorldObjectFromVehicle(Session session) : IOperationHandler
{
    public byte Code => (byte)OperationCode.DetachWorldObjectFromVehicle;

    public void Handle(PhotonPeer peer, OperationRequest request)
    {
        int objectId = Convert.ToInt32(request[(byte)ParameterKey.WorldObjectID]);
        if (!Detach(session, objectId))
        {
            Console.WriteLine($"peer {peer.Id}: cannot detach {objectId}");
            peer.Send(new OperationResponse(request) { ReturnCode = -1 });
            return;
        }
        peer.Send(new OperationResponse(request));
    }

    public static bool Detach(Session session, int objectId)
    {
        if (!session.World.SetParent(objectId, session.World.RootId)) return false;
        session.World.Modify(objectId, obj => obj.SetRuntime("seat", PackedType.Int32, -1));

        var evt = new EventData((byte)EventCode.DetachWorldObjectFromVehicle)
        {
            Parameters = { [(byte)ParameterKey.WorldObjectID] = objectId },
        };
        foreach (Player player in session.Players)
            if (player.InWorld) player.Peer.Send(evt);
        return true;
    }
}
