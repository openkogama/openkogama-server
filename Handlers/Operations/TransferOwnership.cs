using OpenKogama.Game;
using OpenKogama.Kogama;
using OpenKogama.Photon;
using OpenKogama.World;

namespace OpenKogama.Handlers.Operations;

public sealed class TransferOwnership(Session session) : IOperationHandler
{
    const short Refused = -1;

    static readonly ParameterKey[] PositionKeys = [ParameterKey.PosX, ParameterKey.PosY, ParameterKey.PosZ];
    static readonly ParameterKey[] RotationKeys = [ParameterKey.RotX, ParameterKey.RotY, ParameterKey.RotZ, ParameterKey.RotW];
    static readonly ParameterKey[] ScaleKeys = [ParameterKey.ScaleX, ParameterKey.ScaleY, ParameterKey.ScaleZ];

    public byte Code => (byte)OperationCode.TransferOwnership;

    public void Handle(PhotonPeer peer, OperationRequest request)
    {
        int objectId = Convert.ToInt32(request[(byte)ParameterKey.WorldObjectID]);
        int owner = Convert.ToInt32(request[(byte)ParameterKey.OwnerActorNr]);
        bool finalize = Convert.ToBoolean(request[(byte)ParameterKey.FinalizeTransform]);
        Player? sender = session.For(peer);
        WorldObject? target = session.World.Find(objectId);

        if (target is not null && owner != 0 && Plugins.PluginHost.ObjectChanging(session, sender, target, Api.ObjectChangeKind.Grab))
        {
            peer.Send(Response(request, objectId, owner, Refused));
            return;
        }

        float[]? position = finalize ? Floats(request, PositionKeys) : null;
        float[]? rotation = finalize ? Floats(request, RotationKeys) : null;
        float[]? scale = finalize && request.Parameters.ContainsKey((byte)ParameterKey.ScaleX) ? Floats(request, ScaleKeys) : null;
        bool kept = target is not null && finalize
            && Plugins.PluginHost.ObjectChanging(session, sender, target, Api.ObjectChangeKind.Move, position, rotation, scale);

        bool found = session.World.Modify(objectId, obj =>
        {
            obj.Owner = owner;
            if (position is null || rotation is null || kept) return;

            obj.Position = position;
            obj.Rotation = rotation;
            if (scale is not null) obj.Scale = scale;
        });

        if (!found)
        {
            Console.WriteLine($"peer {peer.Id}: transfer ownership of unknown object {objectId}");
            return;
        }

        if (finalize && !kept) session.World.MarkChanged();

        var evt = new EventData((byte)EventCode.TransferOwnership)
        {
            Parameters = kept ? Back(request, target!) : new Dictionary<byte, object?>(request.Parameters),
        };
        foreach (Player player in session.Players)
            if ((kept || player.Peer != peer) && player.InWorld)
                player.Peer.Send(evt);

        peer.Send(Response(request, objectId, owner, 0));

        if (finalize && !kept && target!.Type is not (WorldObjectType.Avatar or WorldObjectType.BuildModeAvatar or WorldObjectType.AvatarSpawnRoleCreator))
            Plugins.PluginHost.Moved(session, target, sender);
    }

    static Dictionary<byte, object?> Back(OperationRequest request, WorldObject obj)
    {
        var parameters = new Dictionary<byte, object?>(request.Parameters);
        Put(parameters, PositionKeys, obj.Position);
        Put(parameters, RotationKeys, obj.Rotation);
        if (parameters.ContainsKey((byte)ParameterKey.ScaleX)) Put(parameters, ScaleKeys, obj.Scale);
        return parameters;
    }

    static void Put(Dictionary<byte, object?> parameters, ParameterKey[] keys, float[] values)
    {
        for (int i = 0; i < keys.Length; i++)
            parameters[(byte)keys[i]] = values[i];
    }

    static OperationResponse Response(OperationRequest request, int objectId, int owner, short code) => new(request)
    {
        ReturnCode = code,
        Parameters =
        {
            [(byte)ParameterKey.WorldObjectID] = objectId,
            [(byte)ParameterKey.OwnerActorNr] = owner,
        },
    };

    static float[] Floats(OperationRequest request, ParameterKey[] keys) =>
        [.. keys.Select(key => Convert.ToSingle(request[(byte)key]))];
}
