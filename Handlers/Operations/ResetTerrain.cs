using OpenKogama.Game;
using OpenKogama.Kogama;
using OpenKogama.Photon;
using OpenKogama.World;

namespace OpenKogama.Handlers.Operations;

public sealed class ResetTerrain(Session session) : IOperationHandler
{
    public byte Code => (byte)OperationCode.ResetTerrain;

    public void Handle(PhotonPeer peer, OperationRequest request)
    {
        int? prototypeId = session.World.FindFirst(WorldObjectType.CubeModelTerrainFineGrained)?.PrototypeId;
        if (prototypeId is not int id || session.World.FindPrototype(id) is not Prototype terrain) return;

        if (Plugins.PluginHost.WatchesCubes && session.For(peer) is Player resetter)
        {
            List<Api.CubeChange> removed = [.. terrain.Cubes.Positions().Select(cube => new Api.CubeChange(cube.X, cube.Y, cube.Z, null))];
            if (removed.Count > 0 && Plugins.PluginHost.CubesChanged(session, resetter, terrain, removed)) return;
        }

        terrain.Cubes.Clear();
        session.World.ClearRuntimeEvents();
        session.World.MarkChanged();

        var evt = new EventData((byte)EventCode.ResetTerrain);
        foreach (Player player in session.Players)
            if (player.InWorld) player.Peer.Send(evt);
    }
}
