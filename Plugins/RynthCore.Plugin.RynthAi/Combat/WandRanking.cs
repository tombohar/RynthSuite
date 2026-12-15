using System;
using System.Collections.Generic;
using RynthCore.Plugin.RynthAi.LegacyUi;

namespace RynthCore.Plugin.RynthAi;

/// <summary>
/// The order the Items list's casters are chosen in when one has to come out (buffing's wand, the
/// debuff wand of "Swap to a wand for debuffs"). Pure; WeaponList.FindWand builds the candidates
/// (listed, carried, wieldable casters, the one in hand never among them: it is used as it is).
///
/// Keys, best first:
///   1. <see cref="Candidate.RolePreference"/>: what the wand is for, from the Items row's "Use for"
///      (ItemRule.UseFor, 2026-11-29): a row set for this use first (-1), then the Any rows (0), then a
///      row set for the other use (1), which is taken only when neither of the first two can be (none
///      carried and wieldable). Asked for no particular use (Use.Any: attacks, recalls, the quick swap)
///      every row is 0: the attack wand never changes with the picker.
///   2. With "Buff with the best melee-defense wand" (BuffWandPrefersDefense): the highest melee
///      defense bonus (PropertyFloat 29, WeaponDefense: 1.15 = +15%). An item whose bonus isn't known
///      (not appraised yet) counts as none. Setting off: this key is left out.
///   3. The caller's rank (buffing: 0 for a caster with no wield requirement, 1 for one with a
///      requirement the character meets).
///   4. List order (the Items list: up/down only move a row inside its group, see the report).
/// With the setting off and every row on Any the order is exactly the old one (rank, then list order).
/// </summary>
internal static class WandRanking
{
    /// <summary>What the wand is wanted for; also a row's "Use for" (Any = both, the default).</summary>
    public enum Use { Any, Buff, Debuff }

    /// <summary>The Items row choices as saved and shown: Any (saved as no field), Buffs, Debuffs.</summary>
    public const string AnyLabel = "Any", BuffsLabel = "Buffs", DebuffsLabel = "Debuffs";

    /// <summary>"any", "both", "buffs", "buff", "debuffs", "debuff" (any case; null or "" = Any); null for anything else.</summary>
    public static Use? ParseUse(string? text) => (text ?? "").Trim().ToLowerInvariant() switch
    {
        "" or "any" or "both" or "all" => Use.Any,
        "buffs" or "buff" or "buffing" => Use.Buff,
        "debuffs" or "debuff" or "debuffing" => Use.Debuff,
        _ => null,
    };

    /// <summary>A row's "Use for"; Any for no row, a profile from before the picker, or a value this build doesn't know.</summary>
    public static Use UseOf(ItemRule? rule) => rule == null ? Use.Any : ParseUse(rule.UseFor) ?? Use.Any;

    public static string Label(Use use) => use switch { Use.Buff => BuffsLabel, Use.Debuff => DebuffsLabel, _ => AnyLabel };

    /// <summary>ItemRule.UseFor as saved: no field for Any (an old profile and a new one read alike).</summary>
    public static string? SavedValue(Use use) => use == Use.Any ? null : Label(use);

    /// <summary>True when some row is set to Buffs or Debuffs.</summary>
    public static bool AnyRoles(IEnumerable<ItemRule>? rules)
    {
        if (rules == null) return false;
        foreach (var r in rules) if (UseOf(r) != Use.Any) return true;
        return false;
    }

    public readonly record struct Candidate(int Id, int ListIndex, int Rank, double DefenseBonus, int RolePreference);

    /// <summary>A candidate; <paramref name="weaponDefense"/> is PropertyFloat 29 as read (1.0 or less = no bonus).</summary>
    public static Candidate Make(int id, int listIndex, int rank, double weaponDefense, int rolePreference)
        => new(id, listIndex, rank, DefenseBonus(weaponDefense), rolePreference);

    /// <summary>The melee defense bonus of a WeaponDefense multiplier: 1.15 -> 0.15; unknown, 1.0 or less -> 0.</summary>
    public static double DefenseBonus(double weaponDefense)
    {
        if (double.IsNaN(weaponDefense) || double.IsInfinity(weaponDefense) || weaponDefense <= 1.0) return 0;
        // Rounded to a tenth of a percent: two wands the client shows as the same % are a tie.
        return Math.Round(weaponDefense - 1.0, 3);
    }

    /// <summary>
    /// How much <paramref name="rule"/>'s item is preferred for <paramref name="use"/>: lower first.
    /// -1 = the row is set for this use, 0 = Any (and every row when <paramref name="use"/> is Any),
    /// 1 = set for the other use (a last resort).
    /// </summary>
    public static int RolePreference(ItemRule? rule, Use use)
    {
        if (use == Use.Any) return 0;
        Use role = UseOf(rule);
        if (role == Use.Any) return 0;
        return role == use ? -1 : 1;
    }

    /// <summary>The row is set for the other use than <paramref name="use"/> (never for Use.Any).</summary>
    public static bool IsOtherUse(ItemRule? rule, Use use) => RolePreference(rule, use) > 0;

    /// <summary>Negative when <paramref name="a"/> is the better wand.</summary>
    public static int Compare(in Candidate a, in Candidate b, bool preferDefense)
    {
        int c = a.RolePreference.CompareTo(b.RolePreference);
        if (c != 0) return c;
        if (preferDefense)
        {
            c = b.DefenseBonus.CompareTo(a.DefenseBonus);
            if (c != 0) return c;
        }
        c = a.Rank.CompareTo(b.Rank);
        if (c != 0) return c;
        return a.ListIndex.CompareTo(b.ListIndex);
    }

    /// <summary>The best of <paramref name="cands"/>, or 0 when there are none.</summary>
    public static int Best(IReadOnlyList<Candidate> cands, bool preferDefense)
    {
        if (cands.Count == 0) return 0;
        Candidate best = cands[0];
        for (int i = 1; i < cands.Count; i++)
            if (Compare(cands[i], best, preferDefense) < 0) best = cands[i];
        return best.Id;
    }

    /// <summary>
    /// The Items row /ra itemuse names: an id (0x8000EF07, 8000EF07 or decimal), else a name, the saved one or
    /// <paramref name="fullName"/>'s (material in front), whole first, then a part of it. Several matches: the
    /// casters among them (<paramref name="isCaster"/>) if that leaves one. Null with <paramref name="problem"/>
    /// set when nothing or more than one row fits.
    /// </summary>
    public static ItemRule? FindRow(IReadOnlyList<ItemRule> rules, string query, Func<ItemRule, string> fullName,
        Func<ItemRule, bool> isCaster, out string? problem)
    {
        problem = null;
        string q = (query ?? "").Trim().Trim('"', '\'').Trim();
        if (q.Length == 0) { problem = "no item named"; return null; }

        if (TryParseId(q, out int id, out bool idShaped))
        {
            foreach (var r in rules) if (r.Id == id) return r;
            if (idShaped) { problem = $"no Items row has the id 0x{(uint)id:X8}"; return null; }
        }

        var whole = new List<ItemRule>();
        var part = new List<ItemRule>();
        foreach (var r in rules)
        {
            string a = r.Name ?? "", b = fullName(r) ?? "";
            if (a.Equals(q, StringComparison.OrdinalIgnoreCase) || b.Equals(q, StringComparison.OrdinalIgnoreCase)) whole.Add(r);
            else if (a.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 || b.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) part.Add(r);
        }
        foreach (var found in new[] { whole, part })
        {
            if (found.Count == 0) continue;
            if (found.Count == 1) return found[0];
            var casters = found.FindAll(r => isCaster(r));
            if (casters.Count == 1) return casters[0];
            var names = new List<string>();
            foreach (var r in casters.Count > 1 ? casters : found) names.Add($"'{fullName(r)}' 0x{(uint)r.Id:X8}");
            problem = $"'{q}' fits {names.Count} Items rows ({string.Join(", ", names)}): give its id";
            return null;
        }
        problem = $"no Items row is named '{q}'";
        return null;
    }

    /// <summary>0x-prefixed hex, 8 hex digits, or decimal. <paramref name="idShaped"/>: hex (a name is never meant then).</summary>
    private static bool TryParseId(string s, out int id, out bool idShaped)
    {
        id = 0;
        idShaped = false;
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            idShaped = true;
            if (uint.TryParse(s.AsSpan(2), System.Globalization.NumberStyles.HexNumber, null, out uint hx)) { id = unchecked((int)hx); return true; }
            return false;
        }
        if (s.Length == 8 && uint.TryParse(s, System.Globalization.NumberStyles.HexNumber, null, out uint h8))
        {
            idShaped = true;
            id = unchecked((int)h8);
            return true;
        }
        if (long.TryParse(s, System.Globalization.NumberStyles.None, null, out long dec) && dec > 0 && dec <= uint.MaxValue)
        {
            id = unchecked((int)(uint)dec);
            return true;
        }
        return false;
    }

    /// <summary>PropertyFloat 29 (WeaponDefense) of <paramref name="wo"/>; 1.0 when not known.</summary>
    public static double WeaponDefenseOf(WorldObject wo) => wo.Values(DoubleValueKey.WeaponDefense, 1.0);
}
