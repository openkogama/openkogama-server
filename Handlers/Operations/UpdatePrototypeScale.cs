using OpenKogama.Game;
using OpenKogama.Kogama;
using OpenKogama.Photon;

namespace OpenKogama.Handlers.Operations;

public sealed class UpdatePrototypeScale(Session session) : IOperationHandler
{
    public byte Code => (byte)OperationCode.UpdatePrototypeScale;

    public void Handle(PhotonPeer peer, OperationRequest request)
    {
        int prototypeId = Convert.ToInt32(request[(byte)ParameterKey.WorldInventoryID]);
        float scale = Convert.ToSingle(request[(byte)ParameterKey.Scale]);

        if (float.IsFinite(scale) && scale > 0f && session.World.FindPrototype(prototypeId) is { } prototype
            && session.World.FirstUser(prototypeId) is int user && session.World.Find(user) is { } model
            && Plugins.PluginHost.ObjectChanging(session, session.For(peer), model, Api.ObjectChangeKind.CubeSize, cubeSize: scale))
        {
            peer.Send(new OperationResponse(request) { ReturnCode = -1 });
            peer.Send(new EventData((byte)EventCode.UpdatePrototypeScale)
            {
                Parameters =
                {
                    [(byte)ParameterKey.WorldInventoryID] = prototypeId,
                    [(byte)ParameterKey.Scale] = prototype.Scale,
                },
            });
            return;
        }

        if (!float.IsFinite(scale) || scale <= 0f || !session.World.SetPrototypeScale(prototypeId, scale))
        {
            peer.Send(new OperationResponse(request) { ReturnCode = -1 });
            return;
        }

        session.World.MarkChanged();
        peer.Send(new OperationResponse(request));

        var evt = new EventData((byte)EventCode.UpdatePrototypeScale)
        {
            Parameters =
            {
                [(byte)ParameterKey.WorldInventoryID] = prototypeId,
                [(byte)ParameterKey.Scale] = scale,
            },
        };
        foreach (Player player in session.Players)
            if (player.InWorld) player.Peer.Send(evt);
        Plugins.PluginHost.CubeSizeChanged(session, prototypeId, session.For(peer));
    }
}
