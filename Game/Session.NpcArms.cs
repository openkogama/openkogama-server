using System.Numerics;
using OpenKogama.Feed;
using OpenKogama.Handlers.Operations;
using OpenKogama.Kogama;
using OpenKogama.Photon;
using OpenKogama.Physics;
using OpenKogama.World;

namespace OpenKogama.Game;

public sealed partial class Session
{
    const float PickupReach = 1f;
    const float PickupHeight = 2f;
    const int CoinPickupValue = 25;
    const int CoinIntervalMs = 2000;
    const int CoinTakenMs = 1300;
    const string CoinAmountKey = "gameCoinAmount";
    const WorldObjectType GameCoin = (WorldObjectType)148;
    const WorldObjectType GameCoinChest = (WorldObjectType)149;
    const int BeamHoldMs = 150;
    const int BeamTickMs = (int)(Weapons.HealTickSeconds * 1000f);
    const int CollectablesRefreshMs = 1000;

    readonly List<Projectile> _projectiles = [];
    readonly Dictionary<int, long> _pickupsReadyAt = [];
    long _projectilesSteppedAt;
    List<(WorldObject Item, Vector3 Position)> _collectables = [];
    bool _coinsActive;
    long _collectablesBuilt = -1;

    public Func<long> NpcClock { get; set; } = () => Environment.TickCount64;

    public void MarkPickupTaken(int id, long readyAt)
    {
        lock (_pickupsReadyAt) _pickupsReadyAt[id] = readyAt;
    }

    public bool PickupReady(int id)
    {
        lock (_pickupsReadyAt) return !_pickupsReadyAt.TryGetValue(id, out long readyAt) || NpcClock() >= readyAt;
    }

    const int FireFacingMs = 600;

    public void TurnNpc(Npc npc, Vector3 direction, float seconds)
    {
        if (new Vector2(direction.X, direction.Z).LengthSquared() < 1e-9f) return;
        npc.FaceYaw = MathF.Atan2(direction.X, direction.Z) * 180f / MathF.PI;
        npc.FaceUntil = NpcClock() + (long)(Math.Max(0f, seconds) * 1000f);
    }

    public bool FireNpc(Npc npc, Vector3 direction)
    {
        if (!npc.Alive || direction.LengthSquared() < 1e-9f) return false;
        direction = Vector3.Normalize(direction);
        long now = NpcClock();
        NpcArms arms = npc.Arms;
        TurnNpc(npc, direction, FireFacingMs / 1000f);

        if (npc.HeldItem == (int)AvatarItemType.HealRay)
        {
            lock (arms.Sync)
            {
                if (!arms.EndlessAmmo && arms.HealAmmo <= 0f) return false;
                if (arms.BeamStarted < 0 || now > arms.BeamUntil)
                {
                    arms.BeamStarted = now;
                    arms.BeamTickAt = now + (long)(Weapons.HealChargeSeconds * 1000f);
                }
                arms.BeamUntil = now + BeamHoldMs;
                arms.BeamDirection = direction;
            }
            npc.Shots.Enqueue((direction, BeamHoldMs));
            return true;
        }

        if (Weapons.Of(npc.HeldItem) is not WeaponSpec weapon) return false;
        bool empty;
        lock (arms.Sync)
        {
            int ammo = arms.AmmoOf(weapon.Item);
            if (now < arms.ReadyAt || ammo == 0) return false;
            arms.ReadyAt = now + (long)(weapon.Interval * 1000f);
            if (ammo > 0) arms.Ammo[weapon.Item] = ammo - 1;
            empty = ammo == 1;
        }

        Vector3 eye = ToVector(npc.Position) + Vector3.UnitY * npc.EyeHeight;
        lock (_projectiles)
            foreach (Vector3 pellet in Weapons.Directions(weapon, direction))
                _projectiles.Add(new Projectile(weapon, npc.Actor, npc.Team, eye, pellet));
        npc.Shots.Enqueue((direction, 0));
        if (empty) Unequip(npc);
        return true;
    }

    static void Unequip(Npc npc)
    {
        npc.HeldItem = null;
        npc.HeldItemData = null;
        npc.HeldItemChanged = true;
    }

    public void ResetNpcCoins()
    {
        long now = NpcClock();
        foreach (Npc npc in Npcs)
            lock (npc.Arms.Sync)
            {
                npc.Arms.GameCoins = 0;
                npc.Arms.CoinsAt = now;
            }
    }

    void Arm(Npc npc, CollisionWorld collision, IReadOnlyList<BodyTarget> bodies, long now)
    {
        Beam(npc, collision, bodies, now);
        Collect(npc, now);
    }

    void StepProjectiles(CollisionWorld collision, IReadOnlyList<BodyTarget> bodies, long now)
    {
        float seconds = MathF.Min(Math.Max(now - _projectilesSteppedAt, 0L) / 1000f, MaxCatchUpSeconds);
        _projectilesSteppedAt = now;
        Projectile[] flying;
        lock (_projectiles)
        {
            if (_projectiles.Count == 0) return;
            flying = [.. _projectiles];
        }
        if (seconds <= 0f) return;

        var done = new HashSet<Projectile>();
        List<BodyTarget> foes = Foes.Bodies();
        IReadOnlyList<BodyTarget> aimed = foes.Count == 0 ? bodies : [.. bodies, .. foes];
        foreach (Projectile projectile in flying)
        {
            IReadOnlyList<BodyTarget> near = projectile.Landed is null ? bodies : aimed;
            if (Weapons.Step(projectile, seconds, collision, Seen(projectile.LateMs, near, now)) is not ProjectileHit hit) continue;
            done.Add(projectile);
            if (projectile.Weapon.BlastRadius > 0f) Explode(projectile, hit.Point, near, now);
            else if (hit.Body is BodyTarget body) Strike(projectile, body, now);
            projectile.Landed?.Invoke(hit);
        }
        lock (_projectiles) _projectiles.RemoveAll(done.Contains);
    }

    internal List<BodyTarget> Targets()
    {
        var bodies = new List<BodyTarget>();
        foreach (Player player in Players)
            if (Targetable(player) && player.LastPosition is float[] at)
                bodies.Add(new BodyTarget(player.Actor, ToVector(at) + SeatOf(player.PlayAvatar), player.Team, 1f));
        foreach (Npc npc in Npcs)
            if (npc.Alive) bodies.Add(new BodyTarget(npc.Actor, ToVector(npc.Position) + SeatOf(npc.AvatarId), npc.Team, npc.Size));
        return bodies;
    }

    internal Vector3 SeatOf(int avatarId) =>
        World.Find(avatarId) is { } avatar && VehicleOf(avatar.ParentId) is { } vehicle ? FeedDrive.Of(vehicle).Seat : default;

    internal HashSet<int>? Carrying(int avatarId) =>
        World.Find(avatarId) is { } avatar && VehicleOf(avatar.ParentId) is { } vehicle ? [.. World.Subtree(vehicle.Id).Select(obj => obj.Id)] : null;

    bool Targetable(Player player) =>
        player.InWorld && player.ActiveSpawnRole == player.PlayAvatar
        && World.Find(player.PlayAvatar) is { } avatar
        && ((avatar.Runtime.Find(pair => pair.Key == "avatarModeTypes").Value as int? ?? (int)NpcMode.Playing) & (int)NpcMode.Playing) != 0;

    bool SameSide(Team? shooter, Team? target) =>
        shooter is Team a && target is Team b && a == b && Teams.Active.Count > 1;

    void Strike(Projectile projectile, BodyTarget body, long now)
    {
        if (SameSide(projectile.Team, body.Team)) return;
        WeaponSpec weapon = projectile.Weapon;
        Deliver(body, projectile.Shooter, new Interaction(weapon.Hit, weapon.Damage, projectile.Direction * weapon.Impulse, weapon.KilledBy), now);
    }

    void Explode(Projectile rocket, Vector3 point, IReadOnlyList<BodyTarget> bodies, long now)
    {
        WeaponSpec weapon = rocket.Weapon;
        foreach (BodyTarget body in bodies)
        {
            if (body.Actor != rocket.Shooter && SameSide(rocket.Team, body.Team)) continue;
            float falloff = Weapons.Falloff(Weapons.Gap(point, body) / weapon.BlastRadius);
            float damage = falloff * weapon.Damage;
            if (!(damage > 0f)) continue;

            Vector3 away = Weapons.Middle(body) - point;
            away = away.LengthSquared() > 1e-6f ? Vector3.Normalize(away) : Vector3.UnitY;
            away.Y += 0.1f;
            Vector3 impulse = Vector3.Normalize(away) * weapon.Impulse * falloff;
            Deliver(body, rocket.Shooter, new Interaction(weapon.Hit, damage, impulse, weapon.KilledBy), now);
        }
    }

    void Deliver(BodyTarget body, int attacker, Interaction hit, long now)
    {
        if (body.Foe != 0)
        {
            if (PlayerOf(attacker) is not Player by || World.Find(body.Foe) is not { } foe) return;
            Foes.Struck(foe, by, hit);
            foreach (Player told in Players)
                if (told.InWorld && told.Feed is null) HitObject(told, foe.Id, attacker, hit);
            return;
        }
        if (NpcByActor(body.Actor) is Npc npc)
        {
            Hit(npc, attacker, hit, now);
            return;
        }
        if (PlayerOf(body.Actor) is not Player player) return;
        HitPlayer(player, attacker, hit.Type is InteractionType.HealRayHit or InteractionType.FlamethrowerHit or InteractionType.MouseGunHit or InteractionType.GrowthGunHit or InteractionType.IceGunHit ? hit : hit with { Type = InteractionType.ProximityDamageAndImpulse });
        if (hit.Damage > 0f && NpcByActor(attacker) is Npc shooter)
            Plugins.PluginHost.DamagedByNpc(this, player, shooter, hit.Damage);
    }

    public void HitPlayer(Player victim, int attackerActor, Interaction hit) =>
        HitObject(victim, VehicleOf(World.Find(victim.PlayAvatar)?.ParentId ?? -1)?.Id ?? victim.PlayAvatar, attackerActor, hit);

    static void HitObject(Player told, int target, int attackerActor, Interaction hit) =>
        told.Peer.Send(new EventData((byte)EventCode.WorldObjectRPCEvent)
        {
            Parameters =
            {
                [(byte)ParameterKey.ActorNr] = attackerActor,
                [(byte)ParameterKey.WorldObjectID] = target,
                [(byte)ParameterKey.WorldObjectRPCData] = new Dictionary<object, object?> { [(byte)0] = hit.ToBytes(told.Build) },
            },
        });

    void Beam(Npc npc, CollisionWorld collision, IReadOnlyList<BodyTarget> bodies, long now)
    {
        NpcArms arms = npc.Arms;
        Vector3 direction;
        lock (arms.Sync)
        {
            if (arms.BeamStarted < 0) return;
            if (!npc.Alive || npc.HeldItem != (int)AvatarItemType.HealRay || now > arms.BeamUntil)
            {
                arms.BeamStarted = -1;
                return;
            }
            if (now < arms.BeamTickAt) return;
            arms.BeamTickAt = now + BeamTickMs;
            if (!arms.EndlessAmmo)
            {
                arms.HealAmmo -= Weapons.HealTickSeconds;
                if (arms.HealAmmo <= 0f)
                {
                    arms.BeamStarted = -1;
                    Unequip(npc);
                    return;
                }
            }
            direction = arms.BeamDirection;
        }

        Vector3 eye = ToVector(npc.Position) + Vector3.UnitY * npc.EyeHeight;
        float reach = Weapons.HealRange;
        if (collision.Cast(eye, direction, new Vector3(0.01f), reach) is VoxelHit wall) reach = wall.Distance;
        BodyTarget? target = null;
        foreach (BodyTarget body in bodies)
        {
            if (body.Actor == npc.Actor) continue;
            if (Weapons.RayCapsule(eye, direction, reach, body.Feet, body.Scale) is float distance && distance < reach)
            {
                reach = distance;
                target = body;
            }
        }
        if (target is null) return;

        bool friend = npc.Team is Team team && target.Team == team;
        if (NpcByActor(target.Actor) is Npc other)
            GiveModifier(other, friend ? ModifierPackageType.RayHeal : ModifierPackageType.RayHealEnemy, npc.Actor, now);
        else if (PlayerOf(target.Actor) is Player player)
            HitPlayer(player, npc.Actor, new Interaction(InteractionType.HealRayHit, 0f, Vector3.Zero, KilledBy.RayHealGun));
    }

    void Collect(Npc npc, long now)
    {
        NpcArms arms = npc.Arms;
        if (!npc.Alive || !arms.CollectsItems) return;
        RefreshCollectables(now);
        lock (arms.Sync)
        {
            if (!_coinsActive) arms.CoinsAt = -1;
            else if (arms.CoinsAt < 0) arms.CoinsAt = now;
            else if (now - arms.CoinsAt > CoinIntervalMs)
            {
                arms.GameCoins += 1;
                arms.CoinsAt = now;
            }
        }
        Vector3 feet = ToVector(npc.Position);
        foreach ((WorldObject item, Vector3 position) in _collectables)
        {
            Vector3 offset = position - feet;
            if (offset.Y < -PickupHeight / 2f || offset.Y > PickupHeight || new Vector2(offset.X, offset.Z).Length() > PickupReach + Weapons.AvatarRadius * npc.Size) continue;
            if (item.Type == GameCoin) TakeCoin(npc, item, now);
            else TakePickup(npc, item, now);
        }
    }

    void RefreshCollectables(long now)
    {
        if (_collectablesBuilt >= 0 && now >= _collectablesBuilt && now - _collectablesBuilt < CollectablesRefreshMs) return;
        _collectablesBuilt = now;
        var collectables = new List<(WorldObject, Vector3)>();
        bool coins = false;
        foreach (WorldObject obj in World.ToSnapshot().Objects)
        {
            if (obj.Type is GameCoin or GameCoinChest || CoinCost(obj) > 0) coins = true;
            if (obj.Type is not (WorldObjectType.PickupItemSpawner or WorldObjectType.PickupCubeGun or GameCoin)) continue;
            Vector3 local = ToVector(obj.Position);
            collectables.Add((obj, Vector3.Transform(local, World.WorldMatrix(obj.ParentId))));
        }
        _collectables = collectables;
        _coinsActive = coins;
    }

    static int CoinCost(WorldObject obj) =>
        obj.Type == GameCoinChest ? 0 : obj.Data.Find(pair => pair.Key == CoinAmountKey).Value is int cost ? cost : 0;

    void TakeCoin(Npc npc, WorldObject coin, long now)
    {
        NpcArms arms = npc.Arms;
        lock (arms.Sync)
        {
            if (arms.CoinsTaken.TryGetValue(coin.Id, out long taken) && now - taken < CoinTakenMs) return;
            arms.CoinsTaken[coin.Id] = now;
            arms.GameCoins += CoinPickupValue;
        }
    }

    void TakePickup(Npc npc, WorldObject spawner, long now)
    {
        if (!PickupReady(spawner.Id) || Pickup.ItemOf(spawner) is not AvatarItemType item) return;
        bool weapon = Weapons.Of((int)item) is not null || item == AvatarItemType.HealRay;
        if (!weapon && item != AvatarItemType.Health) return;

        NpcArms arms = npc.Arms;
        int cost = CoinCost(spawner);
        lock (arms.Sync)
        {
            if (cost > 0)
            {
                if (arms.GameCoins < cost) return;
                arms.GameCoins -= cost;
            }
            if (weapon) arms.Refill(item);
        }

        if (weapon)
        {
            npc.HeldItem = (int)item;
            npc.HeldItemData = spawner.Data.Find(pair => pair.Key == "itemData").Value is List<(string Key, PackedType Type, object Value)> data
                ? (Dictionary<object, object?>)PackedData.ToPhoton(data)
                : null;
            npc.HeldItemChanged = true;
        }
        else
        {
            npc.Packages.Remove(ModifierPackageType.Poison);
            Heal(npc, npc.MaxHealth);
        }
        Pickup.Respawn(this, spawner.Id, npc.Actor);
        Plugins.PluginHost.NpcPickedUp(this, npc, spawner);
    }
}
