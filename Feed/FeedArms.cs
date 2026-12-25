using OpenKogama.Game;
using OpenKogama.Kogama;

namespace OpenKogama.Feed;

enum FeedWay : byte
{
    None = 0,
    Shot = 1,
    Swing = 2,
    Stream = 3,
    Cube = 4,
    Push = 5,
}

sealed record FeedArm(FeedWay Way, WeaponSpec Weapon)
{
    const int Endless = 0;
    const float Instant = 3000f;
    const float PowerRate = 2.1f;
    public const AvatarItemType Star = (AvatarItemType)45;
    public const AvatarItemType Stars = (AvatarItemType)46;
    const AvatarItemType Slap = (AvatarItemType)65;
    const AvatarItemType Shrinker = (AvatarItemType)60;
    const AvatarItemType Grower = (AvatarItemType)62;

    static readonly Dictionary<AvatarItemType, FeedArm> All = new FeedArm[]
    {
        new(FeedWay.Shot, Weapons.CenterGun),
        new(FeedWay.Shot, Weapons.Shotgun),
        new(FeedWay.Shot, Weapons.Bazooka),
        new(FeedWay.Shot, Weapons.CenterGun with { Item = AvatarItemType.CustomGun, KilledBy = KilledBy.CustomGun }),
        new(FeedWay.Shot, new(AvatarItemType.SixShooter, 0.32f, 24, 500f, 100f, 12.5f, 150f, 1, 0f, 0f, InteractionType.SixShooterHit, KilledBy.SixShooter)) { Recoil = 3f },
        new(FeedWay.Shot, new(AvatarItemType.DoubleSixShooter, 0.16f, 48, 500f, 100f, 12.5f, 150f, 1, 0f, 0f, InteractionType.DoubleSixShooterHit, KilledBy.DoubleSixShooter)) { Recoil = 3f },
        new(FeedWay.Shot, new(AvatarItemType.RailGun, 1f, 5, Instant, 300f, 100f, 0f, 1, 0f, 0f, InteractionType.RailGunHit, KilledBy.RailGun)) { Charge = 5f },
        new(FeedWay.Push, new(AvatarItemType.ImpulseGun, 0.1f, Endless, 0f, 25f, 0f, 3000f, 1, 1.2f, 0f, InteractionType.ImpulseGunHit, KilledBy.Impact)) { Charge = 3.2f, Early = true, Recoil = 32f, RecoilReach = 10f },
        new(FeedWay.Shot, new(Star, 0.22f, 60, 100f, 200f, 15f, 0f, 1, 0f, 0f, InteractionType.ThrowingStarHit, KilledBy.ThrowingStar)),
        new(FeedWay.Shot, new(Stars, 1.2f, 30, 100f, 200f, 12f, 0f, 5, 0.012f, 0f, InteractionType.MultiThrowingStarHit, KilledBy.MultiThrowingStar)),
        new(FeedWay.Shot, new(Shrinker, 1f, 5, Instant, 100f, 0f, 0f, 1, 0f, 0f, InteractionType.MouseGunHit, KilledBy.None)),
        new(FeedWay.Shot, new(Grower, 1f, 5, Instant, 100f, 0f, 0f, 1, 0f, 0f, InteractionType.GrowthGunHit, KilledBy.None)),
        new(FeedWay.Swing, new(AvatarItemType.Sword, 0.3f, Endless, 0f, 3.5f, 15f, 500f, 1, 0f, 0f, InteractionType.SwordHit, KilledBy.Sword)),
        new(FeedWay.Swing, new(Slap, 0.3f, Endless, 0f, 5f, 25f, 500f, 1, 0f, 0f, InteractionType.SlapGunHit, KilledBy.SlapGun)),
        new(FeedWay.Stream, new(AvatarItemType.Flamethrower, 0.1f, 200, 0f, 15f, 0f, 0f, 1, 1.5f, 0f, InteractionType.FlamethrowerHit, KilledBy.FlameThrower)),
        new(FeedWay.Stream, new(AvatarItemType.HealRay, 0.1f, 300, 0f, Weapons.HealRange, 0f, 0f, 1, 0f, 0f, InteractionType.HealRayHit, KilledBy.RayHealGun)),
        new(FeedWay.Cube, new(AvatarItemType.CubeGun, 0.3f, 30, 0f, 200f, 0f, 0f, 1, 0f, 0f, InteractionType.None, KilledBy.None)),
    }.ToDictionary(arm => arm.Weapon.Item);

    public float Charge { get; init; }
    public bool Early { get; init; }
    public float Recoil { get; init; }
    public float RecoilReach { get; init; }

    public bool Runs => Weapon.MaxAmmo > Endless;

    public float Power(float charged) => 1f - MathF.Exp(-PowerRate * charged * Charge);

    public static FeedArm? Of(int item) => All.GetValueOrDefault((AvatarItemType)item);
}
