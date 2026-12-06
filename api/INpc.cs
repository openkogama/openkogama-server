using System.Numerics;

namespace OpenKogama.Api;

public interface INpc
{
    int Id { get; }
    int ObjectId { get; }
    string Name { get; }
    IWorld World { get; }
    AvatarSkin Skin { get; }
    Team? Team { get; }
    Vector3 Position { get; }
    Vector3 EyePosition { get; }
    float Yaw { get; }
    string Animation { get; }
    AvatarAnimation AnimationState => Enum.TryParse(Animation, ignoreCase: true, out AvatarAnimation state) ? state : AvatarAnimation.Unknown;
    float Speed { get; set; }
    float Size { get; }
    int Level { get; }
    bool OnFire { get; set; }
    string? Holding { get; set; }
    float MaxHealth { get; set; }
    float DamageScale { get; set; }
    Overhead Overhead { get; set; }
    IWorldObject? Vehicle { get; }
    bool Holstered { get; set; }
    IWorldObject? EnterVehicle(IWorldObject vehicle);
    bool ExitVehicle(Vector3 position, float? yaw = null);
    bool Walking { get; }
    bool Grounded { get; }
    bool Swimming { get; }
    float Oxygen { get; set; }
    float MaxOxygen { get; set; }
    float Health { get; }
    bool Alive { get; }
    bool Exists { get; }
    NpcDamage? LastDamage { get; }
    IReadOnlyList<AvatarModifier> Modifiers { get; }

    void WalkTo(Vector3 target);
    void Stop();
    void Jump(float holdSeconds = 0.5f);
    void Teleport(Vector3 position, float? yaw = null);
    void Move(Vector3 position, float yaw);
    void Face(float yaw);
    void Shoot(Vector3 direction);
    void Shoot(Vector3 direction, float holdSeconds);
    void Aim(Vector3 direction);
    bool Fire(Vector3 direction);
    void TurnTo(Vector3 direction, float seconds = 0.6f);
    bool CanFire { get; }
    int Ammo { get; }
    bool CollectsItems { get; set; }
    bool EndlessAmmo { get; set; }
    int GameCoins { get; }
    bool Hold(IWorldObject weapon);
    bool BecomeColossus(IWorldObject trigger);
    bool BecomeColossus(ColossusSize size);
    void PlayAnimation(string? state);
    void PlayAnimation(AvatarAnimation state) => PlayAnimation(state == AvatarAnimation.Unknown ? null : state.ToString());
#pragma warning disable RS0027
    void Damage(float amount, IPlayer? by = null);
#pragma warning restore RS0027
    void Damage(float amount, IPlayer? by, Vector3 impulse);
    void Damage(float amount, INpc by);
    void Damage(float amount, INpc by, Vector3 impulse);
    void Damage(NpcDamage damage);
    void Heal(float amount);
    void AddModifier(AvatarModifier modifier, IPlayer? by = null);
    void RemoveModifier(AvatarModifier modifier);
    bool SetTeam(Team? team);
    void Say(string text);
    void Respawn(Vector3 position);
    void Remove();
}
