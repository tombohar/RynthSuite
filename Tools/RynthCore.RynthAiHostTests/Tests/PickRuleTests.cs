using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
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

// The Damage tab's picks in the Monsters rules (MonsterPicks), in fields of their own: the store's
// picks move into each monster's rule once, with backups; the engine's pick exports write there; a
// pick reaches the monster of exactly its rule's name and leaves the rule's own settings alone; and
// every monster is given what it was given before. The damage file goes on holding them too, for a
// build from before the move.
internal static class PickRuleTests
{
    private const uint Player = 0x50000C01;
    private const uint Dummy = 616161, Elder = 616162, RatA = 7001, RatB = 7002;
    private const uint Lightning = 0x80000601, Fire = 0x80000602, Shield = 0x80000603;
    private const uint FireEssence = 0x80000611, FrostEssence = 0x80000612;
    private static readonly BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    public static void Register(Runner r)
    {
        r.Add("rule picks: the store's picks move into the rules once, with backups, and nothing given changes", Moved);
        r.Add("rule picks: the engine's pick exports write the rules, and the Damage tab reads them back", Exports);
        r.Add("rule picks: a pick reaches the picked monster only, and a cleared one leaves nothing behind", OwnRuleOnly);
        r.Add("rule picks: a rule made for a pick changes nothing else about its monster", NothingElse);
        r.Add("rule picks: a player's rule that sets nothing stays when picks on it are cleared; a rule made for a pick goes", OwnEmptyRule);
        r.Add("rule picks: a pick and the rule's weapon stand side by side, and Auto gives the rule's back", SideBySide);
        r.Add("rule picks: the move keeps the most-killed wcid's pick, writes over nothing, and logs what differs", Conflicts);
        r.Add("rule picks: an engine without the fields keeps them, and 0 clears a pick", OldEngine);
        r.Add("rule weapons: names are saved beside ids, and a gone item is stood in for by one of its name and element", StandIn);
        r.Add("monsters file: written beside itself and swapped in; a save that can't land leaves it whole", FileSwapped);
        r.Add("monsters file: a swap that loses the old file puts the new one there; leftovers go once the file reads", SwapFailed);
        r.Add("rule picks: the damage file keeps them for an older build, and the rules are what counts", OldBuild);
        r.Add("rule picks: the panel's edits are made by the tick, in the order asked", OnTheTick);
        r.Add("rule picks: a long list's picks are moved in one pass, in under 50 ms", LongMove);
        r.Add("rule picks: sample files move without changing what any monster is given (RYNTHAI_PICK_SAMPLES)", Samples);
    }

    private sealed class Bot : IDisposable
    {
        public readonly MonsterResolverTests.Rig Rig = new();
        public readonly RynthAiPlugin P = new();
        public readonly LegacyDashboardRenderer Dash;
        public readonly string Folder, CharFolder, RulesFile, StoreFile;
        private readonly string _oldBase = LegacyDashboardRenderer.MonstersBase;

        public MonsterDamageStore Store => Rig.Store;
        public LegacyUiSettings S => Rig.S;

        public Bot(string name)
        {
            Folder = Path.Combine(Program.TempRoot, "rule-picks", name);
            if (Directory.Exists(Folder)) Directory.Delete(Folder, true);
            CharFolder = Path.Combine(Folder, "settings", "Tester");
            Directory.CreateDirectory(CharFolder);
            LegacyDashboardRenderer.MonstersBase = Path.Combine(Folder, "monsters");
            Rig.S.SummonPets = true;
            Rig.S.ConsumableRules.Add(new ConsumableRule { Id = unchecked((int)FireEssence), Name = "Fire Moar Essence (50)", Type = "Pet" });
            Rig.S.ConsumableRules.Add(new ConsumableRule { Id = unchecked((int)FrostEssence), Name = "Frost Moar Essence (50)", Type = "Pet" });
            Store.SetCharacter(CharFolder);
            StoreFile = Path.Combine(CharFolder, "monster_damage.txt");

            Dash = new LegacyDashboardRenderer(FakeHost.Create(Player));
            Field(Dash, "_settings", S);
            Field(Dash, "_charFolder", CharFolder);
            Field(Dash, "_profileLoaded", true);
            RulesFile = Dash.MonsterRulesFile;

            typeof(RynthPluginBase).GetMethod("Attach", Any)!.Invoke(P, new object[] { FakeHost.LastApi });
            Field(P, "_dashboard", Dash);
            Field(P, "_damageStore", Store);
            Field(P, "_combatManager", Rig.C);
            Field(P, "_objectCache", Rig.C.GetType().GetField("_worldFilter", Any)!.GetValue(Rig.C)!);
        }

        private static void Field(object on, string field, object value) => on.GetType().GetField(field, Any)!.SetValue(on, value);

        /// <summary>The rules file as it stands now, as an earlier build would have left it.</summary>
        public void SaveRules() => Dash.SaveMonsterRules();

        /// <summary>What the plugin tick does: slim, then move the picks.</summary>
        public void Tick()
        {
            Field(Dash, "_monsterUpgradeNext", default(DateTime));
            Field(P, "_pickMoveNext", default(DateTime));
            Dash.TickMonsterUpgrade();
            P.TickPickMove();
        }

        public void NameWeapons()
        {
            Field(P, "_weaponNamesNext", default(DateTime));
            P.TickRuleWeaponNames();
        }

        public DecisionEntry Weapon(string name, uint wcid)
        {
            Rig.C.GetType().GetField("_planCache", Any)!.SetValue(Rig.C, null);
            return Rig.C.ResolveMonster(name, wcid).Get(DecisionKey.Weapon);
        }

        /// <summary>The weapon, off hand and pet a monster is given, with their levels.</summary>
        public string Given(string name, uint wcid)
        {
            Rig.C.GetType().GetField("_planCache", Any)!.SetValue(Rig.C, null);
            var d = Rig.C.ResolveMonster(name, wcid);
            return string.Join("; ", new[] { DecisionKey.Weapon, DecisionKey.Offhand, DecisionKey.Pet }
                .Select(k => $"{k} {d.Get(k).Value} [{d.Get(k).Source}]"));
        }

        public List<MonsterRule> Saved() =>
            JsonSerializer.Deserialize(File.ReadAllText(RulesFile), RynthAiJsonContext.Default.MonsterRuleList)!;

        public MonsterDamageStore Reloaded()
        {
            var store = new MonsterDamageStore();
            store.SetCharacter(CharFolder);
            return store;
        }

        public JsonElement Row(uint wcid)
        {
            using var doc = JsonDocument.Parse(P.BuildMonsterDamageJson());
            return doc.RootElement.EnumerateArray().First(e => wcid == 0
                ? e.TryGetProperty("isDefault", out var d) && d.GetBoolean()
                : e.GetProperty("wcid").GetInt64() == wcid
                  || (e.TryGetProperty("wcids", out var w) && w.EnumerateArray().Any(x => x.GetInt64() == wcid))).Clone();
        }

        public void Dispose() => LegacyDashboardRenderer.MonstersBase = _oldBase;
    }

    private static readonly (string Name, uint Wcid)[] Monsters =
        { ("Test Dummy", Dummy), ("Test Dummy Elder", Elder), ("Sewer Rat", RatA), ("Sewer Rat", RatB), ("Nobody", 9999) };

    private static void Moved()
    {
        using var bot = new Bot("moved");
        bot.S.MonsterRules.Add(new MonsterRule { Name = "Dummy", Priority = 2 });
        bot.S.MonsterRules.Add(new MonsterRule { Name = "Sewer Rat", Priority = 3, DamageType = "Fire" });
        bot.Store.RecordKill(Fire, Elder, "Test Dummy Elder", "Fire", 6, 3, 100);
        bot.Store.SetManualWeapon(Dummy, Fire, "Test Dummy");
        bot.Store.SetManualOffhand(Dummy, Shield, "Test Dummy");
        bot.Store.SetManualPet(Dummy, "E:Cold", "Test Dummy");
        bot.Store.SetManualWeapon(RatA, Lightning, "Sewer Rat");
        bot.Store.SetManualHp(RatA, 250, "Sewer Rat");
        bot.Store.SetDefaultWeapon(Lightning);
        bot.SaveRules();
        bot.Store.SaveIfDirty();
        string rulesBefore = File.ReadAllText(bot.RulesFile), storeBefore = File.ReadAllText(bot.StoreFile);
        var before = Monsters.Select(m => bot.Given(m.Name, m.Wcid)).ToList();
        Check.True(before[0].Contains("Fire Wand [pick]") && before[0].Contains("Frost Moar Essence (50) [pick]"), "before: " + before[0]);

        bot.Tick();

        var after = Monsters.Select(m => bot.Given(m.Name, m.Wcid)).ToList();
        for (int i = 0; i < Monsters.Length; i++) Check.Eq(after[i], before[i], $"{Monsters[i].Name} ({Monsters[i].Wcid}) is given what it was");

        var rules = bot.S.MonsterRules;
        var own = rules.Single(r => r.Name == "Test Dummy");
        Check.Eq(own.Set!.Count, 0, "a monster with no rule of its name gets one that sets nothing");
        Check.True(MonsterPicks.IsPickRule(own), "it holds picks only");
        Check.Eq((own.WeaponPick, own.OffhandPick, own.PetPick, own.WeaponId),
            ((int?)unchecked((int)Fire), (int?)unchecked((int)Shield), "E:Cold", 0), "with them, in their own fields");
        var rat = rules.Single(r => r.Name == "Sewer Rat");
        Check.Eq((rat.Priority, rat.WeaponPick, rat.WeaponId), (3, (int?)unchecked((int)Lightning), 0), "a rule of the monster's name takes the pick, beside what it had");
        Check.Eq((rules[0].WeaponPick, rules[0].WeaponId, rules[0].RulesSchema),
            ((int?)unchecked((int)Lightning), 0, MonsterPicks.Schema), "the default weapon is DEFAULT's pick, and the list is noted");

        var rulesCopies = Directory.GetFiles(Path.GetDirectoryName(bot.RulesFile)!, "*.bak-*");
        Check.True(rulesCopies.Any(f => File.ReadAllText(f) == rulesBefore), "the rules file as it was is kept");
        var storeCopies = Directory.GetFiles(bot.CharFolder, "monster_damage.txt.bak-*");
        Check.Eq(storeCopies.Length, 1, "one backup of the damage file");
        Check.Eq(File.ReadAllText(storeCopies[0]), storeBefore, "as it was, picks and all");

        string[] lines = File.ReadAllLines(bot.StoreFile);
        Check.True(lines.Contains($"W|{Dummy}|Test Dummy|{Fire}") && lines.Contains($"O|{Dummy}|Test Dummy|{Shield}")
                   && lines.Contains($"P|{Dummy}|Test Dummy|E:Cold") && lines.Contains("DEF|" + Lightning),
            "the old pick rows are still written: " + string.Join(" / ", lines.Where(l => !l.StartsWith("#"))));
        Check.False(lines.Any(l => l.StartsWith("UP|")), "every pick found a rule");
        Check.True(lines.Contains($"M|{RatA}|Sewer Rat|250"), "a manual HP stays in the store");
        var reloaded = bot.Reloaded();
        Check.Eq((reloaded.GetManualWeapon(Dummy), reloaded.GetDefaultWeapon(), reloaded.GetManualHp(RatA)), (Fire, Lightning, 250.0), "after a reload too");
        Check.True(bot.Saved().Any(r => r.Name == "Test Dummy" && r.PetPick == "E:Cold"), "the rules file holds them");

        int backups = Directory.GetFiles(bot.Folder, "*.bak-*", SearchOption.AllDirectories).Length;
        bot.Tick();
        Check.Eq(Directory.GetFiles(bot.Folder, "*.bak-*", SearchOption.AllDirectories).Length, backups, "once only");

        // The same picks reach a list from another profile when it is first brought up to date.
        bot.S.MonsterRules = new List<MonsterRule> { new() { Name = "Default" }, new() { Name = "Sewer Rat", DamageType = "Fire" } };
        bot.SaveRules();
        bot.Tick();
        Check.Eq(bot.S.MonsterRules.Single(r => r.Name == "Test Dummy").WeaponPick, (int?)unchecked((int)Fire), "from the damage file");
        Check.Eq((bot.S.MonsterRules[0].WeaponPick, bot.S.MonsterRules.Single(r => r.Name == "Sewer Rat").WeaponPick),
            ((int?)unchecked((int)Lightning), (int?)unchecked((int)Lightning)), "all of them");
    }

    private static void Exports()
    {
        using var bot = new Bot("exports");
        bot.SaveRules();

        // Before the list has had the store's picks, an export keeps the pick in the store.
        bot.P.SetMonsterWeapon(Dummy, Fire);
        bot.P.ApplyPickEdits();
        Check.Eq((bot.Store.GetManualWeapon(Dummy), bot.S.MonsterRules.Count), (Fire, 1), "not yet");
        bot.Store.SetManualWeapon(Dummy, 0);
        bot.Store.RecordKill(Fire, Dummy, "Test Dummy", "Fire", 6, 3, 100);
        bot.Tick();
        Check.True(MonsterPicks.TakesPicks(bot.S.MonsterRules), "a list with no picks to move is noted too");

        bot.P.SetMonsterWeapon(Dummy, Fire);
        bot.P.SetMonsterOffhand(Dummy, Shield);
        bot.P.SetMonsterPet(Dummy, "I:" + unchecked((int)FrostEssence));
        bot.P.SetDefaultWeapon(Lightning);
        bot.P.ApplyPickEdits();
        var own = bot.Saved().Single(r => r.Name == "Test Dummy");
        Check.Eq((own.WeaponPick, own.OffhandPick, own.PetPick),
            ((int?)unchecked((int)Fire), (int?)unchecked((int)Shield), "I:" + unchecked((int)FrostEssence)), "written on the rule");
        Check.Eq((bot.Saved()[0].WeaponPick, bot.Saved()[0].WeaponId), ((int?)unchecked((int)Lightning), 0), "the default on DEFAULT");
        bot.NameWeapons();
        own = bot.Saved().Single(r => r.Name == "Test Dummy");
        Check.Eq((own.WeaponPickName, own.WeaponPickElement, own.WeaponPickNameId, own.WeaponName),
            ("Fire Wand", "Fire", (int?)unchecked((int)Fire), (string?)null), "the pick's name is saved beside it");
        Check.Eq((bot.Store.GetManualWeapon(Dummy), bot.Store.GetManualPet(Dummy), bot.Store.GetDefaultWeapon()),
            (Fire, "I:" + unchecked((int)FrostEssence), Lightning), "and into the damage file's rows");
        string given = bot.Given("Test Dummy", Dummy);
        Check.True(given.Contains("Fire Wand [pick]") && given.Contains("Frost Moar Essence (50) [pick]"), "and combat reads them: " + given);
        bot.Rig.C.GetType().GetField("_planCache", Any)!.SetValue(bot.Rig.C, null);
        var why = bot.Rig.C.ResolveMonster("Test Dummy", Dummy).Get(DecisionKey.Weapon);
        Check.Eq(why.From, "Test Dummy", "the decision names the rule it is kept on: " + why.Why);
        var target = new WorldObject(unchecked((int)0x80001001u), "Test Dummy", AcObjectClass.Monster);
        Check.Eq(bot.Rig.C.OffhandChoiceFor(target, MonsterRuleMatch.Find(bot.S.MonsterRules, "Test Dummy", null)).ExplicitId,
            unchecked((int)Shield), "the picked off hand too");

        var row = bot.Row(Dummy);
        Check.Eq(((uint)row.GetProperty("assignedWid").GetInt64(), (uint)row.GetProperty("assignedOff").GetInt64(), row.GetProperty("pet").GetString()),
            (Fire, Shield, "I:" + unchecked((int)FrostEssence)), "the Damage tab shows them");
        Check.Eq((uint)bot.Row(0).GetProperty("assignedWid").GetInt64(), Lightning, "and the default");

        // A monster never fought, picked: still a row.
        bot.P.SetMonsterPet(RatA, "E:Fire");
        bot.P.ApplyPickEdits();
        Check.False(bot.S.MonsterRules.Any(r => r.Name.StartsWith("wcid")), "a wcid nobody can name makes no rule");
        Check.Eq(bot.Store.UnmovedPicks(RatA).Pet, "E:Fire", "its pick is read from the damage file");
        Check.Eq(bot.Rig.C.MonsterPetPick(RatA, "Sewer Rat", out _), "E:Fire", "by combat");

        bot.P.SetMonsterWeapon(Dummy, 0);
        bot.P.SetDefaultWeapon(0);
        bot.P.ApplyPickEdits();
        own = bot.Saved().Single(r => r.Name == "Test Dummy");
        Check.Eq((own.WeaponPick, own.WeaponPickName, bot.Saved()[0].WeaponPick), ((int?)null, (string?)null, (int?)null), "cleared: nothing left");
        bot.P.SetMonsterOffhand(Dummy, 0);
        bot.P.SetMonsterPet(Dummy, "");
        bot.P.ApplyPickEdits();
        Check.False(bot.S.MonsterRules.Any(r => r.Name == "Test Dummy"), "a rule the picks made goes with the last of them");

        bot.P.SetMonsterWeapon(Dummy, Fire);
        bot.P.ApplyPickEdits();
        Check.True(bot.P.DeleteMonsterRow(Dummy.ToString()), "the row is removed");
        bot.P.ApplyPickEdits();
        Check.False(bot.S.MonsterRules.Any(r => r.Name == "Test Dummy"), "with its pick");
        Check.Eq(bot.Reloaded().GetManualWeapon(Dummy), 0u, "and from the damage file");
    }

    private static void OwnRuleOnly()
    {
        const uint W = 5, Other = 6;
        var rules = new List<MonsterRule> { new() { Name = "Default", RulesSchema = MonsterPicks.Schema }, new() { Name = "Drudge", Priority = 4, WeaponId = (int)Other } };
        MonsterRule? For(string name) => MonsterRuleMatch.Find(rules, name, null);
        uint Picked(string name) => unchecked((uint)(MonsterPicks.Holder(rules, name, MonsterPicks.WeaponField)?.WeaponPick ?? 0));

        // A rule of the name takes the pick; what it sets, its own weapon included, is untouched.
        rules = MonsterPicks.SetWeapon(rules, "Drudge", W);
        Check.Eq((rules.Count, Picked("Drudge"), For("Drudge")!.WeaponId, For("Drudge")!.Priority), (2, W, (int)Other, 4), "beside the rule's own");
        Check.Eq((Picked("Drudge Prowler"), For("Drudge Prowler")!.WeaponId), (0u, (int)Other), "a longer name takes the rule, never its pick");
        rules = MonsterPicks.SetWeapon(rules, "Drudge", 0);
        Check.Eq((rules.Count, Picked("Drudge"), For("Drudge")!.WeaponId), (2, 0u, (int)Other), "cleared: only the pick goes");

        // A monster with no rule of its name: the pick's rule sets nothing and covers nobody.
        var before = rules;
        rules = MonsterPicks.SetWeapon(rules, "Drudge Slinker", W);
        Check.True(!ReferenceEquals(rules, before) && before.Count == 2, "the list in use is replaced, not changed under readers");
        Check.Eq((rules.Count, Picked("Drudge Slinker"), Picked("Drudge Slinker Elder")), (3, W, 0u), "picked for that monster only");
        Check.Eq((For("Drudge Slinker")!.Name, For("Drudge Slinker Elder")!.Name), ("Drudge", "Drudge"), "and each still gets the rule that covered it");
        Check.Eq(rules[2].Priority, 4, "which its row shows");
        rules = MonsterPicks.SetWeapon(rules, "Drudge Slinker", 0);
        Check.Eq(rules.Count, 2, "the made rule goes with its last pick");

        // A rule with a condition holds no pick: one gets a rule of its own, whatever the condition says.
        rules = new List<MonsterRule> { rules[0], new() { Name = "Tusker", MatchExpression = "true", WeaponId = (int)Other } };
        rules = MonsterPicks.SetWeapon(rules, "Tusker", W);
        Check.Eq((rules.Count, Picked("Tusker"), MonsterRuleMatch.Find(rules, "Tusker", _ => true)!.WeaponId), (3, W, (int)Other), "beside it");

        // Clearing a pick on a rule that sets every field leaves them all set.
        rules = new List<MonsterRule> { rules[0], new() { Name = "Ash Gromnie", Priority = 7, WeaponId = (int)W, WeaponPick = (int)Other } };
        rules = MonsterPicks.SetWeapon(rules, "Ash Gromnie", 0);
        Check.Eq((rules.Count, rules[1].Priority, rules[1].WeaponId, rules[1].WeaponPick, rules[1].Set == null),
            (2, 7, (int)W, (int?)null, true), "only the pick is let go");

        // Removing a row takes the picks, not what was set on the Monsters tab.
        rules = new List<MonsterRule> { rules[0], new() { Name = "Zefir", WeaponId = (int)Other } };
        rules = MonsterPicks.SetPet(rules, "Zefir", "E:Fire");
        rules = MonsterPicks.SetWeapon(rules, "Zefir", W);
        rules = MonsterPicks.Forget(rules, "Zefir");
        Check.Eq((rules.Count, rules[1].WeaponId, rules[1].WeaponPick, rules[1].PetPick), (2, (int)Other, (int?)null, (string?)null), "the panel's weapon stays");

        // A pick rule given a setting on the Monsters tab is a rule like any other, and outlives its pick.
        rules = new List<MonsterRule> { rules[0] };
        rules = MonsterPicks.SetOffhand(rules, "Mosswart", W);
        rules[1].Priority = 6;
        MonsterRuleFields.Materialize(rules);
        Check.Eq((MonsterPicks.IsPickRule(rules[1]), For("Mosswart Gatherer")!.Priority), (false, 6), "it covers by its name now");
        rules = MonsterPicks.Forget(rules, "Mosswart");
        Check.Eq((rules.Count, rules[1].Priority, rules[1].OffhandPick), (2, 6, (int?)null), "and stays");
    }

    private static void SideBySide()
    {
        using var bot = new Bot("side-by-side");
        bot.S.MonsterRules.Add(new MonsterRule { Name = "Test Dummy", WeaponId = unchecked((int)Fire) });
        bot.Store.RecordKill(Fire, Dummy, "Test Dummy", "Fire", 6, 3, 100);
        bot.SaveRules();
        bot.Tick();
        MonsterRule Rule() => bot.S.MonsterRules.Single(r => r.Name == "Test Dummy");
        uint Assigned(uint wcid) => (uint)bot.Row(wcid).GetProperty("assignedWid").GetInt64();
        Check.Eq(Assigned(Dummy), 0u, "the Monsters tab's weapon is not a Damage tab pick");

        bot.P.SetMonsterWeapon(Dummy, Lightning);
        bot.P.ApplyPickEdits();
        Check.Eq((Rule().WeaponId, Rule().WeaponPick, Assigned(Dummy)), (unchecked((int)Fire), (int?)unchecked((int)Lightning), Lightning), "both are kept");
        var why = bot.Weapon("Test Dummy", Dummy);
        Check.True(why.Source == DecisionSource.Pick && why.Value == "Storm Wand", "the pick goes first: " + why.Value + " - " + why.Why);
        bot.P.SetMonsterWeapon(Dummy, 0);
        bot.P.ApplyPickEdits();
        why = bot.Weapon("Test Dummy", Dummy);
        Check.True(why.Source == DecisionSource.OwnRule && why.Value.Contains("Fire"), "Auto gives the rule's weapon back: " + why.Value + " - " + why.Why);

        // The default pick and the DEFAULT row's own weapon, likewise.
        bot.S.MonsterRules[0].WeaponId = unchecked((int)Fire);
        Check.Eq(Assigned(0), 0u, "the Damage tab's default is its pick, not the Monsters DEFAULT row's weapon");
        bot.P.SetDefaultWeapon(Lightning);
        bot.P.ApplyPickEdits();
        why = bot.Weapon("Nobody", 9999);
        Check.True(why.Source == DecisionSource.StoredDefault && why.Value == "Storm Wand", "the default pick: " + why.Value + " - " + why.Why);
        bot.P.SetDefaultWeapon(0);
        bot.P.ApplyPickEdits();
        why = bot.Weapon("Nobody", 9999);
        Check.True(why.Source == DecisionSource.DefaultRule && why.Value.Contains("Fire"), "then the DEFAULT row's: " + why.Value + " - " + why.Why);
        Check.Eq(bot.S.MonsterRules[0].WeaponId, unchecked((int)Fire), "never written by a pick");
    }

    private static void Conflicts()
    {
        using var bot = new Bot("conflicts");
        bot.Store.RecordKill(Fire, RatB, "Sewer Rat", "Fire", 6, 3, 100);
        bot.Store.RecordKill(Fire, RatB, "Sewer Rat", "Fire", 6, 3, 100);
        bot.Store.RecordKill(Lightning, RatA, "Sewer Rat", "Lightning", 6, 3, 100);
        bot.Store.SetManualWeapon(RatA, Lightning, "Sewer Rat");
        bot.Store.SetManualWeapon(RatB, Fire, "Sewer Rat");
        bot.Store.SetManualPet(RatA, "E:Cold", "Sewer Rat");
        bot.SaveRules();
        FakeHost.Logs.Clear();
        bot.Tick();
        var rat = bot.S.MonsterRules.Single(r => r.Name == "Sewer Rat");
        Check.Eq(rat.WeaponPick, (int?)unchecked((int)Fire), "the most-killed wcid's weapon");
        Check.Eq(rat.PetPick, "E:Cold", "the only pet pick, whoever holds it");
        Check.True(FakeHost.Logs.Any(l => l.Contains($"wcid {RatA}'s weapon pick") && l.Contains($"wcid {RatB}'s")),
            "the other is logged: " + string.Join(" | ", FakeHost.Logs.Where(l => l.Contains("Monsters"))));

        // A list that already picks something, and rules with weapons of their own.
        var rules = new List<MonsterRule>
        {
            new() { Name = "Default", RulesSchema = MonsterRuleFields.Schema, WeaponId = 11, WeaponPick = 12 },
            new() { Name = "Drudge", WeaponId = 21, OffhandPick = 22 },
        };
        var log = new List<string>();
        rules = MonsterPicks.Move(rules, new[] { new MonsterPicks.Stored(1, "Drudge", 23, 24, "E:Fire", 5) }, 13, log.Add);
        Check.Eq((rules[0].WeaponId, rules[0].WeaponPick), (11, (int?)12), "the DEFAULT row's weapon and pick stay");
        Check.Eq((rules[1].WeaponId, rules[1].WeaponPick, rules[1].OffhandPick, rules[1].PetPick), (21, (int?)23, (int?)22, "E:Fire"),
            "the rule's weapon and pick stay; what it lacked is written");
        string all = string.Join(" | ", log);
        Check.True(all.Contains("0x00000015 stays beside the Damage tab's 0x00000017"), "the rule's weapon: " + all);
        Check.True(all.Contains("0x00000016; the damage file's 0x00000018 is not written over it"), "the held off hand: " + all);
        Check.True(all.Contains("0x0000000C; the damage file's 0x0000000D is not written over it"), "the held default: " + all);
        Check.True(all.Contains("0x0000000B stays beside the Damage tab's default 0x0000000D"), "the DEFAULT row's weapon: " + all);
    }

    private static void LongMove()
    {
        const int Rules = 500, Kinds = 100, Creatures = 3000;
        // 500 rules, picks on 100 monsters (70 with no rule yet), every pick saved without a name, so
        // each is named from the creature data.
        (double Ms, Bot Bot) Run(string folder, int rules, int kinds, int creatures)
        {
            var bot = new Bot(folder);
            var known = new CreatureProfileStore();
            for (uint w = 1; w <= creatures; w++)
                known.Upsert(new CreatureProfile { Wcid = 40000 + w, Name = $"Kind {w:D4}" });
            bot.Store.NameLookup = w => known.TryGetByWcid(w, out var p) ? p!.Name : "";
            bot.S.MonsterRules = new List<MonsterRule> { new() { Name = "Default", RulesSchema = MonsterRuleFields.Schema, WeaponId = unchecked((int)Fire) } };
            for (int i = 0; i < rules; i++)
                bot.S.MonsterRules.Add(new MonsterRule { Name = $"Rule {i:D4}", Priority = 1 + i % 5, Set = new List<string> { "Priority" } });
            for (uint k = 0; k < kinds; k++)
            {
                // The wcids are the last of the creature data; 3 in 10 are a monster that has a rule.
                uint wcid = 40000 + (uint)creatures - k;
                if (k % 10 < 3) bot.S.MonsterRules[(int)k + 1].Name = $"Kind {(uint)creatures - k:D4}";
                bot.Store.SetManualWeapon(wcid, Lightning);
                bot.Store.SetManualOffhand(wcid, Shield);
                bot.Store.SetManualPet(wcid, "E:Cold");
            }
            bot.Store.SetDefaultWeapon(Lightning);
            bot.SaveRules();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            bot.Tick();
            return (clock.Elapsed.TotalMilliseconds, bot);
        }

        Run("long-move-warm", 20, 10, 50).Bot.Dispose();   // compiled before it is timed
        double best = double.MaxValue;
        for (int attempt = 0; attempt < 3 && best >= 50; attempt++)
        {
            var (ms, bot) = Run("long-move-" + attempt, Rules, Kinds, Creatures);
            using (bot)
            {
                best = Math.Min(best, ms);
                var saved = bot.Saved();
                Check.Eq((saved.Count, saved.Count(r => r.WeaponPick != null && r.OffhandPick != null && r.PetPick != null)),
                    (1 + Rules + Kinds * 7 / 10, Kinds), "every pick on a rule, one new rule for each monster without");
                Check.Eq(saved[0].RulesSchema, MonsterPicks.Schema, "moved");
            }
        }
        Console.WriteLine($"          {Kinds} picked monsters into {Rules} rules among {Creatures} creatures: {best:F0} ms");
        Check.True(best < 50, $"under 50 ms: {best:F0}");
    }

    private static void OnTheTick()
    {
        using var bot = new Bot("on-the-tick");
        bot.Store.RecordKill(Fire, Dummy, "Test Dummy", "Fire", 6, 3, 100);
        bot.SaveRules();
        bot.Tick();
        var list = bot.S.MonsterRules;
        string file = File.ReadAllText(bot.RulesFile);

        // As the engine calls them, from the panel's thread.
        var panel = new System.Threading.Thread(() =>
        {
            bot.P.SetMonsterWeapon(Dummy, Fire);
            bot.P.SetMonsterPet(Dummy, "E:Cold");
            bot.P.SetDefaultWeapon(Lightning);
            bot.P.SetMonsterWeapon(Dummy, Lightning);
        });
        panel.Start();
        panel.Join();
        Check.True(ReferenceEquals(bot.S.MonsterRules, list) && list.Count == 1 && list[0].WeaponPick == null, "nothing changed on that thread");
        Check.Eq((File.ReadAllText(bot.RulesFile), bot.Store.GetManualWeapon(Dummy), bot.Store.GetDefaultWeapon()), (file, 0u, 0u), "nor saved");

        bot.P.ApplyPickEdits();
        var own = bot.Saved().Single(r => r.Name == "Test Dummy");
        Check.Eq((own.WeaponPick, own.PetPick, bot.Saved()[0].WeaponPick),
            ((int?)unchecked((int)Lightning), "E:Cold", (int?)unchecked((int)Lightning)), "made and saved by the tick, the last one last");

        // A removed row, likewise; one nobody knows is refused straight away.
        Check.False(bot.P.DeleteMonsterRow("123456"), "no such row");
        Check.True(bot.P.DeleteMonsterRow(Dummy.ToString()), "taken");
        Check.True(bot.S.MonsterRules.Any(r => r.Name == "Test Dummy"), "not yet gone");
        bot.P.ApplyPickEdits();
        Check.False(bot.S.MonsterRules.Any(r => r.Name == "Test Dummy"), "gone at the tick");
        Check.False(bot.Reloaded().HasWcid(Dummy), "with what was learned");
    }

    private static void OldBuild()
    {
        using var bot = new Bot("old-build");
        bot.Store.RecordKill(Fire, Dummy, "Test Dummy", "Fire", 6, 3, 100);
        bot.Store.RecordKill(Fire, RatA, "Sewer Rat", "Fire", 6, 3, 100);
        bot.Store.SetManualWeapon(Dummy, Fire, "Test Dummy");
        bot.Store.SetManualWeapon(9999, Lightning);              // a wcid nobody has named
        bot.SaveRules();
        bot.Tick();
        Check.True(File.ReadAllLines(bot.StoreFile).Contains("UP|9999"), "the pick that found no rule is marked");
        Check.Eq(bot.Reloaded().UnmovedPicks(9999).Weapon, Lightning, "and still is after a reload");
        Check.Eq(bot.Rig.C.MonsterWeaponPick(9999, "Newcomer", out _), Lightning, "combat reads it there");

        // The rules count: a row the damage file has and the rules don't is not a pick.
        bot.Store.SetManualWeapon(RatA, Lightning, "Sewer Rat");
        Check.Eq(bot.Rig.C.MonsterWeaponPick(RatA, "Sewer Rat", out _), 0u, "not read from the damage file");
        bot.Store.SetManualWeapon(RatA, 0);

        // A pick changed in the list, not through the exports, reaches the old rows.
        MonsterRule Rule(string name) => bot.S.MonsterRules.Single(r => r.Name == name);
        Rule("Test Dummy").WeaponPick = unchecked((int)Lightning);
        Rule("Test Dummy").PetPick = "E:Cold";
        bot.S.MonsterRules.Add(new MonsterRule { Name = "Sewer Rat", OffhandPick = unchecked((int)Shield), Set = new() });
        bot.S.MonsterRules[0].WeaponPick = unchecked((int)Fire);
        bot.Tick();
        Check.Eq((bot.Store.GetManualWeapon(Dummy), bot.Store.GetManualPet(Dummy), bot.Store.GetManualOffhand(RatA), bot.Store.GetDefaultWeapon()),
            (Lightning, "E:Cold", Shield, Fire), "mirrored");
        bot.S.MonsterRules.Remove(Rule("Test Dummy"));
        bot.S.MonsterRules[0].WeaponPick = null;
        bot.Tick();
        Check.Eq((bot.Store.GetManualWeapon(Dummy), bot.Store.GetManualPet(Dummy), bot.Store.GetDefaultWeapon(), bot.Store.GetManualOffhand(RatA)),
            (0u, "", 0u, Shield), "cleared ones too");

        // Back on the older build: it saves the list without the fields it doesn't know. The next
        // run of this build finds a list to move into again, and the damage file still has the picks.
        bot.P.SetMonsterWeapon(Dummy, Fire);
        bot.P.ApplyPickEdits();
        var stripped = bot.Saved();
        foreach (var r in stripped) (r.Set, r.RulesSchema, r.WeaponPick, r.OffhandPick, r.PetPick) = (null, 0, null, null, null);
        stripped.RemoveAll(r => r.Name == "Sewer Rat");
        bot.S.MonsterRules = stripped;
        bot.SaveRules();
        bot.Tick();
        Check.Eq((Rule("Test Dummy").WeaponPick, Rule("Sewer Rat").OffhandPick), ((int?)unchecked((int)Fire), (int?)unchecked((int)Shield)), "picked as before");
    }

    private static void StandIn()
    {
        const uint Spare = 0x80000604;   // an unlisted wand of the Fire element
        using var bot = new Bot("stand-in");
        bot.S.MonsterRules.Add(new MonsterRule { Name = "Test Dummy", WeaponId = unchecked((int)Fire) });
        bot.SaveRules();
        bot.NameWeapons();
        Check.True(bot.S.MonsterRules[1].WeaponName == null, "nothing is added to a list before it is brought up to date");
        bot.Tick();
        bot.NameWeapons();
        MonsterRule Rule() => bot.S.MonsterRules.Single(r => r.Name == "Test Dummy");
        Check.Eq((Rule().WeaponName, Rule().WeaponElement, Rule().WeaponNameId), ("Fire Wand", "Fire", (int?)unchecked((int)Fire)),
            "filled in from the carried weapon");
        Check.True(bot.Saved().Any(r => r.WeaponName == "Fire Wand"), "and saved");

        // The saved item is sold. A carried wand of that name but another element is no stand-in.
        FakeHost.Containers[Fire] = 0x80099999;
        FakeHost.Names[Lightning] = "Fire Wand";
        var why = bot.Weapon("Test Dummy", Dummy);
        Check.False(why.Why.Contains("isn't carried, so"), "wrong element: " + why.Value + " - " + why.Why);
        FakeHost.Names[Spare] = "Fire Wand";
        bot.Rig.C.GetType().GetField("_standIns", Any)!.SetValue(bot.Rig.C,
            Activator.CreateInstance(bot.Rig.C.GetType().GetField("_standIns", Any)!.FieldType));
        why = bot.Weapon("Test Dummy", Dummy);
        Check.Eq((why.Source, why.From), (DecisionSource.OwnRule, "Test Dummy"), "the same name and element: " + why.Why);
        Check.True(why.Why.Contains("isn't carried, so") && why.Why.Contains($"(0x{Spare:X8})"), "said so: " + why.Why);
        var rule = MonsterRuleMatch.Find(bot.S.MonsterRules, "Test Dummy", null)!;
        FakeHost.Logs.Clear();
        var target = new WorldObject(unchecked((int)0x80001001u), "Test Dummy", AcObjectClass.Monster);
        Check.Eq(bot.Rig.C.PlanFor(target, rule).WeaponId, unchecked((int)Spare), "combat wields it");
        Check.True(FakeHost.Logs.Any(l => l.Contains("Monsters rule 'Test Dummy' weapon") && l.Contains("isn't carried")),
            "and logs it: " + string.Join(" | ", FakeHost.Logs.Take(6)));
        bot.NameWeapons();
        Check.Eq((Rule().WeaponId, Rule().WeaponName), (unchecked((int)Fire), "Fire Wand"), "the rule keeps naming what was set");

        // A weapon picked in the Damage tab is stood in for only from the Items list.
        var picked = Rule();
        (picked.WeaponPick, picked.WeaponPickName, picked.WeaponPickElement, picked.WeaponPickNameId) = (picked.WeaponId, "Fire Wand", "Fire", picked.WeaponId);
        picked.WeaponId = 0;
        MonsterRuleFields.Materialize(bot.S.MonsterRules);
        bot.Store.RecordKill(Fire, Dummy, "Test Dummy", "Fire", 6, 3, 100);
        var row = bot.Row(Dummy);
        Check.Eq(row.GetProperty("assignedWeapon").GetString(), "Fire Wand (not carried)", "the Damage tab names it");
        bot.Rig.C.GetType().GetField("_standIns", Any)!.SetValue(bot.Rig.C,
            Activator.CreateInstance(bot.Rig.C.GetType().GetField("_standIns", Any)!.FieldType));
        Check.False(bot.Weapon("Test Dummy", Dummy).Why.Contains("isn't carried, so"), "not from the packs");
        bot.S.ItemRules.Add(new ItemRule { Id = unchecked((int)Spare), Name = "Fire Wand", Element = "Fire", ElementSource = "set" });
        bot.Rig.C.GetType().GetField("_standIns", Any)!.SetValue(bot.Rig.C,
            Activator.CreateInstance(bot.Rig.C.GetType().GetField("_standIns", Any)!.FieldType));
        why = bot.Weapon("Test Dummy", Dummy);
        Check.True(why.Source == DecisionSource.Pick && why.Why.Contains("isn't carried, so"), "from the list: " + why.Why);
    }

    // RYNTHAI_PICK_SAMPLES=<folder>: every subfolder holding a monster_damage.txt (and a rules.json,
    // else a Default row alone) is slimmed and has its picks moved, on copies. Without it, nothing.
    private static void Samples()
    {
        string? root = Environment.GetEnvironmentVariable("RYNTHAI_PICK_SAMPLES");
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) { Check.True(true, "no samples asked for"); return; }
        int files = 0, compared = 0, moved = 0;
        foreach (string sample in Directory.GetDirectories(root))
        {
            string damage = Path.Combine(sample, "monster_damage.txt");
            if (!File.Exists(damage)) continue;
            files++;
            using var bot = new Bot("samples-" + files);
            File.Copy(damage, bot.StoreFile, true);
            bot.Store.Load();
            string rulesFile = Path.Combine(sample, "rules.json");
            bot.S.MonsterRules = File.Exists(rulesFile)
                ? JsonSerializer.Deserialize(File.ReadAllText(rulesFile), RynthAiJsonContext.Default.MonsterRuleList)!
                : new List<MonsterRule> { new() { Name = "Default" } };
            bot.S.EnsureDefaultRule();
            bot.SaveRules();
            var monsters = bot.Store.Snapshot().Select(r => (r.Wcid, r.Name))
                .Concat(bot.Store.PickedMonsters()).Where(m => m.Name.Length > 0).Distinct().ToList();
            // A rule name no known monster has is asked about too (a monster not met yet).
            foreach (var r in bot.S.MonsterRules)
                if (!string.IsNullOrWhiteSpace(r.Name) && !MonsterRuleLabels.IsDefault(r)
                    && !monsters.Any(m => m.Name.Equals(r.Name, StringComparison.OrdinalIgnoreCase))) monsters.Add((0, r.Name));
            string Given((uint Wcid, string Name) m)
            {
                var rule = MonsterRuleMatch.Find(bot.S.MonsterRules, m.Name, null);
                var def = bot.S.MonsterRules.First(MonsterRuleLabels.IsDefault);
                var used = rule ?? def;   // combat's rule for it: the DEFAULT row when no other covers it
                uint pick = bot.Rig.C.MonsterWeaponPick(m.Wcid, m.Name, out _);
                uint defPick = bot.Rig.C.DefaultWeaponPick(out _);
                uint weapon = pick != 0 ? pick : rule != null && rule.WeaponId != 0 ? unchecked((uint)rule.WeaponId)
                    : defPick != 0 ? defPick : unchecked((uint)def.WeaponId);
                uint off = bot.Rig.C.MonsterOffhandPick(m.Wcid, m.Name, out _);
                string pet = bot.Rig.C.MonsterPetPick(m.Wcid, m.Name, out _);
                // Every other field as combat reads it: a value that asks the DEFAULT row is that row's.
                var text = new System.Text.StringBuilder().Append(weapon).Append('/').Append(off).Append('/').Append(pet);
                foreach (var field in MonsterRuleFields.All)
                {
                    var one = new MonsterRule();
                    field.Copy(field.Defers != null && field.Defers(used) ? def : used, one);
                    text.Append('|').Append(field.Name).Append('=').Append(JsonSerializer.Serialize(one, RynthAiJsonContext.Default.MonsterRule));
                }
                // The damage type the pet may take: only one a rule below the DEFAULT row gave.
                text.Append("|petFrom=").Append(rule != null && MonsterRuleFields.FromOwnRule(rule, "DamageType")
                    ? PetChoice.NormalizeElement(rule.DamageType) : "");
                return text.ToString();
            }
            var before = monsters.Select(Given).ToList();
            int rules = bot.S.MonsterRules.Count;
            moved += bot.Store.PickRecords().Count + (bot.Store.GetDefaultWeapon() != 0 ? 1 : 0);
            FakeHost.Logs.Clear();
            bot.Tick();
            Check.True(MonsterPicks.TakesPicks(bot.S.MonsterRules), $"sample {files}: brought up to date");
            int differ = 0;
            for (int i = 0; i < monsters.Count; i++)
            {
                compared++;
                string after = Given(monsters[i]);
                if (after != before[i]) { differ++; Console.WriteLine($"     sample {files}, wcid {monsters[i].Wcid} '{monsters[i].Name}': {before[i]} -> {after}"); }
            }
            Check.Eq(differ, 0, $"sample {files}: monsters given something else");
            foreach (string line in FakeHost.Logs.Where(l => l.Contains("is not kept"))) Console.WriteLine("     " + line);
            Console.WriteLine($"     sample {files}: {monsters.Count} monsters, {rules} rules before, {bot.S.MonsterRules.Count} after");
        }
        Console.WriteLine($"     {files} sample(s), {compared} monsters compared, {moved} stored picks");
    }

    private static void NothingElse()
    {
        var rig = new MonsterResolverTests.Rig();
        var s = rig.S;
        s.SummonPets = true;
        s.ConsumableRules.Add(new ConsumableRule { Id = unchecked((int)FireEssence), Name = "Fire Moar Essence (50)", Type = "Pet" });
        s.ConsumableRules.Add(new ConsumableRule { Id = unchecked((int)FrostEssence), Name = "Frost Moar Essence (50)", Type = "Pet" });
        s.PetElement = "Cold";
        rig.Default.DamageType = "Fire";
        rig.Default.RulesSchema = MonsterPicks.Schema;
        var before = rig.Ask().Get(DecisionKey.Pet);
        Check.Eq(before.Value, "Frost Moar Essence (50)", "with no rule: the Pet element setting, whatever the DEFAULT row's damage");

        s.MonsterRules = MonsterPicks.SetWeapon(s.MonsterRules, "Test Dummy", Lightning);
        var made = s.MonsterRules.Single(r => r.Name == "Test Dummy");
        Check.Eq(made.DamageType, "Fire", "the made rule shows the DEFAULT row's damage");
        var after = rig.Ask().Get(DecisionKey.Pet);
        Check.Eq(after.Value, before.Value, "and its pet is unchanged: " + after.Why);
        Check.Eq(after.Source, before.Source, "from the same place");
        Check.True(MonsterRuleMatch.Find(s.MonsterRules, "Test Dummy", null) == null, "no rule covers the monster");
        Check.True(MonsterPicks.IsPickRule(made), "it lists no monster");

        string file = Path.Combine(Program.TempRoot, "rule-picks-merge.json");
        File.WriteAllText(file, JsonSerializer.Serialize(new List<MonsterRule> { new() { Name = "Test Dummy", Priority = 4 } },
            RynthAiJsonContext.Default.MonsterRuleList));
        var importer = typeof(RynthAiPlugin).Assembly.GetType("RynthCore.Plugin.RynthAi.ProfileImport.VirindiTankProfileImporter")!;
        var merge = importer.GetMethod("TryMergeMonsterFile", BindingFlags.Static | BindingFlags.NonPublic)!;
        object result = Activator.CreateInstance(merge.GetParameters()[2].ParameterType, true)!;
        merge.Invoke(null, new object[] { file, s, result });
        merge.Invoke(null, new object[] { file, s, result });
        Check.Eq(s.MonsterRules.Count(r => r.Name == "Test Dummy"), 1, "an imported rule takes the pick rule's place, once");
        MonsterRuleFields.Materialize(s.MonsterRules);
        var imported = MonsterRuleMatch.Find(s.MonsterRules, "Test Dummy", null)!;
        Check.Eq((imported.Priority, imported.WeaponPick, imported.WeaponId), (4, (int?)unchecked((int)Lightning), 0), "and keeps the pick");
        var replaced = new MonsterRule { Name = "Test Dummy", Priority = 8, WeaponId = unchecked((int)Fire) };
        MonsterPicks.Replace(s.MonsterRules, replaced);
        Check.Eq((s.MonsterRules.Count(r => r.Name == "Test Dummy"), replaced.WeaponPick), (1, (int?)unchecked((int)Lightning)), "so does a rule that replaces it");

        s.MonsterRules = MonsterPicks.SetPet(s.MonsterRules, "Other Dummy", "E:Fire");
        made = s.MonsterRules.Single(r => r.Name == "Other Dummy");
        MonsterRuleFields.MarkSet(made, "Priority");
        Check.False(MonsterPicks.IsPickRule(made), "once anything else is set on it, it is a listed monster");

        // An element a rule names stays set when the list is slimmed, though the DEFAULT row says the same.
        var rules = new List<MonsterRule> { new() { Name = "Default", DamageType = "Fire" }, new() { Name = "Rat", DamageType = "Fire" } };
        MonsterRuleFields.Slim(rules);
        Check.True(rules[1].Set!.Contains("DamageType"), "the rule's own element: " + string.Join(",", rules[1].Set!));
        Check.False(rules[1].Set!.Contains("Priority"), "what it only repeats is let go");
    }

    // A list slimmed from VirindiTank's, where most rules repeat the DEFAULT row, leaves rules that set
    // nothing. A pick on one made it look made for the pick: the meta and the import passed it over,
    // and clearing the pick removed it.
    private static void OwnEmptyRule()
    {
        var rules = new List<MonsterRule> { new() { Name = "Default", Priority = 2 }, new() { Name = "Drudge", Priority = 2 } };
        MonsterRuleFields.Slim(rules);
        MonsterRuleFields.Materialize(rules);
        MonsterRule drudge = rules[1];
        Check.Eq(drudge.Set!.Count, 0, "slimmed: it sets nothing");

        // The move from the damage store puts the pick on it, and makes a rule where there is none.
        rules[0].RulesSchema = MonsterRuleFields.Schema;
        rules = MonsterPicks.Move(rules, new[] { new MonsterPicks.Stored(1, "Drudge", 23, 0, "", 5), new MonsterPicks.Stored(2, "Mosswart", 24, 0, "", 5) }, 0, _ => { });
        MonsterRuleFields.Materialize(rules);
        MonsterRule made = rules.Single(r => r.Name == "Mosswart");
        Check.Eq((drudge.WeaponPick, drudge.PicksOnly, MonsterPicks.IsPickRule(drudge)), ((int?)23, (bool?)null, false), "the player's rule holds the pick and stays a rule");
        Check.Eq((made.PicksOnly, MonsterPicks.IsPickRule(made)), ((bool?)true, true), "the rule made for one is marked");
        Check.True(ReferenceEquals(MonsterRuleMatch.Find(rules, "Drudge", null)?.Primary ?? MonsterRuleMatch.Find(rules, "Drudge", null), drudge), "it still covers its monster");

        // An import by name leaves it: the player has a rule for the monster.
        Check.False(MonsterPicks.AddOver(rules, new MonsterRule { Name = "Drudge", Priority = 4 }), "an imported rule doesn't take its place");

        // Cleared, by Auto and by removing the row.
        rules = MonsterPicks.SetWeapon(rules, "Drudge", 0);
        Check.True(rules.Contains(drudge) && drudge.WeaponPick == null, "Auto clears the pick only");
        rules = MonsterPicks.SetPet(rules, "Drudge", "E:Fire");
        rules = MonsterPicks.Forget(rules, "Drudge");
        Check.True(rules.Contains(drudge) && !MonsterPicks.HasPick(drudge), "so does removing the Damage row");

        // The rule made for a pick goes with its last one.
        rules = MonsterPicks.SetPet(rules, "Mosswart", "E:Cold");
        rules = MonsterPicks.SetWeapon(rules, "Mosswart", 0);
        Check.True(rules.Contains(made), "while a pick is left");
        rules = MonsterPicks.SetPet(rules, "Mosswart", "");
        Check.False(rules.Contains(made), "and goes with the last");

        // Once anything is set on it, it is a rule like any other, also after letting that go again.
        rules = MonsterPicks.SetWeapon(rules, "Tusker", 25);
        made = rules.Single(r => r.Name == "Tusker");
        made.Priority = 5;
        MonsterRuleFields.Materialize(rules);
        Check.Eq((made.PicksOnly, string.Join(",", made.Set!)), ((bool?)null, "Priority"), "a field set takes the mark off");
        made.Set!.Clear();
        MonsterRuleFields.Materialize(rules);
        rules = MonsterPicks.SetWeapon(rules, "Tusker", 0);
        Check.True(rules.Contains(made), "and it stays");

        // The mark travels in the file and the panel's list, and is written only where it is.
        rules = MonsterPicks.SetWeapon(rules, "Banderling", 26);
        string json = JsonSerializer.Serialize(rules, RynthAiJsonContext.Default.MonsterRuleList);
        Check.Eq(json.Split("\"PicksOnly\"").Length - 1, 1, "one rule carries it: " + json);
        var back = JsonSerializer.Deserialize(json, RynthAiJsonContext.Default.MonsterRuleList)!;
        MonsterRuleFields.Materialize(back);
        Check.True(MonsterPicks.IsPickRule(back.Single(r => r.Name == "Banderling")), "read back");
    }

    private static void FileSwapped()
    {
        using var bot = new Bot("file-swap");
        bot.S.EnsureDefaultRule();
        bot.S.MonsterRules.Add(new MonsterRule { Name = "Drudge", Priority = 3 });
        bot.SaveRules();
        string first = File.ReadAllText(bot.RulesFile);
        Check.True(first.Contains("Drudge"), "saved");
        string folder = Path.GetDirectoryName(bot.RulesFile)!;
        Check.Eq(Directory.GetFiles(folder, "*.tmp").Length, 0, "nothing left beside it");

        // Held open by another program that lets nobody replace it.
        using (new FileStream(bot.RulesFile, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            bot.S.MonsterRules.Add(new MonsterRule { Name = "Olthoi" });
            bot.SaveRules();
        }
        Check.Eq(File.ReadAllText(bot.RulesFile), first, "the file is as it was");
        Check.Eq(Directory.GetFiles(folder, "*.tmp").Length, 0, "and no leftover");
        bot.SaveRules();
        Check.True(File.ReadAllText(bot.RulesFile).Contains("Olthoi"), "the next save lands");
    }

    private static void SwapFailed()
    {
        string folder = Path.Combine(Program.TempRoot, "monsters-swap");
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "Tester.json");
        string[] Tmps() => Directory.GetFiles(folder, "*.tmp");
        LegacyDashboardRenderer.WriteMonstersText(path, "old");

        // Windows can fail a replace after it has taken the old file away.
        LegacyDashboardRenderer.WriteMonstersText(path, "new", (_, target) => { File.Delete(target); throw new IOException("1176"); });
        Check.Eq((File.ReadAllText(path), Tmps().Length), ("new", 0), "the new file is put in its place");

        // Where even that can't be done, the new copy is left where it is.
        bool threw = false;
        try
        {
            LegacyDashboardRenderer.WriteMonstersText(path, "newer", (_, target) =>
            {
                File.Delete(target);
                Directory.CreateDirectory(target);
                throw new IOException("1176");
            });
        }
        catch (IOException) { threw = true; }
        Check.True(threw && Tmps().Length == 1 && File.ReadAllText(Tmps()[0]) == "newer", "kept, and the save says it failed");
        Directory.Delete(path);
        File.Delete(Tmps()[0]);

        // A replace that fails with the old file still there leaves that, and no .tmp.
        LegacyDashboardRenderer.WriteMonstersText(path, "old");
        try { LegacyDashboardRenderer.WriteMonstersText(path, "lost", (_, _) => throw new IOException("in use")); }
        catch (IOException) { }
        Check.Eq((File.ReadAllText(path), Tmps().Length), ("old", 0), "as before");

        // Loading: a crash's leftovers go, but only beside a file that reads.
        using var bot = new Bot("stale-tmp");
        bot.S.MonsterRules.Add(new MonsterRule { Name = "Drudge" });
        bot.SaveRules();
        var load = typeof(LegacyDashboardRenderer).GetMethod("LoadMonstersFromFile", Any)!;
        string Left(string suffix, bool old)
        {
            string file = bot.RulesFile + suffix;
            File.WriteAllText(file, "[]");
            if (old) File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddHours(-1));
            return file;
        }
        string stale = Left(".4242.tmp", old: true), fresh = Left(".4243.tmp", old: false), other = Left(".notes.tmp", old: true);
        string good = File.ReadAllText(bot.RulesFile);
        File.WriteAllText(bot.RulesFile, "[{ cut off");
        load.Invoke(bot.Dash, new object[] { false });
        Check.True(File.Exists(stale), "the file doesn't read: everything beside it stays");
        File.Delete(bot.RulesFile);
        load.Invoke(bot.Dash, new object[] { false });
        Check.True(File.Exists(stale), "no file: likewise");
        File.WriteAllText(bot.RulesFile, good);
        load.Invoke(bot.Dash, new object[] { false });
        Check.Eq((File.Exists(stale), File.Exists(fresh), File.Exists(other)), (false, true, true),
            "the old leftover goes; one being written now, and a file of another kind, stay");
    }

    private static void OldEngine()
    {
        using var bot = new Bot("old-engine");
        bot.S.MonsterRules.Add(new MonsterRule { Name = "Sewer Rat", Priority = 3 });
        bot.Store.RecordKill(Fire, Dummy, "Test Dummy", "Fire", 6, 3, 100);
        bot.SaveRules();
        bot.Tick();
        bot.P.SetMonsterWeapon(Dummy, Fire);
        bot.P.SetMonsterOffhand(Dummy, Shield);
        bot.P.SetDefaultWeapon(Lightning);
        bot.P.ApplyPickEdits();

        // The panel sends the rules back without the fields it doesn't have, one priority changed.
        string Strip(string json, string rule, string field, int value, params string[] keys)
        {
            using var doc = JsonDocument.Parse(json);
            var rules = doc.RootElement.EnumerateObject().First(p => p.Name.Equals("rules", StringComparison.OrdinalIgnoreCase))
                .Value.EnumerateArray().Select(r =>
                r.EnumerateObject().Where(p => !keys.Contains(p.Name, StringComparer.OrdinalIgnoreCase))
                 .ToDictionary(p => p.Name, p => (object)p.Value.Clone())).ToList();
            foreach (var r in rules)
                if (r.TryGetValue("Name", out var n) && n.ToString() == rule) r[field] = value;
            return JsonSerializer.Serialize(new Dictionary<string, object> { ["rules"] = rules });
        }
        string[] newKeys = { "Set", "RulesSchema", "WeaponPick", "WeaponPickName", "WeaponPickElement", "WeaponPickNameId", "OffhandPick", "PetPick", "PicksOnly" };
        bot.Dash.ApplyMonstersJson(Strip(bot.Dash.BuildMonstersJson(), "Sewer Rat", "Priority", 9, newKeys));
        var own = bot.S.MonsterRules.Single(r => r.Name == "Test Dummy");
        Check.Eq((own.WeaponPick, own.OffhandPick), ((int?)unchecked((int)Fire), (int?)unchecked((int)Shield)), "kept");
        Check.True(MonsterPicks.IsPickRule(own), "and it still sets nothing: " + string.Join(",", own.Set ?? new List<string>()));
        Check.Eq((bot.S.MonsterRules[0].WeaponPick, bot.S.MonsterRules.Single(r => r.Name == "Sewer Rat").Priority, bot.S.MonsterRules[0].RulesSchema),
            ((int?)unchecked((int)Lightning), 9, MonsterPicks.Schema), "its change is taken, the default pick and the list's version stay");

        // It sets a weapon on the rule: the rule's own, beside the pick.
        bot.Dash.ApplyMonstersJson(Strip(bot.Dash.BuildMonstersJson(), "Test Dummy", "WeaponId", 12345));
        own = bot.S.MonsterRules.Single(r => r.Name == "Test Dummy");
        Check.Eq((own.WeaponId, own.WeaponPick, string.Join(",", own.Set!)), (12345, (int?)unchecked((int)Fire), "WeaponId"), "both");

        // A sender that has the fields clears a pick with 0.
        bot.Dash.ApplyMonstersJson(Strip(bot.Dash.BuildMonstersJson(), "Test Dummy", "WeaponPick", 0));
        own = bot.S.MonsterRules.Single(r => r.Name == "Test Dummy");
        Check.Eq((own.WeaponPick, own.OffhandPick), ((int?)null, (int?)unchecked((int)Shield)), "that one only");
    }
}
