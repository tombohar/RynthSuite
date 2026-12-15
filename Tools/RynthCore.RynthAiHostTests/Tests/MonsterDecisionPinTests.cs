using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using RynthCore.Loot;
using RynthCore.PluginCore;
using RynthCore.PluginSdk;
using RynthCore.Plugin.RynthAi;
using RynthCore.Plugin.RynthAi.CreatureData;
using RynthCore.Plugin.RynthAi.LegacyUi;
using RynthCore.RynthAiHostTests.Fakes;
using RynthCore.RynthAiTests.Harness;

namespace RynthCore.RynthAiHostTests.Tests;

// What combat decides today where no other test says it, written before the monster resolver
// (CombatManager.Resolver.cs) took its answers from the same code: which rule applies, and which
// level gives the off hand, the preferred damage, the attack power and the kite.
internal static class MonsterDecisionPinTests
{
    private const uint Player = 0x50000C01, Monster = 0x80001001, Wcid = 515151;
    private const uint Sword = 0x80000401, Dagger = 0x80000402, Shield = 0x80000404, Round = 0x80000405;
    private const int MeleeSlot = 0x00100000, ShieldSlot = 0x00200000;
    private static readonly BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    public static void Register(Runner r)
    {
        r.Add("monster decisions (pin): the rule is the monster's own, else the DEFAULT row, else none", RuleFallsBack);
        r.Add("monster decisions (pin): off hand mode and item from the pick, the rule, the Default row, the setting", OffhandLevels);
        r.Add("monster decisions (pin): preferred damage, attack power and kite from the rule, else the Default row", RuleThenDefault);
    }

    private sealed class Rig
    {
        public readonly LegacyUiSettings S = new();
        public readonly CombatManager C;
        public readonly MonsterDamageStore Store = new();
        public readonly WorldObject Target;

        public Rig()
        {
            FakeHost.Reset();
            FakeHost.WeaponCalls = true;
            FakeHost.WieldCalls = true;
            FakeHost.Skills[(Player, 49)] = (220, 2);   // Dual Wield trained
            Item(Sword, "Long Sword", 0x1, MeleeSlot, combatUse: 1);
            Item(Dagger, "Dagger", 0x1, MeleeSlot, combatUse: 1);
            Item(Shield, "Kite Shield", 0x2, ShieldSlot, combatUse: 4);
            Item(Round, "Round Shield", 0x2, ShieldSlot, combatUse: 4);
            FakeHost.Wcids[Monster] = Wcid;
            var host = FakeHost.Create();
            var cache = FakeHost.MakeCache(host, Player, new[] { Sword, Dagger, Shield, Round });
            C = new CombatManager(host, S, cache);
            C.SetPlayerId(Player);
            C.SetDamageStores(null, Store);
            var skills = new CharacterSkills(host);
            skills.SetPlayerId(Player);
            C.SetCharacterSkills(skills);
            Target = new WorldObject(unchecked((int)Monster), "Test Dummy", AcObjectClass.Monster);
            S.ItemRules = new[] { Sword, Dagger, Shield, Round }
                .Select(i => new ItemRule { Id = unchecked((int)i), Name = FakeHost.Names[i] }).ToList();
        }

        private static void Item(uint id, string name, uint itemType, int validSlots, int combatUse)
        {
            FakeHost.Names[id] = name;
            FakeHost.ItemTypes[id] = itemType;
            FakeHost.Ints[(id, 9)] = validSlots;
            FakeHost.Ints[(id, 51)] = combatUse;
        }

        public MonsterRule? RuleFor(WorldObject t) =>
            (MonsterRule?)typeof(CombatManager).GetMethod("GetRuleForTarget", Any)!.Invoke(C, new object[] { t });
    }

    private static void RuleFallsBack()
    {
        var rig = new Rig();
        rig.S.MonsterRules = new List<MonsterRule>();
        Check.Null(rig.RuleFor(rig.Target), "no rules at all: none");
        var def = new MonsterRule { Name = "Default" };
        var named = new MonsterRule { Name = "Dummy" };
        var conditional = new MonsterRule { Name = "Test Dummy", MatchExpression = "true" };
        rig.S.MonsterRules = new List<MonsterRule> { def, named, conditional };
        Check.True(ReferenceEquals(rig.RuleFor(rig.Target), conditional), "its expression true: the conditional exact-name rule");
        conditional.MatchExpression = "false";
        Check.True(ReferenceEquals(rig.RuleFor(rig.Target), named), "its expression false: the name rule");
        Check.True(ReferenceEquals(rig.RuleFor(new WorldObject(1, "Olthoi", AcObjectClass.Monster)), def), "nothing matches: the Default row");
        Check.Null(rig.C.OwnRuleFor(null, "Olthoi"), "OwnRuleFor never answers with Default");
        Check.True(ReferenceEquals(rig.C.OwnRuleFor(null, "test dummy"), named), "no monster object: expressions not judged");
    }

    private static void OffhandLevels()
    {
        var rig = new Rig();
        var def = new MonsterRule { Name = "Default" };
        var own = new MonsterRule { Name = "Test Dummy" };
        rig.S.MonsterRules = new List<MonsterRule> { def, own };
        (OffhandMode Mode, int Id, string Source) Choice(WorldObject? t = null) => rig.C.OffhandChoiceFor(t ?? rig.Target, own);

        rig.S.OffhandDefault = "Auto";
        Check.Eq(Choice(), (OffhandMode.Auto, 0, ""), "nothing set: the global Auto, no item");
        rig.S.OffhandDefault = "Shield";
        Check.Eq(Choice().Mode, OffhandMode.Shield, "the global setting");
        def.OffhandId = 3;
        Check.Eq(Choice().Mode, OffhandMode.Weapon, "the Default row's mode over the setting");
        own.OffhandId = 1;
        Check.Eq(Choice().Mode, OffhandMode.Auto, "the rule's mode over the Default row's");

        own.OffhandId = unchecked((int)Shield);
        Check.Eq(Choice(), (OffhandMode.Shield, unchecked((int)Shield), "Monsters rule 'Test Dummy' offhand"), "the rule's item decides the mode, over the Default row's");
        own.OffhandId = 0;
        def.OffhandId = unchecked((int)Round);
        Check.Eq(Choice(), (OffhandMode.Shield, unchecked((int)Round), "Default offhand"), "the Default row's item for a rule left on Default");
        rig.Store.SetManualOffhand(Wcid, Dagger);
        Check.Eq(Choice(), (OffhandMode.Weapon, unchecked((int)Dagger), "Damage tab offhand"), "this monster's pick over both, a weapon: dual wield");
        rig.S.ItemRules.RemoveAll(i => i.Id == unchecked((int)Dagger));
        Check.Eq(Choice(), (OffhandMode.Shield, unchecked((int)Round), "Default offhand"), "an unlisted pick is passed over for the next level's item");
        own.OffhandId = unchecked((int)Sword);
        FakeHost.Skills[(Player, 49)] = (10, 1);
        Check.Eq(Choice(), (OffhandMode.Shield, unchecked((int)Round), "Default offhand"), "a rule's weapon without Dual Wield too");
        FakeHost.Skills[(Player, 49)] = (220, 2);
        def.OffhandId = 0;
        own.OffhandId = unchecked((int)Dagger);          // no longer listed, and nothing below names an item
        Check.Eq(Choice(), (OffhandMode.Shield, 0, ""), "down to the setting");
        own.OffhandId = 0;
        def.OffhandId = 4;
        rig.Store.SetManualOffhand(Wcid, Shield);
        Check.Eq(Choice(), (OffhandMode.Shield, unchecked((int)Shield), "Damage tab offhand"), "a pick over the Default row's None");
        def.OffhandId = unchecked((int)Round);

        rig.Store.SetManualOffhand(Wcid, 0);
        own.OffhandId = 4;
        Check.Eq(Choice(), (OffhandMode.None, 0, ""), "None on the rule: no item looked for");
        rig.Store.SetManualOffhand(Wcid, Shield);
        Check.Eq(Choice(), (OffhandMode.None, 0, ""), "not even a pick");
        rig.Store.SetManualOffhand(Wcid, 0);
        own.OffhandId = unchecked((int)Shield);
        Check.Eq(rig.C.OffhandChoiceFor(null, own), (OffhandMode.Shield, 0, ""), "no target: the mode only");
    }

    private static void RuleThenDefault()
    {
        var rig = new Rig();
        var def = new MonsterRule { Name = "Default" };
        var own = new MonsterRule { Name = "Test Dummy" };
        rig.S.MonsterRules = new List<MonsterRule> { def, own };

        Check.Eq(rig.C.PreferredDamageFor(own), "Auto", "both on Auto");
        def.PreferredDamage = "Melee";
        Check.Eq(rig.C.PreferredDamageFor(own), "Melee", "the Default row's");
        Check.Eq(rig.C.PreferredDamageFor(null), "Melee", "no rule: the Default row's");
        own.PreferredDamage = "War";
        Check.Eq(rig.C.PreferredDamageFor(own), "War", "the rule's own");

        Check.Eq(AttackPowerModes.Effective(own, def), AttackPowerModes.Default, "power: the global settings");
        def.AttackPower = "High";
        Check.Eq(AttackPowerModes.Effective(own, def), AttackPowerModes.High, "power: the Default row's");
        own.AttackPower = "Reckless";
        Check.Eq(AttackPowerModes.Effective(own, def), AttackPowerModes.Reckless, "power: the rule's own");

        Check.Eq(KiteModes.Effective(own, def), KiteModes.Off, "kite: both on Default is Off");
        def.Kite = "PullAway";
        Check.Eq(KiteModes.Effective(own, def), KiteModes.PullAway, "kite: the Default row's");
        Check.Eq(KiteModes.Effective(def, def), KiteModes.PullAway, "kite: on the Default row itself");
        own.Kite = "Off";
        Check.Eq(KiteModes.Effective(own, def), KiteModes.Off, "kite: the rule's own");
        def.Kite = "Default";
        own.Kite = "Default";
        Check.Eq(KiteModes.Effective(def, def), KiteModes.Off, "kite: the Default row on Default is Off");
    }
}
