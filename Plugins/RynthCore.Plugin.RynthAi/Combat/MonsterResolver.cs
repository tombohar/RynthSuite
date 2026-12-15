using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using RynthCore.Plugin.RynthAi.LegacyUi;

namespace RynthCore.Plugin.RynthAi;

// ============================================================================
//  "What will the bot do to this monster, and why": the answer's shape.
//  CombatManager.Resolver.cs fills it from the same functions combat decides
//  with; /ra why prints it and RynthPluginGetMonsterDecisionJson exports it.
// ============================================================================

/// <summary>Where a decision came from. A closed list: the panel colours by it.</summary>
internal static class DecisionSource
{
    public const string Pick = "pick";                    // a Damage-panel choice for this monster
    public const string OwnRule = "own-rule";             // a rule with the monster's exact name
    public const string NameRule = "name-rule";           // a rule that covers it by part of a name or by expression
    public const string DefaultRule = "default-rule";     // the Monsters DEFAULT row
    public const string StoredDefault = "stored-default"; // the Damage tab's DEFAULT weapon
    public const string Setting = "setting";              // a global setting
    public const string Learned = "learned";              // what the Damage tab learned
    public const string Weakness = "weakness";            // what hurts the monster most
    public const string Slayer = "slayer";                // a weapon that slays its creature type
    public const string Auto = "auto";                    // nothing better to go on
    public const string None = "none";                    // nothing

    public static readonly string[] All =
        { Pick, OwnRule, NameRule, DefaultRule, StoredDefault, Setting, Learned, Weakness, Slayer, Auto, None };

    /// <summary>The source a rule stands for, for a monster of this name.</summary>
    public static string OfRule(MonsterRule? rule, string monsterName)
    {
        if (rule == null) return None;
        if (MonsterRuleLabels.IsDefault(rule)) return DefaultRule;
        return rule.Name.Equals(monsterName, StringComparison.OrdinalIgnoreCase) ? OwnRule : NameRule;
    }
}

/// <summary>What a decision entry is about.</summary>
internal static class DecisionKey
{
    public const string Rule = "rule", Priority = "priority", Weapon = "weapon", Element = "element", Prefer = "prefer",
        Offhand = "offhand", Pet = "pet", Power = "power", Kite = "kite", Debuff = "debuff", Shapes = "shapes";

    /// <summary>In the order a decision lists them; "debuff" repeats, one per ticked debuff.</summary>
    public static readonly string[] All =
        { Rule, Priority, Weapon, Element, Prefer, Offhand, Pet, Power, Kite, Debuff, Shapes };
}

/// <summary>How a rule is named in a decision and in the damage rows.</summary>
internal static class MonsterRuleLabels
{
    public static bool IsDefault(MonsterRule rule) => rule.Name.Equals("Default", StringComparison.OrdinalIgnoreCase);

    /// <summary>The rule's name; an expression rule with none is "if " and its expression.</summary>
    public static string Label(MonsterRule? rule)
    {
        if (rule == null) return "";
        if (IsDefault(rule)) return "Default";
        return string.IsNullOrWhiteSpace(rule.Name) ? "if " + rule.MatchExpression : rule.Name;
    }

    /// <summary>"own" (the monster's exact name), "name" (another rule that covers it) or "default".</summary>
    public static string From(MonsterRule? rule, string monsterName) => DecisionSource.OfRule(rule, monsterName) switch
    {
        DecisionSource.OwnRule => "own",
        DecisionSource.NameRule => "name",
        _ => "default",
    };
}

/// <summary>One line of a decision.</summary>
/// <param name="From">The Monsters rule the value came from, when a rule gave it ("" otherwise):
/// with inheritance this need not be the rule that covers the monster.</param>
internal readonly record struct DecisionEntry(string Key, string Value, string Source, string Why, string From = "");

/// <summary>A weapon the choice passed over: who asked for it (a level, or the Items list) and why not.</summary>
internal readonly record struct SkippedWeapon(int Id, string Name, string From, string Why);

/// <summary>
/// Handed to the weapon choice by a question about it: it collects the weapons passed over, and the
/// choice then logs, chats and marks nothing.
/// </summary>
internal sealed class WeaponTrace
{
    /// <summary>ComputePlan's name for the level that fixed the weapon ("" = none did).</summary>
    public string FixedSource = "";
    /// <summary>That level's weapon item is gone and another of its name stands in (said here).</summary>
    public string StandIn = "";
    /// <summary>The weakness ranking the choice was made with (null = nothing known).</summary>
    public CreatureData.CreatureWeakness.Ranking? Weak;
    public readonly List<SkippedWeapon> Skipped = new();

    public void Skip(int id, string name, string from, string why)
    {
        var s = new SkippedWeapon(id, name, from, why);
        if (!Skipped.Contains(s)) Skipped.Add(s);
    }
}

/// <summary>What combat will do to one monster, and why.</summary>
internal sealed class MonsterDecision
{
    public string Name = "";
    public uint Wcid;
    /// <summary>The live object asked about (0 = asked by name: no rule expression was judged).</summary>
    public int ObjectId;
    public bool Live => ObjectId != 0;
    /// <summary>The applied rule (<see cref="MonsterRuleLabels.Label"/>) and "own" | "name" | "default".</summary>
    public string Rule = "", RuleFrom = "default";
    /// <summary>The conditional rules that would apply instead while their expression is true.</summary>
    public readonly List<string> Instead = new();
    public readonly List<DecisionEntry> Entries = new();
    public readonly List<SkippedWeapon> Skipped = new();

    /// <param name="from">The rule the value came from, when a rule gave it.</param>
    public void Add(string key, string value, string source, string why, MonsterRule? from = null) =>
        Entries.Add(new(key, value, source, why, MonsterRuleLabels.Label(from)));

    /// <summary>The first entry of a key (a default one when there is none).</summary>
    public DecisionEntry Get(string key)
    {
        foreach (var e in Entries)
            if (e.Key == key) return e;
        return default;
    }

    /// <summary>Short chat lines: a heading, one per entry (value, then reason), then the weapons passed over.</summary>
    public List<string> ChatLines()
    {
        var lines = new List<string>(Entries.Count + Skipped.Count + 1)
        {
            $"[RynthAi] why '{Name}' ({(Live ? "this one" : "by name, rule expressions not judged")}{(Wcid != 0 ? $", wcid {Wcid}" : ", wcid unknown")}):",
        };
        foreach (var e in Entries)
            lines.Add($"[RynthAi]   {e.Key}: {e.Value} - {e.Why} [{e.Source}]");
        foreach (var s in Skipped)
            lines.Add($"[RynthAi]   passed over: {(s.Name.Length > 0 ? s.Name : $"0x{(uint)s.Id:X8}")} ({s.From}) - {s.Why}");
        return lines;
    }

    /// <summary>The export's JSON (resolver-contract.md). Non-ASCII characters are escaped.</summary>
    public string ToJson()
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteNumber("wcid", Wcid);
            w.WriteString("name", Name);
            w.WriteNumber("id", unchecked((uint)ObjectId));
            w.WriteBoolean("live", Live);
            w.WriteString("rule", Rule);
            w.WriteString("ruleFrom", RuleFrom);
            w.WriteStartArray("instead");
            foreach (string s in Instead) w.WriteStringValue(s);
            w.WriteEndArray();
            w.WriteStartArray("entries");
            foreach (var e in Entries)
            {
                w.WriteStartObject();
                w.WriteString("key", e.Key);
                w.WriteString("value", e.Value);
                w.WriteString("source", e.Source);
                w.WriteString("why", e.Why);
                if (!string.IsNullOrEmpty(e.From)) w.WriteString("from", e.From);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteStartArray("skipped");
            foreach (var s in Skipped)
            {
                w.WriteStartObject();
                w.WriteNumber("id", unchecked((uint)s.Id));
                w.WriteString("name", s.Name);
                w.WriteString("from", s.From);
                w.WriteString("why", s.Why);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }
}

/// <summary>
/// The applied rule by name alone, for the damage rows: ready-made JSON fields per monster name,
/// kept until a rule's name or expression (or the list's order) changes. <see cref="Sync"/> once
/// per export compares the list by reference; a name already answered then costs one lookup.
/// </summary>
internal sealed class MonsterRuleNameCache
{
    private readonly List<(MonsterRule Rule, string Name, string Expression, bool PicksOnly)> _seen = new();
    private readonly Dictionary<string, string> _byName = new(StringComparer.Ordinal);
    private const int MaxNames = 4096;

    private readonly object _gate = new();

    /// <summary>Bumped each time the rules turn out to have changed.</summary>
    public int Revision { get; private set; }
    /// <summary>Tests: names worked out (not answered from the cache).</summary>
    internal int Computed { get; private set; }

    public void Sync(IReadOnlyList<MonsterRule> rules)
    {
        lock (_gate) SyncLocked(rules);
    }

    private void SyncLocked(IReadOnlyList<MonsterRule> rules)
    {
        bool same = rules.Count == _seen.Count;
        for (int i = 0; same && i < _seen.Count; i++)
        {
            var (rule, name, expression, picksOnly) = _seen[i];
            MonsterRule now = rules[i];
            same = ReferenceEquals(rule, now) && ReferenceEquals(name, now.Name) && ReferenceEquals(expression, now.MatchExpression)
                   && picksOnly == MonsterPicks.IsPickRule(now);
        }
        if (same) return;
        _seen.Clear();
        for (int i = 0; i < rules.Count; i++) _seen.Add((rules[i], rules[i].Name, rules[i].MatchExpression, MonsterPicks.IsPickRule(rules[i])));
        _byName.Clear();
        Revision++;
    }

    /// <summary>"rule":..,"ruleFrom":..,["instead":[..],] for a monster of this name, each followed by a comma.</summary>
    public string Fields(IReadOnlyList<MonsterRule> rules, string monsterName)
    {
        lock (_gate) return FieldsLocked(rules, monsterName);
    }

    private string FieldsLocked(IReadOnlyList<MonsterRule> rules, string monsterName)
    {
        if (_byName.TryGetValue(monsterName, out string? cached)) return cached;
        Computed++;
        MonsterRule? rule = MonsterRuleMatch.Find(rules, monsterName, null);
        if (rule == null)
            for (int i = 0; i < rules.Count && rule == null; i++)
                if (MonsterRuleLabels.IsDefault(rules[i])) rule = rules[i];
        var sb = new StringBuilder();
        sb.Append("\"rule\":").Append(Quote(MonsterRuleLabels.Label(rule)))
          .Append(",\"ruleFrom\":\"").Append(MonsterRuleLabels.From(rule, monsterName)).Append("\",");
        var instead = MonsterRuleMatch.Instead(rules, monsterName, rule);
        if (instead.Count > 0)
        {
            sb.Append("\"instead\":[");
            for (int i = 0; i < instead.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(Quote(MonsterRuleLabels.Label(instead[i])));
            }
            sb.Append("],");
        }
        if (_byName.Count >= MaxNames) _byName.Clear();
        return _byName[monsterName] = sb.ToString();
    }

    private static string Quote(string s) => "\"" + JsonEncodedText.Encode(s).ToString() + "\"";
}
