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
}

sealed record FeedArm(FeedWay Way, WeaponSpec Weapon)
{
    const int Endless = 0;
    const AvatarItemType Star = (AvatarItemType)45;
    const AvatarItemType Stars = (AvatarItemType)46;
    const AvatarItemType Slap = (AvatarItemType)65;
    const AvatarItemType Shrinker = (AvatarItemType)60;
    const AvatarItemType Grower = (AvatarItemType)62;

    static readonly Dictionary<AvatarItemType, FeedArm> All = new FeedArm[]
    {
        new(FeedWay.Shot, Weapons.CenterGun),
        new(FeedWay.Shot, Weapons.Shotgun),
        new(FeedWay.Shot, Weapons.Bazooka),
        new(FeedWay.Shot, Weapons.CenterGun with { Item = AvatarItemType.CustomGun, KilledBy = KilledBy.CustomGun }),
        new(FeedWay.Shot, new(AvatarItemType.SixShooter, 0.4f, 60, 80f, 50f, 12.5f, 300f, 1, 0f, 0f, InteractionType.SixShooterHit, KilledBy.SixShooter)),
        new(FeedWay.Shot, new(AvatarItemType.DoubleSixShooter, 0.2f, 120, 80f, 50f, 12.5f, 300f, 1, 0f, 0f, InteractionType.DoubleSixShooterHit, KilledBy.DoubleSixShooter)),
        new(FeedWay.Shot, new(AvatarItemType.RailGun, 2f, 10, 3000f, 300f, 100f, 700f, 1, 0f, 0f, InteractionType.RailGunHit, KilledBy.RailGun)),
        new(FeedWay.Shot, new(AvatarItemType.ImpulseGun, 1f, 30, 400f, 50f, 0f, 1200f, 1, 0f, 0f, InteractionType.ImpulseGunHit, KilledBy.Impact)),
        new(FeedWay.Shot, new(Star, 0.5f, 50, 50f, 60f, 15f, 200f, 1, 0f, 0f, InteractionType.ThrowingStarHit, KilledBy.ThrowingStar)),
        new(FeedWay.Shot, new(Stars, 0.6f, 50, 50f, 60f, 7.5f, 200f, 5, 0.08f, 0f, InteractionType.MultiThrowingStarHit, KilledBy.MultiThrowingStar)),
        new(FeedWay.Shot, new(Shrinker, 1f, 20, 80f, 60f, 0f, 0f, 1, 0f, 0f, InteractionType.MouseGunHit, KilledBy.None)),
        new(FeedWay.Shot, new(Grower, 1f, 20, 80f, 60f, 0f, 0f, 1, 0f, 0f, InteractionType.GrowthGunHit, KilledBy.None)),
        new(FeedWay.Swing, new(AvatarItemType.Sword, 0.5f, Endless, 0f, 3f, 15f, 500f, 1, 0f, 0f, InteractionType.SwordHit, KilledBy.Sword)),
        new(FeedWay.Swing, new(Slap, 0.6f, Endless, 0f, 3f, 35f, 900f, 1, 0f, 0f, InteractionType.SlapGunHit, KilledBy.SlapGun)),
        new(FeedWay.Stream, new(AvatarItemType.Flamethrower, 0.1f, 300, 0f, 12f, 0f, 0f, 1, 1f, 0f, InteractionType.FlamethrowerHit, KilledBy.FlameThrower)),
        new(FeedWay.Stream, new(AvatarItemType.HealRay, 0.1f, 300, 0f, Weapons.HealRange, 0f, 0f, 1, 0f, 0f, InteractionType.HealRayHit, KilledBy.RayHealGun)),
        new(FeedWay.Cube, new(AvatarItemType.CubeGun, 0.3f, Endless, 0f, 30f, 0f, 0f, 1, 0f, 0f, InteractionType.None, KilledBy.None)),
    }.ToDictionary(arm => arm.Weapon.Item);

    public bool Runs => Weapon.MaxAmmo > Endless;

    public static FeedArm? Of(int item) => All.GetValueOrDefault((AvatarItemType)item);
}
