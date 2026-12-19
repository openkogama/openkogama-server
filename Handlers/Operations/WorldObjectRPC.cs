using OpenKogama.Game;
using OpenKogama.Kogama;
using OpenKogama.Kogama.Protocols;
using OpenKogama.Photon;
using OpenKogama.World;

namespace OpenKogama.Handlers.Operations;

public sealed class WorldObjectRPC(Session session) : IOperationHandler
{
    public byte Code => (byte)OperationCode.WorldObjectRPCOperation;

    public void Handle(PhotonPeer peer, OperationRequest request)
    {
        object? rpcData = request[(byte)ParameterKey.WorldObjectRPCData];
        int targetId = Convert.ToInt32(request[(byte)ParameterKey.WorldObjectID]);
        List<Interaction> interactions = Interaction.Parse(rpcData, session.For(peer)?.Build ?? ClientProtocols.ServerVersion);

        if (session.For(peer) is Player shooter
            && session.World.Find(targetId) is { Type: WorldObjectType.AdvancedGhost } ghost
            && interactions.Find(interaction => interaction.Damage > 0f) is { Damage: > 0f } hit)
        {
            session.Round.GhostHit(shooter, ghost, hit.Damage);
        }

        if (session.For(peer) is Player attacker && interactions.Exists(interaction => interaction.Damage > 0f))
        {
            if (session.Players.FirstOrDefault(player => player.PlayAvatar == targetId) is { } victim && victim != attacker)
            {
                if (victim.Team == attacker.Team && session.Teams.Active.Count > 1) return;
                Plugins.PluginHost.Hit(session, victim, attacker);
            }
            else if (Carries(targetId, player => player == attacker)
                || session.Teams.Active.Count > 1 && Carries(targetId, player => player != attacker && player.Team == attacker.Team)) return;
        }

        session.HitNpc(targetId, peer.Id, interactions);
        session.HitVehicle(targetId, peer.Id, interactions);

        var evt = new EventData((byte)EventCode.WorldObjectRPCEvent)
        {
            Parameters =
            {
                [(byte)ParameterKey.ActorNr] = (int)peer.Id,
                [(byte)ParameterKey.WorldObjectID] = targetId,
                [(byte)ParameterKey.WorldObjectRPCData] = rpcData,
            },
        };
        foreach (Player player in session.Players)
            if (player.InWorld) player.Peer.Send(evt);
    }

    bool Carries(int targetId, Func<Player, bool> who)
    {
        if (session.World.Find(targetId) is not { } target || !Vehicles.Types.Contains(target.Type)) return false;
        HashSet<int> inside = [.. session.World.Subtree(targetId).Select(obj => obj.Id)];
        return session.Players.Any(player => who(player) && inside.Contains(player.PlayAvatar));
    }
}
