using System;

namespace RynthCore.Plugin.RynthAi;

// The chat command of Buff with the best melee-defense wand (2026-11-29, off by default; also a tick in
// Settings > Buffing):
//
//   /ra buffwanddefense [on|off]     Buff with the best melee-defense wand (no argument: toggle)
//   /ra buffwanddefense status       the setting and the wand buffing would take out now
//   (the status ends with the wand each Items "Use for" would take: RynthAiPlugin.ItemUse.cs)
//
// PC build: the public "Swap to a wand for debuffs" (/ra debuffwand, its detour) is not here. This PC's
// own debuff wand swap (CombatManager.DebuffSwap.cs, 2026-11-03, always on) does that job; it takes its
// wand from CombatManager.FindDebuffWand (Use for Debuffs first, the defense ranking with this setting).
//
// Every form answers in chat (CommandReply: quiet when a meta sent it and it worked). The verb is in
// TryHandleVTankHotkeyCommand's switch (RynthAiPlugin.VTankHotkeys.cs), beside /ra debuffall.
public sealed partial class RynthAiPlugin
{
    /// <summary>"on", "off", a toggle (empty or "toggle"), or null for anything else.</summary>
    private static bool? OnOffArg(string arg, bool now) => arg switch
    {
        "" or "toggle" => !now,
        "on" or "1" or "true" => true,
        "off" or "0" or "false" => false,
        _ => null,
    };

    private string WandLine(int id)
    {
        if (id == 0) return "none (no listed caster is carried and wieldable)";
        string name = WeaponNames.For(Host, null, id, "?");
        double def = 1.0;
        try { if (Host.HasGetObjectDoubleProperty && Host.TryGetObjectDoubleProperty(unchecked((uint)id), 29, out double v)) def = v; }
        catch { def = 1.0; }
        double bonus = WandRanking.DefenseBonus(def);
        return $"0x{(uint)id:X8} '{name}' (melee defense {(bonus > 0 ? $"+{bonus * 100:0.#}%" : "none known")})";
    }

    private void HandleBuffWandDefenseCommand(string[] parts)
    {
        var dash = _dashboard;
        var s = dash?.Settings;
        if (s == null) { ReplyFail("[RynthAi] Settings not ready."); return; }
        string arg = parts.Length >= 3 ? parts[2].ToLowerInvariant() : "";

        if (arg == "status")
        {
            int wand = _buffManager?.BuffWandChoice() ?? 0;
            ReplyOk($"[RynthAi] Buff with the best melee-defense wand: {(s.BuffWandPrefersDefense ? "on" : "off")}; buffing would take out {WandLine(wand)}. {UseForWandsLine()}.");
            return;
        }

        if (OnOffArg(arg, s.BuffWandPrefersDefense) is not bool on)
        {
            ReplyFail($"[RynthAi] Buff with the best melee-defense wand: unknown '{arg}'. Usage: /ra buffwanddefense [on|off|status] (now {(s.BuffWandPrefersDefense ? "on" : "off")}).");
            return;
        }
        s.BuffWandPrefersDefense = on;
        dash!.SaveSettings();
        ReplyOk(on ? "[RynthAi] Buff with the best melee-defense wand: on (buffing takes out the listed caster with the highest melee defense bonus)."
                   : "[RynthAi] Buff with the best melee-defense wand: off (the first listed caster).");
    }
}
