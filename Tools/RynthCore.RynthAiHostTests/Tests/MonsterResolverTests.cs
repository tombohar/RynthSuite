using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using RynthCore.Loot;
using RynthCore.Plugin.RynthAi;
using RynthCore.Plugin.RynthAi.CreatureData;
using RynthCore.Plugin.RynthAi.LegacyUi;
using RynthCore.PluginCore;
using RynthCore.PluginSdk;
using RynthCore.RynthAiHostTests.Fakes;
using RynthCore.RynthAiTests.Harness;

namespace RynthCore.RynthAiHostTests.Tests;

// The monster resolver (CombatManager.Resolver.cs): the same answers combat gets, each with where
// it came from and why, and asking changes nothing.
internal static class MonsterResolverTests
{
    private const uint Player = 0x50000C01, Monster = 0x80001001, Wcid = 616161;
    private const uint Lightning = 0x80000601, Fire = 0x80000602, Shield = 0x80000603, Unlisted = 0x80000604;
    private const uint FireEssence = 0x80000611, FrostEssence = 0x80000612;
    private const uint STypeCreature = 31, STypeLife = 33, STypeVoid = 43, STypeWar = 34;
    private static readonly BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    public static void Register(Runner r)
    {
        r.Add("monster resolver: the weapon and its level are combat's, in ComputePlan's order", WeaponLevels);
        r.Add("monster resolver: weapons passed over say why, and asking logs and marks nothing", SkippedWeapons);
        r.Add("monster resolver: by name no expression is judged; a live monster's true condition applies", ByNameAndLive);
        r.Add("monster resolver: off hand, preferred damage, power, kite and shapes say which level gave them", Levels);
        r.Add("monster resolver: each ticked debuff names its spell, or why none will be cast", Debuffs);
        r.Add("monster resolver: the pet entry follows the summoner's order", Pets);
        r.Add("monster resolver: an inherited value names the rule it came from", Inherited);
        r.Add("monster resolver: the JSON and the chat lines carry the closed keys and sources", JsonAndChat);
        r.Add("monster rules by name: worked out once per name until a rule's name or expression changes", NameCache);
        r.Add("monster resolver: /ra why <name> prints the decision, with the wcid the Damage tab knows", WhyByName);
        r.Add("monster resolver: the panel's question is answered on the tick, and the damage rows name their rule", PanelExports);
    }

    internal sealed class Rig
    {
        public readonly LegacyUiSettings S = new()
        {
            MinSkillLevelTier1 = 0, MinSkillLevelTier2 = 50, MinSkillLevelTier3 = 100, MinSkillLevelTier4 = 150,
            MinSkillLevelTier5 = 200, MinSkillLevelTier6 = 300, MinSkillLevelTier7 = 350, MinSkillLevelTier8 = 500,
        };
        public readonly CombatManager C;
        public readonly PetManager Pet;
        public readonly MonsterDamageStore Store = new();
        public readonly MonsterRule Default = new() { Name = "Default" };

        public Rig(params string[] knownSpells)
        {
            FakeHost.Reset();
            FakeHost.WeaponCalls = true;
            foreach (string n in knownSpells)
                foreach (var row in SpellTable.Named(n)) FakeHost.Spellbook.Add((uint)row.Id);
            FakeHost.Skills[(Player, STypeCreature)] = (400, 3);
            FakeHost.Skills[(Player, STypeLife)] = (400, 3);
            FakeHost.Skills[(Player, STypeWar)] = (400, 3);
            FakeHost.Skills[(Player, STypeVoid)] = (0, 1);
            Item(Lightning, "Storm Wand", 0x8000);
            FakeHost.Ints[(Lightning, 45)] = 0x40;
            Item(Fire, "Fire Wand", 0x8000);
            FakeHost.Ints[(Fire, 18)] = 0x20;
            Item(Unlisted, "Spare Wand", 0x8000);
            FakeHost.Ints[(Unlisted, 18)] = 0x20;
            Item(Shield, "Kite Shield", 0x2);
            FakeHost.Ints[(Shield, 9)] = 0x00200000;
            FakeHost.Ints[(Shield, 51)] = 4;
            Item(FireEssence, "Fire Moar Essence (50)", 0x80);
            Item(FrostEssence, "Frost Moar Essence (50)", 0x80);
            FakeHost.Wcids[Monster] = Wcid;
            var host = FakeHost.Create(Player);
            var cache = FakeHost.MakeCache(host, Player, new[] { Lightning, Fire, Unlisted, Shield, FireEssence, FrostEssence });
            C = new CombatManager(host, S, cache);
            C.SetPlayerId(Player);
            C.SetDamageStores(null, Store);
            var skills = new CharacterSkills(host);
            skills.SetPlayerId(Player);
            C.SetCharacterSkills(skills);
            var sm = new SpellManager(host, S);
            sm.InitializeNatively();
            sm.SetCharacterSkills(skills);
            sm.RefreshKnownSpells();
            C.SetSpellManager(sm);
            C.CanCastOverride = e => e != "Nether";
            C.InHandOverride = () => unchecked((int)Lightning);
            Pet = new PetManager(host, S, cache, C, null);
            C.PetDecision = Pet.DescribeFor;
            S.ItemRules = new List<ItemRule>
            {
                new() { Id = unchecked((int)Lightning), Name = "Storm Wand", Element = "Lightning", ElementSource = "properties" },
                new() { Id = unchecked((int)Fire), Name = "Fire Wand", Element = "Fire", ElementSource = "properties" },
                new() { Id = unchecked((int)Shield), Name = "Kite Shield", Action = WeaponList.ShieldAction },
            };
            S.MonsterRules = new List<MonsterRule> { Default };
            FakeHost.Logs.Clear();
            FakeHost.Chat.Clear();
        }

        private static void Item(uint id, string name, uint itemType)
        {
            FakeHost.Names[id] = name;
            FakeHost.ItemTypes[id] = itemType;
            FakeHost.Containers[id] = Player;
        }

        public MonsterRule Add(MonsterRule r) { S.MonsterRules.Add(r); return r; }
        public MonsterDecision Ask(string name = "Test Dummy") => C.ResolveMonster(name, Wcid);
    }

    private static void Is(MonsterDecision d, string key, string value, string source, string what)
    {
        var e = d.Get(key);
        Check.Eq($"{e.Value} [{e.Source}]", $"{value} [{source}]", $"{what} ({e.Why})");
    }

    private static void WeaponLevels()
    {
        var rig = new Rig();
        var rule = rig.Add(new MonsterRule { Name = "Dummy" });
        void Same(string value, string source, string what)
        {
            var d = rig.Ask();
            Is(d, DecisionKey.Weapon, value, source, what);
            var combat = rig.C.PlanFor(new WorldObject(unchecked((int)Monster), "Test Dummy", AcObjectClass.Monster), rule);
            Check.Eq(FakeHost.Names[unchecked((uint)combat.WeaponId)], value, what + ": combat's own plan");
            rig.C.GetType().GetField("_planCache", Any)!.SetValue(rig.C, null);
        }

        Same("Storm Wand", DecisionSource.Auto, "nothing set, weakness unknown: the wand in hand");
        rule.DamageType = "Fire";
        Same("Fire Wand", DecisionSource.NameRule, "the rule's damage type");
        Is(rig.Ask(), DecisionKey.Element, "Fire", DecisionSource.NameRule, "and its element");
        rule.DamageType = "Auto";
        rig.Default.WeaponId = unchecked((int)Fire);
        Same("Fire Wand", DecisionSource.DefaultRule, "the Default row's weapon");
        rig.Store.SetDefaultWeapon(Lightning);
        Same("Storm Wand", DecisionSource.StoredDefault, "the Damage tab's DEFAULT weapon over it");
        rule.WeaponId = unchecked((int)Fire);
        Same("Fire Wand", DecisionSource.NameRule, "the rule's weapon over both");
        rule.Name = "Test Dummy";
        Same("Fire Wand", DecisionSource.OwnRule, "an exact-name rule is the monster's own");
        rig.Store.SetManualWeapon(Wcid, Lightning);
        Same("Storm Wand", DecisionSource.Pick, "the Damage tab pick over all");
        var d = rig.Ask();
        Is(d, DecisionKey.Element, "Lightning", DecisionSource.Pick, "the element goes with the pick");
        Is(d, DecisionKey.Rule, "Test Dummy", DecisionSource.OwnRule, "the rule");
    }

    private static void Inherited()
    {
        var rig = new Rig();
        rig.Default.AttackPower = "Variable";
        rig.Add(new MonsterRule { Name = "Dummy", DamageType = "Fire", WeaponId = unchecked((int)Fire), Set = new() { "DamageType", "WeaponId" } });
        rig.Add(new MonsterRule { Name = "Test Dummy", Priority = 4, Set = new() { "Priority" } });
        var d = rig.Ask();
        Is(d, DecisionKey.Rule, "Test Dummy", DecisionSource.OwnRule, "the covering rule");
        Is(d, DecisionKey.Priority, "4", DecisionSource.OwnRule, "its own priority");
        Is(d, DecisionKey.Weapon, "Fire Wand", DecisionSource.NameRule, "the family's weapon");
        Is(d, DecisionKey.Element, "Fire", DecisionSource.NameRule, "and element");
        Check.Eq((d.Get(DecisionKey.Priority).From, d.Get(DecisionKey.Weapon).From, d.Get(DecisionKey.Element).From),
            ("Test Dummy", "Dummy", "Dummy"), "each names its rule");
        Check.True(d.Get(DecisionKey.Element).Why.Contains("'Dummy'"), "in words too: " + d.Get(DecisionKey.Element).Why);
        Is(d, DecisionKey.Power, "Variable", DecisionSource.DefaultRule, "attack power asks DEFAULT");
        Check.Eq(d.Get(DecisionKey.Shapes).From, "Default", "the shape comes from DEFAULT");
        Check.True(d.ToJson().Contains("\"from\":\"Dummy\""), "and the export says so");
    }

    private static void SkippedWeapons()
    {
        var rig = new Rig();
        var rule = rig.Add(new MonsterRule { Name = "Dummy" });
        rig.Store.SetManualWeapon(Wcid, Unlisted);
        var d = rig.Ask();
        Check.True(d.Skipped.Any(s => s.Name == "Spare Wand" && s.From == "Damage tab" && s.Why == "not in the Items list"),
            "an unlisted pick: " + string.Join(" | ", d.Skipped));
        FakeHost.Containers[Fire] = 0x80099999;   // sold
        d = rig.Ask();
        Check.True(d.Skipped.Any(s => s.Name == "Fire Wand" && s.Why.StartsWith("not carried")), "a sold weapon: " + string.Join(" | ", d.Skipped));
        FakeHost.Containers[Fire] = Player;
        rule.WeaponId = 0x6000006F;
        d = rig.Ask();
        Check.True(d.Skipped.Any(s => s.From == "Monsters rule 'Dummy' weapon" && s.Why.StartsWith("not carried")),
            "a rule weapon the client doesn't know: " + string.Join(" | ", d.Skipped));
        Check.Eq(FakeHost.Logs.Count(l => l.Contains("[EquipDiag]") && !l.Contains("slays")), 0,
            "asking logs nothing: " + string.Join(" | ", FakeHost.Logs.Take(8)));
        Check.Eq(FakeHost.Chat.Count, 0, "and chats nothing");
        rig.C.PlanFor(new WorldObject(unchecked((int)Monster), "Test Dummy", AcObjectClass.Monster), rule);
        Check.True(FakeHost.Logs.Any(l => l.Contains("isn't in the Items list")), "combat still says it itself, the first time");
    }

    private static void ByNameAndLive()
    {
        var rig = new Rig();
        var plain = rig.Add(new MonsterRule { Name = "Dummy", Priority = 3 });
        rig.Add(new MonsterRule { Name = "Test Dummy", MatchExpression = "true", Priority = 7 });
        rig.Add(new MonsterRule { Name = "", MatchExpression = "false", Priority = 9 });
        var byName = rig.Ask();
        Is(byName, DecisionKey.Rule, "Dummy", DecisionSource.NameRule, "by name: the conditional rule is not applied");
        Check.Eq(string.Join(",", byName.Instead), "Test Dummy", "it is listed as applying instead");
        Is(byName, DecisionKey.Priority, "3", DecisionSource.NameRule, "priority");
        Check.False(byName.Live, "not live");

        FakeHost.Names[Monster] = "Test Dummy";
        FakeHost.ItemTypes[Monster] = 0x10;
        var cache = (WorldObjectCache)typeof(CombatManager).GetField("_worldFilter", Any)!.GetValue(rig.C)!;
        cache.OnCreateObject(Monster);
        cache.Tick();
        var live = rig.C.ResolveMonster(unchecked((int)Monster));
        Check.True(live != null, "the live monster");
        Is(live!, DecisionKey.Rule, "Test Dummy", DecisionSource.OwnRule, "its condition true: the conditional rule");
        Check.Eq(live!.Instead.Count, 0, "the false expression rule ranks below it");
        Is(live, DecisionKey.Priority, "7", DecisionSource.OwnRule, "its priority");
        Check.Eq(live.Wcid, Wcid, "wcid from the object");
        Check.True(rig.C.ResolveMonster(0x12345) == null, "an unknown object: no decision");

        rig.S.MonsterRules.Remove(plain);
        var other = rig.Ask("Olthoi");
        Is(other, DecisionKey.Rule, "Default", DecisionSource.DefaultRule, "nothing names it");
        Check.Eq(string.Join(",", other.Instead), "if false", "an unnamed expression rule could apply to any monster");
    }

    private static void Levels()
    {
        var rig = new Rig();
        var rule = rig.Add(new MonsterRule { Name = "Test Dummy" });
        var d = rig.Ask();
        Is(d, DecisionKey.Prefer, "Auto", DecisionSource.Auto, "prefer: none");
        Check.Eq(d.Get(DecisionKey.Power).Source, DecisionSource.Setting, "power: the settings");
        Is(d, DecisionKey.Kite, "Off", DecisionSource.None, "kite: nobody asks");
        Is(d, DecisionKey.Shapes, "Bolt", DecisionSource.OwnRule, "a new rule: Bolt");
        Check.Eq(d.Get(DecisionKey.Offhand).Source, DecisionSource.Setting, "off hand: the setting");

        rig.Default.PreferredDamage = "War";
        rig.Default.AttackPower = "High";
        rule.Kite = "PullAway";
        rule.UseArc = true;
        rule.UseRing = true;
        rig.S.RingRange = 8;
        rig.S.MinRingTargets = 3;
        rule.OffhandId = unchecked((int)Shield);
        d = rig.Ask();
        Check.Eq(d.Get(DecisionKey.Prefer).Source, DecisionSource.DefaultRule, "prefer: the Default row");
        Is(d, DecisionKey.Power, "High", DecisionSource.DefaultRule, "power: the Default row");
        Is(d, DecisionKey.Kite, "Pull away", DecisionSource.OwnRule, "kite: the rule");
        Is(d, DecisionKey.Shapes, "Arc, Ring", DecisionSource.OwnRule, "shapes");
        Check.True(d.Get(DecisionKey.Shapes).Why.Contains("Ring when 3 or more are within 8"), d.Get(DecisionKey.Shapes).Why);
        // A wand is the planned weapon: no off hand goes with a caster.
        Is(d, DecisionKey.Offhand, "nothing", DecisionSource.OwnRule, "off hand beside a wand: the rule's shield decided the mode");
        Check.True(d.Get(DecisionKey.Offhand).Why.StartsWith("Shield, as ", StringComparison.Ordinal), d.Get(DecisionKey.Offhand).Why);

        rig.Store.SetManualOffhand(Wcid, Unlisted);
        d = rig.Ask();
        Check.True(d.Skipped.Any(s => s.Id == unchecked((int)Unlisted) && s.Why == "not in the Items list"), "the unusable pick is said");
        Is(d, DecisionKey.Offhand, "nothing", DecisionSource.OwnRule, "and the rule's item answers");

        rule.OffhandId = 4;
        d = rig.Ask();
        Is(d, DecisionKey.Offhand, "None", DecisionSource.OwnRule, "off hand None on the rule");
        rule.UseArc = rule.UseRing = rule.UseBolt = false;
        Is(rig.Ask(), DecisionKey.Shapes, "none", DecisionSource.OwnRule, "no shape ticked");
    }

    private static void Debuffs()
    {
        var rig = new Rig("Imperil Other II", "Gossamer Flesh", "Fire Vulnerability Other VI");
        Is(rig.Ask(), DecisionKey.Debuff, "none", DecisionSource.DefaultRule, "none ticked");
        var rule = rig.Add(new MonsterRule { Name = "Test Dummy", Imperil = true, Fester = true, ExVuln = "Fire", CustomDebuffs = "Gravity Well" });
        var lines = rig.Ask().Entries.Where(e => e.Key == DecisionKey.Debuff).ToList();
        Check.Eq(lines.Count, 4, "one per ticked debuff: " + string.Join(" | ", lines.Select(e => e.Value)));
        Check.Eq(lines[0].Value, "Imperil: Gossamer Flesh", "the spell that will be cast");
        Check.Eq(lines[1].Value, "the Fire vulnerability: Fire Vulnerability Other VI", "the extra vulnerability");
        Check.Eq(lines[2].Value, "Fester: not cast", "a debuff with no known spell");
        Check.True(lines[2].Why.Contains("but "), "and why: " + lines[2].Why);
        Check.Eq(lines[3].Value, "the typed-in debuff 'Gravity Well': not cast", "a typed-in one not known");
        Check.True(lines.All(e => e.Source == DecisionSource.OwnRule), "all from the rule");
        Check.Eq(FakeHost.Chat.Count, 0, "asking tells nothing in chat");
        _ = rule;
    }

    private static void Pets()
    {
        var rig = new Rig();
        rig.S.SummonPets = true;
        Is(rig.Ask(), DecisionKey.Pet, "none", DecisionSource.None, "no essence listed");
        rig.S.ConsumableRules.Add(new ConsumableRule { Id = unchecked((int)FireEssence), Name = "Fire Moar Essence (50)", Type = "Pet" });
        Is(rig.Ask(), DecisionKey.Pet, "Fire Moar Essence (50)", DecisionSource.Auto, "the only one");
        rig.S.ConsumableRules.Add(new ConsumableRule { Id = unchecked((int)FrostEssence), Name = "Frost Moar Essence (50)", Type = "Pet" });
        rig.S.PetElement = "Cold";
        Is(rig.Ask(), DecisionKey.Pet, "Frost Moar Essence (50)", DecisionSource.Setting, "the Pet element setting");
        var rule = rig.Add(new MonsterRule { Name = "Test Dummy", PetDamage = "Fire" });
        Is(rig.Ask(), DecisionKey.Pet, "Fire Moar Essence (50)", DecisionSource.OwnRule, "the rule over the setting");
        rig.Store.SetManualPet(Wcid, "E:Cold");
        Is(rig.Ask(), DecisionKey.Pet, "Frost Moar Essence (50)", DecisionSource.Pick, "the Damage tab pick over the rule");
        rig.Store.SetManualPet(Wcid, "");
        rule.PetDamage = "PAuto";
        rig.S.PetElement = "";
        rig.Default.PetDamage = "Cold";
        Is(rig.Ask(), DecisionKey.Pet, "Frost Moar Essence (50)", DecisionSource.DefaultRule, "the Default row's pet damage");
        rig.S.SummonPets = false;
        Check.True(rig.Ask().Get(DecisionKey.Pet).Why.Contains("Summon Pets is off"), "says when pets are off");
    }

    private static void JsonAndChat()
    {
        var rig = new Rig("Imperil Other II");
        rig.Add(new MonsterRule { Name = "Dummy", Imperil = true, DamageType = "Fire" });
        rig.Store.SetManualWeapon(Wcid, Unlisted);
        var d = rig.Ask();
        Check.True(d.Entries.All(e => DecisionKey.All.Contains(e.Key)), "keys");
        Check.True(d.Entries.All(e => DecisionSource.All.Contains(e.Source)), "sources: " + string.Join(",", d.Entries.Select(e => e.Source)));
        Check.Eq(string.Join(",", d.Entries.Select(e => e.Key)),
            "rule,priority,weapon,element,prefer,offhand,pet,power,kite,debuff,shapes", "one of each, in order");
        Check.True(d.Entries.All(e => e.Value.Length > 0 && e.Why.Length > 0), "each has a value and a reason");
        using var json = JsonDocument.Parse(d.ToJson());
        var root = json.RootElement;
        Check.Eq(root.GetProperty("name").GetString(), "Test Dummy", "name");
        Check.Eq(root.GetProperty("wcid").GetUInt32(), Wcid, "wcid");
        Check.False(root.GetProperty("live").GetBoolean(), "live");
        Check.Eq(root.GetProperty("ruleFrom").GetString(), "name", "ruleFrom");
        Check.Eq(root.GetProperty("entries").GetArrayLength(), d.Entries.Count, "entries");
        Check.Eq(root.GetProperty("skipped")[0].GetProperty("why").GetString(), "not in the Items list", "skipped");
        Check.True(d.ToJson().All(ch => ch < 128), "ASCII, for the ANSI export");
        var chat = d.ChatLines();
        Check.Eq(chat.Count, 1 + d.Entries.Count + d.Skipped.Count, "a heading, an entry each, the passed over");
        Check.True(chat.Any(l => l.Contains("weapon: Fire Wand - ") && l.EndsWith("[name-rule]")), string.Join(" || ", chat));
    }

    private static void WhyByName()
    {
        var rig = new Rig();
        rig.Add(new MonsterRule { Name = "Test Dummy", DamageType = "Fire" });
        rig.Store.SetManualWeapon(Wcid, Lightning, "Test Dummy");
        var plugin = new RynthAiPlugin();
        typeof(RynthPluginBase).GetMethod("Attach", Any)!.Invoke(plugin, new object[] { FakeHost.LastApi });
        void Set(string field, object? value) => typeof(RynthAiPlugin).GetField(field, Any)!.SetValue(plugin, value);
        Set("_combatManager", rig.C);
        Set("_damageStore", rig.Store);
        FakeHost.Chat.Clear();
        typeof(RynthAiPlugin).GetMethod("HandleWhyCommand", Any, new[] { typeof(string[]) })!
            .Invoke(plugin, new object[] { new[] { "/ra", "why", "test", "dummy" } });
        var lines = FakeHost.Chat.ToList();
        string all = string.Join(" || ", lines);
        Check.True(lines.Any(l => l.Contains("why 'Test Dummy' (by name") && l.Contains($"wcid {Wcid}")), all);
        Check.True(lines.Any(l => l.Contains("weapon: Storm Wand - picked for this monster") && l.EndsWith("[pick]")), all);
        Check.True(lines.Any(l => l.Contains("rule: Test Dummy - ") && l.EndsWith("[own-rule]")), all);
        Check.False(lines.Any(l => l.Contains("=== Why ===")), "a named monster: only its decision");
    }

    private static void PanelExports()
    {
        var box = new MonsterDecisionMailbox();
        Check.False(box.Due(100, out _), "nothing asked");
        Check.Eq(box.Ask(7, "Drudge", 1000), "{\"wcid\":7,\"pending\":true}", "not worked out yet");
        Check.True(box.Due(1010, out var wanted), "due at the next tick");
        box.Answer(wanted, "{\"a\":1}", 1010);
        Check.False(box.Due(1500, out _), "fresh: nothing to do");
        Check.Eq(box.Ask(7, "Drudge", 1600), "{\"a\":1}", "the answer");
        Check.True(box.Due(2100, out _), "asked still: worked out again after a second");
        Check.False(box.Due(1600 + MonsterDecisionMailbox.WantedMs + 1, out _), "the panel stopped asking");
        Check.Eq(box.Ask(7, "Drudge", 60_000), "{\"wcid\":7,\"pending\":true}", "an old answer isn't shown");
        Check.Eq(box.Ask(8, "Olthoi", 1700), "{\"wcid\":8,\"pending\":true}", "another monster: its own answer");

        var rig = new Rig();
        rig.Add(new MonsterRule { Name = "Dummy", DamageType = "Fire" });
        rig.Store.SetManualWeapon(Wcid, Lightning, "Test Dummy");
        var plugin = new RynthAiPlugin();
        typeof(RynthPluginBase).GetMethod("Attach", Any)!.Invoke(plugin, new object[] { FakeHost.LastApi });
        void Set(string field, object? value) => typeof(RynthAiPlugin).GetField(field, Any)!.SetValue(plugin, value);
        Set("_combatManager", rig.C);
        Set("_damageStore", rig.Store);
        Check.True(plugin.AskMonsterDecision(Wcid, "Test Dummy").Contains("pending"), "pending first");
        plugin.AnswerMonsterDecision();
        using (var json = JsonDocument.Parse(plugin.AskMonsterDecision(Wcid, "Test Dummy")))
        {
            Check.Eq(json.RootElement.GetProperty("rule").GetString(), "Dummy", "the rule");
            Check.Eq(json.RootElement.GetProperty("wcid").GetUInt32(), Wcid, "wcid");
        }
        Check.Eq(plugin.DecisionForRow(Wcid, "")!.Name, "Test Dummy", "a wcid alone: the row's name");

        var dash = (LegacyDashboardRenderer)RuntimeHelpers.GetUninitializedObject(typeof(LegacyDashboardRenderer));
        typeof(LegacyDashboardRenderer).GetField("_settings", Any)!.SetValue(dash, rig.S);
        Set("_dashboard", dash);
        using var rows = JsonDocument.Parse(plugin.BuildMonsterDamageJson());
        var row = rows.RootElement.EnumerateArray().First(e => e.GetProperty("name").GetString() == "Test Dummy");
        Check.Eq(row.GetProperty("rule").GetString(), "Dummy", "the row's rule");
        Check.Eq(row.GetProperty("ruleFrom").GetString(), "name", "and how it covers it");
        Check.False(row.TryGetProperty("instead", out _), "no conditional rule: no instead");
    }

    private static void NameCache()
    {
        var rules = new List<MonsterRule>
        {
            new() { Name = "Default" },
            new() { Name = "Drudge" },
            new() { Name = "Drudge Skulker", MatchExpression = "range<5" },
        };
        var cache = new MonsterRuleNameCache();
        cache.Sync(rules);
        Check.Eq(cache.Fields(rules, "Drudge"), "\"rule\":\"Drudge\",\"ruleFrom\":\"own\",", "its own rule");
        Check.Eq(cache.Fields(rules, "Drudge Skulker"), "\"rule\":\"Drudge\",\"ruleFrom\":\"name\",\"instead\":[\"Drudge Skulker\"],", "a name rule, and what would apply instead");
        Check.Eq(cache.Fields(rules, "Olthoi"), "\"rule\":\"Default\",\"ruleFrom\":\"default\",", "the Default row");
        int revision = cache.Revision, computed = cache.Computed;
        cache.Sync(rules);
        cache.Fields(rules, "Drudge");
        cache.Fields(rules, "Olthoi");
        Check.Eq(cache.Computed, computed, "answered from the cache");
        Check.Eq(cache.Revision, revision, "unchanged rules: the same revision");
        rules[1].Priority = 5;
        cache.Sync(rules);
        Check.Eq(cache.Revision, revision, "a setting that names nothing changes nothing here");
        rules[1].Name = "Olthoi";
        cache.Sync(rules);
        Check.Eq(cache.Revision, revision + 1, "a renamed rule");
        Check.Eq(cache.Fields(rules, "Olthoi"), "\"rule\":\"Olthoi\",\"ruleFrom\":\"own\",", "worked out again");
        rules.RemoveAt(2);
        cache.Sync(rules);
        Check.Eq(cache.Revision, revision + 2, "a removed rule");
        cache.Sync(new List<MonsterRule>(rules));
        Check.Eq(cache.Revision, revision + 2, "the same rules in another list: nothing changed");
    }
}
