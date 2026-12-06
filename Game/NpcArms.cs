using System.Numerics;
using OpenKogama.Kogama;

namespace OpenKogama.Game;

public sealed class NpcArms
{
    internal object Sync { get; } = new();

    public bool CollectsItems { get; set; }
    public bool EndlessAmmo { get; set; }
    public int GameCoins { get; internal set; }

    internal Dictionary<AvatarItemType, int> Ammo { get; } = [];
    internal long ReadyAt { get; set; }
    internal long BeamUntil { get; set; }
    internal long BeamStarted { get; set; } = -1;
    internal long BeamTickAt { get; set; }
    internal Vector3 BeamDirection { get; set; }
    internal float HealAmmo { get; set; } = Weapons.HealAmmoSeconds;
    internal long CoinsAt { get; set; } = -1;
    internal Dictionary<int, long> CoinsTaken { get; } = [];

    internal void Refill(AvatarItemType item)
    {
        if (item == AvatarItemType.HealRay) HealAmmo = Weapons.HealAmmoSeconds;
        else if (Weapons.Of((int)item) is WeaponSpec weapon) Ammo[item] = weapon.MaxAmmo;
    }

    internal int AmmoOf(AvatarItemType item) =>
        EndlessAmmo ? -1
        : item == AvatarItemType.HealRay ? (int)MathF.Ceiling(HealAmmo)
        : Ammo.TryGetValue(item, out int left) ? left
        : Weapons.Of((int)item)?.MaxAmmo ?? -1;
}
