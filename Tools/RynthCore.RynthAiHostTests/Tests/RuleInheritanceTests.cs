using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using RynthCore.Plugin.RynthAi;
using RynthCore.Plugin.RynthAi.LegacyUi;
using RynthCore.RynthAiHostTests.Fakes;
using RynthCore.RynthAiTests.Harness;

namespace RynthCore.RynthAiHostTests.Tests;

// Monsters rules that set only some fields: each field resolves on its own, most specific rule
// first, then the DEFAULT row.
internal static class RuleInheritanceTests
{
    public static void Register(Runner r)
    {
        r.Add("rule inheritance: each field comes from the most specific rule that sets it, else DEFAULT", PerField);
        r.Add("rule inheritance: an expression rule gives fields only while true, and none by name alone", Expressions);
        r.Add("rule inheritance: values that ask the DEFAULT row keep asking it", Deferred);
        r.Add("rule inheritance: unset fields show what they inherit, and a changed one becomes the rule's own", Kept);
        r.Add("rule inheritance: a panel without Set lists keeps them; one with them is believed", Panel);
        r.Add("rule inheritance: a value changed in the Monsters file counts as set", HandEdited);
        r.Add("rule slimming: a sample list keeps what every monster is given, and lets the rest go", SlimSample);
        r.Add("rule slimming: random lists give every monster the same values before and after", SlimRandom);
        r.Add("rule slimming: the file is backed up once, then written with its lists", SlimOnLoad);
    }

    private static MonsterRule Def() => new() { Name = "Default", Priority = 2, DamageType = "Auto", UseArc = true };

    private static MonsterRule Only(string name, params string[] set) => new() { Name = name, Set = set.ToList() };

    private static List<MonsterRule> Family()
    {
        var olthoi = Only("Olthoi", "DamageType", "Imperil");
        olthoi.DamageType = "Fire";
        olthoi.Imperil = true;
        var noble = Only("Olthoi Noble", "Priority");
        noble.Priority = 7;
        return new List<MonsterRule> { Def(), olthoi, noble };
    }

    private static void PerField()
    {
        var rules = Family();
        var r = MonsterRuleMatch.Find(rules, "Olthoi Noble", null)!;
        Check.Eq(r.Name, "Olthoi Noble", "the covering rule's name");
        Check.Eq((r.Priority, r.DamageType, r.Imperil, r.UseArc), (7, "Fire", true, true), "its own, the family's, the DEFAULT row's");
        Check.Eq(MonsterRuleFields.Origin(r, "Priority"), rules[2], "priority from the rule");
        Check.Eq(MonsterRuleFields.Origin(r, "DamageType"), rules[1], "damage type from the family");
        Check.Eq(MonsterRuleFields.Origin(r, "UseArc"), rules[0], "arc from DEFAULT");
        Check.True(ReferenceEquals(MonsterRuleMatch.Find(rules, "Olthoi Noble", null), r), "the same resolved rule again");

        rules[0].UseArc = false;
        rules[1].DamageType = "Cold";
        r = MonsterRuleMatch.Find(rules, "Olthoi Noble", null)!;
        Check.Eq((r.DamageType, r.UseArc), ("Cold", false), "a change above is followed");

        var worker = MonsterRuleMatch.Find(rules, "Olthoi Worker", null)!;
        Check.Eq((worker.Name, worker.Priority, worker.DamageType), ("Olthoi", 2, "Cold"), "another of the family");

        var whole = new MonsterRule { Name = "Olthoi Noble", Priority = 7 };
        rules[2] = whole;
        Check.True(ReferenceEquals(MonsterRuleMatch.Find(rules, "Olthoi Noble", null), whole), "a rule without a list sets everything");
    }

    private static void Expressions()
    {
        var rules = Family();
        var hurt = Only("Olthoi", "Priority", "Imperil");
        hurt.MatchExpression = "hurt";
        hurt.Priority = 9;
        hurt.Imperil = false;
        rules.Insert(1, hurt);
        var byName = MonsterRuleMatch.Find(rules, "Olthoi Worker", null)!;
        Check.Eq((byName.Priority, byName.Imperil), (2, true), "by name alone the conditional rule is skipped");
        var live = MonsterRuleMatch.Find(rules, "Olthoi Worker", _ => true)!;
        Check.Eq((live.Priority, live.Imperil, live.DamageType), (9, false, "Fire"), "true: its fields, the rest from the next");
        var noble = MonsterRuleMatch.Find(rules, "Olthoi Noble", _ => true)!;
        Check.Eq((noble.Priority, noble.Imperil), (7, false), "below a more specific rule it still beats an equal name lower down");
        var no = MonsterRuleMatch.Find(rules, "Olthoi Noble", _ => false)!;
        Check.Eq((no.Priority, no.Imperil), (7, true), "false: passed over");
    }

    private static void Deferred()
    {
        var rules = Family();
        rules[0].WeaponId = 55;
        rules[0].AttackPower = "Variable";
        rules[0].PreferredDamage = "Missile";
        rules[0].PetDamage = "Cold";
        var r = MonsterRuleMatch.Find(rules, "Olthoi Noble", null)!;
        Check.Eq((r.WeaponId, r.AttackPower, r.PreferredDamage, r.PetDamage, r.OffhandId), (0, "Default", "Auto", "PAuto", 0),
            "combat reads the DEFAULT row for these itself");
        rules[1].Set!.Add("WeaponId");
        rules[1].WeaponId = 77;
        r = MonsterRuleMatch.Find(rules, "Olthoi Noble", null)!;
        Check.Eq(r.WeaponId, 77, "a family rule's weapon is inherited");
        rules[2].Set!.Add("WeaponId");
        r = MonsterRuleMatch.Find(rules, "Olthoi Noble", null)!;
        Check.Eq(r.WeaponId, 0, "unless the rule sets none");
    }

    private static void Kept()
    {
        var rules = Family();
        MonsterRuleFields.Materialize(rules);
        MonsterRule noble = rules[2];
        Check.Eq((noble.DamageType, noble.Imperil, noble.UseArc), ("Fire", true, true), "the unset fields show what they inherit");
        Check.Eq(string.Join(",", noble.Set!), "Priority", "and stay unset");

        rules[0].UseArc = false;
        MonsterRuleFields.Materialize(rules);
        Check.Eq((noble.UseArc, string.Join(",", noble.Set!)), (false, "Priority"), "DEFAULT changed: followed, still unset");

        noble.UseArc = true;   // edited in place
        Check.True(MonsterRuleMatch.Find(rules, "Olthoi Noble", null)!.UseArc, "an edit counts at once");
        MonsterRuleFields.Materialize(rules);
        Check.Eq(string.Join(",", noble.Set!), "Priority,UseArc", "and is the rule's own from then on");

        string json = JsonSerializer.Serialize(rules, RynthAiJsonContext.Default.MonsterRuleList);
        var back = JsonSerializer.Deserialize(json, RynthAiJsonContext.Default.MonsterRuleList)!;
        Check.Eq(string.Join(",", back[2].Set!), "Priority,UseArc", "the list is saved");
        Check.True(back[0].Set == null, "a rule without one stays without");
        using var doc = JsonDocument.Parse(json);
        Check.False(doc.RootElement[0].TryGetProperty("Set", out _), "and writes no key");
    }

    // ── Slimming ─────────────────────────────────────────────────────────────

    private static List<MonsterRule> Copy(List<MonsterRule> rules) => JsonSerializer.Deserialize(
        JsonSerializer.Serialize(rules, RynthAiJsonContext.Default.MonsterRuleList), RynthAiJsonContext.Default.MonsterRuleList)!;

    /// <summary>The fields (by name) some monster is given differently by the two lists.</summary>
    private static List<string> Differences(List<MonsterRule> before, List<MonsterRule> after, IEnumerable<string> monsters)
    {
        var differ = new SortedSet<string>(StringComparer.Ordinal);
        var worlds = new List<Func<MonsterRule, bool>?> { null, _ => true, _ => false,
            r => r.MatchExpression.Length % 2 == 0, r => r.MatchExpression.Length % 2 == 1, r => r.MatchExpression.EndsWith('1') };
        foreach (string monster in monsters)
            foreach (var world in worlds)
            {
                MonsterRule was = MonsterRuleMatch.Find(before, monster, world) ?? before.First(MonsterRuleLabels.IsDefault);
                MonsterRule now = MonsterRuleMatch.Find(after, monster, world) ?? after.First(MonsterRuleLabels.IsDefault);
                if (!was.Name.Equals(now.Name, StringComparison.OrdinalIgnoreCase)) differ.Add("rule");
                foreach (var f in MonsterRuleFields.All)
                    if (!f.Same(was, now)) differ.Add(f.Name);
            }
        return differ.ToList();
    }

    /// <summary>Every rule's own name, every two names together, and each with a word around it.</summary>
    private static IEnumerable<string> MonstersFor(List<MonsterRule> rules)
    {
        var names = rules.Select(r => r.Name).Where(n => n.Length > 0).Distinct().ToList();
        yield return "Nothing Anyone Names";
        foreach (string a in names)
        {
            yield return a;
            yield return "Elder " + a + " Guard";
            foreach (string b in names) yield return a + " " + b;
        }
    }

    private static List<MonsterRule> Sample() => new()
    {
        new() { Name = "Default", Priority = 2, UseArc = true, AttackPower = "Variable" },
        new() { Name = "Olthoi", Priority = 2, UseArc = true, DamageType = "Fire", Imperil = true },
        new() { Name = "Olthoi Noble", Priority = 7, UseArc = true, DamageType = "Fire", Imperil = true, PreferredDamage = "Missile" },
        new() { Name = "Drudge", Priority = 2, UseArc = true, GravityWell = true, WeaponId = 41, OffhandId = 4 },
        new() { Name = "Wisp", Priority = 2, UseArc = false },
        new() { Name = "", MatchExpression = "hurt", Priority = 9, UseArc = true },
    };

    private static void SlimSample()
    {
        var rules = Sample();
        var before = Copy(rules);
        int dropped = MonsterRuleFields.Slim(rules);
        Check.True(dropped > 40, "fields let go: " + dropped);
        Check.Eq(rules[0].RulesSchema, MonsterRuleFields.Schema, "the list's version");
        Check.True(rules[0].Set == null, "DEFAULT sets everything");
        Check.Eq(string.Join(" | ", Differences(before, rules, MonstersFor(before))), "", "every monster is given what it was");

        var noble = rules[2].Set!;
        Check.True(noble.Contains("Priority") && noble.Contains("PreferredDamage"), "what differs stays: " + string.Join(",", noble));
        Check.False(noble.Contains("Vuln") || noble.Contains("AttackPower") || noble.Contains("Broadside"), "what matches is let go: " + string.Join(",", noble));
        Check.True(noble.Contains("GravityWell"), "kept: a Drudge could rank below it with another value");
        Check.True(noble.Contains("OffhandId") && noble.Contains("WeaponId"), "the same for the values that ask DEFAULT");
        Check.True(noble.Contains("Priority") && rules[3].Set!.Contains("Priority"), "kept: the expression rule below says 9");

        rules[0].Broadside = true;
        Check.True(MonsterRuleMatch.Find(rules, "Wisp", null)!.Broadside, "a later DEFAULT change reaches a slimmed rule");
        Check.Eq(MonsterRuleFields.Slim(rules), 0, "slimming again lets nothing more go");

        string? folder = Environment.GetEnvironmentVariable("RYNTHAI_RULE_SAMPLES");
        if (folder == null) return;
        int files = 0, of = 0;
        foreach (string file in Directory.GetFiles(folder, "*.json", SearchOption.AllDirectories))
        {
            var real = JsonSerializer.Deserialize(File.ReadAllText(file), RynthAiJsonContext.Default.MonsterRuleList)!;
            var was = Copy(real);
            of += MonsterRuleFields.Slim(real);
            Check.Eq(string.Join(" | ", Differences(was, real, MonstersFor(was))), "", $"sample file {++files}");
            Check.Eq(string.Join(" | ", Differences(was, Copy(real), MonstersFor(was))), "", $"sample file {files}, saved and read back");
        }
        Console.WriteLine($"          ({files} sample files from RYNTHAI_RULE_SAMPLES: {of} fields let go)");
    }

    private static void SlimRandom()
    {
        var random = new Random(1205);
        string[] names = { "", "a", "b", "ab", "bc", "abc", "cab" };
        var monsters = new List<string> { "" };
        for (int length = 0, from = 0; length < 5; length++)
        {
            int to = monsters.Count;
            for (; from < to; from++)
                foreach (char c in "abc") monsters.Add(monsters[from] + c);
        }
        monsters.RemoveAt(0);
        T Pick<T>(params T[] of) => random.Next(3) == 0 ? of[random.Next(of.Length)] : of[0];
        MonsterRule Make(string name) => new()
        {
            Name = name, MatchExpression = name.Length == 0 || random.Next(4) == 0 ? Pick("e0", "e11", "e222") : "",
            Priority = Pick(1, 2, 3), DamageType = Pick("Auto", "Fire"), WeaponId = Pick(0, 7, 8), OffhandId = Pick(0, 4),
            PreferredDamage = Pick("Auto", "Missile"), UseArc = Pick(false, true), PetDamage = Pick("PAuto", "Cold"),
            Kite = Pick("Default", "PullAway"), CustomDebuffs = Pick("", "x"),
        };
        int dropped = 0;
        var failures = new List<string>();
        for (int round = 0; round < 150; round++)
        {
            var rules = new List<MonsterRule> { Make("x") };
            rules[0].Name = "Default";
            rules[0].MatchExpression = "";
            for (int i = random.Next(1, 7); i > 0; i--) rules.Add(Make(names[random.Next(names.Length)]));
            var before = Copy(rules);
            dropped += MonsterRuleFields.Slim(rules);
            var differ = Differences(before, rules, monsters);
            if (differ.Count > 0) failures.Add($"round {round}: {string.Join(",", differ)}");
        }
        Check.Eq(string.Join(" | ", failures.Take(5)), "", "no monster is given anything else");
        Check.True(dropped > 1000, "and plenty is let go: " + dropped);
    }

    private static void SlimOnLoad()
    {
        string folder = Path.Combine(Program.TempRoot, "rule-slim");
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        Directory.CreateDirectory(folder);
        string old = LegacyDashboardRenderer.MonstersBase;
        try
        {
            LegacyDashboardRenderer.MonstersBase = folder;
            FakeHost.Reset();
            var dash = new LegacyDashboardRenderer(FakeHost.Create());
            var s = dash.Settings;
            s.MonsterRules = Sample();
            void Set(string field, object value) =>
                typeof(LegacyDashboardRenderer).GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(dash, value);
            Set("_charFolder", Path.Combine(folder, "Tester"));
            Set("_profileLoaded", true);
            string file = Path.Combine(folder, "Tester.json");
            string original = JsonSerializer.Serialize(Sample(), RynthAiJsonContext.Default.MonsterRuleList);
            File.WriteAllText(file, original);

            dash.UpgradeMonsterRules();
            var backups = Directory.GetFiles(folder, "Tester.json.bak-*");
            Check.Eq(backups.Length, 1, "one backup");
            Check.Eq(File.ReadAllText(backups[0]), original, "of the file as it was");
            var written = JsonSerializer.Deserialize(File.ReadAllText(file), RynthAiJsonContext.Default.MonsterRuleList)!;
            Check.True(written[0].RulesSchema == MonsterRuleFields.Schema && written[1].Set != null, "the file now has the lists");

            dash.UpgradeMonsterRules();
            Check.Eq(Directory.GetFiles(folder, "Tester.json.bak-*").Length, 1, "and is left alone from then on");
        }
        finally { LegacyDashboardRenderer.MonstersBase = old; }
    }

    private static LegacyDashboardRenderer Dash(LegacyUiSettings s)
    {
        var dash = (LegacyDashboardRenderer)RuntimeHelpers.GetUninitializedObject(typeof(LegacyDashboardRenderer));
        void Set(string field, object value) =>
            typeof(LegacyDashboardRenderer).GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(dash, value);
        Set("_profileLoaded", true);
        Set("_settings", s);
        return dash;
    }

    private static void Panel()
    {
        var s = new LegacyUiSettings { MonsterRules = Family() };
        MonsterRuleFields.Materialize(s.MonsterRules);
        var dash = Dash(s);
        string sent = dash.BuildMonstersJson();
        Check.True(sent.Contains("\"Set\""), "the lists are sent");

        // An engine that doesn't know them: the same rules back, one value changed, no "Set".
        var old = JsonSerializer.Deserialize(sent, RynthAiJsonContext.Default.MonstersBridgePayload)!;
        foreach (var r in old.Rules) r.Set = null;
        old.Rules[0].UseArc = false;
        old.Rules[2].Broadside = true;
        string plain = JsonSerializer.Serialize(old, RynthAiJsonContext.Default.MonstersBridgePayload);
        Check.False(plain.Contains("\"Set\""), "no list in what it sends");
        dash.ApplyMonstersJson(plain);
        MonsterRule noble = s.MonsterRules[2];
        Check.Eq(string.Join(",", noble.Set!), "Priority,Broadside", "the list is kept, with the changed field");
        Check.Eq((noble.DamageType, noble.UseArc), ("Fire", false), "the DEFAULT change reaches the unset field");

        // One that knows them clears a field by leaving it out of the list.
        var knows = JsonSerializer.Deserialize(dash.BuildMonstersJson(), RynthAiJsonContext.Default.MonstersBridgePayload)!;
        knows.Rules[2].Set = new List<string>();
        dash.ApplyMonstersJson(JsonSerializer.Serialize(knows, RynthAiJsonContext.Default.MonstersBridgePayload));
        noble = s.MonsterRules[2];
        Check.Eq((noble.Priority, noble.Broadside, noble.Set!.Count), (2, false, 0), "cleared: inherited again");

        // And one that sends back a changed value without naming it: the value is the player's.
        // Values it only echoes, and a changed DEFAULT row beside them, name nothing.
        var edited = JsonSerializer.Deserialize(dash.BuildMonstersJson(), RynthAiJsonContext.Default.MonstersBridgePayload)!;
        edited.Rules[2].Priority = 7;
        edited.Rules[0].Imperil = !edited.Rules[0].Imperil;
        string sentBack = JsonSerializer.Serialize(edited, RynthAiJsonContext.Default.MonstersBridgePayload);
        Check.True(sentBack.Contains("\"Set\""), "a sender that knows the lists");
        dash.ApplyMonstersJson(sentBack);
        noble = s.MonsterRules[2];
        Check.Eq(string.Join(",", noble.Set!), "Priority", "the edited field joins the list");
        Check.Eq((noble.Priority, noble.Imperil), (7, s.MonsterRules[0].Imperil), "it stays, and the echoed ones follow DEFAULT");
    }

    private static void HandEdited()
    {
        string folder = Path.Combine(Program.TempRoot, "rule-hand-edit");
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        Directory.CreateDirectory(folder);
        string oldBase = LegacyDashboardRenderer.MonstersBase;
        try
        {
            LegacyDashboardRenderer.MonstersBase = folder;
            FakeHost.Reset();
            var dash = new LegacyDashboardRenderer(FakeHost.Create());
            var s = dash.Settings;
            s.MonsterRules = new List<MonsterRule>
            {
                new() { Name = "Default", RulesSchema = MonsterRuleFields.Schema },
                new() { Name = "Drudge", DamageType = "Fire", Set = new List<string> { "DamageType" } },
            };
            void Set(string field, object value) =>
                typeof(LegacyDashboardRenderer).GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(dash, value);
            Set("_charFolder", Path.Combine(folder, "Tester"));
            Set("_profileLoaded", true);
            dash.SaveMonsterRules();
            string file = dash.MonsterRulesFile;

            var rules = JsonSerializer.Deserialize(File.ReadAllText(file), RynthAiJsonContext.Default.MonsterRuleList)!;
            rules[1].Priority = 5;               // typed into the file; "Set" left as it was
            File.WriteAllText(file, JsonSerializer.Serialize(rules, RynthAiJsonContext.Default.MonsterRuleList));
            Set("_monsterFileChanged", true);
            dash.TickMonsterReload();
            Check.Eq(s.MonsterRules[1].Priority, 5, "the edit is read");
            Check.Eq(string.Join(",", s.MonsterRules[1].Set!), "DamageType,Priority", "and the field is the rule's own now");
            s.MonsterRules[0].Priority = 2;
            dash.SaveMonsterRules();
            Check.Eq(s.MonsterRules[1].Priority, 5, "a later DEFAULT change doesn't take it back");
        }
        finally { LegacyDashboardRenderer.MonstersBase = oldBase; }
    }
}
