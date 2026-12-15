using System;
using System.Collections.Generic;
using RynthCore.Plugin.RynthAi.LegacyUi;

namespace RynthCore.Plugin.RynthAi;

/// <summary>
/// Which Monsters rule covers a monster, the one answer for combat, pets and /ra equipfor. Among
/// the rules that match, the most specific name wins: the monster's exact name first, then the
/// longest rule name found in it, then the order of the list. A rule with a match expression
/// matches only while the expression is true (and its name, when it has one, is in the monster's);
/// one with an expression and no name ranks below every named rule. Names compare without case.
/// A rule that only holds Damage tab picks (<see cref="MonsterPicks.IsPickRule"/>) covers no monster:
/// picks are read by exact name.
/// A field the winning rule does not set comes from the next that covers the monster
/// (<see cref="MonsterRuleFields"/>). The DEFAULT row is never returned: the caller falls back to it.
/// </summary>
internal static class MonsterRuleMatch
{
    /// <summary>The rule covering a monster named <paramref name="monsterName"/>, or null when only
    /// the DEFAULT row does. <paramref name="expressionTrue"/> judges a rule's match expression
    /// against the monster; null = there is no monster to judge it against, so no rule with an
    /// expression matches.</summary>
    public static MonsterRule? Find(IReadOnlyList<MonsterRule> rules, string monsterName, Func<MonsterRule, bool>? expressionTrue)
    {
        MonsterRule? best = null;
        int bestRank = -1, bestAt = -1;
        for (int i = 0; i < rules.Count; i++)
        {
            MonsterRule r = rules[i];
            if (r.Name.Equals("Default", StringComparison.OrdinalIgnoreCase)) continue;

            int rank = Rank(r, monsterName);
            if (rank <= bestRank) continue;   // names it not, or an equal rank keeps the rule higher in the list
            if (IsConditional(r) && !(expressionTrue?.Invoke(r) ?? false)) continue;
            best = r;
            bestRank = rank;
            bestAt = i;
        }
        if (best?.Set == null) return best;   // it sets every field: nothing to inherit
        List<MonsterRule> chain = _chain ??= new List<MonsterRule>(8);
        chain.Clear();
        chain.Add(best);
        CoverBelow(rules, monsterName, expressionTrue, bestRank, bestAt, chain);
        MonsterRule effective = MonsterRuleFields.Effective(rules, chain);
        chain.Clear();
        return effective;
    }

    [ThreadStatic] private static List<MonsterRule>? _chain;

    /// <summary>Adds every rule but the DEFAULT row that covers a monster named
    /// <paramref name="monsterName"/>, most specific first.</summary>
    public static void Cover(IReadOnlyList<MonsterRule> rules, string monsterName, Func<MonsterRule, bool>? expressionTrue, List<MonsterRule> into) =>
        CoverBelow(rules, monsterName, expressionTrue, int.MaxValue, -1, into);

    /// <summary><see cref="Cover"/>, for the rules ranked below one of rank <paramref name="topRank"/>
    /// at <paramref name="topAt"/> in the list.</summary>
    private static void CoverBelow(IReadOnlyList<MonsterRule> rules, string monsterName, Func<MonsterRule, bool>? expressionTrue,
        int topRank, int topAt, List<MonsterRule> into)
    {
        int from = into.Count;
        for (int i = 0; i < rules.Count; i++)
        {
            MonsterRule r = rules[i];
            if (r.Name.Equals("Default", StringComparison.OrdinalIgnoreCase)) continue;
            int rank = Rank(r, monsterName);
            if (rank < 0 || rank > topRank || (rank == topRank && i <= topAt)) continue;
            if (IsConditional(r) && !(expressionTrue?.Invoke(r) ?? false)) continue;
            int at = into.Count;
            while (at > from && Rank(into[at - 1], monsterName) < rank) at--;
            into.Insert(at, r);
        }
    }

    /// <summary>A rule that applies only while its match expression is true.</summary>
    public static bool IsConditional(MonsterRule r) => !string.IsNullOrWhiteSpace(r.MatchExpression);

    /// <summary>How closely a rule (not the DEFAULT row) names a monster, its expression aside: -1 not
    /// at all, 0 an expression rule with no name, the length of a name found in the monster's,
    /// int.MaxValue the monster's exact name.</summary>
    public static int Rank(MonsterRule r, string monsterName)
    {
        if (string.IsNullOrWhiteSpace(r.Name)) return IsConditional(r) ? 0 : -1;
        if (MonsterPicks.IsPickRule(r)) return -1;
        if (monsterName.IndexOf(r.Name, StringComparison.OrdinalIgnoreCase) < 0) return -1;
        return monsterName.Equals(r.Name, StringComparison.OrdinalIgnoreCase) ? int.MaxValue : r.Name.Length;
    }

    /// <summary>The conditional rules that would cover the monster in place of
    /// <paramref name="applied"/> (null or the DEFAULT row = no rule covers it) while their expression
    /// is true, in list order.</summary>
    public static List<MonsterRule> Instead(IReadOnlyList<MonsterRule> rules, string monsterName, MonsterRule? applied)
    {
        applied = applied?.Primary ?? applied;
        int appliedAt = -1, appliedRank = -1;
        if (applied != null && !applied.Name.Equals("Default", StringComparison.OrdinalIgnoreCase))
            for (int i = 0; i < rules.Count; i++)
                if (ReferenceEquals(rules[i], applied)) { appliedAt = i; appliedRank = Rank(applied, monsterName); break; }
        var result = new List<MonsterRule>();
        for (int i = 0; i < rules.Count; i++)
        {
            MonsterRule r = rules[i];
            if (ReferenceEquals(r, applied) || !IsConditional(r) || r.Name.Equals("Default", StringComparison.OrdinalIgnoreCase)) continue;
            int rank = Rank(r, monsterName);
            if (rank > appliedRank || (rank >= 0 && rank == appliedRank && i < appliedAt)) result.Add(r);
        }
        return result;
    }
}
