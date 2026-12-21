using System.Numerics;

namespace OpenKogama.Api;

public interface IPlayer : ICommandSender
{
    int Actor { get; }
    int ProfileId { get; }
    long? AccountId { get; }
    new string Name { get; }
    string ClientVersion { get; }
    IWorld World { get; }
    int Xp { get; }
    int Gold { get; }
    AvatarSkin Skin { get; }
    Vector3? Position { get; }
    Quaternion? Rotation { get; }

    float? Yaw
    {
        get
        {
            if (Rotation is not Quaternion turn)
                return null;
            Vector3 forward = Vector3.Transform(Vector3.UnitZ, turn);
            return MathF.Atan2(forward.X, forward.Z) * 180f / MathF.PI;
        }
    }

    bool Alive { get; }
    Overhead Overhead { get; set; }
    IWorldObject? Vehicle { get; }
    new bool IsAdmin { get; }
    Team Team { get; }
    AvatarItem Holding { get; }
    int? HoldingModel { get; }
    int? SoundEmitter { get; }
    Vector3? PlacementScale { get; set; }
    int ReauthsLeft { get; }
    string Language { get; }

    int AddXp(int amount);
    int AddGold(int amount);
    void Message(string text) => Message(text, null);
    new void Message(string text, string? color = null);
    bool SendScriptMessage(string name, string data);
    void Say(string text);
    void SayTo(IPlayer recipient, string text, ChatChannel channel = ChatChannel.Everyone);
    void Notify(string text, bool brief = false);
    void Announce(string text, string? icon = null);
    void Damage(float amount, INpc? by = null, System.Numerics.Vector3? impulse = null);
    bool SetTeam(Team team);
    bool Teleport(Vector3 position, TeleportMethod method);
    bool PressLocally(int id);
    ICubeEdit EditTerrainLocally();
    ICubeEdit EditModelLocally(int id);
    bool SetDataLocally(int id, string key, object value) => SetDataLocally(id, new Dictionary<string, object> { [key] = value });
    bool SetDataLocally(int id, IReadOnlyDictionary<string, object> values);
    bool Equip(AvatarItem item);
    bool Equip(AvatarItem item, Material material);
    bool Hold(IWorldObject weapon);
    bool GiveLightningSpeed();
    bool EnterVehicle(IWorldObject vehicle);
    bool LeaveVehicle();
    bool BecomeColossus(IWorldObject trigger);
    bool SetSkin(AvatarSkin? skin);
    bool Reauth(ReauthOptions options);
    bool MoveToWorld(int world, WorldMode mode = WorldMode.Play);
    void Kick();
}
