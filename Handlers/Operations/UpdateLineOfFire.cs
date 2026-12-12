using System.Numerics;
using OpenKogama.Game;
using OpenKogama.Kogama;
using OpenKogama.Photon;

namespace OpenKogama.Handlers.Operations;

public sealed class UpdateLineOfFire(Session session) : IOperationHandler
{
    const float MaxCoordinate = 1_000_000f;

    public byte Code => (byte)OperationCode.UpdateLineOfFire;

    public void Handle(PhotonPeer peer, OperationRequest request)
    {
        var evt = new EventData((byte)EventCode.UpdateLineOfFire)
        {
            Parameters = new Dictionary<byte, object?>(request.Parameters),
        };
        evt.Parameters[(byte)ParameterKey.ActorNr] = (int)peer.Id;

        foreach (Player other in session.Players)
            if (other.Peer != peer && other.InWorld)
                other.Peer.Send(evt, reliable: false);

        if (session.For(peer) is Player shooter
            && Vector(request, ParameterKey.CamOriginX, ParameterKey.CamOriginY, ParameterKey.CamOriginZ) is Vector3 origin
            && Vector(request, ParameterKey.CamDirX, ParameterKey.CamDirY, ParameterKey.CamDirZ) is Vector3 direction
            && direction.LengthSquared() > 1e-6f)
            Plugins.PluginHost.Fired(session, shooter, origin, Vector3.Normalize(direction));
    }

    static Vector3? Vector(OperationRequest request, ParameterKey x, ParameterKey y, ParameterKey z) =>
        request.Parameters.TryGetValue((byte)x, out object? a) && request.Parameters.TryGetValue((byte)y, out object? b) && request.Parameters.TryGetValue((byte)z, out object? c)
        && a is float or double && b is float or double && c is float or double
        && new Vector3(Convert.ToSingle(a), Convert.ToSingle(b), Convert.ToSingle(c)) is var vector
        && float.IsFinite(vector.X) && float.IsFinite(vector.Y) && float.IsFinite(vector.Z) && vector.Length() <= MaxCoordinate
            ? vector
            : null;
}
