using System.Numerics;
using OpenKogama.Game;
using OpenKogama.World;

namespace OpenKogama.Feed;

sealed partial class FeedView
{
    const int WiresAtOnce = 5000;

    readonly Dictionary<int, (int From, int To)> _wires = [];
    int _looked;

    bool Building => !session.Play;

    public int? Fresh { get; set; }

    void Catalogue()
    {
        List<FeedKind> kinds = FeedCatalogue.For(me.ProfileId, me.ClientVersion);
        using var writer = new FeedWriter(FeedMessage.Catalogue);
        writer.Write((ushort)kinds.Count);
        foreach (FeedKind kind in kinds)
        {
            writer.Text(kind.Key);
            writer.Text(kind.Group);
            writer.Write(FeedParts.IsSingle(kind.Type));
            writer.Size(kind.Half);
            writer.Point(kind.Middle);
        }
        send(writer.ToArray());
    }

    public bool Knows(int id) => _things.ContainsKey(id);

    public void Done(int ticket, int thing, string why)
    {
        using var writer = new FeedWriter(FeedMessage.Done);
        writer.Write(ticket);
        writer.Write(thing);
        writer.Text(why);
        send(writer.ToArray());
    }

    public void Believe(int id, Vector3 at, Quaternion turn)
    {
        if (_things.TryGetValue(id, out FeedThing? thing)) _things[id] = thing with { Position = at, Turn = turn };
    }

    public void Settled(int id)
    {
        Refresh(id);
        if (session.World.Find(id) is not { } obj || session.World.Find(obj.ParentId) is not { Type: WorldObjectType.Blueprint } group) return;
        foreach (int other in _things.Where(entry => entry.Key != id && entry.Value.Parent == group.Id).Select(entry => entry.Key).ToList()) Refresh(other);
    }

    public void Again(int id)
    {
        List<(int Id, FeedThing Thing)> things = [.. session.World.Subtree(id).Where(obj => _things.ContainsKey(obj.Id)).Select(obj => (obj.Id, _things[obj.Id]))];
        foreach (var part in things.Chunk(ThingsAtOnce)) Things([.. part]);
        HashSet<int> ids = [.. things.Select(thing => thing.Id)];
        Wires([.. _wires.Where(wire => ids.Contains(wire.Value.From) || ids.Contains(wire.Value.To)).Select(wire => wire.Key)], false);
    }

    public static int WireOf(int link, bool acts) => link << 1 | (acts ? 1 : 0);

    public void Wires(bool all)
    {
        var now = new Dictionary<int, (int From, int To)>();
        foreach (bool acts in new[] { false, true })
            foreach (Link link in session.World.LinksOf(acts))
            {
                if (!_things.ContainsKey(link.From) || !_things.ContainsKey(link.To)) continue;
                bool turned = acts && session.World.Find(link.From) is { } from && FeedThings.IsModel(from);
                now[WireOf(link.Id, acts)] = turned ? (link.To, link.From) : (link.From, link.To);
            }
        List<int> changed = [.. now.Keys.Where(id => !_wires.TryGetValue(id, out var known) || known != now[id]), .. _wires.Keys.Where(id => !now.ContainsKey(id))];
        _wires.Clear();
        foreach ((int id, var ends) in now) _wires[id] = ends;
        if (all || changed.Count > 0) Wires(changed, all);
    }

    public void Rewire(int id) => Wires([id], false);

    void Wires(List<int> ids, bool all)
    {
        if (ids.Count == 0 && !all) return;
        foreach (int[] part in ids.Count == 0 ? [[]] : ids.Chunk(WiresAtOnce))
        {
            using var writer = new FeedWriter(FeedMessage.Wires);
            writer.Write(all);
            writer.Write((ushort)part.Length);
            foreach (int id in part)
            {
                writer.Write(id);
                writer.Write(_wires.ContainsKey(id));
                if (!_wires.TryGetValue(id, out (int From, int To) ends)) continue;
                writer.Write(ends.From);
                writer.Write(ends.To);
                writer.Write((byte)(id & 1));
            }
            send(writer.ToArray());
            all = false;
        }
    }

    public void Look(int id)
    {
        _looked = id;
        if (id != 0) Settings();
    }

    void Relook(int id)
    {
        if (_looked != 0 && session.World.Find(_looked) is { } thing && FeedParts.Of(FeedParts.Top(thing, session.World), session.World).Exists(part => part.Id == id)) Settings();
    }

    public void Settings()
    {
        if (!_things.ContainsKey(_looked) || session.World.Find(_looked) is not { } thing) return;
        using var writer = new FeedWriter(FeedMessage.Settings);
        List<(WorldObject Part, FeedSetting Setting)> settings = FeedSettings.Of(thing, session.World);
        writer.Write(_looked);
        writer.Write((ushort)settings.Count);
        foreach ((WorldObject part, FeedSetting setting) in settings) setting.Write(writer, part, me);
        send(writer.ToArray());
    }
}
