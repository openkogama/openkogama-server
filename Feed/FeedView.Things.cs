using OpenKogama.World;

namespace OpenKogama.Feed;

sealed partial class FeedView
{
    const int ThingsAtOnce = 1000;

    readonly Dictionary<int, FeedThing> _things = [];
    readonly HashSet<int> _models = [];
    HashSet<int> _unpowered = [];
    Dictionary<int, List<int>> _hiders = [];

    void Add(Snapshot added)
    {
        _hiders = Hiders();
        var players = new HashSet<int>();
        var shown = new List<WorldObject>();
        foreach (WorldObject obj in added.Objects)
        {
            if (FeedThings.IsPlayer(obj) || players.Contains(obj.ParentId)) players.Add(obj.Id);
            else if (FeedThings.Shown(obj)) shown.Add(obj);
        }

        foreach (WorldObject[] part in shown.Chunk(ThingsAtOnce))
        {
            var things = new List<(int Id, FeedThing Thing)>();
            foreach (WorldObject obj in part)
            {
                FeedThing thing = Thing(obj);
                _things[obj.Id] = thing;
                Model(thing.Model);
                things.Add((obj.Id, thing));
            }
            Things(things);
        }
    }

    void Model(int id)
    {
        if (id != 0 && !_models.Contains(id) && session.World.FindPrototype(id) is { } prototype && _models.Add(id)) send(FeedModels.Model(prototype));
    }

    void Things(List<(int Id, FeedThing Thing)> things)
    {
        using var writer = new FeedWriter(FeedMessage.Things);
        writer.Write((ushort)things.Count);
        foreach ((int id, FeedThing thing) in things)
        {
            writer.Write(id);
            writer.Write(thing.Parent);
            writer.Write(thing.Model);
            writer.Point(thing.Position);
            writer.Turn(thing.Turn);
            writer.Size(thing.Scale);
            Traits(writer, thing.Traits, []);
        }
        send(writer.ToArray());
    }

    static void Traits(FeedWriter writer, List<(FeedTrait Trait, byte[] Data)> traits, List<FeedTrait> gone)
    {
        writer.Write((byte)(traits.Count + gone.Count));
        foreach ((FeedTrait trait, byte[] data) in traits)
        {
            writer.Write((byte)trait);
            writer.Write((ushort)data.Length);
            writer.Write(data);
        }
        foreach (FeedTrait trait in gone)
        {
            writer.Write((byte)trait);
            writer.Write(ushort.MaxValue);
        }
    }

    FeedThing Thing(WorldObject obj)
    {
        bool hidden = session.Play && _hiders.TryGetValue(obj.Id, out List<int>? hiders) && hiders.All(_unpowered.Contains);
        return FeedThings.Of(obj, session.World, session.Play && _unpowered.Contains(obj.Id), hidden, true, 0);
    }

    Dictionary<int, List<int>> Hiders()
    {
        var hiders = new Dictionary<int, List<int>>();
        void Hide(int id, int by)
        {
            if (session.World.Find(by)?.Type != WorldObjectType.ModelToggle) return;
            if (!hiders.TryGetValue(id, out List<int>? all)) hiders[id] = all = [];
            all.Add(by);
        }
        foreach (Link link in session.World.LinksOf(objectLink: true))
        {
            Hide(link.To, link.From);
            Hide(link.From, link.To);
        }
        return hiders;
    }
}
