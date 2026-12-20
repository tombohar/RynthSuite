using System;
using RynthCore.PluginSdk.Net;

namespace RynthCore.Plugin.RynthAi;

// Heal Others (2026-12-14): the fellowship members' vitals come from the server's fellowship game
// events (subscribed in Initialize, delivered through PluginExports.OnServerMessage on the pump
// thread) into BuffManager.Fellows; BuffManager.HealOthers.cs casts. Command:
//
//   /ra healothers [on|off|status]    the switch (no argument: toggle); status lists the members
//
// The lines are the Recharge Helper settings (Heal / Re-stam / Infuse Others At), also /vt opt
// recharge-helper-hitp|stam|mana and the meta options HealOthersOn, HealOthersRange, InfuseOthersMinOwnMana.
public sealed partial class RynthAiPlugin
{
    /// <summary>The fellowship events Heal Others reads (added to the server-message interest).</summary>
    internal static readonly uint[] FellowshipEvents =
    {
        GameEventType.FellowshipFullUpdate, GameEventType.FellowshipUpdateFellow,
        GameEventType.FellowshipQuit, GameEventType.FellowshipDismiss, GameEventType.FellowshipDisband,
    };

    internal static bool IsFellowshipEvent(uint eventType) => Array.IndexOf(FellowshipEvents, eventType) >= 0;

    /// <summary>The fellowship's leader from the server's fellowship events (0: none), and whether one has come this login.</summary>
    private uint _fellowLeaderMsg;
    private bool _fellowMsgKnown;

    /// <summary>
    /// The fellowship leader's id, 0 when not in one. The same rule on every client: the server's fellowship events, which
    /// every client gets. Until the first one has come this login (RynthAi loaded with the character already in a
    /// fellowship), the retail client's memory where there is one (FellowshipTracker). rynth-host has no retail client
    /// memory, so on Mattekar RynthAi always said "not in a fellowship" and follow-the-leader never started (12-17).
    /// </summary>
    internal uint FellowshipLeaderId()
    {
        if (_fellowMsgKnown) return _fellowLeaderMsg;
        int fromMemory = _fellowshipTracker?.IsInFellowship == true ? _fellowshipTracker.LeaderId : 0;
        return unchecked((uint)fromMemory);
    }

    /// <summary>A new login: the server sends the fellowship again if there is one.</summary>
    private void ForgetFellowshipEvents() { _fellowMsgKnown = false; _fellowLeaderMsg = 0; }

    /// <summary>One fellowship game event (PluginExports.OnServerMessage). Pump thread.</summary>
    internal void NoteFellowshipEvent(uint eventType, ReadOnlySpan<byte> body)
    {
        // the leader, for follow (FellowshipLeaderId); kept even when Heal Others has no book
        if (eventType == GameEventType.FellowshipFullUpdate && FellowshipFullUpdate.TryParse(body, out var whole))
            (_fellowLeaderMsg, _fellowMsgKnown) = (whole.Fellows.Count > 0 ? whole.LeaderId : 0, true);
        else if (eventType == GameEventType.FellowshipDisband) (_fellowLeaderMsg, _fellowMsgKnown) = (0, true);
        else if ((eventType == GameEventType.FellowshipQuit || eventType == GameEventType.FellowshipDismiss)
                 && FellowshipMemberLeft.TryParse(body, eventType == GameEventType.FellowshipDismiss, out var gone)
                 && gone.FellowId == Host.GetPlayerId())
            (_fellowLeaderMsg, _fellowMsgKnown) = (0, true);

        var book = _buffManager?.Fellows;
        if (book == null) return;
        DateTime now = RynthClock.Now;
        switch (eventType)
        {
            case GameEventType.FellowshipFullUpdate:
                if (FellowshipFullUpdate.TryParse(body, out var full))
                {
                    var list = new System.Collections.Generic.List<(uint, string, uint, uint, uint, uint, uint, uint)>(full.Fellows.Count);
                    foreach (Fellow f in full.Fellows)
                        list.Add((f.Id, f.Name, f.MaxHealth, f.MaxStamina, f.MaxMana, f.Health, f.Stamina, f.Mana));
                    book.SetAll(list, now);
                }
                break;
            case GameEventType.FellowshipUpdateFellow:
                if (FellowshipUpdateFellow.TryParse(body, out var one))
                {
                    Fellow f = one.Fellow;
                    book.Update(f.Id, f.Name, f.MaxHealth, f.MaxStamina, f.MaxMana, f.Health, f.Stamina, f.Mana, now);
                }
                break;
            case GameEventType.FellowshipQuit:
            case GameEventType.FellowshipDismiss:
                if (FellowshipMemberLeft.TryParse(body, eventType == GameEventType.FellowshipDismiss, out var left))
                {
                    // Our own quit or dismissal ends the fellowship for us.
                    if (left.FellowId == Host.GetPlayerId()) book.Clear();
                    else book.Remove(left.FellowId);
                }
                break;
            case GameEventType.FellowshipDisband:
                book.Clear();
                break;
        }
    }

    private void HandleHealOthersCommand(string[] parts)
    {
        var s = _dashboard?.Settings;
        if (s == null || _buffManager == null) { ReplyFail("[RynthAi] Heal Others: not logged in yet."); return; }
        string arg = parts.Length > 2 ? parts[2].Trim().ToLowerInvariant() : "";
        if (arg is "status" or "list" or "?")
        {
            ChatLine("[RynthAi] " + _buffManager.HealOthersStatus());
            return;
        }
        bool? on = arg switch { "" or "toggle" => !s.HealOthersOn, "on" or "1" or "true" => true, "off" or "0" or "false" => false, _ => null };
        if (on is not bool value)
        {
            ReplyFail($"[RynthAi] Heal Others: unknown '{arg}'. Usage: /ra healothers [on|off|status] (now {(s.HealOthersOn ? "on" : "off")}).");
            return;
        }
        s.HealOthersOn = value;
        _dashboard?.SaveSettings();
        ReplyOk($"[RynthAi] Heal Others {(value ? "on" : "off")}: fellowship members get Heal Other under {s.HealOthersAt}%, " +
                $"Revitalize Other under {s.RestamOthersAt}%, Infuse Mana Other under {s.InfuseOthersAt}% (0 = that one off), within {s.HealOthersRange} m.");
    }
}
