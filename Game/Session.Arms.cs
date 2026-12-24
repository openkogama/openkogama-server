using System.Numerics;
using OpenKogama.Physics;

namespace OpenKogama.Game;

public sealed partial class Session
{
    public const int MaxLateMs = 500;
    const float SwingTurn = 0.2f;
    const float PushLift = 0.2f;

    public Foes Foes { get; }

    public Doors Doors { get; }

    readonly Queue<(long At, List<BodyTarget> Bodies)> _seen = [];

    void Remember()
    {
        lock (_seen)
        {
            if (!Players.Any(player => player.Feed is not null))
            {
                _seen.Clear();
                return;
            }
            long now = NpcClock();
            _seen.Enqueue((now, Aimed()));
            while (_seen.Count > 2 && now - _seen.Peek().At > 2 * MaxLateMs) _seen.Dequeue();
        }
    }

    List<BodyTarget> Aimed() => [.. Targets(), .. Foes.Bodies()];

    IReadOnlyList<BodyTarget> Seen(int lateMs, IReadOnlyList<BodyTarget> bodies, long now)
    {
        if (lateMs <= 0) return bodies;
        long at = now - Math.Min(lateMs, MaxLateMs);
        (long At, List<BodyTarget> Bodies) before = (0, []), after = (0, []);
        lock (_seen)
            foreach ((long At, List<BodyTarget> Bodies) moment in _seen)
            {
                after = moment;
                if (moment.At >= at) break;
                before = moment;
            }
        if (before.Bodies.Count == 0 || after.At <= before.At) return bodies;
        float share = Math.Clamp((at - before.At) / (float)(after.At - before.At), 0f, 1f);
        return [.. bodies.Select(body =>
            before.Bodies.Find(past => past.Actor == body.Actor) is { } from && after.Bodies.Find(past => past.Actor == body.Actor) is { } to
                ? body with { Feet = Vector3.Lerp(from.Feet, to.Feet, share) } : body)];
    }

    public void Fire(WeaponSpec weapon, Player shooter, Vector3 eye, Vector3 direction, int lateMs, Action<ProjectileHit> landed)
    {
        HashSet<int>? carrying = Carrying(shooter.PlayAvatar);
        lock (_projectiles)
            foreach (Vector3 pellet in Weapons.Directions(weapon, direction))
                _projectiles.Add(new Projectile(weapon, shooter.Actor, shooter.Team, eye, pellet) { LateMs = lateMs, Landed = landed, Skip = carrying });
    }

    public List<BodyTarget> Swing(WeaponSpec weapon, Player shooter, Vector3 eye, Vector3 direction, int lateMs)
    {
        long now = NpcClock();
        CollisionWorld collision = Collision(now);
        HashSet<int>? carrying = Carrying(shooter.PlayAvatar);
        Vector3 push = Vector3.Normalize(new Vector3(direction.X, 0.02f, direction.Z));
        var struck = new List<BodyTarget>();
        foreach (BodyTarget body in Seen(lateMs, Aimed(), now))
        {
            if (body.Actor == shooter.Actor || SameSide(shooter.Team, body.Team) || Weapons.Gap(eye, body) > weapon.Range) continue;
            Vector3 way = Weapons.Middle(body) - eye;
            float length = way.Length();
            if (length > 1e-3f && (Vector3.Dot(way / length, direction) < SwingTurn || collision.Cast(eye, way / length, new Vector3(0.01f), length, carrying) is not null)) continue;
            struck.Add(body);
            Deliver(body, shooter.Actor, new Interaction(weapon.Hit, weapon.Damage, push * weapon.Impulse, weapon.KilledBy), now);
        }
        return struck;
    }

    public List<BodyTarget> Push(WeaponSpec weapon, float power, Player shooter, Vector3 eye, Vector3 direction, int lateMs)
    {
        long now = NpcClock();
        float reach = Collision(now).Cast(eye, direction, new Vector3(0.01f), weapon.Range, Carrying(shooter.PlayAvatar))?.Distance ?? weapon.Range;
        Vector3 push = Vector3.Normalize(direction + Vector3.UnitY * PushLift) * weapon.Impulse * power;
        var struck = new List<BodyTarget>();
        foreach (BodyTarget body in Seen(lateMs, Aimed(), now))
        {
            if (body.Actor == shooter.Actor || SameSide(shooter.Team, body.Team)) continue;
            Vector3 way = Weapons.Middle(body) - eye;
            float along = Math.Clamp(Vector3.Dot(way, direction), 0f, reach);
            if (Weapons.Gap(eye + direction * along, body) > weapon.Spread) continue;
            struck.Add(body);
            Deliver(body, shooter.Actor, new Interaction(weapon.Hit, weapon.Damage, push, weapon.KilledBy), now);
        }
        return struck;
    }

    public ProjectileHit? Stream(WeaponSpec weapon, Player shooter, Vector3 eye, Vector3 direction, int lateMs)
    {
        long now = NpcClock();
        float reach = weapon.Range;
        VoxelHit? wall = Collision(now).Cast(eye, direction, new Vector3(0.01f), reach, Carrying(shooter.PlayAvatar));
        if (wall is VoxelHit stopped) reach = stopped.Distance;
        BodyTarget? target = null;
        foreach (BodyTarget body in Seen(lateMs, Aimed(), now))
        {
            if (body.Actor == shooter.Actor || Weapons.RayBody(eye, direction, reach, body, weapon.Spread) is not (< float.MaxValue and float distance) || distance >= reach) continue;
            reach = distance;
            target = body;
        }
        if (target is null) return wall is VoxelHit surface ? new ProjectileHit(surface.Point, null, false) { Normal = surface.Normal, ObjectId = surface.ObjectId } : null;

        bool friend = SameSide(shooter.Team, target.Team);
        if (weapon.Hit == InteractionType.HealRayHit && NpcByActor(target.Actor) is Npc npc)
            GiveModifier(npc, friend ? ModifierPackageType.RayHeal : ModifierPackageType.RayHealEnemy, shooter.Actor, now);
        else if (!friend || weapon.Hit == InteractionType.HealRayHit)
            Deliver(target, shooter.Actor, new Interaction(weapon.Hit, weapon.Damage, direction * weapon.Impulse, weapon.KilledBy), now);
        return new ProjectileHit(eye + direction * reach, target, false) { Normal = -direction };
    }
}
