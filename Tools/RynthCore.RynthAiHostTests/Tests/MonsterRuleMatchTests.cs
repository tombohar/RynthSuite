using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using RynthCore.Plugin.RynthAi;
using RynthCore.Plugin.RynthAi.LegacyUi;
using RynthCore.PluginCore;
using RynthCore.RynthAiHostTests.Fakes;
using RynthCore.RynthAiTests.Harness;

namespace RynthCore.RynthAiHostTests.Tests;

// Which Monsters rule covers a monster (report c-monster-rule-matching, 9dff). Combat took the first
// rule in the list whose name was part of the monster's, so a short rule high in the list ("Drudge")
// covered every monster a later, more exact rule was written for. Now the most specific name wins:
// exact, then longest, then list order; /ra equipfor and the pet choice ask the same question.
internal static class MonsterRuleMatchTests
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    private const uint Player = 0x50000E31;
    private const uint Mob = 0x80340010;
    private const uint ShortWeapon = 0x80340001, ExactWeapon = 0x80340002, DefaultWeapon = 0x80340003;
    private const uint Lb = 0xA9B40000;

    public static void Register(Runner r)
    {
        r.Add("monster rules: the exact name beats a name found in it, wherever each is in the list", ExactWins);
        r.Add("monster rules: of two names found in the monster's, the longer wins; equal lengths keep list order", LongerWins);
        r.Add("monster rules: a rule with an expression applies only while it is true; with no monster to judge, never", Expressions);
        r.Add("monster rules: an expression with no name ranks below every named rule", NamelessExpression);
        r.Add("monster rules: no rule matches: none of its own (the DEFAULT row is the caller's fallback)", NoneMatches);
        r.Add("monster rules: combat applies the most specific rule, judging expressions, else Default", CombatLookup);
        r.Add("monster rules: /ra equipfor wields the gear of the rule combat would apply", EquipFor);
    }

    private static List<MonsterRule> Rules(params MonsterRule[] r)
    {
        var list = new List<MonsterRule> { new() { Name = "Default" } };
        list.AddRange(r);
        return list;
    }

    private static MonsterRule Rule(string name, string expression = "", string category = "") =>
        new() { Name = name, MatchExpression = expression, Category = category.Length > 0 ? category : name };

    private static string Pick(List<MonsterRule> rules, string monster, Func<MonsterRule, bool>? expressionTrue = null) =>
        MonsterRuleMatch.Find(rules, monster, expressionTrue)?.Category ?? "(none)";

    private static void ExactWins()
    {
        var shortFirst = Rules(Rule("Drudge"), Rule("Drudge Skulker"));
        Check.Eq(Pick(shortFirst, "Drudge Skulker"), "Drudge Skulker", "the exact rule, listed after the shorter one");
        Check.Eq(Pick(Rules(Rule("Drudge Skulker"), Rule("Drudge")), "Drudge Skulker"), "Drudge Skulker", "and listed before it");
        Check.Eq(Pick(shortFirst, "drudge skulker"), "Drudge Skulker", "names compare without case");
        Check.Eq(Pick(shortFirst, "Drudge Slinker"), "Drudge", "a monster the exact rule doesn't name: the short one");
    }

    private static void LongerWins()
    {
        var rules = Rules(Rule("Drudge"), Rule("Elder Drudge"));
        Check.Eq(Pick(rules, "Elder Drudge Skulker"), "Elder Drudge", "the longer name, though listed second");
        var tie = Rules(Rule("Elder"), Rule("Slink"));
        Check.Eq(Pick(tie, "Elder Slinker"), "Elder", "equal lengths: the higher in the list");
        Check.Eq(Pick(Rules(Rule("Slink"), Rule("Elder")), "Elder Slinker"), "Slink", "and the other way round");
        var same = Rules(Rule("Drudge", category: "first"), Rule("drudge", category: "second"));
        Check.Eq(Pick(same, "Drudge Skulker"), "first", "the same name twice: the first");
    }

    private static void Expressions()
    {
        var rules = Rules(Rule("Drudge"), Rule("Drudge Skulker", "x", "when x"));
        Check.Eq(Pick(rules, "Drudge Skulker", _ => true), "when x", "true: the more specific rule");
        Check.Eq(Pick(rules, "Drudge Skulker", _ => false), "Drudge", "false: skipped");
        Check.Eq(Pick(rules, "Drudge Skulker"), "Drudge", "no monster to judge it against: skipped");
        Check.Eq(Pick(Rules(Rule("Banderling", "x")), "Drudge Skulker", _ => true), "(none)", "true, but the name isn't the monster's");
        var twice = Rules(Rule("Drudge", "x", "conditional"), Rule("Drudge", category: "plain"));
        Check.Eq(Pick(twice, "Drudge Skulker", _ => true), "conditional", "same name: list order while true");
        Check.Eq(Pick(twice, "Drudge Skulker", _ => false), "plain", "and the plain one while false");
        var judged = new List<string>();
        Pick(Rules(Rule("Drudge Skulker", category: "exact"), Rule("Drudge", "x")), "Drudge Skulker", rule => { judged.Add(rule.Name); return true; });
        Check.Eq(judged.Count, 0, "an expression that could not win is not evaluated");
    }

    private static void NamelessExpression()
    {
        var rules = Rules(Rule("", "x", "any"), Rule("Drudge"));
        Check.Eq(Pick(rules, "Drudge Skulker", _ => true), "Drudge", "the named rule, though listed after");
        Check.Eq(Pick(rules, "Banderling", _ => true), "any", "no named match: the expression rule");
        Check.Eq(Pick(rules, "Banderling", _ => false), "(none)", "false: nothing");
        Check.Eq(Pick(Rules(Rule("", "x", "one"), Rule("", "y", "two")), "Banderling", _ => true), "one", "two of them: list order");
        Check.Eq(Pick(Rules(new MonsterRule { Name = "", Category = "blank" }), "Banderling", _ => true), "(none)",
                 "a rule with neither name nor expression covers nothing");
    }

    private static void NoneMatches()
    {
        Check.Eq(Pick(Rules(Rule("Banderling")), "Drudge Skulker", _ => true), "(none)", "no name in it");
        Check.Eq(Pick(Rules(), "Default", _ => true), "(none)", "the DEFAULT row is never returned, even for a monster so named");
    }

    private static void CombatLookup()
    {
        FakeHost.Reset();
        Place(Player, "Me", 96, creature: false);
        Place(Mob, "Drudge Skulker", 99, creature: true);
        FakeHost.PlayerPose = (Lb | 0x1C, 96f, 96f, 0f);
        var s = new LegacyUiSettings { CurrentState = "Boss" };
        s.MonsterRules = Rules(Rule("Drudge"), Rule("Drudge Skulker", "metastate==Boss", "boss"));
        var host = FakeHost.Create(Player);
        var cache = FakeHost.MakeCache(host, Player, new[] { Mob });
        var combat = new CombatManager(host, s, cache);
        combat.SetPlayerId(Player);
        WorldObject mob = cache[unchecked((int)Mob)]!;
        MethodInfo get = typeof(CombatManager).GetMethod("GetRuleForTarget", Any)!;
        string Applied() => ((MonsterRule)get.Invoke(combat, new object[] { mob })!).Category;

        Check.Eq(Applied(), "boss", "the meta state is Boss: the exact rule");
        s.CurrentState = "Hunt";
        Check.Eq(Applied(), "Drudge", "another state: the shorter rule");
        s.MonsterRules = Rules(Rule("Banderling"));
        Check.Eq(((MonsterRule)get.Invoke(combat, new object[] { mob })!).Name, "Default", "no rule matches: Default");
        Check.Null(combat.OwnRuleFor(mob, mob.Name), "and none of its own");
    }

    private static void EquipFor()
    {
        FakeHost.Reset();
        FakeHost.WeaponCalls = true;
        FakeHost.PlayerIdValue = Player;
        Place(Player, "Me", 96, creature: false);
        Place(Mob, "Drudge Skulker", 99, creature: true);
        FakeHost.PlayerPose = (Lb | 0x1C, 96f, 96f, 0f);
        foreach (var (id, name) in new[] { (ShortWeapon, "Short Sword"), (ExactWeapon, "Long Sword"), (DefaultWeapon, "Dirk") })
        {
            FakeHost.Names[id] = name;
            FakeHost.Containers[id] = Player;
            FakeHost.ItemTypes[id] = 0x1;
        }
        var s = new LegacyUiSettings();
        var host = FakeHost.Create(Player);
        var plugin = new RynthAiPlugin();
        typeof(RynthPluginBase).GetMethod("Attach", Any)!.Invoke(plugin, new object[] { FakeHost.LastApi });
        var dash = (LegacyDashboardRenderer)RuntimeHelpers.GetUninitializedObject(typeof(LegacyDashboardRenderer));
        typeof(LegacyDashboardRenderer).GetField("_settings", Any)!.SetValue(dash, s);
        var cache = new WorldObjectCache(host);
        cache.SetPlayerId(Player);
        foreach (uint id in new[] { ShortWeapon, ExactWeapon, DefaultWeapon }) cache.OnCreateObject(id);
        cache.Tick();
        _ = cache[unchecked((int)Mob)];
        var combat = new CombatManager(host, s, cache);
        combat.SetPlayerId(Player);
        void Set(string f, object v) => typeof(RynthAiPlugin).GetField(f, Any)!.SetValue(plugin, v);
        Set("_dashboard", dash);
        Set("_objectCache", cache);
        Set("_combatManager", combat);

        uint Wielded(string monster)
        {
            FakeHost.Uses.Clear();
            typeof(RynthAiPlugin).GetMethod("HandleEquipForCommand", Any)!
                .Invoke(plugin, new object[] { ("/ra equipfor " + monster).Split(' ') });
            Check.True(FakeHost.Uses.Count <= 1, "one weapon at most");
            return FakeHost.Uses.Count == 0 ? 0u : FakeHost.Uses[0];
        }

        var def = new MonsterRule { Name = "Default", WeaponId = unchecked((int)DefaultWeapon) };
        var shorter = new MonsterRule { Name = "Drudge", WeaponId = unchecked((int)ShortWeapon) };
        var exact = new MonsterRule { Name = "Drudge Skulker", WeaponId = unchecked((int)ExactWeapon) };
        s.MonsterRules = new List<MonsterRule> { def, shorter, exact };
        Check.Eq(Wielded("Drudge Skulker"), ExactWeapon, "the exact rule");
        Check.Eq(Wielded("Drudge Slinker"), ShortWeapon, "a monster only the short rule names");
        Check.Eq(Wielded("Banderling"), DefaultWeapon, "no rule: Default");

        exact.MatchExpression = "range<50";
        Check.Eq(Wielded("Drudge Skulker"), ExactWeapon, "its expression is true for the Skulker 3 m off");
        exact.MatchExpression = "range>50";
        Check.Eq(Wielded("Drudge Skulker"), ShortWeapon, "false: passed over (before: the rule was taken whatever its expression said)");
        exact.Name = "Pyre Skeleton";
        exact.MatchExpression = "true";
        Check.Eq(Wielded("Pyre Skeleton"), DefaultWeapon, "no such monster around: its expression can't be judged, so Default");

        // A pick must be in the Items list, as in combat: else the next level, and chat says why.
        string Said() => string.Join(" | ", FakeHost.Chat);
        def.RulesSchema = MonsterPicks.Schema;   // the picks are in the rules
        shorter.WeaponPick = unchecked((int)ExactWeapon);
        shorter.Name = "Drudge Slinker";
        FakeHost.Chat.Clear();
        Check.Eq(Wielded("Drudge Slinker"), ShortWeapon, "the pick isn't listed: the rule's own weapon");
        Check.True(Said().Contains("Long Sword") && Said().Contains("not in the Items list"), "and chat says why: " + Said());
        s.ItemRules.Add(new ItemRule { Id = unchecked((int)ExactWeapon), Name = "Long Sword" });
        FakeHost.Chat.Clear();
        Check.Eq(Wielded("Drudge Slinker"), ExactWeapon, "listed: the pick");
        Check.True(!Said().Contains("passed over"), "nothing was passed over: " + Said());

        // The default pick too: unlisted, the Default row's weapon.
        def.WeaponPick = unchecked((int)ShortWeapon);
        FakeHost.Chat.Clear();
        Check.Eq(Wielded("Banderling"), DefaultWeapon, "the default pick isn't listed: the Default row's weapon");
        Check.True(Said().Contains("the default pick") && Said().Contains("not in the Items list"), "said: " + Said());

        // A weapon that isn't carried is passed over the same way.
        shorter.WeaponPick = null;
        shorter.WeaponId = unchecked((int)0x80340099);
        Check.Eq(Wielded("Drudge Slinker"), DefaultWeapon, "the rule's weapon isn't carried: on to the Default row's");

        // An off-hand pick that isn't listed isn't wielded either.
        shorter.WeaponId = unchecked((int)ShortWeapon);
        shorter.OffhandPick = unchecked((int)ExactWeapon);
        s.ItemRules.Clear();
        FakeHost.Chat.Clear();
        Check.Eq(Wielded("Drudge Slinker"), ShortWeapon, "the weapon only");
        Check.True(Said().Contains("Damage tab offhand") && Said().Contains("not in the Items list"), "said: " + Said());
    }

    private static void Place(uint id, string name, float y, bool creature)
    {
        FakeHost.Names[id] = name;
        FakeHost.Positions[id] = (Lb | 0x1C, 96f, y, 0f);
        if (creature) FakeHost.ItemTypes[id] = 0x10;
    }
}
