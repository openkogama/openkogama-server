namespace OpenKogama.Api;

public interface IServer
{
    event Action<ChatMessage>? Chat;
    event Action<CommandMessage>? CommandSent;
    event Action<IPlayer>? PlayerJoined;
    event Action<IPlayer>? PlayerLeft;
    event Action? Tick;
    event Action<float>? Update;
    event Action<IPlayer, IPlayer>? PlayerKilled;
    event Action<IPlayer, IPlayer>? PlayerHit;
    event Action<IPlayer, System.Numerics.Vector3, System.Numerics.Vector3>? PlayerFired;
    event Action<IPlayer, INpc>? PlayerKilledByNpc;
    event Action<IPlayer, INpc, float>? PlayerDamagedByNpc;
    event Action<IPlayer, IWorldObject>? ItemCollected;
    event Action<IWorld>? RoundStarted;
    event Action<IWorld, IWorldObject, IPlayer?>? ObjectAdded;
    event Action<IWorld, int, IPlayer?>? ObjectRemoved;
    event Action<IWorld, WorldLink, IPlayer?>? LinkAdded;
    event Action<IWorld, WorldLink, IPlayer?>? LinkRemoved;
    event Action<INpc, IPlayer?, float>? NpcDamaged;
    event Action<IWorld, IWorldObject, IPlayer?, float>? VehicleDamaged;
    event Action<IWorld, IWorldObject, IPlayer?>? VehicleDestroyed;
    event Action<INpc, IPlayer?>? NpcKilled;
    event Action<INpc, IWorldObject>? NpcPickedUp;
    event Action<IPlayer, Gesture>? PlayerGestured;
    event Action<IPlayer, AvatarAnimation>? PlayerAnimated;
    event Action<IPlayer, AvatarItem>? PlayerSwitchedItem;
    event Action<IPlayer, AvatarItem>? PlayerPickedUp;
    event Action<PickupAttempt>? PickupAttempted;
    event Action<IPlayer, IWorldObject, bool>? PlayerTriggered;
    event Action<CubeChanges>? CubesChanged;
    event Action<IWorld, IWorldObject, IPlayer?>? ObjectMoved;
    event Action<IWorld, ICubeModel, IPlayer?>? CubeSizeChanged;
    event Action<ThemeChange>? ThemeChanged;
    event Action<ObjectChange>? ObjectChanged;
    event Action<IPlayer, string, string>? ScriptMessage;
    [Obsolete("Use PlayerGestured")]
    event Action<IPlayer, string>? Gesture;
    [Obsolete("Use PlayerAnimated")]
    event Action<IPlayer, string>? Animation;
    ITemplates Templates { get; }
    IAssets Assets { get; }
    IScripts Scripts { get; }

    IReadOnlyList<IPlayer> Players { get; }
    IReadOnlyList<IWorld> Worlds { get; }
    IReadOnlyList<SavedWorld> SavedWorlds { get; }
    IWorld? Open(int worldId, WorldMode mode = WorldMode.Play);
    void ForceAvatar(string name, AvatarSkin? skin);
    bool ShowsXp { get; set; }

    void Broadcast(string text, string? color = null);
    void Notify(string text, bool brief = false);
    void Announce(string text, string? icon = null);
    void AddIcon(string name, byte[] png);
    void Log(string text);
    void AddCommand(string name, Action<IPlayer, string[]> handler);
    void AddCommand(string name, string description, Action<ICommandSender, string[]> handler);
    ICommandSender ConsoleSender { get; }
    bool RunCommand(string command);
    bool RunCommand(ICommandSender sender, string command);
    IPluginStorage Storage(string name);
}
