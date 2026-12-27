using OpenKogama.Kogama;
using OpenKogama.Photon;
using OpenKogama.World;

namespace OpenKogama.Game;

public sealed class Logic(Session session)
{
    const int MaxPasses = 64;
    const int MaxCyclePasses = 256;
    const int NoOutput = -1;
    public const int FrameInterval = 100;
    const int StepInterval = 1000;
    const float DriverDepth = 10_000f;
    const int DriverLinkDelayMs = 500;
    const int ServerActor = 0;
    const int PressMs = 300;

    sealed record Graph(
        int Version,
        WorldObject[] Nodes,
        Dictionary<int, int> Index,
        int[][] Sources,
        int[][] Slots,
        int[] OutputCounts,
        int[] Stateful,
        int[] Pulses,
        bool Cyclic);

    enum TimerState { Listening, Counting, Firing, Resetting, Done }

    sealed class Driver(int negate, int link, List<Player> players)
    {
        public int Negate => negate;
        public int Link => link;
        public List<Player> Players => players;
        public bool Linked { get; set; }
    }

    static readonly HashSet<WorldObjectType> Stateful =
        [WorldObjectType.ToggleBox, WorldObjectType.RandomBox, WorldObjectType.TimeTrigger, WorldObjectType.CountingCube];

    readonly Dictionary<int, bool> _inputs = [];
    readonly Dictionary<int, bool> _timerOutputs = [];
    readonly Dictionary<int, int> _timerVersions = [];
    readonly Dictionary<int, long> _timerStarts = [];
    readonly Dictionary<int, (int Start, int Value)> _counts = [];
    readonly Dictionary<int, bool> _pulses = [];
    readonly Dictionary<int, Driver> _drivers = [];
    readonly object _sync = new();
    readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    int _frame;
    int _step;
    Graph? _graph;
    bool _dirty;

    public Action<int>? DataChanged { get; set; }

    public int Frame
    {
        get { lock (_sync) return _frame; }
    }

    public int StepStamp
    {
        get { lock (_sync) return _step * StepInterval; }
    }

    public int Stamp() => Math.Max(0, (int)((_clock.ElapsedMilliseconds - StepInterval) / FrameInterval) + 2) * FrameInterval;

    public void Evaluate(bool react = true)
    {
        lock (_sync)
        {
            UnplugRemoved();
            for (int round = 0; round < MaxPasses; round++)
            {
                Graph graph = GraphFor();
                bool[] inputs = Propagate(graph);
                bool changed = false;

                foreach (int index in graph.Stateful)
                {
                    WorldObject obj = graph.Nodes[index];
                    bool before = _inputs.GetValueOrDefault(obj.Id);
                    _inputs[obj.Id] = inputs[index];
                    if (react && inputs[index] != before)
                        changed |= OnEdge(obj, inputs[index], graph.OutputCounts[index]);
                }

                foreach (int id in _inputs.Where(entry => entry.Value && !graph.Index.ContainsKey(entry.Key)).Select(entry => entry.Key).ToList())
                {
                    _inputs[id] = false;
                    if (react && session.World.Find(id) is { } obj)
                        changed |= OnEdge(obj, false, 0);
                }

                if (!changed) return;
            }
        }
    }

    public void Resync(Player player)
    {
        if (DataChanged is not null) return;
        if (player.LogicFrames)
        {
            ResyncFrames(player);
            return;
        }

        // These games show every hidden model while they join, and look at it again only when its logic is reset.
        if (session.Play && !player.Legacy)
            foreach (int id in HiddenModels())
                player.Peer.Send(new EventData((byte)EventCode.ResetLogicChunk) { Parameters = { [(byte)ParameterKey.WorldObjectID] = id } });

        foreach (WorldObject obj in session.World.LogicGraph().Objects)
        {
            if (obj.Type is WorldObjectType.PressurePlate or WorldObjectType.TriggerCube && session.Triggers.IsPressed(obj.Id))
            {
                player.Peer.Send(StayEvent(obj.Id, player.Actor, true));
                continue;
            }

            if (obj.Type == WorldObjectType.CountingCube)
            {
                player.Peer.Send(CountEvent(obj.Id, Count(obj)));
                continue;
            }

            if (obj.Type is WorldObjectType.ShootableButton or WorldObjectType.UseLever)
            {
                bool on = session.Triggers.IsOn(obj.Id, StartsOn(obj));
                if (on == StartsOn(obj)) continue;
                player.Peer.Send(StayEvent(obj.Id, player.Actor, on));
                continue;
            }

            if (!Stateful.Contains(obj.Type)) continue;
            string key = obj.Type == WorldObjectType.RandomBox ? "currentOutput" : "state";
            if (obj.Data.Find(pair => pair.Key == key).Value is not { } value) continue;

            player.Peer.Send(new EventData((byte)EventCode.UpdateWorldObjectDataPartial)
            {
                Parameters =
                {
                    [(byte)ParameterKey.WorldObjectID] = obj.Id,
                    [(byte)ParameterKey.WorldObjectData] = new Dictionary<object, object?> { [key] = value },
                },
            });
        }
    }

    public List<int> HiddenModels()
    {
        lock (_sync)
        {
            Graph graph = GraphFor();
            bool[] inputs = Propagate(graph);
            return [.. Enumerable.Range(0, graph.Nodes.Length)
                .Where(index => graph.Nodes[index].Type == WorldObjectType.ModelToggle && graph.Sources[index].Length > 0 && !inputs[index])
                .Select(index => graph.Nodes[index].Id)];
        }
    }

    // A game with logic frames runs the logic by itself, so one that joins later has to start from where the others are.
    public Snapshot Current(Snapshot snapshot, Player player)
    {
        if (DataChanged is not null || !player.LogicFrames) return snapshot;
        var changes = States();
        player.JoinedOn = [.. changes.Where(change => change.Value is { Key: LeverKey or PlateKey, Value: true }).Select(change => change.Key)];
        return changes.Count == 0 ? snapshot : snapshot with
        {
            Objects = [.. snapshot.Objects.Select(obj => changes.TryGetValue(obj.Id, out var change) ? obj.WithRuntime(change.Key, change.Type, change.Value) : obj)],
        };
    }

    public Dictionary<int, (string Key, PackedType Type, object Value)> States()
    {
        var states = new Dictionary<int, (string Key, PackedType Type, object Value)>();
        lock (_sync)
        {
            Graph graph = GraphFor();
            bool[] inputs = Propagate(graph);
            for (int index = 0; index < graph.Nodes.Length; index++)
                if (session.World.Find(graph.Nodes[index].Id) is WorldObject obj && Current(obj, inputs[index]) is { } state)
                    states[obj.Id] = state;
        }
        return states;
    }

    const string LeverKey = "a", PlateKey = "triggerBoxState";

    // The first frame of a game counts an input that is on as one that was just switched on, which these values make up for.
    (string Key, PackedType Type, object Value)? Current(WorldObject obj, bool input)
    {
        switch (obj.Type)
        {
            case WorldObjectType.UseLever:
                return (LeverKey, PackedType.Bool, session.Triggers.IsOn(obj.Id, StartsOn(obj)));
            case WorldObjectType.PressurePlate or WorldObjectType.TriggerCube:
                return (PlateKey, PackedType.Bool, session.Triggers.IsPressed(obj.Id));
            case WorldObjectType.ToggleBox:
                return ("toggled", PackedType.Bool, Once(obj) ? State(obj) : State(obj) != input);
            case WorldObjectType.CountingCube:
                int count = Count(obj);
                bool restarts = Flag(obj, "reset");
                return ("currentValue", PackedType.Int32, !input ? count : restarts && count == StartingValue(obj) || !restarts && count == 0 ? 0 : count + 1);
            case WorldObjectType.TimeTrigger when !Classic(obj):
                int length = (int)(Seconds(obj, "time") * 1000) + (int)(Seconds(obj, "duration") * 1000);
                return ("cT", PackedType.Int32, Timer(obj) switch
                {
                    TimerState.Counting or TimerState.Firing => (int)Math.Clamp(_clock.ElapsedMilliseconds - _timerStarts.GetValueOrDefault(obj.Id), 0, length),
                    _ => input ? length + 1 : -1,
                });
            default:
                return null;
        }
    }

    void ResyncFrames(Player player)
    {
        Graph graph;
        lock (_sync) graph = GraphFor();
        HashSet<int> joinedOn = player.JoinedOn ?? [];

        for (int index = 0; index < graph.Nodes.Length; index++)
        {
            WorldObject obj = graph.Nodes[index];
            switch (obj.Type)
            {
                case WorldObjectType.ShootableButton when session.Triggers.IsOn(obj.Id, false):
                    player.Peer.Send(FiringEvent(obj.Id, true));
                    break;
                case WorldObjectType.UseLever when session.Triggers.IsOn(obj.Id, StartsOn(obj)) is bool on && (on != StartsOn(obj) || on != joinedOn.Contains(obj.Id)):
                    player.Peer.Send(FiringEvent(obj.Id, on));
                    break;
                case WorldObjectType.PressurePlate or WorldObjectType.TriggerCube when session.Triggers.IsPressed(obj.Id) is bool pressed && (pressed || joinedOn.Contains(obj.Id)):
                    player.Peer.Send(FiringEvent(obj.Id, pressed));
                    break;
                case WorldObjectType.RandomBox when session.World.Find(obj.Id) is WorldObject box
                    && CurrentOutput(box) is int current && current != NoOutput && current < graph.OutputCounts[index]:
                    player.Peer.Send(RandomEvent(obj.Id, current));
                    break;
            }
        }
    }

    public void Signal(int id, int actor, bool on)
    {
        WorldObjectType? type = session.World.Find(id)?.Type;
        bool sensor = type is WorldObjectType.PressurePlate or WorldObjectType.TriggerCube or WorldObjectType.ShootableButton or WorldObjectType.UseLever;
        bool timesItself = type == WorldObjectType.ShootableButton && !on;
        EventData stay = StayEvent(id, actor, on);
        EventData firing = FiringEvent(id, on);
        foreach (Player player in session.Players)
        {
            if (sensor && player.LogicFrames && timesItself) continue;
            player.Peer.Send(sensor && player.LogicFrames ? firing : stay);
        }
    }

    public void Tick()
    {
        bool changed;
        int frames, steps;
        lock (_sync)
        {
            long elapsed = _clock.ElapsedMilliseconds;
            frames = (int)(elapsed / FrameInterval) - _frame;
            _frame += frames;
            steps = (int)(elapsed / StepInterval) - _step;
            _step += steps;
            changed = _dirty;
            _dirty = false;
            Graph graph = GraphFor();
            foreach (int index in graph.Pulses)
            {
                bool on = PulseOn(graph.Nodes[index]);
                if (_pulses.TryGetValue(graph.Nodes[index].Id, out bool before) && before == on) continue;
                _pulses[graph.Nodes[index].Id] = on;
                changed = true;
            }
        }

        if (frames > 0 || steps > 0)
        {
            var frame = new EventData((byte)EventCode.LogicFrame);
            foreach (Player player in session.Players.Where(player => player.InWorld && player.LogicFrames))
                for (int i = 0; i < (player.LogicSteps ? steps : frames); i++)
                    player.Peer.Send(frame);
        }

        if (changed) Evaluate();
    }

    public bool? Toggled(int id) => session.World.Find(id) is { Type: WorldObjectType.ToggleBox } obj ? State(obj) : null;

    public bool? Powered(int id)
    {
        lock (_sync)
        {
            if (session.World.Find(id) is null) return null;
            Graph graph = GraphFor();
            return graph.Index.TryGetValue(id, out int index) && Propagate(graph)[index];
        }
    }

    public bool SetToggled(int id, bool on)
    {
        lock (_sync)
        {
            if (session.World.Find(id) is not { Type: WorldObjectType.ToggleBox } obj) return false;
            if (State(obj) == on && _drivers.ContainsKey(id) == on) return true;
            if (State(obj) != on) SetData(id, "state", on);
            session.World.Modify(id, target => target.SetRuntime("toggled", PackedType.Bool, on));
            Drive(id, on);
        }
        Evaluate();
        return true;
    }

    void Drive(int toggle, bool on)
    {
        List<Player> players = [.. session.Players.Where(player => player.InWorld && player.LogicFrames)];
        _drivers.Remove(toggle, out Driver? old);
        if (old is not null) Unplug(old);
        if (on)
        {
            Plug(toggle, players);
            return;
        }

        var reset = new EventData((byte)EventCode.UpdateWorldObjectDataPartial)
        {
            Parameters =
            {
                [(byte)ParameterKey.WorldObjectID] = toggle,
                [(byte)ParameterKey.WorldObjectData] = new Dictionary<object, object?> { ["state"] = false },
            },
        };
        foreach (Player player in players.Where(player => old is null || !old.Linked || !old.Players.Contains(player)))
            player.Peer.Send(reset);
    }

    void Plug(int toggle, List<Player> players)
    {
        if (players.Count == 0) return;
        var negate = new WorldObject
        {
            Id = session.World.NewObjectId(),
            ParentId = session.World.RootId,
            Type = WorldObjectType.Negate,
            Position = [0f, -DriverDepth, 0f],
        };
        RuntimeDefaults.Apply(negate);
        var driver = new Driver(negate.Id, session.World.NewLinkId(), players);
        _drivers[toggle] = driver;
        Handlers.Operations.GetNextGameBatch.SendAdded(session, 0, new Snapshot([], [negate], [], []), players.Contains);

        _ = Task.Delay(DriverLinkDelayMs).ContinueWith(_ =>
        {
            lock (_sync)
            {
                if (_drivers.GetValueOrDefault(toggle) != driver) return;
                driver.Linked = true;
                var link = new EventData((byte)EventCode.AddLink)
                {
                    Parameters =
                    {
                        [(byte)ParameterKey.LinkID] = driver.Link,
                        [(byte)ParameterKey.LinkFromID] = driver.Negate,
                        [(byte)ParameterKey.LinkToID] = toggle,
                    },
                };
                foreach (Player player in Present(driver)) player.Peer.Send(link);
            }
        });
    }

    void Unplug(Driver driver)
    {
        var unlink = new EventData((byte)EventCode.RemoveLink) { Parameters = { [(byte)ParameterKey.LinkID] = driver.Link } };
        var gone = new EventData((byte)EventCode.UnregisterWorldObject) { Parameters = { [(byte)ParameterKey.WorldObjectID] = driver.Negate } };
        foreach (Player player in Present(driver))
        {
            if (driver.Linked) player.Peer.Send(unlink);
            player.Peer.Send(gone);
        }
    }

    void UnplugRemoved()
    {
        foreach ((int toggle, Driver driver) in _drivers.Where(entry => session.World.Find(entry.Key) is null).ToList())
        {
            _drivers.Remove(toggle);
            Unplug(driver);
        }
    }

    IEnumerable<Player> Present(Driver driver) => driver.Players.Where(session.Players.Contains);

    public bool Press(int id)
    {
        if (session.World.Find(id)?.Type is not (WorldObjectType.PressurePlate or WorldObjectType.TriggerCube or WorldObjectType.TriggerBox)) return false;
        Hold(id, true);
        _ = Task.Delay(PressMs).ContinueWith(_ => Hold(id, false));
        return true;
    }

    public bool PressFor(Player player, int id)
    {
        if (session.World.Find(id)?.Type is not (WorldObjectType.PressurePlate or WorldObjectType.TriggerCube or WorldObjectType.TriggerBox)) return false;
        player.Peer.Send(Sensor(player, id, true));
        _ = Task.Delay(PressMs).ContinueWith(_ => player.Peer.Send(Sensor(player, id, false)));
        return true;
    }

    EventData Sensor(Player player, int id, bool pressed) => player.LogicFrames ? FiringEvent(id, pressed) : StayEvent(id, ServerActor, pressed);

    void Hold(int id, bool pressed)
    {
        bool changed = pressed ? session.Triggers.Enter(id, ServerActor) : session.Triggers.Exit(id, ServerActor);
        if (!changed) return;
        Signal(id, ServerActor, pressed);
        Evaluate();
    }

    public void Settle(int rootId)
    {
        lock (_sync)
        {
            var copies = session.World.Subtree(rootId).Select(obj => obj.Id).ToHashSet();
            Graph graph = GraphFor();
            bool[] inputs = Propagate(graph);
            foreach (int index in graph.Stateful)
                if (copies.Contains(graph.Nodes[index].Id))
                    _inputs[graph.Nodes[index].Id] = inputs[index];
        }
    }

    public void ResetAll() => Reset(session.World.ToSnapshot().Objects.Where(obj => Stateful.Contains(obj.Type)).Select(obj => obj.Id));

    public void Restart()
    {
        lock (_sync)
        {
            _clock.Restart();
            _frame = 0;
            _step = 0;
            _inputs.Clear();
            _pulses.Clear();
        }
        ResetAll();
    }

    public void Reset(IEnumerable<int> ids)
    {
        lock (_sync)
        {
            foreach (int id in ids)
            {
                _inputs.Remove(id);
                WorldObject? obj = session.World.Find(id);
                switch (obj?.Type)
                {
                    case WorldObjectType.TimeTrigger when Classic(obj):
                        _timerVersions[id] = _timerVersions.GetValueOrDefault(id) + 1;
                        if (Seconds(obj, "currentTime") != Seconds(obj, "time")) SetData(id, "currentTime", Seconds(obj, "time"));
                        break;
                    case WorldObjectType.CountingCube:
                        _counts[id] = (StartingValue(obj), StartingValue(obj));
                        break;
                    case WorldObjectType.ToggleBox when State(obj):
                        SetData(id, "state", false);
                        break;
                    case WorldObjectType.RandomBox when CurrentOutput(obj) != NoOutput:
                        SetData(id, "currentOutput", NoOutput);
                        break;
                    case WorldObjectType.TimeTrigger:
                        _timerVersions[id] = _timerVersions.GetValueOrDefault(id) + 1;
                        _timerOutputs[id] = false;
                        if (Timer(obj) != TimerState.Listening) SetTimer(id, TimerState.Listening);
                        break;
                }
            }
        }
        Evaluate();
    }

    bool OnEdge(WorldObject obj, bool rising, int outputCount)
    {
        switch (obj.Type)
        {
            case WorldObjectType.ToggleBox when rising:
                if (Once(obj) && State(obj)) return false;
                SetData(obj.Id, "state", !State(obj));
                return true;

            case WorldObjectType.CountingCube when rising:
                int count = Count(obj);
                int next = count == 0 && Flag(obj, "reset") ? StartingValue(obj) : Math.Max(count - 1, 0);
                if (next == count) return false;
                _counts[obj.Id] = (StartingValue(obj), next);
                Broadcast(CountEvent(obj.Id, next));
                return true;

            case WorldObjectType.RandomBox:
                int pick = rising && outputCount > 0 ? Random.Shared.Next(outputCount) : NoOutput;
                if (pick != NoOutput) Broadcast(RandomEvent(obj.Id, pick), frames: true);
                if (pick == CurrentOutput(obj)) return false;
                SetData(obj.Id, "currentOutput", pick);
                return true;

            case WorldObjectType.TimeTrigger when Classic(obj) && rising:
                if (Seconds(obj, "currentTime") > 0) After(obj.Id, Seconds(obj, "currentTime"), OnClassicCounted);
                return false;

            case WorldObjectType.TimeTrigger when Classic(obj):
                _timerVersions[obj.Id] = _timerVersions.GetValueOrDefault(obj.Id) + 1;
                if (Once(obj) || Seconds(obj, "currentTime") == Seconds(obj, "time")) return false;
                SetData(obj.Id, "currentTime", Seconds(obj, "time"));
                return true;

            case WorldObjectType.TimeTrigger when rising && Timer(obj) == TimerState.Listening:
                _timerStarts[obj.Id] = _clock.ElapsedMilliseconds;
                SetTimer(obj.Id, TimerState.Counting);
                After(obj.Id, Seconds(obj, "time"), OnCounted);
                return true;

            case WorldObjectType.TimeTrigger when !rising && Timer(obj) is TimerState.Resetting:
                SetTimer(obj.Id, TimerState.Listening);
                return true;

            case WorldObjectType.TimeTrigger when !rising && Timer(obj) is TimerState.Firing && Seconds(obj, "duration") <= 0:
                SetTimer(obj.Id, Once(obj) ? TimerState.Done : TimerState.Listening);
                return true;

            default:
                return false;
        }
    }

    public void ReleaseLater(WorldObject button)
    {
        lock (_sync) _timerVersions[button.Id] = _timerVersions.GetValueOrDefault(button.Id) + 1;
        After(button.Id, Seconds(button, "duration"), id =>
        {
            if (session.Triggers.Switch(id, false, false))
                Signal(id, 0, false);
        });
    }

    void OnClassicCounted(int id)
    {
        if (session.World.Find(id) is not { } timer || Seconds(timer, "currentTime") <= 0) return;
        SetData(id, "currentTime", 0f);
    }

    void OnCounted(int id)
    {
        if (session.World.Find(id) is not { } timer || Timer(timer) != TimerState.Counting) return;

        SetTimer(id, TimerState.Firing);
        float duration = Seconds(timer, "duration");
        if (duration > 0) After(id, duration, OnFired);
    }

    void OnFired(int id)
    {
        if (session.World.Find(id) is not { } timer || Timer(timer) != TimerState.Firing) return;

        if (Once(timer))
        {
            SetTimer(id, TimerState.Resetting);
            SetTimer(id, TimerState.Done);
            return;
        }

        bool inputHot = _inputs.GetValueOrDefault(id);
        SetTimer(id, inputHot ? TimerState.Resetting : TimerState.Listening);
    }

    void After(int id, float seconds, Action<int> action)
    {
        int version = _timerVersions.GetValueOrDefault(id);
        _ = Task.Delay(TimeSpan.FromSeconds(Math.Max(seconds, 0))).ContinueWith(_ =>
        {
            lock (_sync)
            {
                if (_timerVersions.GetValueOrDefault(id) != version) return;
                action(id);
                _dirty = true;
            }
        });
    }

    Graph GraphFor()
    {
        int version = session.World.LogicVersion;
        if (_graph?.Version == version) return _graph;

        Snapshot world = session.World.LogicGraph();
        var byId = world.Objects.ToDictionary(obj => obj.Id);
        var successors = world.Links.GroupBy(link => link.From)
            .ToDictionary(group => group.Key, group => group.Select(link => link.To).Distinct().ToList());
        var pending = world.Objects.ToDictionary(obj => obj.Id, obj => 0);
        foreach (Link link in world.Links.DistinctBy(link => (link.From, link.To))) pending[link.To]++;

        var order = new List<WorldObject>();
        var ready = new Queue<int>(world.Objects.Where(obj => pending[obj.Id] == 0).Select(obj => obj.Id));
        while (ready.TryDequeue(out int id))
        {
            order.Add(byId[id]);
            foreach (int next in successors.GetValueOrDefault(id, []))
                if (--pending[next] == 0) ready.Enqueue(next);
        }
        bool cyclic = order.Count < world.Objects.Count;
        if (cyclic)
        {
            var placed = order.Select(obj => obj.Id).ToHashSet();
            order.AddRange(world.Objects.Where(obj => !placed.Contains(obj.Id)));
        }

        var position = new Dictionary<int, int>();
        foreach (WorldObject obj in order) position[obj.Id] = position.Count;
        var slot = world.Links.GroupBy(link => link.From)
            .SelectMany(group => group.Select((link, number) => (link.Id, number)))
            .ToDictionary(entry => entry.Id, entry => entry.number);
        var incoming = world.Links.GroupBy(link => link.To).ToDictionary(group => group.Key, group => group.ToList());
        var outgoing = world.Links.GroupBy(link => link.From).ToDictionary(group => group.Key, group => group.Count());

        WorldObject[] nodes = [.. order];
        int[] Sources(WorldObject obj) => incoming.TryGetValue(obj.Id, out List<Link>? links) ? [.. links.Select(link => position[link.From])] : [];
        int[] Slots(WorldObject obj) => incoming.TryGetValue(obj.Id, out List<Link>? links) ? [.. links.Select(link => slot[link.Id])] : [];
        return _graph = new Graph(
            version,
            nodes,
            position,
            [.. nodes.Select(Sources)],
            [.. nodes.Select(Slots)],
            [.. nodes.Select(obj => outgoing.GetValueOrDefault(obj.Id))],
            [.. Enumerable.Range(0, nodes.Length).Where(i => Stateful.Contains(nodes[i].Type))],
            [.. Enumerable.Range(0, nodes.Length).Where(i => nodes[i].Type == WorldObjectType.PulseBox)],
            cyclic);
    }

    bool[] Propagate(Graph graph)
    {
        WorldObject[] nodes = graph.Nodes;
        var outputs = new bool[nodes.Length];
        var inputs = new bool[nodes.Length];
        int passes = graph.Cyclic ? MaxCyclePasses : 1;

        for (int pass = 0; pass < passes; pass++)
        {
            bool changed = false;
            for (int i = 0; i < nodes.Length; i++)
            {
                WorldObject obj = nodes[i];
                int[] sources = graph.Sources[i];
                bool hasInputs = sources.Length > 0;
                bool all = hasInputs, any = false;
                for (int k = 0; k < sources.Length; k++)
                {
                    WorldObject from = nodes[sources[k]];
                    bool value = from.Type == WorldObjectType.RandomBox
                        ? graph.Slots[i][k] == CurrentOutput(from)
                        : outputs[sources[k]];
                    all &= value;
                    any |= value;
                }
                bool input = obj.Type == WorldObjectType.And ? all : any;
                inputs[i] = input;

                bool output = obj.Type switch
                {
                    WorldObjectType.TriggerBox or WorldObjectType.PressurePlate or WorldObjectType.TriggerCube or WorldObjectType.CollectTheItemDropOff => session.Triggers.IsPressed(obj.Id),
                    WorldObjectType.Battery => true,
                    WorldObjectType.GodzillaTrigger => Colossus.Occupant(obj) != Colossus.Empty,
                    WorldObjectType.ToggleBox => State(obj),
                    WorldObjectType.Negate => !input,
                    WorldObjectType.PulseBox => (!hasInputs || input) && PulseOn(obj),
                    WorldObjectType.TimeTrigger => TimerOutput(obj),
                    WorldObjectType.CountingCube => Count(obj) == 0,
                    WorldObjectType.ShootableButton or WorldObjectType.UseLever => session.Triggers.IsOn(obj.Id, StartsOn(obj)),
                    _ => input,
                };

                if (outputs[i] != output)
                {
                    outputs[i] = output;
                    changed = true;
                }
            }
            if (!changed) break;
        }

        return inputs;
    }

    bool PulseOn(WorldObject pulse)
    {
        int on = (int)(Seconds(pulse, "intervalOn") * 1000);
        int off = (int)(Seconds(pulse, "intervalOff") * 1000);
        if (on + off <= 0) return false;
        return Math.Abs(session.Clock()) % (on + off) <= on;
    }

    bool TimerOutput(WorldObject timer)
    {
        if (Classic(timer)) return Seconds(timer, "currentTime") <= 0;

        bool latched = _timerOutputs.GetValueOrDefault(timer.Id);
        float duration = Seconds(timer, "duration");

        bool output = Timer(timer) switch
        {
            TimerState.Firing => true,
            TimerState.Resetting => false,
            TimerState.Counting => duration > 0 && latched,
            TimerState.Listening => duration <= 0 && latched,
            _ => latched,
        };

        _timerOutputs[timer.Id] = output;
        return output;
    }

    static bool Classic(WorldObject obj) => obj.Data.Exists(pair => pair.Key == "currentTime");

    static bool Once(WorldObject obj) => Flag(obj, "once");

    static bool Flag(WorldObject obj, string key) => obj.Data.Find(pair => pair.Key == key).Value as bool? ?? false;

    public static bool StartsOn(WorldObject obj) => obj.Type == WorldObjectType.UseLever && Flag(obj, "beginActivated");

    static int StartingValue(WorldObject obj) => obj.Data.Find(pair => pair.Key == "startingValue").Value as int? ?? 0;

    int Count(WorldObject obj)
    {
        lock (_sync)
        {
            int start = StartingValue(obj);
            if (_counts.TryGetValue(obj.Id, out var count) && count.Start == start) return count.Value;
            _counts[obj.Id] = (start, start);
            return start;
        }
    }

    static EventData StayEvent(int id, int actor, bool on) => new((byte)(on ? EventCode.TriggerBoxStayBegin : EventCode.TriggerBoxStayEnd))
    {
        Parameters = { [(byte)ParameterKey.WorldObjectID] = id, [(byte)ParameterKey.ActorNr] = actor },
    };

    EventData FiringEvent(int id, bool on) => new((byte)EventCode.LogicObjectFiringStateChange)
    {
        Parameters = { [(byte)ParameterKey.WorldObjectID] = id, [(byte)ParameterKey.IsFiring] = on, [(byte)ParameterKey.Timestamp] = Stamp() },
    };

    EventData RandomEvent(int id, int index) => new((byte)EventCode.RandomBoxIndex)
    {
        Parameters = { [(byte)ParameterKey.WorldObjectID] = id, [(byte)ParameterKey.RandomBoxIndex] = index, [(byte)ParameterKey.Timestamp] = Stamp() },
    };

    static EventData CountEvent(int id, int value) => new((byte)EventCode.CountingCubeUpdateEvent)
    {
        Parameters =
        {
            [(byte)ParameterKey.WorldObjectID] = id,
            [(byte)ParameterKey.CountingCubeCurrentValue] = value,
        },
    };

    void Broadcast(EventData evt, bool frames = false)
    {
        foreach (Player player in session.Players)
            if (player.InWorld && player.LogicFrames == frames)
                player.Peer.Send(evt);
    }

    static bool State(WorldObject obj) => obj.Data.Find(pair => pair.Key == "state").Value as bool? ?? false;

    static TimerState Timer(WorldObject obj) => (TimerState)(obj.Data.Find(pair => pair.Key == "state").Value as int? ?? 0);

    static int CurrentOutput(WorldObject obj) => obj.Data.Find(pair => pair.Key == "currentOutput").Value as int? ?? NoOutput;

    static float Seconds(WorldObject obj, string key) => obj.Data.Find(pair => pair.Key == key).Value switch
    {
        float value => value,
        int value => value,
        _ => 0f,
    };

    void SetTimer(int id, TimerState state) => SetData(id, "state", (int)state);

    void SetData(int id, string key, object value)
    {
        var change = new Dictionary<object, object?> { [key] = value };
        session.World.Modify(id, obj => PackedData.Merge(obj.Data, change));

        if (DataChanged is not null)
        {
            DataChanged(id);
            return;
        }

        Broadcast(new EventData((byte)EventCode.UpdateWorldObjectDataPartial)
        {
            Parameters =
            {
                [(byte)ParameterKey.WorldObjectID] = id,
                [(byte)ParameterKey.WorldObjectData] = change,
            },
        });
    }
}
