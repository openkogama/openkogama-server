using System.Numerics;
using OpenKogama.Game;
using OpenKogama.Kogama;
using OpenKogama.Photon;
using OpenKogama.World;

namespace OpenKogama.Feed;

sealed partial class FeedView
{
    const int ThingsAtOnce = 1000;
    const int LongestGlideMs = 60_000;
    const int SwingMs = 60;
    const byte Driver = 0;
    const byte Stand = 1;
    const byte SpawnedVehicle = 3;
    const byte SeatedVehicle = 4;
    const string Explosion = "explosion";
    const float ExplosiveRadius = 10f;
    const byte ExplosiveBlast = 3;
    const float UsualFade = 0.9f;
    const float EmptyFade = 0.6f;

    readonly Dictionary<int, FeedThing> _things = [];
    readonly Dictionary<int, int> _stamps = [];
    readonly Dictionary<int, int> _seats = [];
    readonly HashSet<int> _models = [];
    readonly HashSet<int> _taken = [];
    readonly HashSet<int> _empty = [];
    HashSet<int> _unpowered = [];
    Dictionary<int, List<int>> _hiders = [];
    Dictionary<int, List<int>> _faders = [];
    FeedRubble? _rubble;

    void Add(Snapshot added)
    {
        (_hiders, _faders) = (Acting(WorldObjectType.ModelToggle), Acting(WorldObjectType.ModelTransparency));
        var players = new HashSet<int>();
        var shown = new List<WorldObject>();
        foreach (WorldObject obj in added.Objects)
        {
            if (FeedThings.IsPlayer(obj) || players.Contains(obj.ParentId)) players.Add(obj.Id);
            else if (FeedThings.Shown(obj)) shown.Add(obj);
            if (FeedThings.PickupOf(obj) is not null && !session.PickupReady(obj.Id)) _taken.Add(obj.Id);
            if (FeedThings.IsStand(obj) && !session.PickupReady(obj.Id)) _empty.Add(obj.Id);
            if (FeedThings.IsPlayer(obj) && obj.Owner is int actor && session.World.Find(obj.ParentId) is { } parent && Vehicles.Types.Contains(parent.Type)) _seats[parent.Id] = actor;
        }

        foreach (WorldObject[] part in shown.Chunk(ThingsAtOnce))
        {
            var things = new List<(int Id, FeedThing Thing)>();
            foreach (WorldObject obj in part)
                TickErrors.Guard("feed thing", () =>
                {
                    FeedThing thing = Thing(obj);
                    _things[obj.Id] = thing;
                    Model(thing.Model);
                    things.Add((obj.Id, thing));
                });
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

    bool OfClass(WorldObject obj)
    {
        for (WorldObject? at = obj; at is not null; at = session.World.Find(at.ParentId))
            if (at.Type == WorldObjectType.AvatarSpawnRoleCreator) return true;
        return false;
    }

    FeedThing Thing(WorldObject obj)
    {
        bool hidden = session.Play && (_hiders.TryGetValue(obj.Id, out List<int>? hiders) && hiders.All(_unpowered.Contains) || OfClass(obj));
        Foe? foe = session.Foes.Find(obj.Id) ?? (FeedThings.IsModel(obj) ? session.Foes.Find(obj.ParentId) : null);
        bool ready = !_taken.Contains(obj.Id) && !_empty.Contains(obj.Id);
        FeedThing thing = FeedThings.Of(obj, session.World, session.Play && _unpowered.Contains(obj.Id), hidden, ready, _seats.GetValueOrDefault(obj.Id), me.Level, foe, !session.Play);
        if (obj.Type == WorldObjectType.CountingCube)
        {
            using var writer = new FeedWriter();
            writer.Write(session.Logic.Count(obj));
            thing.Traits.Add((FeedTrait.Count, writer.ToArray()));
        }
        if (Faded(obj) is > 0f and var faded)
        {
            using var writer = new FeedWriter();
            writer.Write(faded);
            thing.Traits.Add((FeedTrait.Faded, writer.ToArray()));
        }
        if (session.Play && FeedThings.IsModel(obj) && Doors.Of(obj, session.World) is { } door)
        {
            (Vector3 position, Quaternion turn) = session.Doors.Placed(door, thing.Position, thing.Turn);
            return thing with { Position = position, Turn = turn };
        }
        return foe?.Id == obj.Id && _foes.TryGetValue(obj.Id, out FoeSeen? seen) && _things.TryGetValue(obj.Id, out FeedThing? known) && seen.MovedAt != 0
            ? thing with { Position = known.Position, Turn = known.Turn } : thing;
    }

    float Faded(WorldObject obj)
    {
        if (Building) return 0f;
        if (OfEmpty(obj)) return EmptyFade;
        if (!_faders.TryGetValue(obj.Id, out List<int>? faders) || faders.Find(fader => !_unpowered.Contains(fader)) is not (not 0 and var fader)) return 0f;
        float solid = session.World.Find(fader) is { } by ? FeedThings.Number(by.Data, "alpha", UsualFade) : 0f;
        return solid > 0f ? Math.Clamp(1f - solid, 0f, 1f) : 0f;
    }

    bool OfEmpty(WorldObject obj)
    {
        for (WorldObject? at = _empty.Count > 0 ? session.World.Find(obj.ParentId) : null; at is not null; at = session.World.Find(at.ParentId))
            if (_empty.Contains(at.Id)) return true;
        return false;
    }

    void Vacated(EventData data)
    {
        if (Table(data, ParameterKey.WorldObjectIDs).GetValueOrDefault(Stand) is int stand && !session.PickupReady(stand) && _empty.Add(stand)) Restand(stand);
    }

    public void Restock()
    {
        foreach (int stand in _empty.Where(session.PickupReady).ToList())
        {
            _empty.Remove(stand);
            Restand(stand);
        }
    }

    void Restand(int stand)
    {
        foreach (WorldObject part in session.World.Subtree(stand)) Refresh(part);
    }

    public void Swung(List<int> doors)
    {
        foreach (int id in doors)
        {
            if (!_things.TryGetValue(id, out FeedThing? known) || session.World.Find(id) is not { } model) continue;
            FeedThing next = Thing(model);
            if (known.SamePlace(next)) continue;
            _things[id] = next;
            Move(id, next, SwingMs);
        }
    }

    public void Refresh(int id)
    {
        if (session.World.Find(id) is { } obj) Refresh(obj);
    }

    void Refresh(WorldObject obj)
    {
        if (!_things.TryGetValue(obj.Id, out FeedThing? known)) return;
        FeedThing next = Thing(obj);
        _things[obj.Id] = next;
        if (!known.SameThing(next))
        {
            Model(next.Model);
            Things([(obj.Id, next)]);
            return;
        }
        if (!known.SamePlace(next)) Move(obj.Id, next, 0);

        List<(FeedTrait Trait, byte[] Data)> changed = [.. next.Traits.Where(trait => !known.Traits.Exists(old => old.Trait == trait.Trait && old.Data.AsSpan().SequenceEqual(trait.Data)))];
        List<FeedTrait> gone = [.. known.Traits.Select(trait => trait.Trait).Where(trait => !next.Traits.Exists(left => left.Trait == trait))];
        if (changed.Count + gone.Count == 0) return;
        using var writer = new FeedWriter(FeedMessage.Traits);
        writer.Write(obj.Id);
        Traits(writer, changed, gone);
        send(writer.ToArray());
    }

    void Move(int id, FeedThing thing, int glide)
    {
        using var writer = new FeedWriter(FeedMessage.Move);
        writer.Write(id);
        writer.Point(thing.Position);
        writer.Turn(thing.Turn);
        writer.Size(thing.Scale);
        writer.Write((ushort)glide);
        send(writer.ToArray());
    }

    void Glide(int id, EventData data)
    {
        if (!_things.TryGetValue(id, out FeedThing? thing) || Point(data) is not Vector3 position) return;
        int stamp = Number(data, ParameterKey.Timestamp);
        bool jump = data[(byte)ParameterKey.TransformPackageType] is (byte)TransformPackage.Teleport;
        int glide = jump || !_stamps.TryGetValue(id, out int last) ? 0 : Math.Clamp(stamp - last, 0, LongestGlideMs);
        _stamps[id] = stamp;
        if (session.World.Find(id) is { } moved) position += FeedThings.Raised(moved, session.World);
        thing = thing with { Position = position, Turn = Exact(id, data) ?? thing.Turn };
        _things[id] = thing;
        Move(id, thing, glide);
    }

    Quaternion? Exact(int id, EventData data)
    {
        if (data[(byte)ParameterKey.ByteRotation] is byte[] packed && session.World.Find(id) is { } obj
            && QuaternionCompression.ToBytes(obj.Rotation[0], obj.Rotation[1], obj.Rotation[2], obj.Rotation[3]).AsSpan().SequenceEqual(packed))
            return Quaternion.Normalize(new Quaternion(obj.Rotation[0], obj.Rotation[1], obj.Rotation[2], obj.Rotation[3]));
        return Turn(data);
    }

    public void Gone(int id)
    {
        if (!_things.ContainsKey(id)) return;
        var gone = new HashSet<int> { id };
        for (int count = 0; count != gone.Count;)
        {
            count = gone.Count;
            foreach ((int child, FeedThing thing) in _things)
                if (gone.Contains(thing.Parent)) gone.Add(child);
        }
        foreach (int each in gone)
        {
            _things.Remove(each);
            _stamps.Remove(each);
            _seats.Remove(each);
            _foes.Remove(each);
        }
        using var writer = new FeedWriter(FeedMessage.Gone);
        writer.Write((ushort)1);
        writer.Write(id);
        send(writer.ToArray());
    }

    void Changed(int id, EventData data)
    {
        if (session.World.Find(id) is not { } obj || !_things.ContainsKey(id)) return;
        List<(string Key, PackedType Type, object Value)> values = [.. obj.Data];
        if ((EventCode)data.Code != EventCode.RemoveWorldObjectDataPartial) PackedData.Merge(values, Table(data, ParameterKey.WorldObjectData));
        Refresh(new WorldObject
        {
            Id = obj.Id,
            ParentId = obj.ParentId,
            Type = obj.Type,
            Position = obj.Position,
            Rotation = obj.Rotation,
            Scale = obj.Scale,
            Data = values,
            Owner = obj.Owner,
            Runtime = obj.Runtime,
        });
        if (Building) Relook(id);
        if (obj.Type != WorldObjectType.Blueprint) return;
        foreach (int child in _things.Where(entry => entry.Value.Parent == id).Select(entry => entry.Key).ToList()) Refresh(child);
    }

    void Edited(int prototype, byte[] changes)
    {
        if (!_models.Contains(prototype)) return;
        foreach (byte[] edit in FeedModels.Edits(prototype, CubeModel.Changes(changes))) send(edit);
    }

    void Scaled(int prototype)
    {
        foreach (int id in _things.Where(entry => entry.Value.Model == prototype).Select(entry => entry.Key).ToList()) Refresh(id);
    }

    void Ungrouped(int group)
    {
        foreach (int child in _things.Where(entry => entry.Value.Parent == group).Select(entry => entry.Key).ToList()) Refresh(child);
        Gone(group);
    }

    void Linked()
    {
        List<int> before = [.. _hiders.Keys, .. _faders.Keys];
        (_hiders, _faders) = (Acting(WorldObjectType.ModelToggle), Acting(WorldObjectType.ModelTransparency));
        foreach (int id in before.Union(_hiders.Keys).Union(_faders.Keys)) Refresh(id);
    }

    public List<Vector3> Power(HashSet<int> unpowered)
    {
        if (Building || unpowered.SetEquals(_unpowered)) return [];
        List<Vector3> blasts = [.. _unpowered.Where(id => !unpowered.Contains(id) && session.World.Find(id)?.Type == WorldObjectType.Explosives)
            .Select(id => session.World.WorldMatrix(id).Translation)];
        HashSet<int> changed = [.. unpowered];
        changed.SymmetricExceptWith(_unpowered);
        _unpowered = unpowered;
        foreach (int id in changed) Refresh(id);
        foreach ((int id, List<int> acting) in _hiders.Concat(_faders))
            if (acting.Exists(changed.Contains)) Refresh(id);
        foreach (Vector3 blast in blasts)
        {
            Effect(Explosion, blast, Vector3.Zero, ExplosiveRadius);
            if (Rubble() is { } rubble) Broke([rubble.Blast(ExplosiveBlast, blast)]);
        }
        return blasts;
    }

    void Seated(EventData data, byte vehicleKey)
    {
        Dictionary<object, object?> ids = Table(data, ParameterKey.WorldObjectIDs);
        if (ids.GetValueOrDefault(vehicleKey) is not int vehicle || ids.GetValueOrDefault(Driver) is not int driver) return;
        if (!_things.ContainsKey(vehicle)) Add(session.World.SubtreeSnapshot(vehicle));
        if (session.World.Find(driver)?.Owner is not int actor) return;
        Seat(vehicle, actor);
    }

    void Seat(int vehicle, int actor)
    {
        foreach (int left in _seats.Where(entry => entry.Value == actor && entry.Key != vehicle).Select(entry => entry.Key).ToList()) Free(left);
        _seats[vehicle] = actor;
        Refresh(vehicle);
        Sit(actor, true);
    }

    void Unseated(int avatar)
    {
        if (session.World.Find(avatar)?.Owner is not int actor) return;
        foreach (int left in _seats.Where(entry => entry.Value == actor).Select(entry => entry.Key).ToList()) Free(left);
        Sit(actor, false);
    }

    void Wrecked(int id)
    {
        if (session.World.Find(id) is not { } vehicle || !Vehicles.Types.Contains(vehicle.Type) || !_things.ContainsKey(id)) return;
        Effect(Explosion, session.World.WorldMatrix(id).Translation, Vector3.Zero, vehicle.Type == WorldObjectType.JetPack ? ExplosiveRadius / 2f : ExplosiveRadius);
        Gone(id);
    }

    void Free(int vehicle)
    {
        _seats.Remove(vehicle);
        Refresh(vehicle);
    }

    public void Picked(int id, bool ready)
    {
        if (ready ? _taken.Remove(id) : _taken.Add(id)) Refresh(id);
    }

    FeedRubble? Rubble() => _rubble ??=
        Terrain(WorldObjectType.CubeModelPrototypeTerrain) is { } coarse && Terrain(WorldObjectType.CubeModelTerrainFineGrained) is { } fine ? new FeedRubble(coarse, fine) : null;

    Prototype? Terrain(WorldObjectType type) => session.World.FindFirst(type)?.PrototypeId is int id ? session.World.FindPrototype(id) : null;

    void Broke(IReadOnlyList<byte[]> runtimeEvents)
    {
        if (runtimeEvents.Count == 0 || Rubble() is not { } rubble) return;
        var coarse = new List<(CubeAction, short, short, short, byte[]?)>();
        var fine = new List<(CubeAction, short, short, short, byte[]?)>();
        foreach (byte[] runtimeEvent in runtimeEvents)
        {
            (var blocks, var pieces) = rubble.Apply(runtimeEvent);
            coarse.AddRange(blocks);
            fine.AddRange(pieces);
        }
        foreach (byte[] edit in FeedModels.Edits(rubble.Coarse, coarse).Concat(FeedModels.Edits(rubble.Fine, fine))) send(edit);
    }

    void Blown(byte[] runtimeEvent)
    {
        if (Rubble() is { } rubble && TerrainEvents.Valid(runtimeEvent) && FeedRubble.RadiusOf(runtimeEvent[0]) is float radius)
            Effect(Explosion, rubble.Center(TerrainEvents.Cube(runtimeEvent)), Vector3.Zero, radius);
        Broke([runtimeEvent]);
    }

    public void Correct(int model, IEnumerable<(CubeAction Action, short X, short Y, short Z, byte[]? Cube)> asked, bool all = false)
    {
        if (session.World.FindPrototype(model) is not { } prototype || !_models.Contains(model)) return;
        var kept = new List<(CubeAction, short, short, short, byte[]?)>();
        foreach ((_, short x, short y, short z, byte[]? cube) in asked)
        {
            byte[]? actual = prototype.Cubes.Get(x, y, z);
            if (all || (actual is null ? cube is not null : cube is null || !FeedModels.Same(actual, cube)))
                kept.Add((actual is null ? CubeAction.Deleted : CubeAction.Added, x, y, z, actual is null ? null : FeedModels.One(actual)));
        }
        foreach (byte[] edit in FeedModels.Edits(model, kept)) send(edit);
    }

    void Restarted()
    {
        List<int> taken = [.. _taken];
        _taken.Clear();
        foreach (int id in taken) Refresh(id);
        self.Checkpoint = null;
        Place(FeedPlace.Spawn);
    }

    void Mended()
    {
        if (Rubble() is not { } rubble) return;
        _rubble = null;
        foreach (int id in new[] { rubble.Coarse, rubble.Fine })
            if (_models.Remove(id)) Model(id);
    }

    public byte[]? BlastAt(byte type, Vector3 at) =>
        Rubble() is { } rubble && rubble.Blast(type, at) is var blast && (type == ExplosiveBlast || rubble.Breaks(blast)) ? blast : null;

    public byte[]? Placed(Vector3 at, Vector3 normal, byte material) => Rubble()?.Put(at, normal, material);

    public void Effect(string key, Vector3 at, Vector3 direction, float amount)
    {
        using var writer = new FeedWriter(FeedMessage.Effect);
        writer.Text(key);
        writer.Point(at);
        writer.Point(direction);
        writer.Write(amount);
        send(writer.ToArray());
    }

    Dictionary<int, List<int>> Acting(WorldObjectType type)
    {
        var acting = new Dictionary<int, List<int>>();
        void Act(int on, int by)
        {
            if (session.World.Find(by)?.Type != type) return;
            if (!acting.TryGetValue(on, out List<int>? all)) acting[on] = all = [];
            all.Add(by);
        }
        foreach (Link link in session.World.LinksOf(objectLink: true))
        {
            Act(link.To, link.From);
            Act(link.From, link.To);
        }
        return acting;
    }
}
