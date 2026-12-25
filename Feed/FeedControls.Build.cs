using System.Numerics;
using OpenKogama.Game;
using OpenKogama.Handlers.Operations;
using OpenKogama.Kogama;
using OpenKogama.Photon;
using OpenKogama.World;

namespace OpenKogama.Feed;

sealed partial class FeedControls
{
    const string Fine = "";
    const string NoRoom = "full";
    const string NotAllowed = "barred";
    const string InHand = "locked";
    const string Missing = "gone";
    const string Wrong = "bad";
    const int MostRemovals = 100;
    const int MostKeptCubes = 200_000;
    const float SmallestCube = 0.03125f;
    const float BiggestCube = 4f;
    const float Farthest = 1_000_000f;
    const byte FirstMaterial = 21;

    sealed record Removal(int Ticket, long At, List<Snapshot> Trees)
    {
        public int Cubes { get; } = Trees.Sum(tree => tree.Prototypes.Sum(prototype => prototype.Cubes.Count));
    }

    readonly List<Removal> _removals = [];
    readonly List<(int Ticket, int Thing)> _made = [];

    bool Builds => me.Mode == GameMode.Edit && !session.Play;

    string Refusal(int id)
    {
        if (!Builds) return NotAllowed;
        bool known = false;
        show(view => known = view.Knows(id));
        if (!known || session.World.Find(id) is not { } obj) return Missing;
        if (FeedParts.IsFixed(obj)) return Wrong;
        for (WorldObject? each = obj; each is not null; each = session.World.Find(each.ParentId))
            if (Held(each)) return InHand;
        return Fine;
    }

    bool Held(WorldObject obj) => obj.Owner is int owner && owner != me.Actor && session.Players.Any(player => player.Actor == owner);

    void Answer(int ticket, int id, string why) => show(view => view.Done(ticket, id, why));

    void Made(int ticket, int id, string why)
    {
        if (id != 0) _made.Add((ticket, id));
        if (_made.Count > MostRemovals) _made.RemoveAt(0);
        Answer(ticket, id, why);
    }

    void Mood(FeedMood? mood)
    {
        if (Builds) session.Mood = mood?.ToArray();
        show(view =>
        {
            if (Builds) view.Believe(mood);
            else view.SkyAgain();
        });
    }

    void Publish(int ticket)
    {
        bool may = Builds && session.WorldId is not null && Plugins.PluginHost.Admin(me);
        if (may) session.Publish();
        Answer(ticket, 0, may ? Fine : NotAllowed);
    }

    static bool Reachable(Vector3 at) => MathF.Max(MathF.Abs(at.X), MathF.Max(MathF.Abs(at.Y), MathF.Abs(at.Z))) <= Farthest;

    static (ParameterKey Key, object Value)[] Place(Vector3 at, Quaternion turn) =>
    [
        (ParameterKey.PosX, at.X), (ParameterKey.PosY, at.Y), (ParameterKey.PosZ, at.Z),
        (ParameterKey.RotX, turn.X), (ParameterKey.RotY, turn.Y), (ParameterKey.RotZ, turn.Z), (ParameterKey.RotW, turn.W),
    ];

    void Put(int ticket, string key, Vector3 at, Quaternion turn, float size, byte[] cubes)
    {
        (int id, string why) = !Builds ? (0, NotAllowed)
            : !Reachable(at) || FeedCatalogue.Find(key, me.ProfileId, me.ClientVersion) is not { } kind ? (0, Wrong)
            : FeedParts.IsSingle(kind.Type) && session.World.FindFirst(kind.Type) is not null ? (0, NoRoom)
            : kind.Key == FeedCatalogue.Model ? PutModel(at, turn, size, cubes) : PutItem(kind, at, turn);
        Made(ticket, id, why);
    }

    (int Id, string Why) PutModel(Vector3 at, Quaternion turn, float size, byte[] cubes)
    {
        if (size is < SmallestCube or > BiggestCube || !float.IsInteger(MathF.Log2(size))) return (0, Wrong);
        var cells = CubeModel.Changes(cubes);
        byte[]? first = cells.Find(cell => cell.Cube is not null).Cube;
        byte material = first is null ? FirstMaterial : CubeModel.Materials(first)[0];
        if (Added(OperationCode.RequestBuiltInItem, at, turn,
            [
                (ParameterKey.BuiltInType, RequestBuiltInItem.CubeModelItem),
                (ParameterKey.ScaleX, size), (ParameterKey.ScaleY, size), (ParameterKey.ScaleZ, size),
                (ParameterKey.Data, new Dictionary<object, object?> { [(byte)1] = size, [(byte)2] = material }),
            ]) is not int id || session.World.Find(id)?.PrototypeId is not int model) return (0, NotAllowed);
        if (first is null) return (id, Fine);

        List<byte> changes = [.. cubes];
        if (!cells.Exists(cell => cell is { X: 0, Y: 0, Z: 0 })) CubeModel.AppendDeleted(changes, 0, 0, 0);
        byte[] all = [.. changes];
        ask(OperationCode.UpdatePrototype, [(ParameterKey.WorldInventoryID, model), (ParameterKey.WorldInventoryData, all)]);
        show(view => view.Correct(model, CubeModel.Changes(all), all: true));
        return (id, Fine);
    }

    (int Id, string Why) PutItem(FeedKind kind, Vector3 at, Quaternion turn)
    {
        if (Added(OperationCode.AddItemToWorld, at, FeedThings.Untipped(kind.Type, turn), [(ParameterKey.ItemID, kind.Item)]) is not int id || session.World.Find(id) is not { } root) return (0, NotAllowed);
        Vector3 middle = FeedParts.Middle(root, session.World);
        if (middle == Vector3.Zero) return (id, Fine);
        foreach (WorldObject child in session.World.Subtree(id).Where(obj => obj.ParentId == id))
            Settle(child.Id, FeedThings.ToVector(child.Position) - middle, new Quaternion(child.Rotation[0], child.Rotation[1], child.Rotation[2], child.Rotation[3]));
        return (id, Fine);
    }

    int? Added(OperationCode code, Vector3 at, Quaternion turn, (ParameterKey Key, object Value)[] what)
    {
        int root = session.World.RootId;
        Matrix4x4 place = Matrix4x4.CreateFromQuaternion(turn) * Matrix4x4.CreateTranslation(at);
        if (Matrix4x4.Invert(session.World.WorldMatrix(root), out Matrix4x4 inward) && Matrix4x4.Decompose(place * inward, out _, out Quaternion turned, out Vector3 moved)) (at, turn) = (moved, turned);
        int? id = null;
        show(view => view.Fresh = null);
        ask(code, [.. what, .. Place(at, turn), (ParameterKey.OwnerActorNr, 0), (ParameterKey.WorldObjectGroupID, root)]);
        show(view => id = view.Fresh);
        return id;
    }

    bool Settle(int id, Vector3 at, Quaternion turn)
    {
        OperationResponse? answer = ask(OperationCode.TransferOwnership,
            [(ParameterKey.WorldObjectID, id), (ParameterKey.OwnerActorNr, 0), (ParameterKey.FinalizeTransform, true), .. Place(at, turn)]);
        show(view => view.Settled(id));
        return answer is { ReturnCode: 0 };
    }

    void Shift(int id, Vector3 at, Quaternion turn, bool last)
    {
        show(view => view.Believe(id, at, turn));
        if (Refusal(id) != Fine || session.World.Find(id) is not { } obj || FeedParts.IsPart(obj, session.World) || !Reachable(at))
        {
            show(view => view.Refresh(id));
            return;
        }
        turn = FeedThings.Untipped(obj.Type, turn);
        if (last)
        {
            Settle(id, at, turn);
            return;
        }
        if (obj.Owner != me.Actor
            && ask(OperationCode.TransferOwnership, [(ParameterKey.WorldObjectID, id), (ParameterKey.OwnerActorNr, me.Actor), (ParameterKey.FinalizeTransform, false)]) is not { ReturnCode: 0 })
        {
            show(view => view.Refresh(id));
            return;
        }
        ask(OperationCode.UpdateWorldObject,
        [
            (ParameterKey.WorldObjectID, id),
            (ParameterKey.Timestamp, me.Peer.ServerTime),
            .. Place(at, turn),
            (ParameterKey.ByteRotation, QuaternionCompression.ToBytes(turn.X, turn.Y, turn.Z, turn.W)),
            (ParameterKey.TransformPackageType, (byte)TransformPackage.Interpolate),
        ]);
    }

    void Remove(int ticket, List<int> ids)
    {
        List<Snapshot> trees = [];
        string why = Missing;
        var done = new HashSet<int>();
        foreach (int id in ids)
        {
            string refusal = Refusal(id);
            if (refusal == Fine && session.World.Find(id) is { } obj)
            {
                WorldObject whole = FeedParts.Whole(obj, session.World);
                List<WorldObject> under = session.World.Subtree(whole.Id);
                Snapshot tree = session.World.Around(whole.Id);
                refusal = under.Exists(Held) ? InHand
                    : LastSpawn(under) ? Wrong
                    : ask(OperationCode.UnregisterWorldObject, [(ParameterKey.WorldObjectID, whole.Id)]) is not { ReturnCode: 0 } ? NotAllowed : Fine;
                if (refusal == Fine)
                {
                    trees.Add(tree);
                    done.UnionWith(under.Select(each => each.Id));
                    show(view => view.Gone(whole.Id));
                    continue;
                }
            }
            if (done.Contains(id)) continue;
            why = refusal;
            show(view => view.Again(id));
        }
        if (trees.Count > 0)
        {
            _removals.Add(new Removal(ticket, Environment.TickCount64, trees));
            while (_removals.Count > MostRemovals || _removals.Count > 1 && _removals.Sum(removal => removal.Cubes) > MostKeptCubes) _removals.RemoveAt(0);
        }
        Answer(ticket, trees.Count > 0 ? trees[0].Objects[0].Id : 0, trees.Count > 0 ? Fine : why);
    }

    bool LastSpawn(List<WorldObject> going)
    {
        List<WorldObject> spawns = [.. FeedThings.SpawnTypes.Append(WorldObjectType.AvatarSpawnRoleCreator).SelectMany(session.World.FindAll)];
        return spawns.Count > 0 && spawns.TrueForAll(spawn => going.Exists(obj => obj.Id == spawn.Id));
    }

    void Restore(int ticket, int which)
    {
        int at = _removals.FindLastIndex(removal => removal.Ticket == which);
        if (at < 0 && _made.FindLast(made => made.Ticket == which).Thing is var lost and not 0)
            at = _removals.FindLastIndex(removal => removal.Trees.Exists(tree => tree.Objects.Any(obj => obj.Id == lost)));
        string why = !Builds ? NotAllowed
            : at < 0 ? Missing
            : _removals[at].Trees.SelectMany(tree => tree.Objects).Any(obj => FeedParts.IsSingle(obj.Type) && session.World.FindFirst(obj.Type) is not null) ? NoRoom : Fine;
        int first = 0;
        if (why == Fine)
        {
            Removal back = _removals[at];
            _removals.RemoveAt(at);
            foreach (Snapshot tree in back.Trees.AsEnumerable().Reverse())
            {
                first = UnregisterWorldObject.Undo(session, tree, me, back.At)?.Id ?? first;
                int old = tree.Objects[0].Id, now = first;
                if (old != now) _made.AddRange([.. _made.Where(made => made.Thing == old).Select(made => (made.Ticket, now))]);
            }
        }
        Answer(ticket, first, why);
    }

    void Copy(int ticket, int id, Vector3 at, Quaternion turn)
    {
        string why = Refusal(id);
        int copy = 0;
        if (why == Fine && session.World.Find(id) is { } obj)
        {
            WorldObject whole = FeedParts.Whole(obj, session.World);
            List<WorldObject> originals = session.World.Subtree(whole.Id);
            if (whole.Type == WorldObjectType.CollectTheItem || !Reachable(at)) why = Wrong;
            else if (originals.Exists(each => FeedParts.IsSingle(each.Type))) why = NoRoom;
            else if (ask(OperationCode.CloneWorldObjectTree,
                [(ParameterKey.WorldObjectID, whole.Id), (ParameterKey.OwnerActorNr, 0), (ParameterKey.CloneToRootGroup, false), (ParameterKey.SetAsPreviewItem, false)])
                is not { ReturnCode: 0 } answer || answer.Parameters.GetValueOrDefault((byte)ParameterKey.WorldObjectID) is not int clone) why = NotAllowed;
            else
            {
                turn = FeedThings.Untipped(obj.Type, turn);
                if (whole.Id != id) (at, turn) = Carried(whole, obj, at - FeedThings.Raised(obj, session.World), turn);
                Settle(clone, at, turn);
                List<WorldObject> copies = session.World.Subtree(clone);
                foreach (WorldObject model in copies.Where(each => each.Type == WorldObjectType.CubeModel))
                    if (Refusal(model.Id) == Fine) ask(OperationCode.RequestWoUniquePrototype, [(ParameterKey.WorldObjectID, model.Id)]);
                copy = copies[Math.Max(0, originals.FindIndex(each => each.Id == id))].Id;
            }
        }
        Made(ticket, copy, why);
    }

    (Vector3 At, Quaternion Turn) Carried(WorldObject whole, WorldObject part, Vector3 at, Quaternion turn)
    {
        Matrix4x4 wanted = Matrix4x4.CreateScale(FeedThings.ToVector(part.Scale)) * Matrix4x4.CreateFromQuaternion(turn) * Matrix4x4.CreateTranslation(at) * session.World.WorldMatrix(part.ParentId);
        return Matrix4x4.Invert(session.World.WorldMatrix(part.Id), out Matrix4x4 outward) && Matrix4x4.Invert(session.World.WorldMatrix(whole.ParentId), out Matrix4x4 inward)
            && Matrix4x4.Decompose(session.World.WorldMatrix(whole.Id) * outward * wanted * inward, out _, out Quaternion turned, out Vector3 moved) ? (moved, turned) : (at, turn);
    }

    void Wire(int ticket, int from, int to, bool acts, bool make)
    {
        string why = Refusal(from) is var first && first != Fine ? first : Refusal(to);
        int wire = 0;
        if (why == Fine && session.World.Find(from) is { } source && session.World.Find(to) is { } target)
            (wire, why) = make ? Join(source, target, acts) : Part(source, target, acts);
        Answer(ticket, wire, why);
    }

    (int Wire, string Why) Join(WorldObject from, WorldObject to, bool acts)
    {
        if (FeedParts.WithPort(from, acts ? FeedPort.Model : FeedPort.Out, session.World) is not { } source
            || (acts ? to.Type == WorldObjectType.CubeModel ? to : null : FeedParts.WithPort(to, FeedPort.In, session.World)) is not { } target
            || source.Id == target.Id || Joined(source.Id, target.Id, acts) is not null || !acts && Leads(target.Id, source.Id)) return (0, Wrong);
        if (ask(acts ? OperationCode.AddObjectLink : OperationCode.AddLink, [(ParameterKey.LinkFromID, source.Id), (ParameterKey.LinkToID, target.Id)])
            is not { ReturnCode: 0 } answer || answer.Parameters.GetValueOrDefault((byte)ParameterKey.LinkID) is not int link) return (0, NotAllowed);
        show(view => view.Wires(false));
        return (FeedView.WireOf(link, acts), Fine);
    }

    (int Wire, string Why) Part(WorldObject from, WorldObject to, bool acts)
    {
        WorldObject source = FeedParts.WithPort(from, acts ? FeedPort.Model : FeedPort.Out, session.World) ?? from;
        WorldObject target = acts ? to : FeedParts.WithPort(to, FeedPort.In, session.World) ?? to;
        if (Joined(source.Id, target.Id, acts) is not { } link) return (0, Missing);
        bool gone = ask(acts ? OperationCode.RemoveObjectLink : OperationCode.RemoveLink, [(ParameterKey.LinkID, link.Id)]) is { ReturnCode: 0 };
        int wire = FeedView.WireOf(link.Id, acts);
        show(view =>
        {
            if (gone) view.Wires(false);
            else view.Rewire(wire);
        });
        return gone ? (wire, Fine) : (0, NotAllowed);
    }

    Link? Joined(int from, int to, bool acts) =>
        session.World.LinksOf(acts).Find(link => (link.From, link.To) == (from, to) || acts && (link.From, link.To) == (to, from));

    bool Leads(int from, int to)
    {
        ILookup<int, int> next = session.World.LinksOf(false).ToLookup(link => link.From, link => link.To);
        var seen = new HashSet<int> { from };
        var pending = new Queue<int>([from]);
        while (pending.TryDequeue(out int current))
        {
            if (current == to) return true;
            foreach (int each in next[current])
                if (seen.Add(each)) pending.Enqueue(each);
        }
        return false;
    }

    void Set(int id, string key, FeedReader message)
    {
        if (Refusal(id) == Fine && session.World.Find(id) is { } thing
            && FeedSettings.Of(thing, session.World).Find(entry => entry.Setting.Key == key) is ({ } part, { } setting)
            && setting.Read(message, part, me, out bool removes) is { } table)
        {
            object? before = setting.Now(part);
            ask(removes ? OperationCode.RemoveWorldObjectDataPartial : OperationCode.UpdateWorldObjectDataPartial,
                [(ParameterKey.WorldObjectID, part.Id), (removes ? ParameterKey.WorldObjectDataToRemove : ParameterKey.WorldObjectData, table)]);
            if (session.World.Find(part.Id) is { } changed && !Equals(before, setting.Now(changed))) return;
        }
        show(view => view.Settings());
    }
}
