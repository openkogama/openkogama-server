using OpenKogama.Game;
using OpenKogama.Kogama;
using OpenKogama.Photon;

namespace OpenKogama.Handlers.Operations;

public sealed class TransferWorldObjectsToGroup(Session session) : IOperationHandler
{
    public byte Code => (byte)OperationCode.TransferWorldObjectsToGroup;

    public void Handle(PhotonPeer peer, OperationRequest request)
    {
        int groupId = Convert.ToInt32(request[(byte)ParameterKey.WorldObjectID]);
        int[] ids = (int[])request[(byte)ParameterKey.WorldObjectIDs]!;
        Player? sender = session.For(peer);

        if (ids.Any(id => session.World.Find(id) is { } child
            && Plugins.PluginHost.ObjectChanging(session, sender, child, Api.ObjectChangeKind.Group, group: groupId)))
        {
            peer.Send(new OperationResponse(request)
            {
                ReturnCode = -1,
                Parameters = { [(byte)ParameterKey.WorldObjectID] = groupId },
            });
            return;
        }

        bool moved = ids.All(id => session.World.Reparent(id, groupId));
        session.World.MarkChanged();

        peer.Send(new OperationResponse(request)
        {
            ReturnCode = (short)(moved ? 0 : -1),
            Parameters = { [(byte)ParameterKey.WorldObjectID] = groupId },
        });

        var evt = new EventData((byte)EventCode.TransferWorldObjectsToGroup)
        {
            Parameters =
            {
                [(byte)ParameterKey.WorldObjectID] = groupId,
                [(byte)ParameterKey.WorldObjectIDs] = ids,
            },
        };
        foreach (Player player in session.Players)
            if (player.InWorld) player.Peer.Send(evt);
    }
}
