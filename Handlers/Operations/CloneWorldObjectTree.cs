using OpenKogama.Game;
using OpenKogama.Kogama;
using OpenKogama.Photon;
using OpenKogama.World;

namespace OpenKogama.Handlers.Operations;

public sealed class CloneWorldObjectTree(Session session) : IOperationHandler
{
    public byte Code => (byte)OperationCode.CloneWorldObjectTree;

    public void Handle(PhotonPeer peer, OperationRequest request)
    {
        int objectId = Convert.ToInt32(request[(byte)ParameterKey.WorldObjectID]);
        int owner = Convert.ToInt32(request[(byte)ParameterKey.OwnerActorNr]);
        bool toRoot = Convert.ToBoolean(request[(byte)ParameterKey.CloneToRootGroup]);
        bool asPreview = Convert.ToBoolean(request[(byte)ParameterKey.SetAsPreviewItem]);

        WorldObject? original = session.World.Find(objectId);
        if (original is null || original.Type == WorldObjectType.Avatar)
        {
            Console.WriteLine($"peer {peer.Id}: cannot clone object {objectId}");
            return;
        }
        Player? sender = session.For(peer);
        if (Plugins.PluginHost.ObjectChanging(session, sender, original, Api.ObjectChangeKind.Clone))
        {
            peer.Send(new OperationResponse(request)
            {
                ReturnCode = -1,
                Parameters = { [(byte)ParameterKey.WorldObjectID] = objectId },
            });
            return;
        }

        WorldObject clone = session.World.CloneTree(objectId, out int firstLinkId, out int firstObjectLinkId)!;
        if (!toRoot) session.World.Modify(clone.Id, obj => obj.ParentId = original.ParentId);
        session.Logic.Settle(clone.Id);
        session.World.MarkChanged();
        session.Teams.Update();

        var evt = new EventData((byte)EventCode.CloneWorldObjectTree)
        {
            Parameters =
            {
                [(byte)ParameterKey.WorldObjectIDs] = new[] { objectId, clone.Id },
                [(byte)ParameterKey.OwnerActorNr] = owner,
                [(byte)ParameterKey.LinkID] = firstLinkId,
                [(byte)ParameterKey.ObjectLinkID] = firstObjectLinkId,
                [(byte)ParameterKey.CloneToRootGroup] = toRoot,
                [(byte)ParameterKey.PreviewProfileOwnerID] = asPreview ? sender?.ProfileId ?? 0 : 0,
            },
        };
        Snapshot cloned = session.World.SubtreeSnapshot(clone.Id);
        foreach (Player player in session.Players)
            if (player.Knows(cloned))
                player.Peer.Send(evt);

        peer.Send(new OperationResponse(request)
        {
            Parameters = { [(byte)ParameterKey.WorldObjectID] = clone.Id },
        });

        Console.WriteLine($"peer {peer.Id}: cloned {objectId} as {clone.Id}");
        if (session.World.Find(clone.Id) is WorldObject added) Plugins.PluginHost.Added(session, added, sender);
    }
}
