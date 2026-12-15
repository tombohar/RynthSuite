using System;
using System.Collections.Generic;
using RynthCore.Loot;
using RynthCore.Plugin.RynthAi.LegacyUi;

namespace RynthCore.Plugin.RynthAi;

/// <summary>
/// Ticked Monsters switches that can do nothing: a debuff the character has no spell for, Wall
/// with Wall Range 0. Each reason is said once a session (a chat line and a log line); combat goes
/// on without it, as before.
/// </summary>
public partial class CombatManager
{
    private readonly HashSet<string> _idleNoted = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The debuff keys already looked into this session (<see cref="NoteDebuffUncastable"/>).</summary>
    private readonly HashSet<string> _debuffsExamined = new(StringComparer.OrdinalIgnoreCase);

    private void NoteIdleOnce(string reason, string text)
    {
        if (!_idleNoted.Add(reason)) return;
        string line = "[RynthAi] Monsters: " + text;
        _host.Log(line);
        _host.WriteToChat(line, 2);
    }

    /// <summary>A real attack cast under a rule with Wall ticked while Wall Range is 0.</summary>
    private void NoteWallRangeOff(MonsterRule rule) =>
        NoteIdleOnce("wall-range",
            $"rule '{rule.Name}' has Wall ticked, but Wall Range is {_settings.WallRange}: walls are off (Settings > Wall Range).");

    /// <summary>
    /// A rule's debuff that <see cref="DebuffSpellFor"/> found no spell for. Silent while the
    /// spellbook isn't read yet, and for a spell only held back for missing components (it returns).
    /// Each debuff is looked into once a session: the debuff passes come here every time for as long
    /// as it has no spell, and finding the reason asks for every level by name.
    /// </summary>
    private void NoteDebuffUncastable(MonsterRule rule, string debuffKey)
    {
        if (_spellManager == null || !_spellManager.IsKnownSnapshotWarm || !_debuffsExamined.Add(debuffKey)) return;
        if (DebuffUncastableReason(debuffKey, out string kind) is not { } why) return;
        NoteIdleOnce($"debuff|{debuffKey}|{kind}", $"{DebuffLabel(debuffKey)} is ticked (rule '{rule.Name}') but {why}. It is skipped.");
    }

    private static string DebuffLabel(string debuffKey)
    {
        if (debuffKey.StartsWith("Vuln:")) return $"the {debuffKey.Substring(5)} vulnerability";
        if (debuffKey.StartsWith("Void:")) return debuffKey.Substring(5);
        if (debuffKey.StartsWith("Custom:")) return $"the typed-in debuff '{debuffKey.Substring(7)}'";
        return debuffKey;
    }

    /// <summary>Why no spell can be cast for <paramref name="debuffKey"/>: no level known, or only
    /// levels above what the casting skill allows. Null = neither (nothing to report).</summary>
    private string? DebuffUncastableReason(string debuffKey, out string kind)
    {
        kind = "";
        string spellBase;
        string? level7 = null;
        int cap;
        string skill;
        if (debuffKey.StartsWith("Vuln:"))
        {
            string element = debuffKey.Substring(5);
            if (!VulnSpells.TryGetValue(element, out var vuln))
            {
                kind = "element";
                return $"there is no {element} vulnerability spell";
            }
            spellBase = vuln.Base;
            level7 = vuln.Level7;
            cap = EffectiveMaxTier(AcSkillType.LifeMagic);
            skill = "Life Magic";
        }
        else if (debuffKey.StartsWith("Void:"))
        {
            spellBase = debuffKey.Substring(5);
            cap = EffectiveMaxTier(AcSkillType.VoidMagic);
            skill = "Void Magic";
        }
        else if (debuffKey.StartsWith("Custom:"))
        {
            spellBase = debuffKey.Substring(7).Trim();
            if (_spellManager!.TryResolveKnownSpellId(spellBase, out _)) return null;   // a full name casts at any level
            cap = Math.Max(Math.Max(EffectiveMaxTier(AcSkillType.CreatureEnchantment), EffectiveMaxTier(AcSkillType.LifeMagic)),
                           EffectiveMaxTier(AcSkillType.VoidMagic));
            skill = "magic skill";
        }
        else
        {
            if (!DebuffSpells.TryGetValue(debuffKey, out var spell)) return null;
            spellBase = spell.Base;
            level7 = spell.Level7;
            cap = EffectiveMaxTier(spell.School);
            skill = spell.School == AcSkillType.LifeMagic ? "Life Magic" : "Creature Enchantment";
        }

        int lowest = 0;   // the lowest level known, 0 = none
        for (int t = 8; t >= 1; t--)
        {
            bool known = _spellManager!.TryResolveKnownSpellId(t == 8 ? $"Incantation of {spellBase}" : $"{spellBase} {GetRomanNumeral(t)}", out _)
                         || (t == 7 && level7 != null && _spellManager.TryResolveKnownSpellId(level7, out _));
            if (known) lowest = t;
        }
        if (lowest == 0)
        {
            kind = "unknown";
            return $"you know no {spellBase} spell";
        }
        if (lowest > cap)
        {
            kind = "skill";
            return $"every level of {spellBase} you know is above what your {skill} allows (level {cap})";
        }
        return null;
    }
}
