using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using RynthCore.Loot;
using RynthCore.Plugin.RynthAi;
using RynthCore.Plugin.RynthAi.LegacyUi;
using RynthCore.RynthAiHostTests.Fakes;
using RynthCore.RynthAiTests.Harness;

namespace RynthCore.RynthAiHostTests.Tests;

// The Monsters tab's Creature and Life debuffs (2026-12-05 audit). Every one was capped by Creature
// Enchantment, though Imperil, Fester and the vulnerabilities are Life Magic: a character strong in
// Creature and weak in Life cast levels that fizzled, and the other way round cast weak ones.
// Broadside looked for "Missile Weapon Ineptitude Other" (the Missile Weapons skill, not Missile
// Defense, which Broadside of a Barn lowers), and Yield's level 7 for a spell named "Yield".
internal static class DebuffSpellTests
{
    private const uint Player = 0x50000182;
    private const uint STypeCreature = 31, STypeLife = 33, STypeVoid = 43;
    private static readonly string[] Numerals = { "I", "II", "III", "IV", "V", "VI" };
    private static readonly string[] Elements = { "Fire", "Cold", "Lightning", "Acid", "Blade", "Slash", "Pierce", "Bludgeon" };

    public static void Register(Runner r)
    {
        r.Add("debuff spells: every column's names are in the spell catalog, in its school, one family, cast on others", Catalog);
        r.Add("debuff spells: the level is capped by each spell's own school (Life: Imperil, Fester, the vulns; Creature: the rest)", OwnSchool);
        r.Add("debuff spells: Broadside casts the Defenselessness line, Yield's level 7 is Futility", BroadsideAndYield);
        r.Add("debuff spells: a level 7 vulnerability is found by its own name", VulnLevelSeven);
        r.Add("debuff notices: a ticked debuff with no spell says why once a session, per debuff and reason", Notices);
        r.Add("debuff notices: nothing is said while the spellbook isn't read, or for a debuff that can be cast", NoFalseNotice);
        r.Add("debuff notices: each debuff is looked into once a session, and not before the spellbook is read", ExaminedOnce);
    }

    /// <summary>The debuffs of <paramref name="rule"/> the weapon swap would go out for (null = none): the path that
    /// looks at every ticked debuff.</summary>
    private static string Due(CombatManager c, MonsterRule rule)
    {
        var due = (List<string>?)typeof(CombatManager).GetMethod("CastablePendingDebuffs", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(c, new object[] { rule, "Fire" });
        return due == null ? "(none)" : string.Join("|", due);
    }

    private static List<string> Said() => FakeHost.Chat.Where(l => l.Contains("is ticked", StringComparison.Ordinal)).ToList();

    private static void Notices()
    {
        var c = Caster(creature: 60, life: 400, "Imperil Other VI", "Gravity Well");
        var rule = new MonsterRule { Name = "Drudge", Imperil = true, Yield = true, GravityWell = true, ExVuln = "Nether", CustomDebuffs = "No Such Spell" };
        for (int i = 0; i < 3; i++) Check.Eq(Due(c, rule), "Imperil", "only Imperil can be cast");
        var said = Said();
        Check.Eq(said.Count, 4, "one line each for the four that can't (" + string.Join(" / ", said) + ")");
        Check.True(said.Contains("[RynthAi] Monsters: Yield is ticked (rule 'Drudge') but you know no Magic Yield Other spell. It is skipped."), "unknown");
        Check.True(said.Contains("[RynthAi] Monsters: Gravity is ticked (rule 'Drudge') but every level of Vulnerability Other you know is above what your Creature Enchantment allows (level 2). It is skipped."),
            "known only above the skill's level");
        Check.True(said.Contains("[RynthAi] Monsters: the Nether vulnerability is ticked (rule 'Drudge') but there is no Nether vulnerability spell. It is skipped."), "no such vulnerability");
        Check.True(said.Contains("[RynthAi] Monsters: the typed-in debuff 'No Such Spell' is ticked (rule 'Drudge') but you know no No Such Spell spell. It is skipped."), "a typed-in one");
        Check.Eq(FakeHost.Logs.Count(l => l.Contains("Yield is ticked")), 1, "logged once too");

        Check.Eq(Due(c, new MonsterRule { Name = "Mosswart", Yield = true }), "(none)", "another rule with the same debuff");
        Check.Eq(Said().Count, 4, "the same reason isn't said again");

        c.SetPlayerId(Player + 1);   // another character
        Due(c, new MonsterRule { Name = "Mosswart", Yield = true });
        Check.Eq(Said().Count, 5, "a new character hears it again");
    }

    private static void NoFalseNotice()
    {
        var cold = Caster(creature: 400, life: 400);   // no spellbook read yet
        Check.Eq(Due(cold, new MonsterRule { Name = "Drudge", Imperil = true, Yield = true }), "(none)", "nothing castable");
        Check.Eq(Said().Count, 0, "and nothing said: the spellbook may still be loading");

        var fine = Caster(creature: 400, life: 400, "Imperil Other VI", "Futility");
        Check.Eq(Due(fine, new MonsterRule { Name = "Drudge", Imperil = true, Yield = true }), "Imperil|Yield", "both castable");
        Check.Eq(Said().Count, 0, "nothing said");
    }

    private static void ExaminedOnce()
    {
        var c = Caster(creature: 400, life: 400);   // no spellbook read yet
        var sm = (SpellManager)typeof(CombatManager).GetField("_spellManager", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(c)!;
        var note = typeof(CombatManager).GetMethod("NoteDebuffUncastable", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var rule = new MonsterRule { Name = "Drudge" };
        long Lookups(string key)
        {
            long before = sm.KnownSpellLookups;
            note.Invoke(c, new object[] { rule, key });
            return sm.KnownSpellLookups - before;
        }

        Check.Eq(Lookups("Yield"), 0L, "cold: nothing is asked");
        foreach (var row in SpellTable.Named("Imperil Other VI")) FakeHost.Spellbook.Add((uint)row.Id);
        typeof(SpellManager).GetField("_lastKnownRefreshUtc", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(sm, DateTime.MinValue);
        sm.RefreshKnownSpells();

        Check.True(Lookups("Yield") > 0, "once the spellbook is read, the cold call hasn't used up the look");
        Check.Eq(Said().Count, 1, "and the reason is said");
        Check.Eq(Lookups("Yield"), 0L, "the second call asks nothing");
        rule = new MonsterRule { Name = "Mosswart" };
        Check.Eq(Lookups("Yield"), 0L, "nor does another rule with the same debuff");
        Check.True(Lookups("Imperil") > 0, "a debuff with nothing to say (here: known and within skill) is looked into");
        Check.Eq(Lookups("Imperil"), 0L, "once");
        Check.Eq(Said().Count, 1, "nothing more said");

        c.SetPlayerId(Player + 1);   // another character
        Check.True(Lookups("Yield") > 0, "looked into again for a new character");
        Check.Eq(Said().Count, 2, "who hears it");
    }

    private static string SchoolName(AcSkillType s) => s switch
    {
        AcSkillType.LifeMagic => "Life Magic",
        AcSkillType.CreatureEnchantment => "Creature Enchantment",
        _ => s.ToString(),
    };

    private static SpellCatalogEntry Entry(string name)
    {
        SpellCatalogEntry? e = SpellCatalog.GetByName(name);
        Check.True(e != null, $"'{name}' is in the catalog");
        Check.True(SpellDatabase.GetIdByName(name) > 0, $"'{name}' is in the spell table");
        return e!;
    }

    private static void Catalog()
    {
        Check.Eq(string.Join(",", CombatManager.DebuffSpells.Keys.OrderBy(k => k, StringComparer.Ordinal)),
                 "Broadside,Fester,Gravity,Imperil,Yield", "the five columns");
        foreach (var (key, spell) in CombatManager.DebuffSpells)
        {
            int family = Entry($"{spell.Base} I").FamilyId;
            foreach (string name in Numerals.Select(n => $"{spell.Base} {n}").Append(spell.Level7).Append($"Incantation of {spell.Base}"))
            {
                SpellCatalogEntry e = Entry(name);
                Check.Eq(e.School, SchoolName(spell.School), $"{key}: {name}'s school");
                Check.Eq(e.FamilyId, family, $"{key}: {name} is in {spell.Base}'s family");
                Check.Eq(e.Target, "Other", $"{key}: {name} is cast on another");
            }
            Check.Eq(Entry(spell.Level7).Level, 7, $"{key}: {spell.Level7} is level 7");
        }
        var vulns = Vulns();
        foreach (string element in Elements)
        {
            var (b, level7) = vulns[element];
            int family = Entry($"{b} I").FamilyId;
            foreach (string name in Numerals.Select(n => $"{b} {n}").Append(level7).Append($"Incantation of {b}"))
            {
                SpellCatalogEntry e = Entry(name);
                Check.Eq(e.School, "Life Magic", $"{element}: {name}'s school");
                Check.Eq(e.FamilyId, family, $"{element}: {name} is in {b}'s family");
                Check.Eq(e.Target, "Other", $"{element}: {name} is cast on another");
            }
            Check.Eq(Entry(level7).Level, 7, $"{element}: {level7} is level 7");
        }
    }

    private static Dictionary<string, (string Base, string Level7)> Vulns() =>
        (Dictionary<string, (string Base, string Level7)>)typeof(CombatManager)
            .GetField("VulnSpells", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;

    private static void VulnLevelSeven()
    {
        var vulns = Vulns();
        foreach (string element in vulns.Keys)
        {
            var (b, level7) = vulns[element];
            string[] book = { $"{b} VI", level7 };
            Check.Eq(Cast(Caster(creature: 60, life: 360, book), $"Vuln:{element}"), $"{level7} (7)", $"{element}: level 7 when Life allows it");
            Check.Eq(Cast(Caster(creature: 400, life: 320, book), $"Vuln:{element}"), $"{b} VI (6)", $"{element}: VI when Life stops at 6");
            Check.Eq(Cast(Caster(creature: 60, life: 600, $"Incantation of {b}", level7), $"Vuln:{element}"), $"Incantation of {b} (8)", $"{element}: the Incantation above level 7");
            Check.Eq(Cast(Caster(creature: 60, life: 600, level7), $"Vuln:{element}"), $"{level7} (7)", $"{element}: level 7 alone, with level 8 skill");
        }
    }

    /// <summary>A character who knows <paramref name="known"/>, with these buffed skills (tier by the thresholds: 0/50/.../300 = 1..6, 350 = 7, 500 = 8).</summary>
    private static CombatManager Caster(int creature, int life, params string[] known)
    {
        FakeHost.Reset();
        foreach (string n in known)
        {
            var rows = SpellTable.Named(n).ToList();
            Check.True(rows.Count > 0, $"'{n}' is in the spell table");
            foreach (var row in rows) FakeHost.Spellbook.Add((uint)row.Id);
        }
        FakeHost.Skills[(Player, STypeCreature)] = (creature, 3);
        FakeHost.Skills[(Player, STypeLife)] = (life, 3);
        FakeHost.Skills[(Player, STypeVoid)] = (0, 1);
        var s = new LegacyUiSettings
        {
            MinSkillLevelTier1 = 0, MinSkillLevelTier2 = 50, MinSkillLevelTier3 = 100, MinSkillLevelTier4 = 150,
            MinSkillLevelTier5 = 200, MinSkillLevelTier6 = 300, MinSkillLevelTier7 = 350, MinSkillLevelTier8 = 500,
        };
        var host = FakeHost.Create(Player);
        var cache = FakeHost.MakeCache(host, Player, Array.Empty<uint>());
        var c = new CombatManager(host, s, cache);
        c.SetPlayerId(Player);
        var skills = new CharacterSkills(host);
        skills.SetPlayerId(Player);
        var sm = new SpellManager(host, s);
        sm.InitializeNatively();
        sm.SetCharacterSkills(skills);
        sm.RefreshKnownSpells();
        c.SetSpellManager(sm);
        return c;
    }

    /// <summary>The spell a debuff key (as BuildDebuffList writes it) resolves to, with its level: "Imperil Other II (2)".</summary>
    private static string Cast(CombatManager c, string key)
    {
        object[] args = { key, 0 };
        int id = (int)typeof(CombatManager).GetMethod("DebuffSpellFor", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(c, args)!;
        return id == 0 ? "(none)" : $"{SpellTableStub.GetById(id)?.Name} ({(int)args[1]})";
    }

    private static readonly string[] Book =
    {
        "Imperil Other II", "Gossamer Flesh", "Fester Other II", "Decrepitude's Grasp",
        "Fire Vulnerability Other II", "Fire Vulnerability Other VI",
        "Vulnerability Other II", "Gravity Well", "Magic Yield Other II", "Futility",
        "Defenselessness Other II", "Broadside of a Barn",
    };

    private static void OwnSchool()
    {
        var creature = Caster(creature: 400, life: 60, Book);   // Creature level 7, Life level 2
        Check.Eq(Cast(creature, "Imperil"), "Imperil Other II (2)", "Imperil is Life: level 2 (before: Gossamer Flesh)");
        Check.Eq(Cast(creature, "Fester"), "Fester Other II (2)", "Fester is Life");
        Check.Eq(Cast(creature, "Vuln:Fire"), "Fire Vulnerability Other II (2)", "a vulnerability is Life (before: VI)");
        Check.Eq(Cast(creature, "Gravity"), "Gravity Well (7)", "Gravity Well is Creature");
        Check.Eq(Cast(creature, "Yield"), "Futility (7)", "Yield is Creature");
        Check.Eq(Cast(creature, "Broadside"), "Broadside of a Barn (7)", "Broadside is Creature");

        var life = Caster(creature: 60, life: 400, Book);   // the other way round
        Check.Eq(Cast(life, "Imperil"), "Gossamer Flesh (7)", "Imperil by Life (before: II)");
        Check.Eq(Cast(life, "Fester"), "Decrepitude's Grasp (7)", "Fester by Life");
        Check.Eq(Cast(life, "Vuln:Fire"), "Fire Vulnerability Other VI (6)", "the vulnerability by Life");
        Check.Eq(Cast(life, "Gravity"), "Vulnerability Other II (2)", "Gravity by Creature");
        Check.Eq(Cast(life, "Yield"), "Magic Yield Other II (2)", "Yield by Creature");
        Check.Eq(Cast(life, "Broadside"), "Defenselessness Other II (2)", "Broadside by Creature");
    }

    private static void BroadsideAndYield()
    {
        var six = Caster(creature: 320, life: 320, "Defenselessness Other VI", "Missile Weapon Ineptitude Other VI", "Magic Yield Other VI");
        Check.Eq(Cast(six, "Broadside"), "Defenselessness Other VI (6)", "Missile Defense, not the Missile Weapons skill");
        Check.Eq(Cast(six, "Yield"), "Magic Yield Other VI (6)", "Yield VI");
        var wrong = Caster(creature: 320, life: 320, "Missile Weapon Ineptitude Other VI");
        Check.Eq(Cast(wrong, "Broadside"), "(none)", "knowing only the skill debuff is no Broadside");
        var eight = Caster(creature: 600, life: 600, "Incantation of Defenselessness Other", "Broadside of a Barn", "Futility", "Magic Yield Other VI");
        Check.Eq(Cast(eight, "Broadside"), "Incantation of Defenselessness Other (8)", "the Incantation above level 7");
        Check.Eq(Cast(eight, "Yield"), "Futility (7)", "no Incantation known: Futility (before: Magic Yield Other VI)");
    }
}
