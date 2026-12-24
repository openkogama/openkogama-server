using System.Numerics;
using OpenKogama.Kogama;
using OpenKogama.Photon;
using OpenKogama.Physics;
using OpenKogama.World;

namespace OpenKogama.Game;

public enum FoeMood : byte { Down, Calm, Alert, Angry }

public sealed class Foe(int id, WorldObjectType type)
{
    public int Id => id;
    public WorldObjectType Type => type;
    public int Actor => int.MinValue + id;
    public Team? Team { get; internal set; }
    public FoeMood Mood { get; internal set; } = FoeMood.Calm;
    public float Health { get; internal set; } = 1f;
    public Vector3 Position { get; internal set; }
    public Vector3 Facing { get; internal set; } = Vector3.UnitZ;

    internal Matrix4x4 Home;
    internal Vector3 Velocity;
    internal Vector3 Goal;
    internal float Speed, Roam, Radius = 0.5f, Low, High = 1f;
    internal bool Ice, Placed;
    internal int Prey = -1;
    internal long LookedAt, BeatAt, HitAt;
    internal readonly List<BodyTarget> Seen = [];
    internal readonly Dictionary<int, long> Touched = [];
    readonly Queue<(long At, Vector3 Position)> _been = [];

    internal Vector3 Middle => Position + Vector3.UnitY * Foes.EyeHeight;

    internal void Remember(long now)
    {
        _been.Enqueue((now, Position));
        while (_been.Count > 2 && now - _been.Peek().At > Session.MaxLateMs) _been.Dequeue();
    }

    internal Vector3 Was(long at)
    {
        (long At, Vector3 Position) before = (0, Position);
        foreach ((long At, Vector3 Position) moment in _been)
        {
            if (moment.At >= at)
                return before.At == 0 ? moment.Position : Vector3.Lerp(before.Position, moment.Position, (at - before.At) / (float)Math.Max(1, moment.At - before.At));
            before = moment;
        }
        return Position;
    }
}

public sealed class Foes(Session session)
{
    public readonly record struct Ray(int Foe, int Actor, bool Ice);
    public readonly record struct Touch(int Actor, Interaction Hit);

    public const WorldObjectType Phantom = (WorldObjectType)53;
    internal const float EyeHeight = 1f;
    const int RestMs = 15000;
    const float HunterHealth = 80f;
    const float TowerHealth = 300f;

    const float Step = 0.02f;
    const int MostSteps = 15;
    const long ScanEveryMs = 2000;
    const long LookEveryMs = 1000;
    const long BeatMs = 1000;
    const long AgainMs = 500;
    const long BurnEveryMs = 100;

    const float TowerReach = 20f;
    const float Sight = 15f;
    const float SightPerSpeed = 0.3f;
    const float PatrolPace = 0.2f;
    const float AngryWithin = 0.8f;
    const float Grip = 0.04f;
    const float Gather = 0.1f;
    const float TurnRate = 0.1f;
    const float HunterDamage = 55f;
    const float HunterImpulse = 2500f;
    const float ShotToVelocity = 0.02f;
    const float PhantomReach = 0.55f;
    const float PhantomDamage = 50f;
    const float BurnedHere = 1.8f;
    const float BiggestBall = 4f;
    static readonly WorldObjectType[] Types = [WorldObjectType.SentryGun, WorldObjectType.AdvancedGhost, Phantom];

    readonly object _sync = new();
    readonly Dictionary<int, (float Lost, int DiedAt, int Deaths)> _harm = [];
    Dictionary<int, Foe> _all = [];
    long _scannedAt, _steppedAt;

    public static bool Is(WorldObject obj) => Types.Contains(obj.Type);

    public Foe? Find(int id) => _all.GetValueOrDefault(id);

    public ICollection<Foe> All => _all.Values;

    public void Reset()
    {
        lock (_sync) _harm.Clear();
        foreach (Foe foe in _all.Values)
            (foe.Placed, foe.Prey) = (false, -1);
    }

    public bool Struck(WorldObject target, Player by, Interaction hit)
    {
        Team? side = TeamOf(target);
        float amount = hit.Type switch
        {
            InteractionType.FlamethrowerHit => BurnedHere,
            InteractionType.HealRayHit => side == by.Team && session.Teams.Active.Count > 1 ? -1f : 0f,
            _ => hit.Damage,
        };
        if (target.Type == Phantom) return false;
        if (Find(target.Id) is { } foe && target.Type == WorldObjectType.AdvancedGhost) foe.Velocity += hit.Impulse * ShotToVelocity;
        if (amount == 0f) return false;
        bool killed;
        lock (_sync)
        {
            (float lost, int diedAt, int deaths) = _harm.GetValueOrDefault(target.Id, (0f, int.MinValue / 2, 0));
            if (Down(target, diedAt, deaths)) return false;
            lost = MathF.Max(0f, lost + amount);
            killed = lost >= Full(target.Type);
            _harm[target.Id] = killed ? (0f, session.Clock(), deaths + 1) : (lost, diedAt, deaths);
        }
        if (killed && target.Type == WorldObjectType.AdvancedGhost) session.Round.GhostKilled(by);
        return killed;
    }

    static float Full(WorldObjectType type) => type == WorldObjectType.SentryGun ? TowerHealth : HunterHealth;

    bool Down(WorldObject foe, int diedAt, int deaths) =>
        session.Clock() - diedAt < RestMs || foe.Data.Find(pair => pair.Key == "Lives").Value is int lives and >= 0 && deaths >= lives;

    static Team? TeamOf(WorldObject obj) => obj.Data.Find(pair => pair.Key == "team").Value is int team && Enum.IsDefined((Team)team) ? (Team)team : null;

    static float Number(WorldObject obj, string key, float fallback) => obj.Data.Find(pair => pair.Key == key).Value switch
    {
        float value => value,
        int value => value,
        string text when float.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out float value) => value,
        _ => fallback,
    };

    internal List<BodyTarget> Bodies() =>
        [.. _all.Values.Where(foe => foe.Mood != FoeMood.Down && foe.Type != Phantom).Select(foe => new BodyTarget(foe.Actor, foe.Type == WorldObjectType.SentryGun ? foe.Position : foe.Middle, foe.Team, 1f)
        {
            Ball = foe.Type == WorldObjectType.SentryGun ? 1.5f : Math.Clamp(foe.Radius * 0.8f, 1f, BiggestBall),
            Foe = foe.Id,
        })];

    void Scan()
    {
        var all = new Dictionary<int, Foe>();
        foreach (WorldObject obj in Types.SelectMany(session.World.FindAll))
        {
            Foe foe = _all.GetValueOrDefault(obj.Id) is { } known && known.Type == obj.Type ? known : new Foe(obj.Id, obj.Type);
            foe.Home = session.World.WorldMatrix(obj.Id);
            foe.Team = TeamOf(obj);
            foe.Ice = Convert.ToInt32(obj.Data.Find(pair => pair.Key == "beamType").Value ?? 0) == 1;
            foe.Speed = MathF.Max(0.1f, Number(obj, "Speed", obj.Type == Phantom ? 5f : 10f));
            foe.Roam = MathF.Max(0.1f, Number(obj, obj.Type == Phantom ? "Distance" : "Radius", 10f));
            if (obj.Type == WorldObjectType.AdvancedGhost) Measure(foe);
            all[obj.Id] = foe;
        }
        _all = all;
    }

    void Measure(Foe foe)
    {
        (foe.Radius, foe.Low, foe.High) = (0.5f, 0.5f, 1.5f);
        if (!Matrix4x4.Invert(foe.Home, out Matrix4x4 inward)) return;
        foreach (WorldObject part in session.World.Subtree(foe.Id))
        {
            if (part.PrototypeId is not int id || session.World.FindPrototype(id)?.Cubes.Bounds() is not var ((ax, ay, az), (bx, by, bz))) continue;
            Matrix4x4 place = session.World.WorldMatrix(part.Id) * inward;
            for (int corner = 0; corner < 8; corner++)
            {
                Vector3 at = Vector3.Transform(new((corner & 1) == 0 ? ax - 0.5f : bx + 0.5f, (corner & 2) == 0 ? ay - 0.5f : by + 0.5f, (corner & 4) == 0 ? az - 0.5f : bz + 0.5f), place);
                foe.Low = MathF.Min(foe.Low, at.Y);
                foe.High = MathF.Max(foe.High, at.Y);
                if ((corner & 5) is 0 or 5) foe.Radius = MathF.Max(foe.Radius, new Vector2(at.X, at.Z).Length() / MathF.Sqrt(2f));
            }
        }
    }

    internal (List<Ray> Rays, List<Touch> Touches, List<Vector3> Fell) Tick(IReadOnlySet<int> unpowered, IReadOnlyDictionary<int, int> late)
    {
        var rays = new List<Ray>();
        var touches = new List<Touch>();
        var fell = new List<Vector3>();
        long now = session.NpcClock();
        if (now - _scannedAt >= ScanEveryMs)
        {
            Scan();
            _scannedAt = now;
        }
        int steps = Math.Min((int)((now - _steppedAt) / 1000f / Step), MostSteps);
        if (steps <= 0 || _all.Count == 0) return (rays, touches, fell);
        _steppedAt = steps == MostSteps ? now : _steppedAt + (long)(steps * Step * 1000f);

        List<BodyTarget> targets = session.Targets();
        foreach (Foe foe in _all.Values)
        {
            FoeMood was = foe.Mood;
            Rest(foe);
            if (foe.Mood == FoeMood.Down)
            {
                if (was != FoeMood.Down && foe.Type != WorldObjectType.SentryGun) fell.Add(foe.Middle);
                foe.Placed = false;
                continue;
            }
            switch (foe.Type)
            {
                case WorldObjectType.SentryGun:
                    foe.Position = foe.Home.Translation;
                    if (!unpowered.Contains(foe.Id)) Beam(foe, targets, late, now, rays);
                    else foe.Mood = FoeMood.Calm;
                    break;

                case WorldObjectType.AdvancedGhost:
                    Hunt(foe, targets, now);
                    for (int i = 0; i < steps; i++) Fly(foe);
                    foe.Remember(now);
                    Bump(foe, late, now, touches);
                    break;

                default:
                    for (int i = 0; i < steps; i++) Haunt(foe, targets);
                    foe.Remember(now);
                    Burn(foe, late, now, touches);
                    break;
            }
        }
        return (rays, touches, fell);
    }

    void Rest(Foe foe)
    {
        (float lost, int diedAt, int deaths) harm;
        lock (_sync) harm = _harm.GetValueOrDefault(foe.Id, (0f, int.MinValue / 2, 0));
        bool down = session.World.Find(foe.Id) is not { } obj || Down(obj, harm.diedAt, harm.deaths);
        foe.Health = down ? 0f : 1f - harm.lost / Full(foe.Type);
        if (down) foe.Mood = FoeMood.Down;
        else if (foe.Mood == FoeMood.Down) foe.Mood = FoeMood.Calm;
    }

    void Beam(Foe foe, List<BodyTarget> targets, IReadOnlyDictionary<int, int> late, long now, List<Ray> rays)
    {
        if (now - foe.BeatAt < BeatMs) return;
        foe.BeatAt = foe.BeatAt == 0 ? now - foe.Id * 37 % BeatMs : foe.BeatAt + (now - foe.BeatAt) / BeatMs * BeatMs;
        foe.Mood = FoeMood.Calm;
        CollisionWorld? collision = null;
        foreach (BodyTarget body in targets)
        {
            if (!late.ContainsKey(body.Actor) || Weapons.Gap(foe.Position, body) > TowerReach) continue;
            Vector3 way = Weapons.Middle(body) - foe.Position;
            float length = way.Length();
            if (length < 1e-3f) continue;
            collision ??= session.Collision(now);
            HashSet<int>? carrying = session.Carrying(session.Players.FirstOrDefault(player => player.Actor == body.Actor)?.PlayAvatar ?? -1);
            if (collision.Cast(foe.Position, way / length, new Vector3(0.01f), length, carrying) is not null) continue;
            foe.Mood = FoeMood.Angry;
            foe.Facing = way / length;
            rays.Add(new Ray(foe.Id, body.Actor, foe.Ice));
        }
    }

    Vector3 Patrol(Foe foe)
    {
        int round = Math.Max(1, (int)(1000f * foe.Roam * MathF.Tau / (foe.Speed * PatrolPace)));
        return Vector3.Transform(new Vector3(foe.Roam * MathF.Cos(MathF.Tau * (session.Clock() % round) / round), 0f, 0f), foe.Home);
    }

    void Hunt(Foe foe, List<BodyTarget> targets, long now)
    {
        Vector3 patrol = Patrol(foe);
        if (!foe.Placed)
        {
            (foe.Position, foe.Velocity, foe.Placed, foe.Prey) = (patrol, Vector3.Zero, true, -1);
            foe.LookedAt = now - foe.Id % LookEveryMs;
        }
        float sight = Sight + foe.Speed * SightPerSpeed, roam = foe.Roam + sight;
        if (now - foe.LookedAt >= LookEveryMs)
        {
            foe.LookedAt = now;
            foe.Seen.Clear();
            foe.Seen.AddRange(targets.Where(body => Weapons.Gap(patrol, body) <= sight && !Friend(foe, body)));
        }

        BodyTarget? Near()
        {
            BodyTarget? nearest = null;
            float best = roam;
            foreach (BodyTarget seen in foe.Seen)
            {
                if (targets.Find(body => body.Actor == seen.Actor) is not { } body) continue;
                Vector3 at = Weapons.Middle(body);
                float far = Vector3.Distance(at, patrol);
                if (far >= best || far > sight || Vector3.Distance(at, foe.Home.Translation) > roam) continue;
                (nearest, best) = (body, far);
            }
            return nearest;
        }

        BodyTarget? prey = null;
        if (foe.Mood == FoeMood.Angry)
        {
            prey = targets.Find(body => body.Actor == foe.Prey);
            if (prey is null || Friend(foe, prey) || Vector3.Distance(Weapons.Middle(prey), foe.Home.Translation) > roam) prey = Near();
        }
        else prey = Near();

        foe.Prey = prey?.Actor ?? -1;
        foe.Mood = prey is null ? FoeMood.Calm
            : foe.Mood == FoeMood.Angry || Vector3.Distance(prey.Feet, foe.Position) < sight * AngryWithin ? FoeMood.Angry
            : FoeMood.Alert;
        foe.Goal = foe.Mood == FoeMood.Angry ? Weapons.Middle(prey!) : patrol;
        if (prey is not null) foe.Facing = Turned(foe.Facing, Weapons.Middle(prey) - foe.Middle);
    }

    bool Friend(Foe foe, BodyTarget body) => session.Teams.Active.Count > 1 && body.Team is Team side && side == foe.Team;

    static Vector3 Turned(Vector3 facing, Vector3 way)
    {
        way.Y = 0f;
        if (way.LengthSquared() < 1e-4f) return facing;
        Vector3 turned = Vector3.Lerp(facing, Vector3.Normalize(way), 0.25f);
        return turned.LengthSquared() > 1e-4f ? Vector3.Normalize(turned) : Vector3.Normalize(way);
    }

    static void Fly(Foe foe)
    {
        Vector3 move = (foe.Goal - foe.Position) / Step;
        float wanted = MathF.Min(move.Length(), foe.Speed), pace = foe.Velocity.Length();
        Vector3 desired = move.LengthSquared() > 1e-8f ? Vector3.Normalize(move) * (pace + (wanted - pace) * Gather) : Vector3.Zero;
        foe.Velocity += (desired - foe.Velocity) * Grip;
        foe.Position += foe.Velocity * Step;
        if (foe.Mood == FoeMood.Calm && foe.Velocity.LengthSquared() > 0.01f)
        {
            Vector3 way = foe.Velocity with { Y = 0f };
            if (way.LengthSquared() > 1e-4f) foe.Facing = Vector3.Normalize(Vector3.Lerp(foe.Facing, Vector3.Normalize(way), TurnRate) + new Vector3(1e-5f, 0f, 0f));
        }
    }

    void Bump(Foe foe, IReadOnlyDictionary<int, int> late, long now, List<Touch> touches)
    {
        foreach (BodyTarget player in session.Targets().Where(target => late.ContainsKey(target.Actor)))
        {
            if (foe.Touched.TryGetValue(player.Actor, out long last) && now - last < AgainMs) continue;
            Vector3 at = foe.Was(now - late[player.Actor]);
            Vector3 way = player.Feet - at;
            float tall = Weapons.AvatarHeight * player.Scale;
            if (new Vector2(way.X, way.Z).Length() > foe.Radius + Weapons.AvatarRadius * player.Scale || way.Y > foe.High || way.Y + tall < foe.Low) continue;
            foe.Touched[player.Actor] = now;
            foe.HitAt = now;
            float share = foe.Mood switch { FoeMood.Angry => 1f, FoeMood.Alert => 0.5f, _ => 0.3f };
            Vector3 away = Weapons.Middle(player) - at;
            away = away.LengthSquared() > 1e-6f ? Vector3.Normalize(away) : Vector3.UnitY;
            touches.Add(new Touch(player.Actor, new Interaction(InteractionType.AdvancedGhostBodyRotateWeapon, Friend(foe, player) ? 0f : HunterDamage * share, away * HunterImpulse * share, KilledBy.AdvancedGhost)));
        }
    }

    void Haunt(Foe foe, List<BodyTarget> targets)
    {
        Vector3 home = foe.Home.Translation;
        float seconds = session.Clock() / 1000f;
        Vector3 patrol = home + Vector3.UnitY + Vector3.Transform(Vector3.UnitZ * foe.Roam * MathF.Sin(seconds / (foe.Roam * 10f)),
            Quaternion.CreateFromAxisAngle(Vector3.UnitY, seconds * 10f / foe.Roam * MathF.PI / 180f));
        if (!foe.Placed) (foe.Position, foe.Placed) = (patrol, true);
        BodyTarget? prey = targets.MinBy(body => Vector3.DistanceSquared(body.Feet, home));
        bool chases = prey is not null && Vector3.Distance(prey.Feet + Vector3.UnitY, home) <= foe.Roam;
        foe.Mood = chases ? FoeMood.Angry : FoeMood.Calm;
        Vector3 way = (chases ? prey!.Feet + Vector3.UnitY : patrol) - foe.Position;
        float step = (chases ? foe.Speed : 1f) * Step;
        if (way.LengthSquared() >= step) foe.Position += Vector3.Normalize(way) * step;
        foe.Facing = Turned(foe.Facing, way);
    }

    void Burn(Foe foe, IReadOnlyDictionary<int, int> late, long now, List<Touch> touches)
    {
        if (now - foe.BeatAt < BurnEveryMs) return;
        foe.BeatAt = now;
        foreach (BodyTarget player in session.Targets().Where(target => late.ContainsKey(target.Actor)))
            if (Vector3.Distance(foe.Was(now - late[player.Actor]), player.Feet + Vector3.UnitY) < PhantomReach)
                touches.Add(new Touch(player.Actor, new Interaction(InteractionType.ProximityDamageAndImpulse, PhantomDamage * BurnEveryMs / 1000f, Vector3.Zero, KilledBy.Ghost)));
    }
}
