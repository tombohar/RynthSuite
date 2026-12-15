using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using RynthCore.Plugin.RynthAi.LegacyUi;

namespace RynthCore.Plugin.RynthAi;

/// <summary>
/// Inheritance between Monsters rules. A rule sets the fields its "Set" list names (every one
/// when it has no list). Each field resolves on its own for a monster: the first rule that covers
/// it, most specific first (<see cref="MonsterRuleMatch"/>), that sets the field; else the DEFAULT
/// row. Combat is handed one rule with every field resolved (<see cref="Effective"/>), which keeps
/// the covering rule's name and knows the rule each field came from (<see cref="Origin"/>).
///
/// Some values already mean "ask the DEFAULT row" and combat reads that row itself (no weapon, no
/// off hand, Preferred damage Auto, pet damage Auto, Attack Power and Kite Default). When no rule
/// that covers the monster sets such a field, the resolved rule keeps that value, so the DEFAULT
/// row is read exactly as before (its weapon ranks below the Damage tab's DEFAULT weapon).
///
/// A field a rule does not set still holds a value: what it inherits by name alone, written back
/// by <see cref="Materialize"/> so panels and files show it. A value changed from that is the
/// player's, and counts as set from then on.
/// </summary>
internal static class MonsterRuleFields
{
    internal sealed class Field
    {
        public required string Name { get; init; }
        public required Action<MonsterRule, MonsterRule> Copy { get; init; }   // (from, to)
        public required Func<MonsterRule, MonsterRule, bool> Same { get; init; }
        /// <summary>The value means "ask the DEFAULT row" (null = the field has no such value).</summary>
        public Func<MonsterRule, bool>? Defers { get; init; }
        /// <summary>Writes that value.</summary>
        public Action<MonsterRule>? Defer { get; init; }
        public int Index { get; internal set; }
    }

    private static Field Flag(string name, Func<MonsterRule, bool> get, Action<MonsterRule, bool> set) => new()
    {
        Name = name, Copy = (f, t) => set(t, get(f)), Same = (a, b) => get(a) == get(b),
    };

    private static Field Number(string name, Func<MonsterRule, int> get, Action<MonsterRule, int> set) => new()
    {
        Name = name, Copy = (f, t) => set(t, get(f)), Same = (a, b) => get(a) == get(b),
    };

    private static Field Text(string name, Func<MonsterRule, string?> get, Action<MonsterRule, string> set) => new()
    {
        Name = name, Copy = (f, t) => set(t, get(f) ?? ""),
        Same = (a, b) => string.Equals(get(a) ?? "", get(b) ?? "", StringComparison.OrdinalIgnoreCase),
    };

    private static Field Deferring(Field field, Func<MonsterRule, bool> defers, Action<MonsterRule> defer) => new()
    {
        Name = field.Name, Copy = field.Copy,
        Defers = defers, Defer = defer,
        // Every way of saying "ask the DEFAULT row" is the same value.
        Same = (a, b) => defers(a) ? defers(b) : field.Same(a, b),
    };

    /// <summary>Every field a rule resolves on its own: all but its name, category and expression.</summary>
    public static readonly Field[] All = Build();

    private static Field[] Build()
    {
        Field[] all =
        {
            Number("Priority", r => r.Priority, (r, v) => r.Priority = v),
            Text("DamageType", r => r.DamageType, (r, v) => r.DamageType = v),
            Deferring(Text("PreferredDamage", r => r.PreferredDamage, (r, v) => r.PreferredDamage = v),
                r => DamageStyles.Parse(r.PreferredDamage) == DamageStyle.Auto, r => r.PreferredDamage = "Auto"),
            // The weapon, with what it is called.
            Deferring(new Field
                {
                    Name = "WeaponId",
                    Copy = (f, t) =>
                    {
                        t.WeaponId = f.WeaponId;
                        t.WeaponName = f.WeaponName; t.WeaponElement = f.WeaponElement; t.WeaponNameId = f.WeaponNameId;
                    },
                    Same = (a, b) => a.WeaponId == b.WeaponId,
                },
                r => r.WeaponId == 0,
                r => { r.WeaponId = 0; r.WeaponName = null; r.WeaponElement = null; r.WeaponNameId = null; }),
            Flag("Fester", r => r.Fester, (r, v) => r.Fester = v),
            Flag("Broadside", r => r.Broadside, (r, v) => r.Broadside = v),
            Flag("GravityWell", r => r.GravityWell, (r, v) => r.GravityWell = v),
            Flag("Imperil", r => r.Imperil, (r, v) => r.Imperil = v),
            Flag("Yield", r => r.Yield, (r, v) => r.Yield = v),
            Flag("Vuln", r => r.Vuln, (r, v) => r.Vuln = v),
            Flag("Corrosion", r => r.Corrosion, (r, v) => r.Corrosion = v),
            Flag("Corruption", r => r.Corruption, (r, v) => r.Corruption = v),
            Flag("DestructiveCurse", r => r.DestructiveCurse, (r, v) => r.DestructiveCurse = v),
            Flag("WeakeningCurse", r => r.WeakeningCurse, (r, v) => r.WeakeningCurse = v),
            Flag("FesteringCurse", r => r.FesteringCurse, (r, v) => r.FesteringCurse = v),
            Flag("UseArc", r => r.UseArc, (r, v) => r.UseArc = v),
            Flag("UseRing", r => r.UseRing, (r, v) => r.UseRing = v),
            Flag("UseStreak", r => r.UseStreak, (r, v) => r.UseStreak = v),
            Flag("UseBolt", r => r.UseBolt, (r, v) => r.UseBolt = v),
            Flag("UseBlast", r => r.UseBlast, (r, v) => r.UseBlast = v),
            Flag("UseWall", r => r.UseWall, (r, v) => r.UseWall = v),
            Text("ExVuln", r => r.ExVuln, (r, v) => r.ExVuln = v),
            Deferring(Number("OffhandId", r => r.OffhandId, (r, v) => r.OffhandId = v),
                r => r.OffhandId == 0, r => r.OffhandId = 0),
            Number("PreferredAmmoItemId", r => r.PreferredAmmoItemId, (r, v) => r.PreferredAmmoItemId = v),
            Deferring(Text("PetDamage", r => r.PetDamage, (r, v) => r.PetDamage = v),
                r => PetChoice.NormalizeElement(r.PetDamage).Length == 0, r => r.PetDamage = "PAuto"),
            Text("CustomDebuffs", r => r.CustomDebuffs, (r, v) => r.CustomDebuffs = v),
            Deferring(Text("AttackPower", r => r.AttackPower, (r, v) => r.AttackPower = v),
                r => AttackPowerModes.Normalize(r.AttackPower) == AttackPowerModes.Default, r => r.AttackPower = AttackPowerModes.Default),
            Deferring(Text("Kite", r => r.Kite, (r, v) => r.Kite = v),
                r => KiteModes.Normalize(r.Kite) == "Default", r => r.Kite = "Default"),
        };
        for (int i = 0; i < all.Length; i++) all[i].Index = i;
        return all;
    }

    public static Field Of(string name)
    {
        foreach (var f in All)
            if (f.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return f;
        throw new ArgumentException("not a Monsters rule field: " + name);
    }

    private static bool Named(List<string> set, string name)
    {
        for (int i = 0; i < set.Count; i++)
            if (string.Equals(set[i], name, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>The rule sets this field itself: it is in its list (or it has none), or the value
    /// was changed from what it inherited.</summary>
    public static bool IsSet(MonsterRule rule, Field field) =>
        rule.Set == null || Named(rule.Set, field.Name) || (rule.Inherited != null && !field.Same(rule, rule.Inherited));

    /// <summary>The player set this field on the rule, whatever the value.</summary>
    public static void MarkSet(MonsterRule rule, string field)
    {
        if (rule.Set != null && !Named(rule.Set, field)) rule.Set.Add(Of(field).Name);
        MonsterPicks.Settle(rule);
    }

    /// <summary>The rule a resolved rule's field came from (the rule itself when it isn't a resolved one).</summary>
    public static MonsterRule? Origin(MonsterRule? rule, string field) =>
        rule?.Origins == null ? rule : rule.Origins[Of(field).Index] ?? rule;

    /// <summary>A rule other than the DEFAULT row gave the resolved rule this field. For the fields
    /// where what that row says is no choice about this monster (the damage type, to its pet and to
    /// how a weapon swap treats it).</summary>
    public static bool FromOwnRule(MonsterRule rule, string field) =>
        Origin(rule, field) is { } from && !MonsterRuleLabels.IsDefault(from);

    private static MonsterRule? DefaultOf(IReadOnlyList<MonsterRule> rules)
    {
        for (int i = 0; i < rules.Count; i++)
            if (MonsterRuleLabels.IsDefault(rules[i])) return rules[i];
        return null;
    }

    private static readonly MonsterRule Blank = new();

    /// <summary>The version of a list whose rules say which fields they set, noted on its DEFAULT row.</summary>
    public const int Schema = 2;

    public static bool NeedsSlimming(IReadOnlyList<MonsterRule> rules) => DefaultOf(rules) is { } def && def.RulesSchema < Schema;

    /// <summary>Writes every field of <paramref name="into"/> from <paramref name="chain"/> (most
    /// specific first) over <paramref name="def"/>, noting where each came from.</summary>
    private static void Fill(MonsterRule into, IReadOnlyList<MonsterRule> chain, MonsterRule? def, MonsterRule?[]? origins)
    {
        foreach (var field in All)
        {
            MonsterRule? from = null;
            for (int i = 0; i < chain.Count; i++)
                if (IsSet(chain[i], field)) { from = chain[i]; break; }
            if (from != null) field.Copy(from, into);
            else
            {
                if (field.Defer != null) field.Defer(into);
                else field.Copy(def ?? Blank, into);
                from = def;
            }
            if (origins != null) origins[field.Index] = from;
        }
    }

    // ── The rule combat reads ────────────────────────────────────────────────

    private sealed record Merged(MonsterRule[] Chain, MonsterRule Rule);

    // Per covering rule, one resolved rule for each chain of rules met under it. The same instance
    // comes back for the same chain, so a cache keyed on the rule (the weapon plan's) keeps working.
    private static readonly ConditionalWeakTable<MonsterRule, List<Merged>> Resolved = new();

    /// <summary>
    /// The rule that answers for a monster covered by <paramref name="chain"/> (the rules that cover
    /// it, most specific first): the first itself when it sets everything, else a resolved rule over
    /// the chain and the DEFAULT row, brought up to date on every call.
    /// </summary>
    public static MonsterRule Effective(IReadOnlyList<MonsterRule> rules, IReadOnlyList<MonsterRule> chain)
    {
        MonsterRule primary = chain[0];
        if (primary.Set == null) return primary;
        var list = Resolved.GetValue(primary, static _ => new List<Merged>(1));
        lock (list)
        {
            Merged? hit = null;
            foreach (var m in list)
            {
                if (m.Chain.Length != chain.Count) continue;
                bool same = true;
                for (int i = 0; same && i < chain.Count; i++) same = ReferenceEquals(m.Chain[i], chain[i]);
                if (same) { hit = m; break; }
            }
            if (hit == null)
            {
                var copy = new MonsterRule[chain.Count];
                for (int i = 0; i < copy.Length; i++) copy[i] = chain[i];
                if (list.Count >= 32) list.Clear();
                list.Add(hit = new Merged(copy, new MonsterRule { Primary = primary, Origins = new MonsterRule?[All.Length] }));
            }
            MonsterRule into = hit.Rule;
            into.Name = primary.Name;
            into.Category = primary.Category;
            into.MatchExpression = primary.MatchExpression;
            Fill(into, hit.Chain, DefaultOf(rules), into.Origins);
            return into;
        }
    }

    // ── Keeping the list ─────────────────────────────────────────────────────

    /// <summary>
    /// True when <paramref name="s"/> (not the DEFAULT row) can cover a monster that
    /// <paramref name="r"/> covers and rank below it there: what r doesn't set can come from s.
    /// </summary>
    private static bool CanRankBelow(IReadOnlyList<MonsterRule> rules, int s, int r)
    {
        MonsterRule low = rules[s], high = rules[r];
        bool lowNameless = string.IsNullOrWhiteSpace(low.Name), highNameless = string.IsNullOrWhiteSpace(high.Name);
        if (lowNameless && !MonsterRuleMatch.IsConditional(low)) return false;   // never covers anything
        if (lowNameless) return !highNameless || s > r;
        if (highNameless) return false;
        if (low.Name.Equals(high.Name, StringComparison.OrdinalIgnoreCase)) return s > r;
        // A name holding both: the longer name ranks higher, equal lengths by list order.
        if (low.Name.Length < high.Name.Length) return true;
        return low.Name.Length == high.Name.Length && s > r;
    }

    /// <summary>The rules rule <paramref name="r"/> inherits from by its name alone (no expression is
    /// judged), most specific first.</summary>
    private static List<MonsterRule> ChainBelow(IReadOnlyList<MonsterRule> rules, int r)
    {
        var chain = new List<MonsterRule>();
        MonsterRule rule = rules[r];
        if (string.IsNullOrWhiteSpace(rule.Name)) return chain;
        MonsterRuleMatch.Cover(rules, rule.Name, null, chain);
        // Those ranked at or above it for its own name don't answer for it: itself, and an
        // earlier rule of the same name.
        chain.RemoveAll(c => c.Name.Equals(rule.Name, StringComparison.OrdinalIgnoreCase) && IndexOf(rules, c) <= r);
        return chain;
    }

    private static int IndexOf(IReadOnlyList<MonsterRule> rules, MonsterRule rule)
    {
        for (int i = 0; i < rules.Count; i++)
            if (ReferenceEquals(rules[i], rule)) return i;
        return -1;
    }

    /// <summary>
    /// Brings the list up to date after a change or a load: a value changed from what was inherited
    /// joins its rule's "Set" list, and every field a rule doesn't set is rewritten with what it
    /// inherits by name now.
    /// </summary>
    public static void Materialize(IReadOnlyList<MonsterRule> rules)
    {
        bool any = false;
        foreach (var rule in rules)
        {
            if (rule.Set != null && !MonsterRuleLabels.IsDefault(rule))
            {
                any = true;
                if (rule.Inherited != null)
                    foreach (var field in All)
                        if (!Named(rule.Set, field.Name) && !field.Same(rule, rule.Inherited)) rule.Set.Add(field.Name);
            }
            MonsterPicks.Settle(rule);
        }
        if (!any) return;
        MonsterRule? def = DefaultOf(rules);
        var scratch = new MonsterRule();
        for (int r = 0; r < rules.Count; r++)
        {
            MonsterRule rule = rules[r];
            if (rule.Set == null || MonsterRuleLabels.IsDefault(rule)) continue;
            Fill(scratch, ChainBelow(rules, r), def, null);
            foreach (var field in All)
                if (!Named(rule.Set, field.Name)) field.Copy(scratch, rule);
            var snapshot = new MonsterRule();
            foreach (var field in All) field.Copy(rule, snapshot);
            rule.Inherited = snapshot;
        }
    }

    /// <summary>
    /// Brings a list from before inheritance up to <see cref="Schema"/>: each rule but DEFAULT stops
    /// setting the fields whose value it would inherit anyway, so a later change above reaches it.
    /// Nothing any monster is given changes: a field is only let go when it equals the DEFAULT row's
    /// (or asks for it) and no rule that could rank below this one for some monster sets another
    /// value. A damage type that names an element stays (<see cref="FromOwnRule"/>). Rules that
    /// already have a "Set" list are left. Returns how many fields were let go.
    /// </summary>
    public static int Slim(IReadOnlyList<MonsterRule> rules)
    {
        MonsterRule? def = DefaultOf(rules);
        if (def == null) return 0;
        var lists = new List<string>?[rules.Count];
        int dropped = 0;
        var below = new List<MonsterRule>();
        for (int r = 0; r < rules.Count; r++)
        {
            MonsterRule rule = rules[r];
            if (rule.Set != null || MonsterRuleLabels.IsDefault(rule)) continue;
            below.Clear();
            for (int s = 0; s < rules.Count; s++)
                if (s != r && !MonsterRuleLabels.IsDefault(rules[s]) && CanRankBelow(rules, s, r)) below.Add(rules[s]);
            var set = new List<string>();
            foreach (var field in All)
            {
                bool inherits = field.Defers != null ? field.Defers(rule) : field.Same(rule, def);
                if (field.Name == "DamageType" && PetChoice.NormalizeElement(rule.DamageType).Length > 0) inherits = false;
                for (int i = 0; inherits && i < below.Count; i++)
                    inherits = !IsSet(below[i], field) || (field.Defers != null ? field.Defers(below[i]) : field.Same(below[i], def));
                if (inherits) dropped++;
                else set.Add(field.Name);
            }
            lists[r] = set;
        }
        for (int r = 0; r < rules.Count; r++)
            if (lists[r] != null) rules[r].Set = lists[r];
        def.RulesSchema = Schema;
        Materialize(rules);
        return dropped;
    }

    /// <summary>
    /// Brings the "Set" lists of a list sent in (the panel, or a Monsters file edited outside) into
    /// line with the rules it replaces (same name and expression, taken in list order): a value
    /// changed from the one stored counts as set, whether or not its name was added. A sender that
    /// knows the lists (<paramref name="knowsSet"/>) clears a field by leaving its name out; one
    /// that doesn't keeps each rule's list.
    /// </summary>
    public static void CarrySet(IReadOnlyList<MonsterRule> current, IReadOnlyList<MonsterRule> incoming, bool knowsSet)
    {
        // The list's version is not the sender's to lose.
        if (DefaultOf(current) is { } was && DefaultOf(incoming) is { } now && now.RulesSchema < was.RulesSchema)
            now.RulesSchema = was.RulesSchema;
        var taken = new bool[current.Count];
        foreach (var rule in incoming)
        {
            if (MonsterRuleLabels.IsDefault(rule)) continue;
            MonsterRule? old = null;
            for (int i = 0; i < current.Count && old == null; i++)
                if (!taken[i] && SameRule(current[i], rule)) { old = current[i]; taken[i] = true; }
            if (old?.Set == null) continue;                  // a new rule, or one that set everything
            if (rule.Set == null)
            {
                if (knowsSet) continue;                      // it says: this rule sets everything
                var set = new List<string>();
                foreach (var field in All)
                    if (IsSet(old, field) || !field.Same(rule, old)) set.Add(field.Name);
                rule.Set = set;
            }
            else
            {
                // A name the sender left out of a field that was set clears it; a new value in
                // a field that wasn't is the player's.
                foreach (var field in All)
                    if (!Named(rule.Set, field.Name) && !IsSet(old, field) && !field.Same(rule, old)) rule.Set.Add(field.Name);
            }
        }
    }

    /// <summary>
    /// The pick fields and saved weapon names of a list sent in: a field left out keeps the value of
    /// the rule it replaces (same name and expression, taken in list order), as an engine or editor
    /// without these fields leaves them all out. A pick sent as 0 or "" is cleared; a weapon or pick
    /// the sender changed keeps no saved name of the one before. Run before <see cref="CarrySet"/>.
    /// </summary>
    public static void CarryPickFields(IReadOnlyList<MonsterRule> current, IReadOnlyList<MonsterRule> incoming)
    {
        var taken = new bool[current.Count];
        foreach (var rule in incoming)
        {
            for (int i = 0; i < current.Count; i++)
            {
                MonsterRule old = current[i];
                if (taken[i] || !SameRule(old, rule)) continue;
                taken[i] = true;
                rule.WeaponPick ??= old.WeaponPick;
                rule.OffhandPick ??= old.OffhandPick;
                rule.PetPick ??= old.PetPick;
                rule.PicksOnly ??= old.PicksOnly;   // a sender without the mark doesn't take it off
                if ((rule.WeaponPick ?? 0) == (old.WeaponPick ?? 0) && rule.WeaponPickNameId == null)
                    (rule.WeaponPickName, rule.WeaponPickElement, rule.WeaponPickNameId) = (old.WeaponPickName, old.WeaponPickElement, old.WeaponPickNameId);
                if (rule.WeaponId == old.WeaponId && rule.WeaponNameId == null)
                    (rule.WeaponName, rule.WeaponElement, rule.WeaponNameId) = (old.WeaponName, old.WeaponElement, old.WeaponNameId);
                break;
            }
            MonsterPicks.Tidy(rule);
        }
    }

    private static bool SameRule(MonsterRule a, MonsterRule b) =>
        string.Equals(a.Name, b.Name, StringComparison.OrdinalIgnoreCase)
        && string.Equals(a.MatchExpression ?? "", b.MatchExpression ?? "", StringComparison.OrdinalIgnoreCase);
}
