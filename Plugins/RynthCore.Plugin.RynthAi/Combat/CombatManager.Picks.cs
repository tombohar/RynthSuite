using RynthCore.Plugin.RynthAi.LegacyUi;

namespace RynthCore.Plugin.RynthAi;

// What the Damage tab picked, as combat reads it. A list that takes picks (MonsterPicks) answers from
// the rules, by the monster's exact name; the damage store only for a pick that couldn't be moved
// there. Before that, the store answers. "holder" is the rule a pick came from, null for a stored one.
public partial class CombatManager
{
    private bool RulesTakePicks => MonsterPicks.TakesPicks(_settings.MonsterRules);

    private MonsterRule? PickHolder(string? name, string field) =>
        RulesTakePicks ? MonsterPicks.Holder(_settings.MonsterRules, name ?? "", field) : null;

    /// <summary>The weapon picked for this monster (0 = none).</summary>
    internal uint MonsterWeaponPick(uint wcid, string? name, out MonsterRule? holder)
    {
        holder = PickHolder(name, MonsterPicks.WeaponField);
        if (holder != null) return unchecked((uint)holder.WeaponPick!.Value);
        if (wcid == 0 || _damageStore == null) return 0;
        return RulesTakePicks ? _damageStore.UnmovedPicks(wcid).Weapon : _damageStore.GetManualWeapon(wcid, name);
    }

    /// <summary>The default weapon picked in the Damage tab (0 = none).</summary>
    internal uint DefaultWeaponPick(out MonsterRule? holder)
    {
        holder = null;
        if (!RulesTakePicks) return _damageStore?.GetDefaultWeapon() ?? 0;
        if (DefaultMonsterRule() is not { WeaponPick: not (null or 0) } def) return 0;
        holder = def;
        return unchecked((uint)def.WeaponPick!.Value);
    }

    private MonsterRule? DefaultPickHolder()
    {
        DefaultWeaponPick(out MonsterRule? holder);
        return holder;
    }

    /// <summary>The off-hand item picked for this monster (0 = none).</summary>
    internal uint MonsterOffhandPick(uint wcid, string? name, out MonsterRule? holder)
    {
        holder = PickHolder(name, MonsterPicks.OffhandField);
        if (holder != null) return unchecked((uint)holder.OffhandPick!.Value);
        if (wcid == 0 || _damageStore == null) return 0;
        return RulesTakePicks ? _damageStore.UnmovedPicks(wcid).Offhand : _damageStore.GetManualOffhand(wcid, name);
    }

    /// <summary>The pet picked for this monster ("" = Auto).</summary>
    internal string MonsterPetPick(uint wcid, string? name, out MonsterRule? holder)
    {
        holder = PickHolder(name, MonsterPicks.PetField);
        if (holder != null) return holder.PetPick!;
        if (wcid == 0 || _damageStore == null) return "";
        return RulesTakePicks ? _damageStore.UnmovedPicks(wcid).Pet : _damageStore.GetManualPet(wcid, name);
    }
}
