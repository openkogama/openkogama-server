using OpenKogama.Handlers.Operations;
using OpenKogama.Kogama;
using OpenKogama.Physics;
using OpenKogama.World;

namespace OpenKogama.Feed;

sealed partial class FeedControls
{
    static readonly Dictionary<AvatarItemType, ModifierPackageType> Potions = new()
    {
        [AvatarItemType.NinjaRun] = ModifierPackageType.NinjaRun,
        [AvatarItemType.Mutant] = ModifierPackageType.Mutant,
        [(AvatarItemType)63] = ModifierPackageType.Shrunken,
        [(AvatarItemType)64] = ModifierPackageType.Enlarged,
    };

    static readonly Dictionary<ModifierEffect, float> Usual = new() { [ModifierEffect.Speed] = 1f, [ModifierEffect.JumpPower] = 1f, [ModifierEffect.Scale] = 1f };

    void Drink(WorldObject pickup)
    {
        if (Pickup.ItemOf(pickup) is not AvatarItemType item || !Potions.TryGetValue(item, out ModifierPackageType package)) return;
        if (package is ModifierPackageType.NinjaRun or ModifierPackageType.Mutant) _packages.Remove(ModifierPackageType.NinjaRun);
        if (package == ModifierPackageType.NinjaRun) _packages.Remove(ModifierPackageType.Mutant);
        _packages.Add(package);
    }

    void Empower()
    {
        if (!_packages.Changed) return;
        _packages.Changed = false;
        var modifiers = new Dictionary<object, object?>();
        foreach ((string key, byte renewals) in _packages.RuntimeKeys) modifiers[key] = renewals;
        Change(new() { ["modifiers"] = modifiers });
        if (_packages.Has(ModifierEffect.DisableWeapons)) Disarm();
        float Power(ModifierEffect effect) => _packages.Apply(effect, Usual[effect]);
        show(view => view.Powers(Power(ModifierEffect.Speed), Power(ModifierEffect.JumpPower), Power(ModifierEffect.Scale),
            _packages.Has(ModifierEffect.DisableWeapons), _packages.Has(ModifierEffect.DisableVehicles), _packages.Has(ModifierEffect.Invulnerable),
            _packages.Has(ModifierPackageType.Frozen)));
    }
}
