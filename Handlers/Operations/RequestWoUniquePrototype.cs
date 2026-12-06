using OpenKogama.Game;
using OpenKogama.Kogama;
using OpenKogama.Photon;
using OpenKogama.World;

namespace OpenKogama.Handlers.Operations;

public sealed class RequestWoUniquePrototype(Session session) : IOperationHandler
{
    public byte Code => (byte)OperationCode.RequestWoUniquePrototype;

    public void Handle(PhotonPeer peer, OperationRequest request)
    {
        int objectId = Convert.ToInt32(request[(byte)ParameterKey.WorldObjectID]);

        if (session.World.Find(objectId) is WorldObject target
            && Plugins.PluginHost.ObjectChanging(session, session.For(peer), target, Api.ObjectChangeKind.MakeUnique))
        {
            peer.Send(new OperationResponse(request)
            {
                ReturnCode = -1,
                Parameters = { [(byte)ParameterKey.WorldObjectID] = objectId },
            });
            return;
        }

        Prototype? unique = session.World.MakeUniquePrototype(objectId);
        if (unique is null)
        {
            Console.WriteLine($"peer {peer.Id}: no prototype to make unique for {objectId}");
            return;
        }

        session.World.MarkChanged();
        Announce(session, objectId, unique);
        peer.Send(new OperationResponse(request));
    }

    public static void Announce(Session session, int objectId, Prototype unique)
    {
        var evt = new EventData((byte)EventCode.WoUniquePrototype)
        {
            Parameters =
            {
                [(byte)ParameterKey.WorldObjectID] = objectId,
                [(byte)ParameterKey.WorldInventoryID] = unique.Id,
            },
        };
        foreach (Player player in session.Players)
            if (player.InWorld) player.Peer.Send(evt);
    }
}
