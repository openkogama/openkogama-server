using OpenKogama.Game;
using OpenKogama.Kogama;
using OpenKogama.Photon;
using OpenKogama.World;

namespace OpenKogama.Handlers.Operations;

public sealed class UnregisterWorldObject(Session session) : IOperationHandler
{
    const int PrototypeGoneDelayMs = 30000;

    public byte Code => (byte)OperationCode.UnregisterWorldObject;

    public void Handle(PhotonPeer peer, OperationRequest request)
    {
        int objectId = Convert.ToInt32(request[(byte)ParameterKey.WorldObjectID]);

        WorldObject? obj = session.World.Find(objectId);
        if (obj is null || obj.Type == WorldObjectType.Avatar || obj.ParentId == -1)
        {
            Console.WriteLine($"peer {peer.Id}: cannot delete object {objectId}");
            return;
        }
        if (Plugins.PluginHost.ObjectChanging(session, session.For(peer), obj, Api.ObjectChangeKind.Remove))
        {
            peer.Send(new OperationResponse(request) { ReturnCode = -1 });
            return;
        }
        if (obj.Type == WorldObjectType.Theme && session.For(peer) is { } remover && !session.Theme.Removing(remover))
        {
            peer.Send(new OperationResponse(request) { ReturnCode = -1 });
            return;
        }

        int count = session.World.Subtree(objectId).Count;
        List<(int Id, bool ObjectLink)> links = session.World.LinksAround(objectId);
        List<int> removedPrototypes = session.World.RemoveTree(objectId);
        Console.WriteLine($"peer {peer.Id}: removed {obj.Type} {objectId} ({count} objects)");
        session.World.MarkChanged();
        session.Logic.Evaluate();
        session.Teams.Update();
        Broadcast(session, objectId, removedPrototypes, peer, links);

        peer.Send(new OperationResponse(request)
        {
            Parameters = { [(byte)ParameterKey.WorldObjectID] = objectId },
        });
        Plugins.PluginHost.Removed(session, objectId, session.For(peer));
    }

    public static WorldObject? Undo(Session session, Snapshot removed, Player? by, long removedAt)
    {
        Snapshot back = session.World.PutBack(removed);
        session.Logic.Settle(back.Objects[0].Id);
        session.World.MarkChanged();
        session.Logic.Evaluate();
        session.Teams.Update();

        List<EventData> events = [];
        if (Environment.TickCount64 - removedAt < PrototypeGoneDelayMs)
            events.AddRange(back.Prototypes.Select(prototype => new EventData((byte)EventCode.UnregisterPrototype) { Parameters = { [(byte)ParameterKey.WorldInventoryID] = prototype.Id } }));
        Tell(session, events);
        GetNextGameBatch.SendAdded(session, by?.Actor ?? 0, new Snapshot(back.Prototypes, back.Objects, [], []));
        Tell(session, [.. back.Links.Select(link => Added(link, EventCode.AddLink)), .. back.ObjectLinks.Select(link => Added(link, EventCode.AddObjectLink))]);

        WorldObject? placed = session.World.Find(back.Objects[0].Id);
        if (placed is not null) Plugins.PluginHost.Added(session, placed, by);
        return placed;
    }

    static EventData Added(Link link, EventCode code) => new((byte)code)
    {
        Parameters =
        {
            [(byte)ParameterKey.LinkID] = link.Id,
            [(byte)ParameterKey.LinkFromID] = link.From,
            [(byte)ParameterKey.LinkToID] = link.To,
        },
    };

    static void Tell(Session session, List<EventData> events)
    {
        foreach (Player player in session.Players.Where(player => player.InWorld))
            foreach (EventData evt in events) player.Peer.Send(evt);
    }

    public static void Broadcast(Session session, int objectId, List<int> removedPrototypes, PhotonPeer? except, List<(int Id, bool ObjectLink)> links)
    {
        foreach ((int linkId, bool objectLink) in links)
        {
            var linkGone = new EventData((byte)(objectLink ? EventCode.RemoveObjectLink : EventCode.RemoveLink))
            {
                Parameters = { [(byte)ParameterKey.LinkID] = linkId },
            };
            foreach (Player player in session.Players)
                if (player.InWorld) player.Peer.Send(linkGone);
        }

        var objectGone = new EventData((byte)EventCode.UnregisterWorldObject)
        {
            Parameters = { [(byte)ParameterKey.WorldObjectID] = objectId },
        };
        foreach (Player player in session.Players)
            if (player.Peer != except && player.InWorld)
                player.Peer.Send(objectGone);

        if (removedPrototypes.Count == 0) return;
        Player[] audience = [.. session.Players.Where(player => player.InWorld)];
        _ = Task.Delay(PrototypeGoneDelayMs).ContinueWith(_ =>
        {
            foreach (int prototypeId in removedPrototypes.Where(id => session.World.FindPrototype(id) is null))
            {
                var prototypeGone = new EventData((byte)EventCode.UnregisterPrototype)
                {
                    Parameters = { [(byte)ParameterKey.WorldInventoryID] = prototypeId },
                };
                foreach (Player player in audience)
                    if (player.InWorld) player.Peer.Send(prototypeGone);
            }
        });
    }
}
