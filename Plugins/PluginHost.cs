using System.Net;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using OpenKogama.Api;
using OpenKogama.Content;
using OpenKogama.Game;
using OpenKogama.Storage;
using OpenKogama.World;

namespace OpenKogama.Plugins;

public static partial class PluginHost
{
    const byte ChatText = 5;
    const int TickMs = 1000;

    static readonly AssemblyName ApiAssembly = typeof(IPlugin).Assembly.GetName();
    static PluginServer Server = new();
    static readonly object Sync = new();
    static readonly HashSet<string> UnknownAnimations = [];
    static readonly List<AssemblyLoadContext> Contexts = [];
    static readonly List<IPlugin> Loaded = [];
    static readonly List<PluginFile> Files = [];
    static string _folder = "plugins";
    static readonly ConditionalWeakTable<Player, PluginPlayer> Players = new();
    static readonly ConditionalWeakTable<Session, PluginWorld> Worlds = new();
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, AvatarSkin> Forced = new(StringComparer.OrdinalIgnoreCase);
    static readonly HashSet<Player> Present = [];
    static Func<IReadOnlyList<Session>> _sessions = () => [];
    static Func<int, bool, Session?> _open = (_, _) => null;
    static Action<Session> _release = session => session.Held = false;
    static string _dataFolder = Path.Combine("plugins", "data");
    static long _lastTick;
    static long _lastUpdate = Environment.TickCount64;

    public static IReadOnlyCollection<string> Admins { get; set; } = [];
    public static IReadOnlyList<string> Rules { get; set; } = [];

    public static void LoadAll(string folder, Func<IReadOnlyList<Session>> sessions, Func<int, bool, Session?>? open = null, Action<Session>? release = null)
    {
        _sessions = sessions;
        _open = open ?? _open;
        _release = release ?? _release;
        _folder = folder;
        _dataFolder = Path.Combine(folder, "data");
        Directory.CreateDirectory(folder);
        lock (Sync) Load();
    }

    public static int Reload()
    {
        lock (Sync)
        {
            UnloadPlugins();
            foreach (AssemblyLoadContext context in Contexts) context.Unload();
            Contexts.Clear();

            int count = Load();
            lock (Present)
                foreach (Player player in Present)
                    if (Players.TryGetValue(player, out PluginPlayer? wrapper)) Server.OnJoined(wrapper);
            return count;
        }
    }

    public static void Shutdown()
    {
        lock (Sync) UnloadPlugins();
    }

    public sealed record PluginFile(string File, string[] Plugins, string? Error);

    public static IReadOnlyList<PluginFile> Status()
    {
        lock (Files) return [.. Files];
    }

    static void Record(string path, string[] plugins, string? error)
    {
        lock (Files) Files.Add(new(Path.GetFileName(path), plugins, error));
    }

    public static AvatarSkin? ForcedAvatar(string? name) => name is not null && Forced.TryGetValue(name, out AvatarSkin? skin) ? skin : null;

    static void UnloadPlugins()
    {
        Forced.Clear();
        foreach (IPlugin plugin in Loaded)
        {
            try
            {
                plugin.Unload();
            }
            catch (Exception error)
            {
                Console.WriteLine($"plugin {plugin.GetType().FullName} failed to unload: {error}");
            }
        }
        Loaded.Clear();
        foreach (Session session in Sessions.Where(session => session.Held))
            _release(session);
        CustomContent.Clear();
        ClientScripts.ClearAdded();
        Themes.Reset();
        Experience.Visible = true;
        Server = new PluginServer();
    }

    static int Load()
    {
        lock (Files) Files.Clear();
        foreach (string path in Directory.GetFiles(_folder, "*.dll"))
        {
            var context = new AssemblyLoadContext(Path.GetFileNameWithoutExtension(path), isCollectible: true);
            context.Resolving += (resolver, name) =>
                File.Exists(Path.Combine(_folder, name.Name + ".dll")) ? FromFile(resolver, Path.Combine(_folder, name.Name + ".dll")) : null;
            try
            {
                Assembly assembly = FromFile(context, path);
                if (assembly.GetReferencedAssemblies().FirstOrDefault(reference => reference.Name == ApiAssembly.Name)?.Version is Version needed && needed > ApiAssembly.Version)
                {
                    string reason = $"needs plugin API {needed.ToString(2)}, this server has {ApiAssembly.Version!.ToString(2)}, update the server";
                    Console.WriteLine($"plugin {Path.GetFileName(path)} {reason}");
                    Record(path, [], reason);
                    context.Unload();
                    continue;
                }
                List<string> plugins = [];
                foreach (Type type in assembly.GetTypes().Where(type => typeof(IPlugin).IsAssignableFrom(type) && !type.IsAbstract))
                {
                    var plugin = (IPlugin)Activator.CreateInstance(type)!;
                    plugin.Load(Server);
                    Loaded.Add(plugin);
                    plugins.Add(type.FullName!);
                    Console.WriteLine($"plugin {type.FullName} loaded from {Path.GetFileName(path)}");
                }
                Record(path, [.. plugins], null);
                Contexts.Add(context);
            }
            catch (Exception error)
            {
                Console.WriteLine($"plugin {Path.GetFileName(path)} failed to load: {error}");
                Record(path, [], error.Message);
                context.Unload();
            }
        }
        return Loaded.Count;
    }

    static Assembly FromFile(AssemblyLoadContext context, string path)
    {
        using var stream = new MemoryStream(File.ReadAllBytes(path));
        return context.LoadFromStream(stream);
    }

    internal static bool Admin(Player player)
    {
        IPAddress address = Access.Plain(player.Peer.EndPoint.Address);
        bool tunneled = P2p.Tunnel.Carries(address);
        return IPAddress.IsLoopback(address) && !tunneled || Access.Admin(tunneled ? null : address, player.Account);
    }

    internal static PluginPlayer PlayerOf(Session session, Player player) => Players.GetValue(player, _ => new PluginPlayer(player, session));

    internal static PluginWorld WorldOf(Session session) => Worlds.GetValue(session, _ => new PluginWorld(session));

    public static void Detach(Session session)
    {
        if (Worlds.TryGetValue(session, out PluginWorld? world))
            world.Detach();
    }

    internal static IReadOnlyList<Session> Sessions => _sessions();

    public static void Joined(Session session, Player player)
    {
        lock (Present)
            if (!Present.Add(player)) return;
        Server.OnJoined(PlayerOf(session, player));
    }

    public static void Left(Session session, Player player)
    {
        lock (Present)
            if (!Present.Remove(player)) return;
        Server.OnLeft(PlayerOf(session, player));
    }

    public static void Tick()
    {
        RunTyped();
        long now = Environment.TickCount64;
        if (Server.WatchesTriggers)
            foreach (Session session in Sessions)
                TeleporterPads.Watch(session, Triggered);
        Server.OnUpdate((now - Interlocked.Exchange(ref _lastUpdate, now)) / 1000f);
        foreach ((string token, ScriptMessages.Message message) in ScriptMessages.Take())
            if (ByToken(token) is (Session session, Player player)) Server.OnScriptMessage(PlayerOf(session, player), message.Name, message.Data);
        if (now - Interlocked.Read(ref _lastTick) < TickMs) return;
        Interlocked.Exchange(ref _lastTick, now);
        ScriptMessages.Sweep();
        Server.OnTick();
    }

    static (Session, Player)? ByToken(string token)
    {
        foreach (Session session in Sessions)
            foreach (Player player in session.Players)
                if (player.Token == token) return (session, player);
        return null;
    }

    public static string? Chat(Session session, Player player, string text, ChatKind kind = ChatKind.Everyone) =>
        Server.OnChat(PlayerOf(session, player), text, (ChatChannel)(int)kind);

    static string PluginList()
    {
        lock (Sync)
        {
            string[] names =
            [
                .. Loaded.Select(plugin => plugin.GetType().Assembly.GetName().Name!).Distinct().Order().Select(name => $"<color=#55FF55>{name}</color>"),
                .. Files.Where(file => file.Error is not null).Select(file => Path.GetFileNameWithoutExtension(file.File)).Order().Select(name => $"<color=#FF5555>{name}</color>"),
            ];
            return $"Plugins ({names.Length}): {string.Join(", ", names)}";
        }
    }

    public static void Killed(Session session, Player victim, Player killer) =>
        Server.OnKilled(PlayerOf(session, victim), PlayerOf(session, killer));

    public static void Hit(Session session, Player victim, Player attacker) =>
        Server.OnHit(PlayerOf(session, victim), PlayerOf(session, attacker));

    public static void Fired(Session session, Player shooter, Vector3 origin, Vector3 direction) =>
        Server.OnFired(PlayerOf(session, shooter), origin, direction);

    public static bool WatchesCubes => Server.WatchesCubes;

    public static bool CubesChanged(Session session, Player player, Prototype prototype, List<CubeChange> changes)
    {
        GameWorld world = session.World;
        bool terrain = world.FindFirst(WorldObjectType.CubeModelPrototypeTerrain)?.PrototypeId == prototype.Id;
        ICubeModel? model = !terrain && world.FirstUser(prototype.Id) is int id ? new CubesEditor(world, session, id) : null;
        var edit = new CubeChanges(PlayerOf(session, player), WorldOf(session), model, changes);
        Server.OnCubesChanged(edit);
        return edit.Cancel;
    }

    public static bool ThemeChanging(Session session, Player player, ThemeEntry? theme, Dictionary<string, object>? settings)
    {
        var change = new ThemeChange(PlayerOf(session, player), WorldOf(session), theme is null ? null : PluginThemes.Of(theme),
            settings is null ? null : ThemeSettingsMap.ToSettings(settings));
        Server.OnThemeChanged(change);
        return change.Cancel;
    }

    public static bool ObjectChanging(Session session, Player? player, WorldObject obj, ObjectChangeKind kind,
        float[]? position = null, float[]? rotation = null, float[]? scale = null, float? cubeSize = null, int? group = null,
        Dictionary<object, object?>? data = null)
    {
        if (player is null || !Server.WatchesObjects || obj.Type is WorldObjectType.Avatar or WorldObjectType.BuildModeAvatar
            || player.Owns(obj.Id) || player.ExtraRole(obj.Id))
            return false;
        var change = new ObjectChange(PlayerOf(session, player), WorldOf(session), kind, new PluginObject(obj))
        {
            Position = position is [float x, float y, float z] ? new Vector3(x, y, z) : null,
            Rotation = rotation is [float rx, float ry, float rz, float rw] ? new Quaternion(rx, ry, rz, rw) : null,
            Scale = scale is [float sx, float sy, float sz] ? new Vector3(sx, sy, sz) : null,
            CubeSize = cubeSize,
            Group = group,
            Data = data?.ToDictionary(pair => pair.Key.ToString() ?? "", pair => pair.Value),
        };
        Server.OnObjectChanged(change);
        return change.Cancel;
    }

    public static void KilledByNpc(Session session, Player victim, Npc npc) =>
        Server.OnKilledByNpc(PlayerOf(session, victim), new PluginNpc(session, npc));

    public static void DamagedByNpc(Session session, Player victim, Npc npc, float amount) =>
        Server.OnDamagedByNpc(PlayerOf(session, victim), new PluginNpc(session, npc), amount);

    public static void Collected(Session session, Player player, WorldObject obj) =>
        Server.OnCollected(PlayerOf(session, player), new PluginObject(obj));

    public static void Triggered(Session session, Player player, WorldObject obj, bool on) =>
        Server.OnTriggered(PlayerOf(session, player), new PluginObject(obj), on);

    public static void RoundStarted(Session session) => Server.OnRoundStarted(WorldOf(session));

    public static void Gestured(Session session, Player player, Gesture gesture) => Server.OnGestured(PlayerOf(session, player), gesture);

    public static AvatarItem ItemOf(int type) => Enum.IsDefined((AvatarItem)type) ? (AvatarItem)type : AvatarItem.Unknown;

    public static void SwitchedItem(Session session, Player player, int type) => Server.OnSwitchedItem(PlayerOf(session, player), ItemOf(type));

    public static bool PickingUp(Session session, Player player, WorldObject pickup, int? type)
    {
        var attempt = new PickupAttempt(PlayerOf(session, player), new PluginObject(pickup), type is int known ? ItemOf(known) : AvatarItem.Unknown);
        Server.OnPickupAttempted(attempt);
        return !attempt.Cancel;
    }

    public static void PickedUp(Session session, Player player, int? type) =>
        Server.OnPickedUp(PlayerOf(session, player), type is int known ? ItemOf(known) : AvatarItem.Unknown);

    public static void Animated(Session session, Player player, string state)
    {
        if (!Enum.TryParse(state, ignoreCase: true, out AvatarAnimation animation))
        {
            animation = AvatarAnimation.Unknown;
            lock (UnknownAnimations)
                if (UnknownAnimations.Add(state)) Console.WriteLine($"animation state {state} has no AvatarAnimation value");
        }
        Server.OnAnimated(PlayerOf(session, player), animation, state);
    }

    public static void NpcDamaged(Session session, Npc npc, Player? by, float amount) =>
        Server.OnNpcDamaged(new PluginNpc(session, npc), by is null ? null : PlayerOf(session, by), amount);

    public static void NpcKilled(Session session, Npc npc, Player? by) =>
        Server.OnNpcKilled(new PluginNpc(session, npc), by is null ? null : PlayerOf(session, by));

    public static void NpcPickedUp(Session session, Npc npc, WorldObject pickup) =>
        Server.OnNpcPickedUp(new PluginNpc(session, npc), new PluginObject(pickup));
    public static void VehicleDamaged(Session session, WorldObject vehicle, Player? by, float amount) =>
        Server.OnVehicleDamaged(WorldOf(session), new PluginObject(vehicle), by is null ? null : PlayerOf(session, by), amount);

    public static void VehicleDestroyed(Session session, WorldObject vehicle, Player? by) =>
        Server.OnVehicleDestroyed(WorldOf(session), new PluginObject(vehicle), by is null ? null : PlayerOf(session, by));

    public static void Added(Session session, WorldObject obj, Player? by) =>
        Server.OnAdded(WorldOf(session), new PluginObject(obj), by is null ? null : PlayerOf(session, by));

    public static void Removed(Session session, int objectId, Player? by) =>
        Server.OnRemoved(WorldOf(session), objectId, by is null ? null : PlayerOf(session, by));

    public static void Moved(Session session, WorldObject obj, Player? by) =>
        Server.OnMoved(WorldOf(session), new PluginObject(obj), by is null ? null : PlayerOf(session, by));

    public static void CubeSizeChanged(Session session, int prototypeId, Player? by)
    {
        if (session.World.FirstUser(prototypeId) is int objectId)
            Server.OnCubeSizeChanged(WorldOf(session), new CubesEditor(session.World, session, objectId), by is null ? null : PlayerOf(session, by));
    }

    internal static void Hold(Session session, bool keep)
    {
        if (keep) session.Held = true;
        else _release(session);
    }

    public static void LinkAdded(Session session, Link link, bool objectLink, Player? by) =>
        Server.OnLinkAdded(WorldOf(session), new WorldLink(link.Id, link.From, link.To, objectLink), by is null ? null : PlayerOf(session, by));

    public static void LinkRemoved(Session session, Link link, bool objectLink, Player? by) =>
        Server.OnLinkRemoved(WorldOf(session), new WorldLink(link.Id, link.From, link.To, objectLink), by is null ? null : PlayerOf(session, by));

    public static bool Chat(Session session, Player player, Dictionary<object, object?> data, ChatKind kind = ChatKind.Everyone)
    {
        object? key = data.Keys.FirstOrDefault(key => Convert.ToInt32(key) == ChatText);
        if (key is null || data[key] is not string text) return true;

        if (Chat(session, player, text, kind) is not { } result) return false;
        data[key] = result;
        return true;
    }

    sealed class PluginServer : IServer
    {
        public event Action<ChatMessage>? Chat;
        public event Action<IPlayer>? PlayerJoined;
        public event Action<IPlayer>? PlayerLeft;
        public event Action? Tick;
        public event Action<float>? Update;
        public event Action<IPlayer, IPlayer>? PlayerKilled;
        public event Action<IPlayer, IPlayer>? PlayerHit;
        public event Action<IPlayer, Vector3, Vector3>? PlayerFired;
        public event Action<IPlayer, INpc>? PlayerKilledByNpc;
        public event Action<IPlayer, INpc, float>? PlayerDamagedByNpc;
        public event Action<IPlayer, IWorldObject>? ItemCollected;
        public event Action<IWorld>? RoundStarted;
        public event Action<IWorld, IWorldObject, IPlayer?>? ObjectAdded;
        public event Action<IWorld, int, IPlayer?>? ObjectRemoved;
        public event Action<IWorld, WorldLink, IPlayer?>? LinkAdded;
        public event Action<IWorld, WorldLink, IPlayer?>? LinkRemoved;
        public event Action<INpc, IPlayer?, float>? NpcDamaged;
        public event Action<INpc, IPlayer?>? NpcKilled;
        public event Action<INpc, IWorldObject>? NpcPickedUp;
        public event Action<IWorld, IWorldObject, IPlayer?, float>? VehicleDamaged;
        public event Action<IWorld, IWorldObject, IPlayer?>? VehicleDestroyed;
        public event Action<IPlayer, Gesture>? PlayerGestured;
        public event Action<IPlayer, AvatarAnimation>? PlayerAnimated;
        public event Action<IPlayer, AvatarItem>? PlayerSwitchedItem;
        public event Action<IPlayer, AvatarItem>? PlayerPickedUp;
        public event Action<PickupAttempt>? PickupAttempted;
        public event Action<IPlayer, IWorldObject, bool>? PlayerTriggered;
        public event Action<CubeChanges>? CubesChanged;
        public event Action<IWorld, IWorldObject, IPlayer?>? ObjectMoved;
        public event Action<IWorld, ICubeModel, IPlayer?>? CubeSizeChanged;
        public event Action<ThemeChange>? ThemeChanged;
        public event Action<ObjectChange>? ObjectChanged;
        public event Action<IPlayer, string, string>? ScriptMessage;
        public event Action<IPlayer, string>? Gesture;
        public event Action<IPlayer, string>? Animation;

        public event Action<CommandMessage>? CommandSent;

        readonly Dictionary<string, Command> _commands = new(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, PluginStorage> _storage = [];

        public ITemplates Templates { get; } = new PluginTemplates();
        public IAssets Assets { get; } = new PluginAssets();
        public IScripts Scripts { get; } = new PluginScripts();

        public IReadOnlyList<IPlayer> Players => [.. Sessions.SelectMany(session => session.Players.Select(player => PlayerOf(session, player)))];

        public IReadOnlyList<IWorld> Worlds => [.. Sessions.Select(WorldOf)];

        public IReadOnlyList<SavedWorld> SavedWorlds => [.. Stores.Worlds.List().Select(world => new SavedWorld(world.Id, world.Name))];

        public bool ShowsXp
        {
            get => Experience.Visible;
            set => Experience.Visible = value;
        }

        public void ForceAvatar(string name, AvatarSkin? skin)
        {
            if (string.IsNullOrWhiteSpace(name)) return;
            if (skin is null) Forced.TryRemove(name.Trim(), out _);
            else Forced[name.Trim()] = skin;
        }

        public IWorld? Open(int worldId, WorldMode mode = WorldMode.Play) =>
            mode != WorldMode.AvatarEditor && _open(worldId, mode == WorldMode.Play) is Session session ? WorldOf(session) : null;

        public void AddIcon(string name, byte[] png) => CustomBadges.Register(name, png);

        public void Announce(string text, string? icon = null)
        {
            foreach (Session session in Sessions)
                WorldOf(session).Announce(text, icon);
        }

        public void Notify(string text, bool brief = false)
        {
            foreach (Session session in Sessions)
                WorldOf(session).Notify(text, brief);
        }

        public void Broadcast(string text, string? color = null)
        {
            foreach (Session session in Sessions)
                WorldOf(session).Broadcast(text, color);
        }

        public void Log(string text) => Console.WriteLine($"plugin: {text}");

        public void AddCommand(string name, Action<IPlayer, string[]> handler) =>
            Add(new Command(CommandName(name), "", (sender, arguments) =>
            {
                if (sender is IPlayer player) handler(player, arguments);
                else sender.Message($"{CommandName(name)} only works for players");
            }, PlayersOnly: true));

        public void AddCommand(string name, string description, Action<ICommandSender, string[]> handler) =>
            Add(new Command(CommandName(name), description, handler));

        void Add(Command command)
        {
            lock (_commands) _commands[command.Name] = command;
        }

        public ICommandSender ConsoleSender => TheConsole;

        public bool RunCommand(string command) => RunCommand(TheConsole, command);

        public bool RunCommand(ICommandSender sender, string command) => PluginHost.RunCommand(sender, command);

        public Command? FindCommand(string name)
        {
            lock (_commands) return _commands.GetValueOrDefault(name);
        }

        public IReadOnlyList<Command> AllCommands()
        {
            lock (_commands) return [.. _commands.Values];
        }

        public bool OnCommand(CommandMessage message)
        {
            Raise(CommandSent, message);
            return !message.Cancel;
        }

        public IPluginStorage Storage(string name)
        {
            lock (_storage)
            {
                if (!_storage.TryGetValue(name, out PluginStorage? storage))
                    _storage[name] = storage = new PluginStorage(_dataFolder, name);
                return storage;
            }
        }

        public string? OnChat(IPlayer player, string text, ChatChannel channel = ChatChannel.Everyone)
        {
            if ((text.StartsWith('/') || text.StartsWith('!')) && PluginHost.RunCommand(player, text)) return null;

            var message = new ChatMessage(player, text, channel);
            Raise(Chat, message);
            return message.Cancel ? null : message.Text;
        }

        public void OnKilled(IPlayer victim, IPlayer killer)
        {
            foreach (Action<IPlayer, IPlayer> handler in Handlers(PlayerKilled))
                Guard(() => handler(victim, killer));
        }

        public void OnHit(IPlayer victim, IPlayer attacker)
        {
            foreach (Action<IPlayer, IPlayer> handler in Handlers(PlayerHit))
                Guard(() => handler(victim, attacker));
        }

        public void OnFired(IPlayer shooter, Vector3 origin, Vector3 direction)
        {
            foreach (Action<IPlayer, Vector3, Vector3> handler in Handlers(PlayerFired))
                Guard(() => handler(shooter, origin, direction));
        }

        public void OnKilledByNpc(IPlayer victim, INpc killer)
        {
            foreach (Action<IPlayer, INpc> handler in Handlers(PlayerKilledByNpc))
                Guard(() => handler(victim, killer));
        }

        public void OnDamagedByNpc(IPlayer victim, INpc attacker, float amount)
        {
            foreach (Action<IPlayer, INpc, float> handler in Handlers(PlayerDamagedByNpc))
                Guard(() => handler(victim, attacker, amount));
        }

        public void OnCollected(IPlayer player, IWorldObject obj)
        {
            foreach (Action<IPlayer, IWorldObject> handler in Handlers(ItemCollected))
                Guard(() => handler(player, obj));
        }

        public bool WatchesTriggers => PlayerTriggered is not null;

        public bool WatchesCubes => CubesChanged is not null;

        public void OnCubesChanged(CubeChanges changes)
        {
            foreach (Action<CubeChanges> handler in Handlers(CubesChanged))
                Guard(() => handler(changes));
        }

        public void OnThemeChanged(ThemeChange change)
        {
            foreach (Action<ThemeChange> handler in Handlers(ThemeChanged))
                Guard(() => handler(change));
        }

        public bool WatchesObjects => ObjectChanged is not null;

        public void OnObjectChanged(ObjectChange change)
        {
            foreach (Action<ObjectChange> handler in Handlers(ObjectChanged))
                Guard(() => handler(change));
        }

        public void OnTriggered(IPlayer player, IWorldObject obj, bool on)
        {
            foreach (Action<IPlayer, IWorldObject, bool> handler in Handlers(PlayerTriggered))
                Guard(() => handler(player, obj, on));
        }

        public void OnRoundStarted(IWorld world) => Raise(RoundStarted, world);

        public void OnAdded(IWorld world, IWorldObject obj, IPlayer? by)
        {
            foreach (Action<IWorld, IWorldObject, IPlayer?> handler in Handlers(ObjectAdded))
                Guard(() => handler(world, obj, by));
        }

        public void OnRemoved(IWorld world, int objectId, IPlayer? by)
        {
            foreach (Action<IWorld, int, IPlayer?> handler in Handlers(ObjectRemoved))
                Guard(() => handler(world, objectId, by));
        }

        public void OnMoved(IWorld world, IWorldObject obj, IPlayer? by)
        {
            foreach (Action<IWorld, IWorldObject, IPlayer?> handler in Handlers(ObjectMoved))
                Guard(() => handler(world, obj, by));
        }

        public void OnCubeSizeChanged(IWorld world, ICubeModel model, IPlayer? by)
        {
            foreach (Action<IWorld, ICubeModel, IPlayer?> handler in Handlers(CubeSizeChanged))
                Guard(() => handler(world, model, by));
        }

        public void OnLinkAdded(IWorld world, WorldLink link, IPlayer? by)
        {
            foreach (Action<IWorld, WorldLink, IPlayer?> handler in Handlers(LinkAdded))
                Guard(() => handler(world, link, by));
        }

        public void OnLinkRemoved(IWorld world, WorldLink link, IPlayer? by)
        {
            foreach (Action<IWorld, WorldLink, IPlayer?> handler in Handlers(LinkRemoved))
                Guard(() => handler(world, link, by));
        }

        public void OnVehicleDamaged(IWorld world, IWorldObject vehicle, IPlayer? by, float amount)
        {
            foreach (Action<IWorld, IWorldObject, IPlayer?, float> handler in Handlers(VehicleDamaged))
                Guard(() => handler(world, vehicle, by, amount));
        }

        public void OnVehicleDestroyed(IWorld world, IWorldObject vehicle, IPlayer? by)
        {
            foreach (Action<IWorld, IWorldObject, IPlayer?> handler in Handlers(VehicleDestroyed))
                Guard(() => handler(world, vehicle, by));
        }

        public void OnNpcDamaged(INpc npc, IPlayer? by, float amount)
        {
            foreach (Action<INpc, IPlayer?, float> handler in Handlers(NpcDamaged))
                Guard(() => handler(npc, by, amount));
        }

        public void OnNpcKilled(INpc npc, IPlayer? by)
        {
            foreach (Action<INpc, IPlayer?> handler in Handlers(NpcKilled))
                Guard(() => handler(npc, by));
        }

        public void OnNpcPickedUp(INpc npc, IWorldObject pickup)
        {
            foreach (Action<INpc, IWorldObject> handler in Handlers(NpcPickedUp))
                Guard(() => handler(npc, pickup));
        }

        static IEnumerable<T> Handlers<T>(T? handlers) where T : Delegate =>
            handlers?.GetInvocationList().Cast<T>() ?? [];

        public void OnScriptMessage(IPlayer player, string name, string data)
        {
            foreach (Action<IPlayer, string, string> handler in Handlers(ScriptMessage))
                Guard(() => handler(player, name, data));
        }

        public void OnJoined(IPlayer player) => Raise(PlayerJoined, player);

        public void OnLeft(IPlayer player) => Raise(PlayerLeft, player);

        public void OnGestured(IPlayer player, Gesture gesture)
        {
            foreach (Action<IPlayer, Gesture> handler in Handlers(PlayerGestured))
                Guard(() => handler(player, gesture));
            string name = gesture.ToString().ToLowerInvariant();
            foreach (Action<IPlayer, string> handler in Handlers(Gesture))
                Guard(() => handler(player, name));
        }

        public void OnAnimated(IPlayer player, AvatarAnimation animation, string state)
        {
            foreach (Action<IPlayer, AvatarAnimation> handler in Handlers(PlayerAnimated))
                Guard(() => handler(player, animation));
            foreach (Action<IPlayer, string> handler in Handlers(Animation))
                Guard(() => handler(player, state));
        }

        public void OnSwitchedItem(IPlayer player, AvatarItem item)
        {
            foreach (Action<IPlayer, AvatarItem> handler in Handlers(PlayerSwitchedItem))
                Guard(() => handler(player, item));
        }

        public void OnPickupAttempted(PickupAttempt attempt)
        {
            foreach (Action<PickupAttempt> handler in Handlers(PickupAttempted))
                Guard(() => handler(attempt));
        }

        public void OnPickedUp(IPlayer player, AvatarItem item)
        {
            foreach (Action<IPlayer, AvatarItem> handler in Handlers(PlayerPickedUp))
                Guard(() => handler(player, item));
        }

        public void OnUpdate(float seconds) => Raise(Update, seconds);

        public void OnTick()
        {
            foreach (Action handler in Tick?.GetInvocationList().Cast<Action>() ?? [])
                Guard(() => handler());
        }

        static void Raise<T>(Action<T>? handlers, T argument)
        {
            foreach (Action<T> handler in handlers?.GetInvocationList().Cast<Action<T>>() ?? [])
                Guard(() => handler(argument));
        }

        static void Guard(Action action)
        {
            try
            {
                action();
            }
            catch (Exception error)
            {
                Console.WriteLine($"plugin handler failed: {error}");
            }
        }
    }
}
