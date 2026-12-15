using System;
using System.Collections.Generic;
using RynthCore.Plugin.RynthAi.LegacyUi;

namespace RynthCore.Plugin.RynthAi;

// "Use for" of a listed caster (2026-11-29; the Items window's picker on caster rows: Any, Buffs, Debuffs):
//
//   /ra itemuse <item name or id> <any|buffs|debuffs>   set a caster row's Use for
//   /ra itemuse status                                  the casters' Use for and the wand each use would take
//
// Buffs: buffing (and spell heals) take that caster out first; Debuffs: the debuff wand swap does (CombatManager.DebuffSwap.cs).
// Any (the default): both, in the old order. A caster set for one use is taken for the other only when no
// caster for that use and no Any one can come out (WandRanking.RolePreference). Attacks never read it.
// Every form answers in chat. The verb is in TryHandleVTankHotkeyCommand's switch, beside /ra buffwanddefense.
public sealed partial class RynthAiPlugin
{
    private const string ItemUseUsage = "Usage: /ra itemuse <item name or id> <any|buffs|debuffs>, or /ra itemuse status.";

    /// <summary>True / false when the client knows whether the row's item is a caster; null when it doesn't (not carried).</summary>
    private bool? RowIsCaster(ItemRule r)
    {
        if (WeaponList.IsShieldRule(r)) return false;
        var wo = _objectCache?[r.Id];
        return wo == null ? null : WeaponList.IsWand(wo);
    }

    private string RowName(ItemRule r) => WeaponNames.For(Host, null, r.Id, r.Name);

    /// <summary>The wand each use would take now, and how many rows are set (both status commands).</summary>
    private string UseForWandsLine()
    {
        var rules = _dashboard?.Settings?.ItemRules ?? new List<ItemRule>();
        int buffs = 0, debuffs = 0;
        foreach (var r in rules)
        {
            var u = WandRanking.UseOf(r);
            if (u == WandRanking.Use.Buff) buffs++;
            else if (u == WandRanking.Use.Debuff) debuffs++;
        }
        int bw = _buffManager?.BuffWandChoice() ?? 0;
        int dw = _combatManager?.FindDebuffWand() ?? 0;
        string set = buffs + debuffs == 0 ? "every caster on Any" : $"{buffs} set to Buffs, {debuffs} to Debuffs, the rest Any";
        return $"Use for ({set}): buffing takes {WandLine(bw)}; the debuff wand swap takes {WandLine(dw)}";
    }

    private void HandleItemUseCommand(string[] parts)
    {
        var dash = _dashboard;
        var s = dash?.Settings;
        if (s == null) { ReplyFail("[RynthAi] Settings not ready."); return; }
        var rules = s.ItemRules ??= new List<ItemRule>();

        if (parts.Length == 3 && parts[2].Equals("status", StringComparison.OrdinalIgnoreCase))
        {
            var rows = new List<string>();
            foreach (var r in rules)
            {
                bool? isCaster = RowIsCaster(r);
                if (isCaster == false) continue;
                var u = WandRanking.UseOf(r);
                if (isCaster == null && u == WandRanking.Use.Any) continue;   // not known and nothing set: not shown
                rows.Add($"'{RowName(r)}' {WandRanking.Label(u)}" + (isCaster == null ? " (not carried)" : ""));
            }
            string list = rows.Count == 0 ? "no casters in Items" : string.Join(", ", rows);
            ReplyOk($"[RynthAi] Items casters: {list}. {UseForWandsLine()}.");
            return;
        }

        if (parts.Length < 4)
        {
            ReplyFail("[RynthAi] Use for: say which item and which use. " + ItemUseUsage);
            return;
        }
        string useArg = parts[^1];
        if (WandRanking.ParseUse(useArg) is not WandRanking.Use use)
        {
            ReplyFail($"[RynthAi] Use for: unknown '{useArg}' (any, buffs or debuffs). " + ItemUseUsage);
            return;
        }
        string query = string.Join(" ", parts, 2, parts.Length - 3);
        var row = WandRanking.FindRow(rules, query, RowName, r => RowIsCaster(r) == true, out string? problem);
        if (row == null)
        {
            ReplyFail($"[RynthAi] Use for: {problem}. {ItemUseUsage}");
            return;
        }
        bool? caster = RowIsCaster(row);
        if (caster == false)
        {
            ReplyFail($"[RynthAi] Use for: '{RowName(row)}' isn't a caster. Use for is only for wands, staffs and orbs in Items.");
            return;
        }
        var was = WandRanking.UseOf(row);
        row.UseFor = WandRanking.SavedValue(use);
        if (was != use) dash!.SaveSettings();
        string meaning = use switch
        {
            WandRanking.Use.Buff => "buffing and spell heals take it out first; the debuff wand swap only when no other caster can come out",
            WandRanking.Use.Debuff => "the debuff wand swap takes it out first; buffing only when no other caster can come out",
            _ => "used for both, in the list's order",
        };
        ReplyOk($"[RynthAi] Use for: '{RowName(row)}' 0x{(uint)row.Id:X8} is {WandRanking.Label(use)}" +
                (was == use ? " (it already was)" : "") + (caster == null ? " (not carried right now)" : "") +
                $": {meaning}. {UseForWandsLine()}.");
    }
}
