using System.Collections.Concurrent;
using System.Numerics;
using OpenKogama.Game;
using OpenKogama.Handlers;
using OpenKogama.Handlers.Legacy;
using OpenKogama.Kogama;
using OpenKogama.Photon;
using OpenKogama.Physics;
using OpenKogama.World;

namespace OpenKogama.Feed;

sealed partial class FeedControls(Func<OperationCode, (ParameterKey Key, object Value)[], OperationResponse?> ask, Session session, Player me, FeedSelf self, Action<Action<FeedView>> show)
{
    const int TeamMessage = 8;
    const int NearbyMessage = 9;
    public const int AvatarKilled = 0;
    const int KillNotification = 1;
    const int DeadMode = 2;
    const float ImpulseToVelocity = 0.02f;
    const float HeadStep = 0.05f;
    const long StopAfterMs = 300;
    const long BlameMs = 4000;
    const long DressEveryMs = 2000;
    const float BlastRadius = 10f;
    const float BlastDamage = 150f;
    const float BlastImpulse = 3500f;
    const float BurstRadius = 5f;
    const float BurstDamage = 20f;
    const float BurstImpulse = 1000f;

    readonly object _sync = new();
    readonly ConcurrentQueue<(int Actor, Interaction Hit)> _hits = new();
    readonly ModifierPackages _packages = new();
    string _animation = FeedPose.Idle;
    float _pitch;
    bool _stopped = true;
    bool _dead;
    long _posedAt;
    long _steppedAt = Environment.TickCount64;
    (int Actor, KilledBy With, long At)? _attacker;
    (bool New, FeedGuise? Guise) _wears;
    long _dressedAt = -DressEveryMs;

    public void Handle(FeedAction action, FeedReader message)
    {
        lock (_sync)
            switch (action)
            {
                case FeedAction.Pose:
                    Pose(new FeedPose(message.Point(), message.Point(), message.Single(), message.Single(), (FeedState)message.Byte()));
                    break;

                case FeedAction.Chat:
                    Chat(message.Byte(), message.Text());
                    break;

                case FeedAction.Hurt:
                    Hurt(message.Single(), message.Byte(), message.Int());
                    break;

                case FeedAction.Respawn:
                    Respawn();
                    break;

                case FeedAction.Touch:
                    Touch(message.Int(), message.Byte() != 0);
                    break;

                case FeedAction.Use:
                    Use(message.Int());
                    break;

                case FeedAction.Take:
                    Take(message.Int());
                    break;

                case FeedAction.Finish:
                    Finish(message.Int());
                    break;

                case FeedAction.Edit:
                    Edit(message);
                    break;

                case FeedAction.Fire:
                    Fire(message.Point(), message.Point(), message.Int(), message.Single());
                    break;

                case FeedAction.Drop:
                    Disarm();
                    break;

                case FeedAction.Wreck:
                    Wreck(message.Int());
                    break;

                case FeedAction.Drift:
                    Drift(message.Int(), message.Point(), message.Single(), message.Byte() != 0);
                    break;

                case FeedAction.Team:
                    Side(message.Byte() - 1);
                    break;

                case FeedAction.Put:
                    Put(message.Int(), message.Text(), message.Point(), message.Turn(), message.Single(), FeedModels.Changes(message));
                    break;

                case FeedAction.Move:
                    Shift(message.Int(), message.Point(), message.Turn(), message.Byte() != 0);
                    break;

                case FeedAction.Remove:
                    Remove(message.Int(), [.. Enumerable.Range(0, message.Count()).Select(_ => message.Int())]);
                    break;

                case FeedAction.Copy:
                    Copy(message.Int(), message.Int(), message.Point(), message.Turn());
                    break;

                case FeedAction.Wire:
                    Wire(message.Int(), message.Int(), message.Int(), message.Byte() != 0, message.Byte() != 0);
                    break;

                case FeedAction.Look when Builds:
                    int looked = message.Int();
                    show(view => view.Look(looked));
                    break;

                case FeedAction.Set:
                    Set(message.Int(), message.Text(), message);
                    break;

                case FeedAction.Restore:
                    Restore(message.Int(), message.Int());
                    break;

                case FeedAction.Wear when FeedGuise.Read(message, out FeedGuise? guise):
                    _wears = (true, guise);
                    Dress();
                    break;

                case FeedAction.Mood:
                    Mood(message.Byte() != 0 ? FeedMood.Read(message) : null);
                    break;

                case FeedAction.Publish:
                    Publish(message.Int());
                    break;
            }
    }

    public void Hit(int actor, Interaction hit) => _hits.Enqueue((actor, hit));

    public bool Dead => _dead;

    public void Blast(Vector3 at) => Blast(at, BlastRadius, BlastDamage, BlastImpulse, KilledBy.Explosive);

    public void Burst(Vector3 at) => Blast(at, BurstRadius, BurstDamage, BurstImpulse, KilledBy.AdvancedGhost);

    void Blast(Vector3 at, float radius, float damage, float impulse, KilledBy by)
    {
        if (self.Pose is not { } pose) return;
        Vector3 feet = pose.Feet + session.SeatOf(me.PlayAvatar);
        if (Weapons.SurfaceDistance(at, feet, 1f) is var distance && !(distance < radius)) return;
        float share = 1f - distance / radius;
        Hit(me.Actor, new Interaction(InteractionType.ProximityDamageAndImpulse, damage * share, UnityMath.Normalized(feet - at) * share * impulse, by));
    }

    public void Bumped(Foes.Touch touch)
    {
        if (touch.Actor == me.Actor) Hit(me.Actor, touch.Hit);
    }

    public void Rayed(Foes.Ray ray)
    {
        if (ray.Actor == me.Actor) Hit(me.Actor, new Interaction(ray.Ice ? InteractionType.SentryTowerIce : InteractionType.SentryTowerFire, 0f, Vector3.Zero, KilledBy.Environmental));
    }

    public void Tick()
    {
        lock (_sync)
        {
            long now = Environment.TickCount64;
            float seconds = (now - _steppedAt) / 1000f;
            _steppedAt = now;
            if (!_stopped && now - _posedAt > StopAfterMs && self.Pose is { } last)
            {
                Move(last, TransformPackage.Stop);
                _stopped = true;
            }
            while (_hits.TryDequeue(out (int Actor, Interaction Hit) hit)) Struck(hit.Actor, hit.Hit, now);
            Dress();
            Cease(now);
            Clear(now);
            _packages.Update(seconds);
            Empower();
            foreach ((int actor, float perSecond) in _packages.ApplyById(ModifierEffect.FlamerDamagePrSec, 0f))
                Damage(actor, perSecond * seconds, KilledBy.FlameThrower, now);
            foreach ((int actor, float perSecond) in _packages.ApplyById(ModifierEffect.RayHealEnemyDamagePrSec, 0f))
                Damage(actor, perSecond * seconds, KilledBy.RayHealGun, now);
            if (_packages.Apply(ModifierEffect.EnvironmentDamagePrSec, 0f) is > 0f and float burning) Damage(me.Actor, burning * seconds, KilledBy.Fire, now);
            if (_packages.Apply(ModifierEffect.EnvironmentHealingPrSec, 0f) is > 0f and float healing && !_dead && self.Health < self.FullHealth)
            {
                self.Health = MathF.Min(self.FullHealth, self.Health + healing * seconds);
                Change(new() { ["health"] = self.Health });
                show(view => view.Vitals());
            }
        }
    }

    void Dress()
    {
        long now = Environment.TickCount64;
        if (!_wears.New || now - _dressedAt < DressEveryMs) return;
        (_wears.New, _dressedAt) = (false, now);
        AvatarSkins.Wear(session, me, _wears.Guise);
    }

    void Pose(FeedPose pose)
    {
        if (self.Take(pose) is not TransformPackage package) return;
        _posedAt = Environment.TickCount64;
        if (package != TransformPackage.Stop || !_stopped) Move(pose, package);
        _stopped = package == TransformPackage.Stop;
        if (_dead) return;

        var changes = new Dictionary<object, object?>();
        if (pose.Animation != _animation) changes["animation"] = Animated(_animation = pose.Animation);
        if (MathF.Abs(pose.Pitch - _pitch) > HeadStep)
        {
            _pitch = pose.Pitch;
            changes["headRotationPitch"] = pose.HeadPitch;
        }
        if (changes.Count > 0) Change(changes);
    }

    void Move(FeedPose pose, TransformPackage package) => Move(Vehicle ?? me.ActiveSpawnRole, pose, package);

    void Move(int id, FeedPose pose, TransformPackage package)
    {
        float[] turn = pose.Rotation;
        ask(OperationCode.UpdateWorldObject,
        [
            (ParameterKey.WorldObjectID, id),
            (ParameterKey.Timestamp, me.Peer.ServerTime),
            (ParameterKey.PosX, pose.Feet.X),
            (ParameterKey.PosY, pose.Feet.Y),
            (ParameterKey.PosZ, pose.Feet.Z),
            (ParameterKey.RotX, turn[0]),
            (ParameterKey.RotY, turn[1]),
            (ParameterKey.RotZ, turn[2]),
            (ParameterKey.RotW, turn[3]),
            (ParameterKey.ByteRotation, QuaternionCompression.ToBytes(turn[0], turn[1], turn[2], turn[3])),
            (ParameterKey.TransformPackageType, (byte)package),
        ]);
    }

    Dictionary<object, object?> Animated(string state) => new() { ["state"] = state, ["timeStamp"] = me.Peer.ServerTime };

    void Change(Dictionary<object, object?> runtime) =>
        ask(OperationCode.UpdateWorldObjectRunTimeData, [(ParameterKey.WorldObjectID, me.ActiveSpawnRole), (ParameterKey.WorldObjectRunTimeData, runtime)]);

    void Chat(byte kind, string text) =>
        ask(OperationCode.PostChatMsg,
        [
            (ParameterKey.GameMsgType, kind switch { 0 => NearbyMessage, 2 => TeamMessage, _ => SendChatMsg.ChatMessage }),
            (ParameterKey.GameMsgData, new Dictionary<object, object?> { [SendChatMsg.Sender] = me.Actor, [SendChatMsg.Text] = text }),
        ]);

    void Hurt(float health, byte why, int by)
    {
        if (_dead) return;
        long now = Environment.TickCount64;
        self.Health = Math.Clamp(health, 0f, self.FullHealth);
        if (self.Health > 0f) Change(new() { ["health"] = self.Health });
        else if (by == 0 && _attacker is var (actor, with, at) && now - at <= BlameMs) Die(actor, with);
        else Die(by == 0 ? me.Actor : by, why == 0 ? KilledBy.Impact : self.Pose is { } pose && pose.Feet.Y < session.Floor ? KilledBy.FallOffWorld : KilledBy.Environmental);
    }

    void Struck(int actor, Interaction hit, long now)
    {
        if (_dead) return;
        if (hit.Impulse != Vector3.Zero) show(view => view.Shove(hit.Impulse * ImpulseToVelocity));
        switch (hit.Type)
        {
            case InteractionType.FlamethrowerHit:
                _packages.Add(ModifierPackageType.FlamerBurn, actor);
                break;

            case InteractionType.HealRayHit:
                _packages.Add(session.Teams.Active.Count > 1 && session.Players.Any(player => player.Actor == actor && player.Team == me.Team)
                    ? ModifierPackageType.RayHeal : ModifierPackageType.RayHealEnemy, actor);
                break;

            case InteractionType.MouseGunHit:
                _packages.Add(ModifierPackageType.Shrunken, actor);
                break;

            case InteractionType.GrowthGunHit:
                _packages.Add(ModifierPackageType.Enlarged, actor);
                break;

            case InteractionType.SentryTowerFire:
                _packages.Add(ModifierPackageType.Fire);
                break;

            case InteractionType.IceGunHit or InteractionType.SentryTowerIce:
                _packages.Add(ModifierPackageType.Frozen, actor);
                break;

            default:
                Damage(actor, hit.Damage, hit.KilledBy, now);
                break;
        }
    }

    void Damage(int actor, float amount, KilledBy with, long now)
    {
        if (_dead || !(amount > 0f) || _packages.Has(ModifierEffect.Invulnerable)) return;
        amount *= _packages.Apply(ModifierEffect.DamageMultiplier, 1f);
        self.Health = MathF.Max(0f, self.Health - amount);
        if (actor != me.Actor) _attacker = (actor, with, now);
        if (self.Health > 0f) Change(new() { ["health"] = self.Health });
        else Die(actor, with);
        show(view => view.Vitals());
    }

    void Die(int killer, KilledBy with)
    {
        _dead = true;
        Alight();
        Disarm();
        _animation = FeedPose.Dead;
        Change(new() { ["health"] = 0f, ["avatarModeTypes"] = DeadMode, ["animation"] = Animated(FeedPose.Dead) });
        byte reason = KillReasons.ToClient(with, me.Build);
        ask(OperationCode.PostGameMsg,
        [
            (ParameterKey.GameMsgType, AvatarKilled),
            (ParameterKey.GameMsgData, new Dictionary<object, object?> { [(byte)0] = me.Actor, [(byte)1] = killer, [(byte)2] = reason }),
        ]);
        ask(OperationCode.Notification,
        [
            (ParameterKey.NotificationType, KillNotification),
            (ParameterKey.NotificationData, new Dictionary<object, object?> { [(byte)7] = me.Actor, [(byte)6] = killer, [(byte)8] = reason }),
        ]);
    }

    public void Side(int? wanted = null)
    {
        List<Team> active = session.Teams.Active;
        if (active.Count <= 1) return;
        int Members(Team team) => session.Players.Count(player => player != me && player.InWorld && player.Team == team);
        Team side = wanted is int asked && active.Contains((Team)asked) ? (Team)asked : active.MinBy(Members);
        if (side == me.Team) return;
        self.Checkpoint = null;
        if (me.ClassAvatars.ContainsValue(me.ActiveSpawnRole)) ask(OperationCode.SetActiveSpawnRole, [(ParameterKey.Id, me.AvatarId)]);
        ask(OperationCode.SetTeam, [(ParameterKey.TeamID, (int)side)]);
    }

    void Respawn()
    {
        _dead = false;
        _attacker = null;
        _packages.Clear();
        _packages.Add(ModifierPackageType.SpawnProtection);
        self.Health = self.FullHealth;
        Change(new() { ["health"] = self.Health, ["avatarModeTypes"] = Avatar.Playing, ["animation"] = Animated(_animation = FeedPose.Idle) });
        show(view =>
        {
            view.Place(FeedPlace.Respawn);
            view.Vitals();
        });
    }
}
