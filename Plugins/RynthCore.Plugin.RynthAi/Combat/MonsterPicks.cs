using System;
using System.Collections.Generic;
using RynthCore.Plugin.RynthAi.LegacyUi;

namespace RynthCore.Plugin.RynthAi;

/// <summary>
/// The Damage tab's picks live in the Monsters rules, in fields of their own (WeaponPick,
/// OffhandPick, PetPick) beside what each rule sets; on the DEFAULT row, WeaponPick is the default
/// weapon. A pick is for the one monster named exactly like its rule (one with no match expression):
/// it is not inherited and reaches nothing the rule covers. Where a monster has no such rule, the
/// pick makes one that sets nothing, marked PicksOnly, which covers no monster and goes again with
/// its last pick. A rule of the player's that sets nothing (it repeats the DEFAULT row) has no such
/// mark and stays a rule, with or without picks.
/// Before this they were kept per wcid in monster_damage.txt (<see cref="Move"/> carries those over).
/// </summary>
internal static class MonsterPicks
{
    /// <summary>The DEFAULT row's list version once the store's picks are in the rules.</summary>
    public const int Schema = 3;

    /// <summary>The kinds of pick, by the rule field that holds each.</summary>
    public const string WeaponField = "WeaponPick", OffhandField = "OffhandPick", PetField = "PetPick";

    /// <summary>One wcid's picks as the damage store keeps them (0 / "" = none).</summary>
    public sealed record Stored(uint Wcid, string Name, uint Weapon, uint Offhand, string Pet, int Kills);

    /// <summary>What is picked for a monster (0 / "" = nothing).</summary>
    public readonly record struct Own(uint Weapon, uint Offhand, string Pet, string WeaponName);

    private static MonsterRule? DefaultOf(IReadOnlyList<MonsterRule> rules)
    {
        for (int i = 0; i < rules.Count; i++)
            if (MonsterRuleLabels.IsDefault(rules[i])) return rules[i];
        return null;
    }

    /// <summary>A pick is written to this list: the store's have been moved into it.</summary>
    public static bool TakesPicks(IReadOnlyList<MonsterRule> rules) => DefaultOf(rules) is { } d && d.RulesSchema >= Schema;

    /// <summary>The list is slimmed and has not had the store's picks yet.</summary>
    public static bool NeedsMove(IReadOnlyList<MonsterRule> rules) =>
        DefaultOf(rules) is { } d && d.RulesSchema >= MonsterRuleFields.Schema && d.RulesSchema < Schema;

    public static bool HasPick(MonsterRule r) =>
        (r.WeaponPick ?? 0) != 0 || (r.OffhandPick ?? 0) != 0 || !string.IsNullOrEmpty(r.PetPick);

    /// <summary>A rule made to hold picks, still setting nothing: it covers no monster and lists none.</summary>
    public static bool IsPickRule(MonsterRule r) => IsHolderOnly(r) && HasPick(r);

    private static bool IsHolderOnly(MonsterRule r) => r.PicksOnly == true && r.Set is { Count: 0 } && !MonsterRuleLabels.IsDefault(r);

    /// <summary>A rule for picks and nothing else, to be filled and added to a list.</summary>
    private static MonsterRule NewHolder(string name) => new() { Name = name, Set = new List<string>(), PicksOnly = true };

    /// <summary>A rule that sets anything is the player's from then on: the mark goes.</summary>
    public static void Settle(MonsterRule r)
    {
        if (r.PicksOnly != null && !IsHolderOnly(r)) r.PicksOnly = null;
    }

    /// <summary>A rule whose picks apply: exactly the monster's name, with no condition.</summary>
    private static bool IsOwn(MonsterRule r, string name) =>
        !MonsterRuleLabels.IsDefault(r) && !MonsterRuleMatch.IsConditional(r) && r.Name.Equals(name, StringComparison.OrdinalIgnoreCase);

    private static bool Holds(MonsterRule r, string field) => field switch
    {
        WeaponField => (r.WeaponPick ?? 0) != 0,
        OffhandField => (r.OffhandPick ?? 0) != 0,
        _ => !string.IsNullOrEmpty(r.PetPick),
    };

    /// <summary>The rule that holds the monster's pick of <paramref name="field"/>, the first in the
    /// list; null = nothing picked there.</summary>
    public static MonsterRule? Holder(IReadOnlyList<MonsterRule> rules, string name, string field)
    {
        if (string.IsNullOrEmpty(name)) return null;
        for (int i = 0; i < rules.Count; i++)
            if (Holds(rules[i], field) && IsOwn(rules[i], name)) return rules[i];
        return null;
    }

    /// <summary>What is picked for every monster, in one pass over the list.</summary>
    public static Dictionary<string, Own> ByName(IReadOnlyList<MonsterRule> rules)
    {
        var by = new Dictionary<string, Own>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < rules.Count; i++)
        {
            MonsterRule r = rules[i];
            if (!HasPick(r) || MonsterRuleLabels.IsDefault(r) || MonsterRuleMatch.IsConditional(r) || string.IsNullOrWhiteSpace(r.Name)) continue;
            by.TryGetValue(r.Name, out Own had);
            bool first = had.Weapon == 0;
            NamedWeapon weapon = NamedWeapon.PickOf(r);
            by[r.Name] = new Own(first ? unchecked((uint)weapon.Id) : had.Weapon,
                had.Offhand != 0 ? had.Offhand : unchecked((uint)(r.OffhandPick ?? 0)),
                string.IsNullOrEmpty(had.Pet) ? r.PetPick ?? "" : had.Pet,
                first ? (weapon.Saved ? weapon.Name! : "") : had.WeaponName);
        }
        return by;
    }

    /// <summary>Changes whenever some pick in the list does (for noticing it; allocates nothing).</summary>
    public static int Stamp(IReadOnlyList<MonsterRule> rules)
    {
        var hash = new HashCode();
        for (int i = 0; i < rules.Count; i++)
        {
            MonsterRule r = rules[i];
            if (!HasPick(r)) continue;
            hash.Add(r.Name, StringComparer.OrdinalIgnoreCase);
            hash.Add(r.MatchExpression);
            hash.Add(r.WeaponPick);
            hash.Add(r.OffhandPick);
            hash.Add(r.PetPick);
        }
        return hash.ToHashCode();
    }

    // ── Writing ──────────────────────────────────────────────────────────────

    private static void PickWeapon(MonsterRule r, uint weaponId)
    {
        int? value = weaponId == 0 ? null : unchecked((int)weaponId);
        if (r.WeaponPick != value) (r.WeaponPickName, r.WeaponPickElement, r.WeaponPickNameId) = (null, null, null);
        r.WeaponPick = value;
    }

    private static void PickOffhand(MonsterRule r, uint offhandId) => r.OffhandPick = offhandId == 0 ? null : unchecked((int)offhandId);

    private static void PickPet(MonsterRule r, string? choice) => r.PetPick = string.IsNullOrEmpty(choice) ? null : choice;

    /// <summary>Writes "no pick" one way: a field left out.</summary>
    public static void Tidy(MonsterRule r)
    {
        if (r.WeaponPick is null or 0) PickWeapon(r, 0);
        if (r.OffhandPick == 0) r.OffhandPick = null;
        if (r.PetPick?.Length == 0) r.PetPick = null;
        if (r.PicksOnly == false) r.PicksOnly = null;
    }

    /// <summary>A rule made for picks with none left: nothing is left of it.</summary>
    private static bool IsSpent(MonsterRule r) => IsHolderOnly(r) && !HasPick(r);

    private static List<MonsterRule> Write(List<MonsterRule> rules, string name, string field, Action<MonsterRule> write)
    {
        MonsterRule? rule = Holder(rules, name, field);
        for (int i = 0; rule == null && i < rules.Count; i++)
            if (IsOwn(rules[i], name)) rule = rules[i];
        if (rule != null)
        {
            write(rule);
            return rules;
        }
        rule = NewHolder(name);
        write(rule);
        var copy = new List<MonsterRule>(rules) { rule };
        MonsterRuleFields.Materialize(copy);
        return copy;
    }

    /// <summary>Takes picks off the monster's rules; a rule with nothing left goes.</summary>
    private static List<MonsterRule> Take(List<MonsterRule> rules, string name, Func<MonsterRule, bool> take)
    {
        MonsterRuleFields.Materialize(rules);   // a value changed since the last write is the rule's to keep
        List<MonsterRule>? keep = null;
        for (int i = 0; i < rules.Count; i++)
        {
            MonsterRule r = rules[i];
            if (!IsOwn(r, name) || !take(r) || !IsSpent(r)) continue;
            keep ??= new List<MonsterRule>(rules);
            keep.Remove(r);
        }
        if (keep == null) return rules;
        MonsterRuleFields.Materialize(keep);
        return keep;
    }

    private static bool TakeOne(MonsterRule r, string field, Action<MonsterRule> clear)
    {
        if (!Holds(r, field)) return false;
        clear(r);
        return true;
    }

    // Each returns the list to use from now on: the same one, or a copy with a rule added or gone.

    /// <summary>Picks (0 clears) the monster's weapon.</summary>
    public static List<MonsterRule> SetWeapon(List<MonsterRule> rules, string name, uint weaponId) =>
        weaponId == 0
            ? Take(rules, name, r => TakeOne(r, WeaponField, x => PickWeapon(x, 0)))
            : Write(rules, name, WeaponField, r => PickWeapon(r, weaponId));

    /// <summary>Picks (0 clears) the monster's off-hand item.</summary>
    public static List<MonsterRule> SetOffhand(List<MonsterRule> rules, string name, uint offhandId) =>
        offhandId == 0
            ? Take(rules, name, r => TakeOne(r, OffhandField, x => PickOffhand(x, 0)))
            : Write(rules, name, OffhandField, r => PickOffhand(r, offhandId));

    /// <summary>Picks ("" clears) the monster's pet.</summary>
    public static List<MonsterRule> SetPet(List<MonsterRule> rules, string name, string choice) =>
        string.IsNullOrEmpty(choice)
            ? Take(rules, name, r => TakeOne(r, PetField, x => PickPet(x, null)))
            : Write(rules, name, PetField, r => PickPet(r, choice));

    /// <summary>Picks (0 clears) the default weapon, on the DEFAULT row.</summary>
    public static void SetDefaultWeapon(List<MonsterRule> rules, uint weaponId)
    {
        if (DefaultOf(rules) is { } def) PickWeapon(def, weaponId);
    }

    /// <summary>The monster's row was removed from the Damage tab: its picks go. What was set on the
    /// Monsters tab stays.</summary>
    public static List<MonsterRule> Forget(List<MonsterRule> rules, string name) =>
        Take(rules, name, r =>
        {
            if (!HasPick(r)) return false;
            PickWeapon(r, 0);
            PickOffhand(r, 0);
            PickPet(r, null);
            return true;
        });

    // ── Rules replaced by an import ──────────────────────────────────────────

    /// <summary>The picks of <paramref name="from"/> that <paramref name="onto"/> has none of.</summary>
    private static void CarryOnto(MonsterRule from, MonsterRule onto)
    {
        if ((onto.WeaponPick ?? 0) == 0 && (from.WeaponPick ?? 0) != 0)
            (onto.WeaponPick, onto.WeaponPickName, onto.WeaponPickElement, onto.WeaponPickNameId) =
                (from.WeaponPick, from.WeaponPickName, from.WeaponPickElement, from.WeaponPickNameId);
        if ((onto.OffhandPick ?? 0) == 0) onto.OffhandPick = from.OffhandPick;
        if (string.IsNullOrEmpty(onto.PetPick)) onto.PetPick = from.PetPick;
    }

    /// <summary><paramref name="imported"/> replaces the rules of its name; the picks on them (and
    /// the DEFAULT row's version) stay, on it or, when it has a condition, on a rule for them.</summary>
    public static void Replace(List<MonsterRule> rules, MonsterRule imported)
    {
        bool isDefault = MonsterRuleLabels.IsDefault(imported);
        MonsterRule held = NewHolder(imported.Name);
        for (int i = 0; i < rules.Count; i++)
        {
            MonsterRule r = rules[i];
            if (isDefault ? !MonsterRuleLabels.IsDefault(r) : !IsOwn(r, imported.Name)) continue;
            CarryOnto(r, held);
            if (isDefault && r.RulesSchema > imported.RulesSchema) imported.RulesSchema = r.RulesSchema;
        }
        rules.RemoveAll(r => r.Name.Equals(imported.Name, StringComparison.OrdinalIgnoreCase));
        rules.Add(imported);
        if (!HasPick(held)) return;
        if (isDefault || !MonsterRuleMatch.IsConditional(imported)) CarryOnto(held, imported);
        else rules.Add(held);
    }

    /// <summary>Adds an imported rule to a list that may have picks under its name: false when the
    /// name has a rule already. A rule that only holds picks is none: the imported one takes its
    /// place, and its picks.</summary>
    public static bool AddOver(List<MonsterRule> rules, MonsterRule imported)
    {
        bool Named(MonsterRule r) => !MonsterRuleLabels.IsDefault(r) && r.Name.Equals(imported.Name, StringComparison.OrdinalIgnoreCase);
        if (rules.Exists(r => Named(r) && (!IsPickRule(r) || IsPickRule(imported)))) return false;
        int at = rules.FindIndex(Named);
        if (at < 0 || MonsterRuleMatch.IsConditional(imported)) rules.Add(imported);
        else
        {
            foreach (MonsterRule r in rules)
                if (Named(r) && !MonsterRuleMatch.IsConditional(r)) CarryOnto(r, imported);
            rules.RemoveAll(r => Named(r) && !MonsterRuleMatch.IsConditional(r));
            rules.Insert(Math.Min(at, rules.Count), imported);
        }
        return true;
    }

    // ── The move from the damage store ───────────────────────────────────────

    /// <summary>
    /// Writes the store's picks into a list that has not had them. A name covers several weenies:
    /// of picks that differ, the one on the wcid with the most kills (then the lowest wcid) is kept,
    /// the others are logged. A pick the list already holds is not written over, and a rule's own
    /// weapon stays beside the pick that goes before it; both are logged. Picks of a wcid with no
    /// name stay in the store. The list is gone through once and the new rules are added together;
    /// the caller brings the list up to date (and saves it) once, with
    /// <see cref="MonsterRuleFields.Materialize"/>.
    /// </summary>
    public static List<MonsterRule> Move(List<MonsterRule> rules, IReadOnlyList<Stored> picks, uint defaultWeapon, Action<string> log)
    {
        if (DefaultOf(rules) is not { } def) return rules;
        var byName = new SortedDictionary<string, List<Stored>>(StringComparer.OrdinalIgnoreCase);
        foreach (Stored p in picks)
        {
            if (p.Name.Length == 0) continue;
            if (!byName.TryGetValue(p.Name, out var group)) byName[p.Name] = group = new List<Stored>();
            group.Add(p);
        }
        // Each monster's own rules, in list order: found once, not looked for pick by pick.
        var ownRules = new Dictionary<string, List<MonsterRule>>(byName.Count, StringComparer.OrdinalIgnoreCase);
        foreach (MonsterRule r in rules)
        {
            if (!byName.ContainsKey(r.Name) || !IsOwn(r, r.Name)) continue;
            if (!ownRules.TryGetValue(r.Name, out var own)) ownRules[r.Name] = own = new List<MonsterRule>(1);
            own.Add(r);
        }

        var added = new List<MonsterRule>();
        var none = new List<MonsterRule>();
        foreach (var (name, group) in byName)
        {
            group.Sort((a, b) => a.Kills != b.Kills ? b.Kills.CompareTo(a.Kills) : a.Wcid.CompareTo(b.Wcid));
            uint weapon = Winner(group, p => p.Weapon, v => v != 0, "weapon", name, log);
            uint offhand = Winner(group, p => p.Offhand, v => v != 0, "off hand", name, log);
            string? pet = Winner(group, p => p.Pet, v => !string.IsNullOrEmpty(v), "pet", name, log);
            if (weapon == 0 && offhand == 0 && string.IsNullOrEmpty(pet)) continue;

            if (!ownRules.TryGetValue(name, out var own)) own = none;
            MonsterRule? made = null;
            // Where a pick goes when none of the name's rules holds one: the first of them, else a new one.
            MonsterRule Target()
            {
                if (own.Count > 0) return own[0];
                if (made == null) added.Add(made = NewHolder(name));
                return made;
            }
            MonsterRule? HeldBy(string field) => own.Find(r => Holds(r, field));

            if (weapon != 0)
            {
                if (HeldBy(WeaponField) is { } held)
                    Kept(unchecked((uint)held.WeaponPick!.Value) != weapon, name, "weapon", $"0x{unchecked((uint)held.WeaponPick!.Value):X8}", $"0x{weapon:X8}", log);
                else PickWeapon(Target(), weapon);
                foreach (MonsterRule r in own)
                    if (r.WeaponId != 0 && r.WeaponId != unchecked((int)weapon) && MonsterRuleFields.IsSet(r, MonsterRuleFields.Of("WeaponId")))
                        log($"[RynthAi] Monsters: {name}: its rule's weapon 0x{unchecked((uint)r.WeaponId):X8} stays beside the Damage tab's 0x{weapon:X8}, which goes before it.");
            }
            if (offhand != 0)
            {
                if (HeldBy(OffhandField) is { } held)
                    Kept(unchecked((uint)held.OffhandPick!.Value) != offhand, name, "off hand", $"0x{unchecked((uint)held.OffhandPick!.Value):X8}", $"0x{offhand:X8}", log);
                else PickOffhand(Target(), offhand);
            }
            if (!string.IsNullOrEmpty(pet))
            {
                if (HeldBy(PetField) is { } held)
                    Kept(!held.PetPick!.Equals(pet, StringComparison.OrdinalIgnoreCase), name, "pet", held.PetPick!, pet, log);
                else PickPet(Target(), pet);
            }
        }
        if (added.Count > 0)
        {
            rules = new List<MonsterRule>(rules);
            rules.AddRange(added);
        }
        if (defaultWeapon != 0)
        {
            if ((def.WeaponPick ?? 0) != 0)
                Kept(unchecked((uint)def.WeaponPick!.Value) != defaultWeapon, "the DEFAULT row", "weapon", $"0x{unchecked((uint)def.WeaponPick!.Value):X8}", $"0x{defaultWeapon:X8}", log);
            else SetDefaultWeapon(rules, defaultWeapon);
            if (def.WeaponId != 0 && def.WeaponId != unchecked((int)defaultWeapon))
                log($"[RynthAi] Monsters: the DEFAULT row's weapon 0x{unchecked((uint)def.WeaponId):X8} stays beside the Damage tab's default 0x{defaultWeapon:X8}, which goes before it.");
        }
        def.RulesSchema = Schema;
        return rules;
    }

    private static void Kept(bool differs, string name, string what, string held, string stored, Action<string> log)
    {
        if (differs) log($"[RynthAi] Monsters: {name}: the rules already pick {what} {held}; the damage file's {stored} is not written over it.");
    }

    private static T? Winner<T>(List<Stored> group, Func<Stored, T> read, Func<T, bool> isSet, string what, string name, Action<string> log)
    {
        Stored? best = null;
        foreach (Stored p in group)
        {
            T value = read(p);
            if (!isSet(value)) continue;
            if (best == null) { best = p; continue; }
            if (!EqualityComparer<T>.Default.Equals(value, read(best)))
                log($"[RynthAi] Monsters: {name}: wcid {p.Wcid}'s {what} pick ({value}) is not kept; wcid {best.Wcid}'s ({read(best)}, {best.Kills} kills against {p.Kills}) is.");
        }
        return best == null ? default : read(best);
    }
}
