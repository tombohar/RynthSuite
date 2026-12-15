using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using RynthCore.Plugin.RynthAi;
using RynthCore.Plugin.RynthAi.CreatureData;
using RynthCore.Plugin.RynthAi.LegacyUi;
using RynthCore.PluginSdk;
using RynthCore.RynthAiHostTests.Fakes;
using RynthCore.RynthAiTests.Harness;

namespace RynthCore.RynthAiHostTests.Tests;

// What the stored numbers are allowed to say (a best needs a comparison), and element probing:
// a caster tries each element on a monster nothing is known about.
internal static class LearningTests
{
    private const uint Mob = 717171;
    private const string Name = "Test Dummy";
    private static readonly BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    public static void Register(Runner r)
    {
        r.Add("learned best weapon: only by seconds per kill, against another with three timed kills", BestWeapon);
        r.Add("learned best element: casts to kill, else damage at one spell level, never one element alone", BestElement);
        r.Add("learned best: the ranking and the resolver say what was compared", Described);
        r.Add("element probe store: ratios to the best, one-cast kills first, kept in the file", ProbeStore);
        r.Add("element probe: a caster tries each element twice, then casts the one that did most", ProbeCasts);
        r.Add("element probe: with a blocked arc, elements are compared at the level that is cast", ProbeBlockedArc);
        r.Add("element probe: not with an elemental wand, a damage type, a vulnerability, a known monster or switched off", ProbeNot);
    }

    private static MonsterDamageStore Store(string folderName, out string folder)
    {
        folder = Path.Combine(Program.TempRoot, folderName);
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        Directory.CreateDirectory(folder);
        var s = new MonsterDamageStore();
        s.SetCharacter(folder);
        return s;
    }

    private static void Timed(MonsterDamageStore s, uint weapon, int kills, double sec)
    {
        for (int i = 0; i < kills; i++) s.RecordFightTime(weapon, Mob, Name, sec, null);
    }

    private static void BestWeapon()
    {
        var s = Store("learned-weapon", out _);
        Timed(s, 11, 10, 4);
        Check.Eq(s.GetBestWeapon(Mob), 0u, "the only weapon ever used is not a best");
        Timed(s, 12, 2, 9);
        Check.Eq(s.GetBestWeapon(Mob), 0u, "two timed kills are not enough to compare with");
        Timed(s, 12, 1, 9);
        Check.True(s.TryGetLearnedWeapon(Mob, 0, out var best), "three each");
        Check.Eq((best.WeaponId, best.Kills, best.OtherId, best.OtherKills), (11u, 10, 12u, 3), "the faster, and what it beat");
        Check.Near(best.Sec, 4, 1e-9, "its seconds");
        Timed(s, 13, 3, 4);
        Check.Eq(s.GetBestWeapon(Mob), 11u, "level with another: the one with more kills, as a third is still behind");

        var level = Store("learned-weapon-level", out _);
        Timed(level, 11, 3, 5);
        Timed(level, 12, 3, 5);
        Check.Eq(level.GetBestWeapon(Mob), 0u, "level: neither is ahead");

        // A difficulty tier has its own fight times.
        s.Difficulty = 4;
        Check.Eq(s.GetBestWeapon(Mob), 0u, "nothing timed at tier 4");
        Timed(s, 12, 3, 6);
        Timed(s, 11, 3, 8);
        Check.Eq(s.GetBestWeapon(Mob), 12u, "tier 4's own best");
        Check.Eq(s.GetBestWeapon(Mob, 0), 11u, "tier 0's unchanged");
    }

    private static void BestElement()
    {
        var s = Store("learned-element", out _);
        for (int i = 0; i < 6; i++) s.RecordKill(11, Mob, Name, "Fire", 7, 2, 400);
        for (int i = 0; i < 4; i++) s.RecordHit(11, Mob, Name, "Fire", 7, 300, false);
        Check.Eq(s.GetBestElement(Mob), "", "only Fire was ever used");
        for (int i = 0; i < 2; i++) s.RecordKill(11, Mob, Name, "Cold", 7, 4, 400);
        Check.Eq(s.GetBestElement(Mob), "", "two counted Cold kills are not enough");
        for (int i = 0; i < 3; i++) s.RecordHit(11, Mob, Name, "Cold", 6, 500, false);
        Check.Eq(s.GetBestElement(Mob), "", "damage at another spell level doesn't compare");
        for (int i = 0; i < 3; i++) s.RecordHit(11, Mob, Name, "Cold", 7, 100, false);
        Check.True(s.TryGetLearnedElement(Mob, 0, out var byDamage), "three hits each at level 7");
        Check.Eq((byDamage.Element, byDamage.ByCasts, byDamage.Other, byDamage.SpellTier), ("Fire", false, "Cold", 7), "by damage");
        Check.Eq(byDamage.Describe(), "learned: Fire 300 damage over 4 hits vs Cold 100 over 3 (spell level 7)", "in words");

        s.RecordKill(11, Mob, Name, "Cold", 7, 4, 400);
        Check.True(s.TryGetLearnedElement(Mob, 0, out var byCasts), "now three counted Cold kills");
        Check.Eq((byCasts.Element, byCasts.ByCasts, byCasts.Samples, byCasts.OtherSamples), ("Fire", true, 6, 3), "by casts to kill");
        Check.Eq(byCasts.Describe(), "learned: Fire 2.0 casts/kill over 6 kills vs Cold 4.0 over 3", "in words");

        // Crits don't count as damage, and a tier has its own casts to kill.
        var t = Store("learned-element-crit", out _);
        for (int i = 0; i < 3; i++) t.RecordHit(11, Mob, Name, "Fire", 7, 900, true);
        for (int i = 0; i < 3; i++) t.RecordHit(11, Mob, Name, "Cold", 7, 100, false);
        Check.Eq(t.GetBestElement(Mob), "", "Fire has only crits");
        t.Difficulty = 2;
        for (int i = 0; i < 3; i++) t.RecordKill(11, Mob, Name, "Acid", 7, 3, 400);
        for (int i = 0; i < 3; i++) t.RecordKill(11, Mob, Name, "Pierce", 7, 5, 400);
        Check.Eq(t.GetBestElement(Mob), "Acid", "tier 2's casts to kill");
        Check.Eq(t.TryGetLearnedElement(Mob, 0, out _), false, "tier 0 has none");
    }

    private static void Described()
    {
        var rig = new Rig();
        for (int i = 0; i < 6; i++) rig.Store.RecordKill(Orb, Mob, Name, "Cold", 6, 2, 400);
        for (int i = 0; i < 4; i++) rig.Store.RecordKill(Orb, Mob, Name, "Fire", 6, 5, 400);
        var weak = rig.C.WeaknessFor(Mob, Name)!;
        Check.Eq((weak.Source, weak.Order[0].Element, weak.Samples), ("learned", "Cold", 6), "the ranking");
        rig.S.TryElementsOnUnknown = false;
        var d = rig.C.ResolveMonster(Name, Mob);
        var element = d.Get("element");
        Check.Eq(element.Value, "Cold", "the element");
        Check.True(element.Source != "weakness", "not called a weakness");
        var weapon = d.Get("weapon");
        Check.True(weapon.Why.Contains("learned: Cold 2.0 casts/kill over 6 kills vs Fire 5.0 over 4")
                   || element.Why.Contains("learned: Cold 2.0"), "what was compared: " + weapon.Why);

        for (int i = 0; i < 3; i++) rig.Store.RecordFightTime(Orb, Mob, Name, 4, null);
        for (int i = 0; i < 3; i++) rig.Store.RecordFightTime(Staff, Mob, Name, 6, null);
        weapon = rig.C.ResolveMonster(Name, Mob).Get("weapon");
        Check.True(weapon.Why.Length > 0, "a weapon reason");
    }

    private static void ProbeStore()
    {
        var s = Store("probe-store", out string folder);
        void Hits(string element, double damage) { s.NoteProbeTry(Mob, Name, element, 6); s.NoteProbeTry(Mob, Name, element, 6); for (int i = 0; i < 2; i++) s.RecordHit(11, Mob, Name, element, 6, damage, false); }
        Hits("Fire", 400);
        Hits("Cold", 200);
        for (int i = 0; i < ProbeTries; i++) s.NoteProbeTry(Mob, Name, "Acid", 6);
        Check.True(s.GetProbeStat(Mob, "Acid", 6).Settled, "an element that never hits is given up on");
        Check.False(s.GetProbeStat(Mob, "Pierce", 6).Settled, "an untried one isn't");
        Check.False(s.TryGetProbeResult(Mob, out _), "no ranking while the probe runs");
        s.MarkProbed(Mob, Name, 6, new[] { "Fire", "Cold", "Acid" });
        Check.True(s.TryGetProbeResult(Mob, out var result), "finished");
        Check.Eq(string.Join(",", result.Order.Select(o => $"{o.Element} {o.Mult:0.00}")), "Fire 1.00,Cold 0.50", "ratios; Acid never gave a number");
        Check.Eq(result.Samples, 4, "the hits behind it");

        // An element that kills in one cast sends no damage line: it is first.
        for (int i = 0; i < 2; i++) s.RecordKill(11, Mob, Name, "Pierce", 6, 1, 0);
        s.MarkProbed(Mob, Name, 6, new[] { "Fire", "Cold", "Acid", "Pierce" });
        s.TryGetProbeResult(Mob, out result);
        Check.Eq((result.Order[0].Element, result.Order[0].Mult), ("Pierce", 1.0), "the one-cast killer");
        Check.True(result.Order[1].Mult < 1.0, "the rest below it");

        s.SaveIfDirty();
        var again = new MonsterDamageStore();
        again.SetCharacter(folder);
        Check.True(again.TryGetProbeResult(Mob, out var reloaded), "reloaded");
        Check.Eq(reloaded.Order.Count, 3, "the same elements");
        Check.Eq(again.GetProbeStat(Mob, "Acid", 6).Tries, ProbeTries, "and tries");

        again.DeleteRow(Mob, 11, "Fire", 6);
        Check.False(again.TryGetProbeResult(Mob, out _), "a deleted row reopens the probe");
        again.ClearAllStats();
        Check.Eq(again.GetProbeStat(Mob, "Acid", 6).Tries, 0, "a stats reset forgets it");
    }

    private const int ProbeTries = MonsterDamageStore.ProbeMaxTries;

    private const uint Player = 0x50000C01, Monster = 0x80001001, Orb = 0x80000701, Staff = 0x80000702;

    /// <summary>A war caster with a wand of no element, knowing four level VI bolts, fighting a
    /// monster no table knows, under a Default rule with damage type Auto.</summary>
    private sealed class Rig
    {
        public readonly LegacyUiSettings S = new();
        public readonly CombatManager C;
        public readonly MonsterDamageStore Store = new();
        public readonly MonsterRule Default = new() { Name = "Default", UseBolt = true };
        public readonly WorldObject Target;
        // Ahead of the real clock: anything the rig stamped while being built is in the past.
        public DateTime Now = new(2100, 1, 1, 12, 0, 0);

        public Rig(params string[] book)
        {
            FakeHost.Reset();
            FakeHost.WeaponCalls = true;
            FakeHost.CombatModeValue = CombatMode.Magic;
            if (book.Length == 0) book = new[] { "Flame Bolt VI", "Frost Bolt VI", "Force Bolt VI", "Whirling Blade VI" };
            foreach (string n in book)
                foreach (var row in SpellTable.Named(n)) FakeHost.Spellbook.Add((uint)row.Id);
            S.MinSkillLevelTier1 = 0; S.MinSkillLevelTier2 = 0; S.MinSkillLevelTier3 = 0;
            S.MinSkillLevelTier4 = 0; S.MinSkillLevelTier5 = 0; S.MinSkillLevelTier6 = 0;
            S.MinSkillLevelTier7 = 10000; S.MinSkillLevelTier8 = 10000;
            S.RingRange = 0;
            S.MonsterRange = 20;
            S.EnableCombat = true;
            FakeHost.Names[Orb] = "Plain Orb";
            FakeHost.ItemTypes[Orb] = 0x8000;
            FakeHost.Containers[Orb] = unchecked((int)Player);
            FakeHost.Names[Staff] = "Plain Staff";
            FakeHost.ItemTypes[Staff] = 0x8000;
            FakeHost.Containers[Staff] = unchecked((int)Player);
            FakeHost.Appraised.Add(Orb);
            FakeHost.Appraised.Add(Staff);
            FakeHost.PlayerPose = (0x0101001Bu, 0f, 0f, 0f);
            FakeHost.Positions[Player] = FakeHost.PlayerPose;
            FakeHost.Names[Monster] = Name;
            FakeHost.Positions[Monster] = (0x0101001Bu, 0f, 10f, 0f);
            FakeHost.ItemTypes[Monster] = 0x10;
            FakeHost.Wcids[Monster] = Mob;
            var host = FakeHost.Create(Player);
            var cache = FakeHost.MakeCache(host, Player, new[] { Monster, Orb, Staff });
            C = new CombatManager(host, S, cache);
            C.SetPlayerId(Player);
            C.SetDamageStores(null, Store);
            var sm = new SpellManager(host, S);
            sm.InitializeNatively();
            sm.RefreshKnownSpells();
            C.SetSpellManager(sm);
            C.InHandOverride = () => unchecked((int)Orb);
            S.ItemRules = new List<ItemRule> { new() { Id = unchecked((int)Orb), Name = "Plain Orb", Element = "" } };
            S.MonsterRules = new List<MonsterRule> { Default };
            C.ScanNearbyTargets();
            C.activeTargetId = unchecked((int)Monster);
            Set("_fightTargetId", unchecked((int)Monster));
            Set("_fightTargetWcid", Mob);
            Set("_fightTargetName", Name);
            Target = cache[unchecked((int)Monster)]!;
        }

        private void Set(string field, object value) => typeof(CombatManager).GetField(field, Any)!.SetValue(C, value);

        /// <summary>One attack cycle; returns the spell cast.</summary>
        public string Attack()
        {
            Now = Now.AddSeconds(3);
            Set("_awaitingCastResolution", false);
            int before = FakeHost.Casts.Count;
            typeof(CombatManager).GetMethod("AttackWithMagic", Any)!.Invoke(C, new object[] { Target });
            if (FakeHost.Casts.Count == before) return "(none: " + C.LastCombatSkipReason + ")";
            return SpellTableStub.GetById(FakeHost.Casts[^1].SpellId)?.Name ?? "?";
        }

        public void Hit(string spell, int damage) => C.HandleChatForDamage($"You blast {Name} for {damage} points with {spell}.", 7);

        public void Run(Action body)
        {
            var old = RynthClock.TestNow;
            RynthClock.TestNow = () => Now;
            try { body(); }
            finally { RynthClock.TestNow = old; }
        }
    }

    private static readonly Dictionary<string, int> Damage = new()
    {
        ["Whirling Blade VI"] = 100, ["Flame Bolt VI"] = 300, ["Frost Bolt VI"] = 200, ["Force Bolt VI"] = 60,
    };

    private static void ProbeCasts()
    {
        var rig = new Rig();
        rig.Run(() =>
        {
            var d = rig.C.ResolveMonster(unchecked((int)Monster))!;
            var element = d.Get("element");
            Check.True(element.Why.StartsWith("no known weakness, so elements are tried (spell level 6)"), "/ra why says it: " + element.Why);
            Check.Eq(rig.Store.GetProbeStat(Mob, element.Value, 6).Tries, 0, "asking spends no try");

            var cast = new List<string>();
            for (int i = 0; i < 8; i++)
            {
                string spell = rig.Attack();
                cast.Add(spell);
                if (Damage.TryGetValue(spell, out int dmg)) rig.Hit(spell, dmg);
            }
            Check.Eq(string.Join(",", cast.GroupBy(s => s).Select(g => $"{g.Key} x{g.Count()}").OrderBy(s => s)),
                "Flame Bolt VI x2,Force Bolt VI x2,Frost Bolt VI x2,Whirling Blade VI x2", "each element twice");
            Check.True(cast.Take(4).Distinct().Count() == 4, "all once before any twice: " + string.Join(",", cast));
            Check.False(rig.Store.TryGetProbeResult(Mob, out _), "marked at the next cast");
            rig.Attack();
            Check.True(rig.Store.TryGetProbeResult(Mob, out var result), "finished");
            Check.Eq(result.Order[0].Element, "Fire", "the most damage");
            var weak = rig.C.WeaknessFor(Mob, Name)!;
            Check.Eq(weak.Source, "learned by trying 4 elements", "its ranking");
            Check.Near(weak.Order[1].Mult, 200.0 / 300, 1e-9, "a real ratio");
            Check.Eq(rig.Attack(), "Flame Bolt VI", "the best one from now on");
            Check.Eq(rig.Attack(), "Flame Bolt VI", "and again");
        });

        // A damage line that lands after the next cast went out is learned under the spell it names.
        var late = new Rig();
        late.Run(() =>
        {
            string first = late.Attack(), second = late.Attack();
            late.Hit(first, 111);
            string element = first.StartsWith("Flame") ? "Fire" : first.StartsWith("Frost") ? "Cold" : first.StartsWith("Force") ? "Pierce" : "Slash";
            Check.True(second != first, "two elements");
            Check.Eq(late.Store.GetProbeStat(Mob, element, 6).Hits, 1, "the first spell's element got the hit");
        });
    }

    // An uneven spellbook: arcs at VI, the bolts a blocked arc gives way to only at IV. The probe
    // used to pick its level from the arcs, so the bolt cast was counted where it never looked and
    // the same element was tried for ever.
    private static void ProbeBlockedArc()
    {
        var rig = new Rig("Flame Arc VI", "Frost Arc VI", "Flame Bolt IV", "Frost Bolt IV");
        rig.Default.UseArc = true;
        rig.Default.UseRing = true;          // no ring is known
        rig.S.RingRange = 5;
        rig.C.RingCountOverride = () => 5;
        bool blocked = true;
        rig.C.ArcBlockedOverride = _ => blocked;
        rig.Run(() =>
        {
            Check.True(rig.C.ResolveMonster(unchecked((int)Monster))!.Get("element").Why.Contains("(spell level 4)"), "/ra why names the level cast");
            var cast = new List<string>();
            for (int i = 0; i < 4; i++)
            {
                rig.C.ForgetArcVerdict();
                string spell = rig.Attack();
                cast.Add(spell);
                rig.Hit(spell, spell.StartsWith("Flame") ? 300 : 200);
            }
            Check.Eq(string.Join(",", cast.GroupBy(s => s).Select(g => $"{g.Key} x{g.Count()}").OrderBy(s => s)),
                "Flame Bolt IV x2,Frost Bolt IV x2", "each element twice, in the bolt cast");
            Check.Eq((rig.Store.GetProbeStat(Mob, "Fire", 4).Tries, rig.Store.GetProbeStat(Mob, "Cold", 4).Tries), (2, 2), "counted at its level");
            rig.C.ForgetArcVerdict();
            rig.Attack();
            Check.True(rig.Store.TryGetProbeResult(Mob, out var result) && result.Order[0].Element == "Fire", "finished");
            var rings = FakeHost.Chat.Where(c => c.Contains("Ring spell not found")).ToList();
            Check.True(rings.Count > 0 && rings.All(c => c.Contains("for Fire ") || c.Contains("for Cold ")),
                "a missing ring is said only for elements cast, none for those only asked about: " + string.Join(" / ", rings));

            // The arc is clear again: probing is at the arcs' level, where nothing is tried yet.
            blocked = false;
            rig.C.ForgetArcVerdict();
            string arc = rig.Attack();
            Check.True(arc is "Flame Arc VI" or "Frost Arc VI", "the arc: " + arc);
            Check.Eq(rig.Store.GetProbeStat(Mob, "Fire", 6).Tries + rig.Store.GetProbeStat(Mob, "Cold", 6).Tries, 1, "counted at 6");
        });
    }

    private static void ProbeNot()
    {
        void None(string why, Action<Rig> change)
        {
            var rig = new Rig();
            change(rig);
            rig.Run(() =>
            {
                string planned = rig.C.ResolveMonster(unchecked((int)Monster))!.Get("element").Value;
                Check.True(rig.C.ProbeElementFor(rig.Target, Mob, Name, rig.S.MonsterRules[0], planned, unchecked((int)Orb)) == null, why);
                rig.Attack();
                rig.Attack();
                Check.Eq(FakeHost.Casts.Select(c => c.SpellId).Distinct().Count() <= 1, true, why + ": one element cast");
            });
        }
        None("switched off", r => r.S.TryElementsOnUnknown = false);
        None("the rule names a damage type", r => r.Default.DamageType = "Cold");
        None("the rule casts a vulnerability", r => r.Default.ExVuln = "Cold");
        None("a wand with its own element", r => FakeHost.Ints[(Orb, 45)] = 0x10);
        None("a wand not identified yet", r => FakeHost.Appraised.Remove(Orb));

        var known = new Rig();
        Check.True(CreatureWeakness.HasTableRow(0, "Olthoi Worker"), "the server table has it");
        Check.True(known.C.ProbeElementFor(null, 0, "Olthoi Worker", known.Default, "Slash", unchecked((int)Orb)) == null, "no wcid: nothing to keep it under");
    }
}
