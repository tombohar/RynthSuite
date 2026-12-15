using System;
using System.Collections.Generic;
using RynthCore.Plugin.RynthAi.LegacyUi;
using RynthCore.PluginSdk;

namespace RynthCore.Plugin.RynthAi;

/// <summary>A weapon a Monsters rule names by object id, with the name saved for it.</summary>
internal readonly record struct NamedWeapon(int Id, string? Name, string? Element, int? NameId)
{
    /// <summary>The rule's own weapon (WeaponId).</summary>
    public static NamedWeapon Of(MonsterRule rule) => new(rule.WeaponId, rule.WeaponName, rule.WeaponElement, rule.WeaponNameId);

    /// <summary>The weapon picked in the Damage tab (WeaponPick).</summary>
    public static NamedWeapon PickOf(MonsterRule rule) =>
        new(rule.WeaponPick ?? 0, rule.WeaponPickName, rule.WeaponPickElement, rule.WeaponPickNameId);

    /// <summary>The saved name belongs to the weapon (one changed since has none yet).</summary>
    public bool Saved => Id != 0 && NameId == Id && !string.IsNullOrEmpty(Name);
}

/// <summary>
/// A Monsters rule names its weapons by object id (WeaponId, WeaponPick). Each weapon's name and
/// element are saved beside it, so that when that item is gone (a new server copy of it, a replaced
/// weapon) a carried one of the same name and element stands in.
/// </summary>
internal static class RuleWeaponNames
{

    /// <summary>The player has the item (an engine that can't say counts a known item as theirs).</summary>
    public static bool Carried(WorldObjectCache cache, int id) => cache[id] != null && cache.PlayerHas(id) != false;

    /// <summary>The item goes by <paramref name="saved"/>: its full name (with the material), or its plain one.</summary>
    public static bool IsNamed(RynthCoreHost host, WorldObject wo, string saved) =>
        saved.Equals(wo.Name, StringComparison.OrdinalIgnoreCase)
        || saved.Equals(WeaponNames.For(host, null, wo.Id, wo.Name), StringComparison.OrdinalIgnoreCase);

    /// <summary><paramref name="wo"/> goes by the name of a rule weapon or pick that isn't carried: it
    /// may be used for it.</summary>
    public static bool MayStandFor(RynthCoreHost host, WorldObjectCache cache, MonsterRule rule, WorldObject wo) =>
        MayStandFor(host, cache, NamedWeapon.Of(rule), wo) || MayStandFor(host, cache, NamedWeapon.PickOf(rule), wo);

    public static bool MayStandFor(RynthCoreHost host, WorldObjectCache cache, NamedWeapon weapon, WorldObject wo) =>
        weapon.Saved && !Carried(cache, weapon.Id) && IsNamed(host, wo, weapon.Name!);
}

public partial class CombatManager
{
    private const double StandInMs = 2000;

    // Looking through the packs for a stand-in, at most every StandInMs per missing weapon.
    private readonly Dictionary<(int Id, string Name, string Element, bool Listed), (int Found, DateTime At)> _standIns = new();
    private readonly HashSet<(int, int)> _standInLogged = new();

    /// <summary>The item a rule's weapon (WeaponId) stands for now: itself while it is carried, else a
    /// carried weapon of the saved name and element (from the Items list first), else itself.
    /// <paramref name="note"/> says when another item stands in.</summary>
    internal int RuleWeaponId(MonsterRule rule, out string note) => StandInFor(NamedWeapon.Of(rule), listedOnly: false, out note);

    /// <summary><see cref="RuleWeaponId"/> for the weapon picked on the rule: only the Items list stands in.</summary>
    internal int PickWeaponId(MonsterRule rule, out string note) => StandInFor(NamedWeapon.PickOf(rule), listedOnly: true, out note);

    /// <summary>The weapon /ra equipfor wields: the first of the named ones, in the order combat takes
    /// them (ComputePlan), that combat could use now: the monster's pick, its rule's weapon, the
    /// default pick, the Default row's weapon. A pick must be in the Items list. 0 = none;
    /// <paramref name="on"/> is the rule that named it (null: a pick kept in the damage store),
    /// <paramref name="passed"/> collects those passed over and why. Nothing is logged here.</summary>
    internal int NamedWeaponNow(MonsterRule? own, string name, uint wcid, out MonsterRule? on, List<SkippedWeapon> passed)
    {
        int found = 0;
        MonsterRule? gave = null;

        void Try(int id, MonsterRule? rule, bool pick, string from)
        {
            if (found != 0 || id == 0) return;
            if (rule != null) id = pick ? PickWeaponId(rule, out _) : RuleWeaponId(rule, out _);
            var listed = _settings.ItemRules.Find(r => r.Id == id);
            var trace = new WeaponTrace();
            if (pick && listed == null) trace.Skip(id, WeaponName(id), from, "not in the Items list");
            else if (CandidateFor(id, listed?.Element, InHandWeaponId(), admitCasters: false, from, out _, trace) != null)
            {
                found = id;
                gave = rule;
                return;
            }
            passed.Add(trace.Skipped.Count > 0 ? trace.Skipped[0]
                : new SkippedWeapon(id, WeaponName(id), from, "a shield or ammunition, not a weapon"));
        }

        var def = DefaultMonsterRule();
        uint picked = MonsterWeaponPick(wcid, name, out MonsterRule? pickedOn);
        Try(unchecked((int)picked), pickedOn, true, "the monster's pick");
        if (own != null) Try(own.WeaponId, own, false, $"the weapon on rule '{MonsterRuleLabels.Label(own)}'");
        uint pickedDefault = DefaultWeaponPick(out MonsterRule? defaultOn);
        Try(unchecked((int)pickedDefault), defaultOn, true, "the default pick");
        if (def != null) Try(def.WeaponId, def, false, "the DEFAULT row's weapon");
        on = gave;
        return found;
    }

    /// <summary>The item /ra equipfor wields in the off hand: the one combat's off-hand levels name
    /// for the monster (0 = a mode, or nothing). Those passed over are collected, not logged.</summary>
    internal int NamedOffhandNow(MonsterRule? rule, string name, uint wcid, List<SkippedWeapon> passed)
    {
        var skipped = new List<PassedOffhand>();
        var level = OffhandLevels(name, wcid, hasMonster: true, rule, skipped);
        foreach (var p in skipped) passed.Add(new SkippedWeapon(p.Id, WeaponName(p.Id), p.Source, p.Why));
        return level.Mode == OffhandMode.None ? 0 : level.ExplicitId;
    }

    private int StandInFor(NamedWeapon weapon, bool listedOnly, out string note)
    {
        note = "";
        int id = weapon.Id;
        if (!weapon.Saved || id == InHandWeaponId() || RuleWeaponNames.Carried(_worldFilter, id)) return id;
        // Mid-swap a weapon is briefly in neither hand nor the pack walk (as in CandidateFor).
        if (_worldFilter[id] != null && (RynthClock.Now - _lastEquipTime).TotalMilliseconds < NotCarriedGraceMs) return id;

        var key = (id, weapon.Name!, weapon.Element ?? "", listedOnly);
        DateTime now = RynthClock.Now;
        if (!_standIns.TryGetValue(key, out var hit) || (now - hit.At).TotalMilliseconds >= StandInMs || (now < hit.At)
            || (hit.Found != 0 && !RuleWeaponNames.Carried(_worldFilter, hit.Found)))
        {
            hit = (FindStandIn(key.Item2, key.Item3, key.Item4), now);
            if (_standIns.Count >= 64) _standIns.Clear();
            _standIns[key] = hit;
        }
        if (hit.Found == 0) return id;
        note = $"the saved item (0x{(uint)id:X8}) isn't carried, so the {weapon.Name} carried (0x{(uint)hit.Found:X8}) is used";
        return hit.Found;
    }

    private int FindStandIn(string name, string element, bool listedOnly)
    {
        bool Fits(WorldObject wo) =>
            RuleWeaponNames.Carried(_worldFilter, wo.Id) && RuleWeaponNames.IsNamed(_host, wo, name)
            && (element.Length == 0 || ListedElementOf(wo.Id).Equals(element, StringComparison.OrdinalIgnoreCase));

        foreach (var item in _settings.ItemRules)
            if (item.Id != 0 && !WeaponList.IsShieldRule(item) && _worldFilter[item.Id] is { } listed && Fits(listed))
                return item.Id;
        if (listedOnly) return 0;
        foreach (var wo in _worldFilter.GetInventory())
            if (wo.ObjectClass is AcObjectClass.MeleeWeapon or AcObjectClass.MissileWeapon or AcObjectClass.WandStaffOrb && Fits(wo))
                return wo.Id;
        return 0;
    }

    /// <summary>The item is standing in for a rule's missing weapon.</summary>
    private bool IsStandIn(int id)
    {
        foreach (var kv in _standIns)
            if (kv.Value.Found == id) return true;
        return false;
    }

    /// <summary>Saves the name and element beside every rule's weapon and pick that is carried now
    /// (files from before they were kept, and a weapon changed since). True when anything changed.</summary>
    internal bool FillRuleWeaponNames(IReadOnlyList<MonsterRule> rules)
    {
        bool changed = false;
        var weapon = MonsterRuleFields.Of("WeaponId");
        for (int i = 0; i < rules.Count; i++)
        {
            MonsterRule rule = rules[i];
            if (MonsterRuleFields.IsSet(rule, weapon) && NameNow(NamedWeapon.Of(rule)) is { } own)
            {
                (rule.WeaponName, rule.WeaponElement, rule.WeaponNameId) = (own.Name, own.Element, own.NameId);
                changed = true;
            }
            if (NameNow(NamedWeapon.PickOf(rule)) is { } pick)
            {
                (rule.WeaponPickName, rule.WeaponPickElement, rule.WeaponPickNameId) = (pick.Name, pick.Element, pick.NameId);
                changed = true;
            }
        }
        return changed;
    }

    /// <summary>What should be saved for a carried weapon; null = it isn't carried or nothing differs.</summary>
    private NamedWeapon? NameNow(NamedWeapon saved)
    {
        int id = saved.Id;
        if (id == 0 || !RuleWeaponNames.Carried(_worldFilter, id)) return null;
        string name = WeaponNames.For(_host, null, id, _worldFilter[id]!.Name);
        if (name.Length == 0) return null;
        bool same = saved.NameId == id;
        string element = ListedElementOf(id);
        if (element.Length == 0 && same) element = saved.Element ?? "";
        if (same && name == saved.Name && element == (saved.Element ?? "")) return null;
        return new NamedWeapon(id, name, element.Length == 0 ? null : element, id);
    }
}
