using System.Numerics;
using OpenKogama.Kogama;
using OpenKogama.Physics;

namespace OpenKogama.Game;

public sealed record WeaponSpec(
    AvatarItemType Item, float Interval, int MaxAmmo, float Speed, float Range, float Damage, float Impulse,
    int Pellets, float Spread, float BlastRadius, InteractionType Hit, KilledBy KilledBy);

public sealed record BodyTarget(int Actor, Vector3 Feet, Team? Team, float Scale)
{
    public float Ball { get; init; }
    public int Foe { get; init; }
}

public sealed class Projectile(WeaponSpec weapon, int shooter, Team? team, Vector3 origin, Vector3 direction)
{
    public WeaponSpec Weapon => weapon;
    public int Shooter => shooter;
    public Team? Team => team;
    public Vector3 Position { get; set; } = origin;
    public Vector3 Direction => direction;
    public float Traveled { get; set; }
    public int LateMs { get; init; }
    public Action<ProjectileHit>? Landed { get; init; }
    public IReadOnlySet<int>? Skip { get; init; }
}

public readonly record struct ProjectileHit(Vector3 Point, BodyTarget? Body, bool Expired)
{
    public Vector3 Normal { get; init; }
    public int? ObjectId { get; init; }
}

public static class Weapons
{
    public const float AvatarRadius = 0.45f;
    public const float AvatarHeight = 1.9f;
    public const float HealRange = 20f;
    public const float HealLockRange = 25f;
    public const float HealChargeSeconds = 0.5f;
    public const float HealAmmoSeconds = 30f;
    public const float HealTickSeconds = 0.05f;

    public static readonly WeaponSpec CenterGun = new(AvatarItemType.CenterGun, 0.14f, 150, 240f, 150f, 11.5f, 500f, 1, 0f, 0f, InteractionType.CenterGun, KilledBy.CenterGun);
    public static readonly WeaponSpec Shotgun = new(AvatarItemType.Shotgun, 0.7f, 24, 350f, 50f, 13f, 200f, 5, 0.038f, 0f, InteractionType.ShotgunHit, KilledBy.Shotgun);
    public static readonly WeaponSpec Bazooka = new(AvatarItemType.Bazooka, 1.3f, 12, 30f, 150f, 45f, 1000f, 1, 0f, 10f, InteractionType.ProximityDamageAndImpulse, KilledBy.BazookaGun);

    static readonly Dictionary<AvatarItemType, WeaponSpec> ByItem = new()
    {
        [CenterGun.Item] = CenterGun,
        [Shotgun.Item] = Shotgun,
        [Bazooka.Item] = Bazooka,
    };

    static readonly float[] OffsetsX = [-1f, -1f, 0f, 1f, 1f];
    static readonly float[] OffsetsY = [-1f, 1f, 0f, -1f, 1f];

    const float FalloffEnd = 0.6f;
    const float FalloffStart = 1.0072463f;
    const float FalloffEndSlope = -3.143f;
    static readonly Vector3 BulletRadius = new(0.01f);

    public static WeaponSpec? Of(int? item) =>
        item is int type && ByItem.TryGetValue((AvatarItemType)type, out WeaponSpec? weapon) ? weapon : null;

    public static IEnumerable<Vector3> Directions(WeaponSpec weapon, Vector3 look)
    {
        look = Vector3.Normalize(look);
        if (weapon.Pellets <= 1)
        {
            yield return look;
            yield break;
        }

        Vector3 right = Vector3.Cross(Vector3.UnitY, look);
        right = right.LengthSquared() < 1e-6f ? Vector3.UnitX : Vector3.Normalize(right);
        Vector3 up = Vector3.Cross(look, right);
        for (int i = 0; i < weapon.Pellets; i++)
            yield return Vector3.Normalize(look + right * OffsetsX[i % OffsetsX.Length] * weapon.Spread + up * OffsetsY[i % OffsetsY.Length] * weapon.Spread);
    }

    public static float Falloff(float t)
    {
        if (t <= 0f) return FalloffStart;
        if (t >= FalloffEnd) return 0f;
        float s = t / FalloffEnd, s2 = s * s, s3 = s2 * s;
        return (2f * s3 - 3f * s2 + 1f) * FalloffStart + (s3 - s2) * FalloffEndSlope * FalloffEnd;
    }

    internal static ProjectileHit? Step(Projectile projectile, float seconds, CollisionWorld world, IReadOnlyList<BodyTarget> bodies)
    {
        float step = projectile.Weapon.Speed * seconds;
        bool expired = projectile.Traveled + step >= projectile.Weapon.Range;
        if (expired) step = projectile.Weapon.Range - projectile.Traveled;

        Vector3 from = projectile.Position;
        float nearest = step;
        BodyTarget? struck = null;
        VoxelHit? stopped = null;
        if (world.Cast(from, projectile.Direction, BulletRadius, step, projectile.Skip) is VoxelHit wall && wall.Distance < nearest)
        {
            nearest = wall.Distance;
            stopped = wall;
        }
        foreach (BodyTarget body in bodies)
        {
            if (body.Actor == projectile.Shooter) continue;
            if (RayBody(from, projectile.Direction, nearest, body) is float distance && distance < nearest)
            {
                nearest = distance;
                struck = body;
            }
        }

        projectile.Traveled += nearest;
        projectile.Position = from + projectile.Direction * nearest;
        if (struck is not null || nearest < step) return new ProjectileHit(projectile.Position, struck, false)
        {
            Normal = struck is null && stopped is VoxelHit surface ? surface.Normal : -projectile.Direction,
            ObjectId = struck is null ? stopped?.ObjectId : null,
        };
        return expired ? new ProjectileHit(projectile.Position, null, true) : null;
    }

    public static float? RayBody(Vector3 origin, Vector3 direction, float length, BodyTarget body, float wide = 0f)
    {
        if (body.Ball <= 0f) return RayCapsule(origin, direction, length, body.Feet, body.Scale, wide);
        Vector3 way = body.Feet - origin;
        float along = Math.Clamp(Vector3.Dot(way, direction), 0f, length), radius = body.Ball + wide;
        float gap = Vector3.DistanceSquared(way, direction * along);
        return gap > radius * radius ? null : MathF.Max(0f, along - MathF.Sqrt(radius * radius - gap));
    }

    public static float Gap(Vector3 point, BodyTarget body) =>
        body.Ball > 0f ? MathF.Max(0f, Vector3.Distance(point, body.Feet) - body.Ball) : SurfaceDistance(point, body.Feet, body.Scale);

    public static Vector3 Middle(BodyTarget body) => body.Ball > 0f ? body.Feet : Center(body.Feet, body.Scale);

    public static float? RayCapsule(Vector3 origin, Vector3 direction, float length, Vector3 feet, float scale, float wide = 0f)
    {
        float radius = AvatarRadius * scale;
        Vector3 bottom = feet + Vector3.UnitY * radius;
        Vector3 top = feet + Vector3.UnitY * MathF.Max(radius, AvatarHeight * scale - radius);
        radius += wide;
        (float along, Vector3 near, Vector3 axis) = Closest(origin, origin + direction * length, bottom, top);
        float gap = Vector3.Distance(near, axis);
        if (gap > radius) return null;
        float back = MathF.Sqrt(MathF.Max(0f, radius * radius - gap * gap));
        return MathF.Max(0f, along * length - back);
    }

    public static float SurfaceDistance(Vector3 point, Vector3 feet, float scale)
    {
        float radius = AvatarRadius * scale;
        Vector3 bottom = feet + Vector3.UnitY * radius;
        Vector3 top = feet + Vector3.UnitY * MathF.Max(radius, AvatarHeight * scale - radius);
        Vector3 axis = bottom + Vector3.UnitY * Math.Clamp(point.Y - bottom.Y, 0f, top.Y - bottom.Y);
        return MathF.Max(0f, Vector3.Distance(point, axis) - radius);
    }

    public static Vector3 Center(Vector3 feet, float scale) => feet + Vector3.UnitY * (AvatarHeight * scale / 2f);

    static (float Along, Vector3 OnRay, Vector3 OnAxis) Closest(Vector3 p1, Vector3 q1, Vector3 p2, Vector3 q2)
    {
        Vector3 d1 = q1 - p1, d2 = q2 - p2, r = p1 - p2;
        float a = Vector3.Dot(d1, d1), e = Vector3.Dot(d2, d2), f = Vector3.Dot(d2, r);
        float s, t;
        if (a <= 1e-9f && e <= 1e-9f) return (0f, p1, p2);
        if (a <= 1e-9f)
        {
            s = 0f;
            t = Math.Clamp(f / e, 0f, 1f);
        }
        else
        {
            float c = Vector3.Dot(d1, r);
            if (e <= 1e-9f)
            {
                t = 0f;
                s = Math.Clamp(-c / a, 0f, 1f);
            }
            else
            {
                float b = Vector3.Dot(d1, d2), denom = a * e - b * b;
                s = denom > 1e-9f ? Math.Clamp((b * f - c * e) / denom, 0f, 1f) : 0f;
                t = (b * s + f) / e;
                if (t < 0f)
                {
                    t = 0f;
                    s = Math.Clamp(-c / a, 0f, 1f);
                }
                else if (t > 1f)
                {
                    t = 1f;
                    s = Math.Clamp((b - c) / a, 0f, 1f);
                }
            }
        }
        return (s, p1 + d1 * s, p2 + d2 * t);
    }
}
