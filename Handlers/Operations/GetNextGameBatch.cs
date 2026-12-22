using OpenKogama.Game;
using OpenKogama.Kogama;
using OpenKogama.Photon;
using OpenKogama.World;

namespace OpenKogama.Handlers.Operations;

public sealed class GetNextGameBatch(Session session) : IOperationHandler
{
    public static void Introduce(Session session, Player me, Player other)
    {
        var join = new EventData((byte)EventCode.Join)
        {
            Parameters = { [(byte)ParameterKey.ActorNr] = me.Actor },
        };
        foreach ((ParameterKey key, object value) in me.Info()) join.Parameters[(byte)key] = value;
        join.Parameters[(byte)ParameterKey.TeamID] = session.Teams.IdFor(other, (int)me.Team);
        join.Parameters[(byte)ParameterKey.Bool] = false;
        other.Peer.Send(join);
        other.Sees(me.Actor);
        if (other.Peer.Translator is Kogama.Protocols.OperationRemap)
            other.Peer.Send(new EventData((byte)EventCode.JoinNotification) { Parameters = { [(byte)ParameterKey.ActorNr] = me.Actor } });
        if (other.SpawnRoles)
            other.Peer.Send(new EventData((byte)EventCode.ReplicateSpawnRoleData)
            {
                Parameters = { [(byte)ParameterKey.ActorNr] = me.Actor, [(byte)ParameterKey.Data] = me.SpawnRoleData() },
            });
    }

    public static void SendAdded(Session session, int actor, Snapshot added, Func<Player, bool>? audience = null)
    {
        var formats = new Dictionary<object, byte[]>();
        foreach (Player player in session.Players)
        {
            if (audience is null ? !player.InWorld : !audience(player)) continue;
            if (!player.Knows(added)) continue;
            object format = player.WorldFormat;
            if (!formats.TryGetValue(format, out byte[]? data))
                formats[format] = data = player.WorldData(added);
            int queryId = NextQueryId();
            player.Peer.Send(new EventData((byte)EventCode.GetGameBatch)
            {
                Parameters =
                {
                    [(byte)ParameterKey.ActorNr] = actor,
                    [(byte)ParameterKey.Data] = data,
                    [(byte)ParameterKey.QueryType] = (byte)QueryType.AddToGameWorld,
                    [(byte)ParameterKey.QueryId] = queryId,
                    [(byte)ParameterKey.QueryDataLeft] = false,
                },
            });
            if (player.WaitsForQueryReady)
                player.Peer.Send(new EventData((byte)EventCode.GameQueryReady) { Parameters = { [(byte)ParameterKey.QueryId] = queryId } });
        }
    }

    static int _queryIds = 1_000_000;

    public static int NextQueryId() => Interlocked.Increment(ref _queryIds);

    readonly HashSet<short> _worldSent = [];

    public byte Code => (byte)OperationCode.GetNextGameBatch;

    public void Handle(PhotonPeer peer, OperationRequest request)
    {
        int queryId = Convert.ToInt32(request[(byte)ParameterKey.QueryId]);

        peer.Send(new OperationResponse(request));

        SendWorld(peer, world =>
        {
            peer.Send(new EventData((byte)EventCode.GetGameBatch)
            {
                Parameters =
                {
                    [(byte)ParameterKey.ActorNr] = session.For(peer)!.Actor,
                    [(byte)ParameterKey.Data] = world,
                    [(byte)ParameterKey.QueryType] = (byte)QueryType.GameWorld,
                    [(byte)ParameterKey.QueryId] = queryId,
                    [(byte)ParameterKey.QueryDataLeft] = false,
                },
            });

            peer.Send(new EventData((byte)EventCode.GameQueryReady)
            {
                Parameters = { [(byte)ParameterKey.QueryId] = queryId },
            });
        });
    }

    public void SendWorld(PhotonPeer peer, Action<byte[]> deliver)
    {
        if (!_worldSent.Add(peer.Id)) return;

        Player? me = session.For(peer);
        if (me is null) return;

        me.InWorld = true;
        bool native = peer.Translator is not Kogama.Protocols.LegacyTranslator;
        if (native) Console.WriteLine($"peer {peer.Id}: client {me.ClientVersion}");
        Snapshot snapshot = session.WithoutClassicAvatars(session.World.ToSnapshot());
        if (me.SeesNpcs)
        {
            foreach (Npc npc in session.Npcs.Where(npc => !me.Saw(npc.Actor)))
                session.Introduce(me, npc);
            snapshot = session.NpcsAway(snapshot);
        }
        else
        {
            snapshot = session.WithoutNpcs(snapshot);
        }
        if (native && me.Feed is null)
        {
            snapshot = LegacyWorld.KnownItems(snapshot, Kogama.Protocols.ProtocolTable.For(me.ClientVersion), out int dropped);
            if (dropped > 0) Console.WriteLine($"peer {peer.Id}: hid {dropped} unsupported or broken objects");
        }
        snapshot = session.Theme.ForPlayer(snapshot, me);
        if (me.Feed is { } feed) feed.Show(session, me, snapshot);
        else deliver(me.WorldData(snapshot));

        List<Snapshot> avatars = session.AvatarSnapshots(me);

        foreach (Player other in session.Players)
        {
            if (other.Peer == peer) continue;
            Introduce(session, me, other);

            foreach (Snapshot avatar in avatars)
            {
                if (!other.SpawnRoles && avatar.Objects is [{ Type: WorldObjectType.BuildModeAvatar }, ..]) continue;

                int added = NextQueryId();
                other.Peer.Send(new EventData((byte)EventCode.GetGameBatch)
                {
                    Parameters =
                    {
                        [(byte)ParameterKey.ActorNr] = me.Actor,
                        [(byte)ParameterKey.Data] = other.WorldData(avatar),
                        [(byte)ParameterKey.QueryType] = (byte)QueryType.AddToGameWorld,
                        [(byte)ParameterKey.QueryId] = added,
                        [(byte)ParameterKey.QueryDataLeft] = false,
                    },
                });
                if (other.WaitsForQueryReady)
                    other.Peer.Send(new EventData((byte)EventCode.GameQueryReady) { Parameters = { [(byte)ParameterKey.QueryId] = added } });
            }
        }

        Console.WriteLine($"peer {peer.Id}: world sent, players now {session.Players.Count}");
    }
}
