using System.Numerics;
using OpenKogama.Api;
using OpenKogama.Game;
using OpenKogama.Handlers.Operations;
using OpenKogama.World;
using OpenKogama.Kogama;
using OpenKogama.Physics;

namespace OpenKogama.Plugins;

sealed class PluginNpc(Session session, Npc npc) : INpc
{
    public int Id => npc.Actor;
    public int ObjectId => npc.AvatarId;
    public string Name => npc.Name;
    public IWorld World => PluginHost.WorldOf(session);
    public Api.Team? Team => npc.Team is Game.Team team ? (Api.Team)(int)team : null;

    public AvatarSkin Skin => new(
        [.. (npc.Parts ?? []).Select(part => new AvatarSkinPart(part.Bone, part.Scale, part.Cubes))],
        [.. (npc.Accessories ?? []).Select(worn => new AvatarSkinAccessory(worn.Item, worn.Slot, worn.Offset, worn.Scale))]);
    public Vector3 Position => new(npc.Position[0], npc.Position[1], npc.Position[2]);
    public Vector3 EyePosition => Position + Vector3.UnitY * npc.EyeHeight;
    public float Yaw => npc.Yaw;
    public string Animation => npc.Animation;
    public bool Walking => npc.Target is not null;
    public bool Grounded => npc.Grounded;
    public bool Swimming => npc.Water.Swimming;
    public float Health => npc.Health;
    public bool Alive => npc.Alive;
    public bool Exists => session.Npcs.Contains(npc);

    public float Oxygen
    {
        get => npc.Water.Oxygen;
        set => npc.Water.Oxygen = value;
    }

    public float MaxOxygen
    {
        get => npc.Water.MaxOxygen;
        set => npc.Water.MaxOxygen = value;
    }

    public NpcDamage? LastDamage => npc.LastDamage is { } taken
        ? new NpcDamage(taken.Amount, (KillReason)taken.KilledBy, PlayerOf(taken.Actor), NpcOf(taken.Actor), taken.Impulse)
        : null;

    public IReadOnlyList<AvatarModifier> Modifiers =>
        [.. npc.Packages.Active.Select(type => (AvatarModifier)type).Where(modifier => Enum.IsDefined(modifier))];

    public float Speed
    {
        get => npc.Speed;
        set => npc.Speed = Math.Max(0f, value);
    }

    public float Size => npc.Size;
    public int Level => npc.Level;

    public bool OnFire
    {
        get => npc.OnFire;
        set => npc.OnFire = value;
    }

    public string? Holding
    {
        get => npc.HeldItem is int item ? ((AvatarItemType)item).ToString() : null;
        set
        {
            npc.HeldItem = value is null ? null
                : Enum.TryParse(value, ignoreCase: true, out AvatarItemType item) ? (int)item
                : throw new ArgumentException($"unknown item {value}, use one of {string.Join(", ", Enum.GetNames<AvatarItemType>())}");
            npc.HeldItemData = null;
            npc.HeldItemChanged = true;
        }
    }

    public void Shoot(Vector3 direction) => Shoot(direction, 0f);

    public void Shoot(Vector3 direction, float holdSeconds) =>
        npc.Shots.Enqueue((Vector3.Normalize(direction), (int)(Math.Max(0f, holdSeconds) * 1000f)));

    public void Aim(Vector3 direction) => npc.Aims.Enqueue(Vector3.Normalize(direction));

    public bool Fire(Vector3 direction) => session.FireNpc(npc, direction);

    public void TurnTo(Vector3 direction, float seconds = 0.6f) => session.TurnNpc(npc, direction, seconds);

    public bool CanFire
    {
        get
        {
            if (!npc.Alive) return false;
            if (npc.HeldItem == (int)AvatarItemType.HealRay) return npc.Arms.AmmoOf(AvatarItemType.HealRay) != 0;
            lock (npc.Arms.Sync)
                return Weapons.Of(npc.HeldItem) is WeaponSpec weapon && session.NpcClock() >= npc.Arms.ReadyAt && npc.Arms.AmmoOf(weapon.Item) != 0;
        }
    }

    public int Ammo
    {
        get
        {
            lock (npc.Arms.Sync)
                return npc.HeldItem is int item && (Weapons.Of(item) is not null || item == (int)AvatarItemType.HealRay) ? npc.Arms.AmmoOf((AvatarItemType)item) : 0;
        }
    }

    public bool CollectsItems
    {
        get => npc.Arms.CollectsItems;
        set => npc.Arms.CollectsItems = value;
    }

    public bool EndlessAmmo
    {
        get => npc.Arms.EndlessAmmo;
        set => npc.Arms.EndlessAmmo = value;
    }

    public int GameCoins => npc.Arms.GameCoins;

    public bool Hold(IWorldObject weapon)
    {
        if (Pickup.Weapon(session, weapon.Id) is not { } pickup || Pickup.ItemOf(pickup) is not AvatarItemType item) return false;

        npc.HeldItem = (int)item;
        npc.HeldItemData = pickup.Data.Find(pair => pair.Key == "itemData").Value is List<(string Key, PackedType Type, object Value)> data
            ? (Dictionary<object, object?>)PackedData.ToPhoton(data)
            : null;
        npc.HeldItemChanged = true;
        return true;
    }

    public bool BecomeColossus(IWorldObject trigger) =>
        session.World.Find(trigger.Id) is { Type: WorldObjectType.GodzillaTrigger } target && session.MakeColossus(npc, target);

    public bool BecomeColossus(ColossusSize size) => session.MakeColossus(npc, Colossus.PackageOf((int)size));

    public float MaxHealth
    {
        get => npc.MaxHealth;
        set
        {
            float max = Math.Max(1f, value);
            npc.Health = npc.Health * max / npc.MaxHealth;
            npc.MaxHealth = max;
            npc.HealthChanged = npc.MaxHealthChanged = true;
        }
    }

    public float DamageScale
    {
        get => npc.DamageScale;
        set => npc.DamageScale = float.IsFinite(value) ? Math.Max(0f, value) : 1f;
    }

    public Overhead Overhead
    {
        get => npc.Overhead;
        set
        {
            Overhead shown = value & Overhead.All;
            if (npc.Overhead == shown) return;
            npc.Overhead = shown;
            Overheads.Changed(session);
        }
    }

    public IWorldObject? Vehicle => npc.Vehicle is int id ? World.Find(id) : null;

    public bool Holstered
    {
        get => npc.Holstered;
        set
        {
            if (npc.Holstered == value) return;
            npc.Holstered = value;
            npc.HeldItemChanged = true;
        }
    }

    public IWorldObject? EnterVehicle(IWorldObject vehicle) =>
        session.World.Find(vehicle.Id) is { } target && session.Board(npc, target) is int id ? World.Find(id) : null;

    public bool ExitVehicle(Vector3 position, float? yaw = null) => session.Alight(npc, position, yaw);

    public void WalkTo(Vector3 target)
    {
        npc.Puppet = false;
        npc.Target = [target.X, target.Y, target.Z];
    }

    public void Stop()
    {
        npc.Puppet = false;
        npc.Target = null;
    }

    public void Jump(float holdSeconds = 0.5f)
    {
        npc.Puppet = false;
        npc.JumpUntil = session.NpcClock() + (long)(Math.Max(0f, holdSeconds) * 1000f);
    }

    public void Teleport(Vector3 position, float? yaw = null)
    {
        npc.Puppet = false;
        npc.Target = null;
        npc.Position = [position.X, position.Y, position.Z];
        if (yaw is float facing) npc.Yaw = facing;
        npc.Teleported = true;
    }

    public void Move(Vector3 position, float yaw)
    {
        npc.Target = null;
        npc.Position = [position.X, position.Y, position.Z];
        npc.Yaw = yaw;
        npc.Puppet = true;
    }

    public void Face(float yaw) => npc.Yaw = yaw;

    public void PlayAnimation(string? state) => npc.AnimationOverride = state;

    public void Damage(float amount, IPlayer? by = null) => Damage(amount, by, Vector3.Zero);

    public void Damage(float amount, IPlayer? by, Vector3 impulse) => npc.Damages.Enqueue((amount, by?.Actor ?? npc.Actor, impulse, null));

    public void Damage(float amount, INpc by) => Damage(amount, by, Vector3.Zero);

    public void Damage(float amount, INpc by, Vector3 impulse) => npc.Damages.Enqueue((amount, by.Id, impulse, null));

    public void Damage(NpcDamage damage)
    {
        if (!Enum.IsDefined(damage.Reason)) throw new ArgumentException($"unknown kill reason {damage.Reason}, use one of {string.Join(", ", Enum.GetNames<KillReason>())}");
        npc.Damages.Enqueue((damage.Amount, damage.By?.Actor ?? damage.ByNpc?.Id ?? npc.Actor, damage.Impulse, (KilledBy)damage.Reason));
    }

    public void Heal(float amount) => npc.Heals.Enqueue(amount);

    public void AddModifier(AvatarModifier modifier, IPlayer? by = null) => npc.ModifierChanges.Enqueue((Package(modifier), by?.Actor ?? npc.Actor, true));

    public void RemoveModifier(AvatarModifier modifier) => npc.ModifierChanges.Enqueue((Package(modifier), npc.Actor, false));

    static ModifierPackageType Package(AvatarModifier modifier) =>
        Enum.IsDefined(modifier) ? (ModifierPackageType)modifier : throw new ArgumentException($"unknown modifier {modifier}, use one of {string.Join(", ", Enum.GetNames<AvatarModifier>())}");

    IPlayer? PlayerOf(int actor) => session.Players.FirstOrDefault(player => player.Actor == actor) is { } player ? PluginHost.PlayerOf(session, player) : null;

    INpc? NpcOf(int actor) => actor != npc.Actor && session.NpcByActor(actor) is { } other ? new PluginNpc(session, other) : null;

    public bool SetTeam(Api.Team? team) => session.Teams.Set(npc, team is Api.Team joined ? (Game.Team)(int)joined : null);

    public void Say(string text) => ServerChat.Say(session, npc, text);

    public void Respawn(Vector3 position) => npc.Respawns.Enqueue(position);

    public void Remove() => session.RemoveNpc(npc);
}
