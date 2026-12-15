using System;
using RynthCore.Plugin.RynthAi.Loot;

namespace RynthCore.Plugin.RynthAi;

// RynthAi's half of a quest run. The runner (another plugin) walks a quest's steps, travelling with RynthNav, and
// has RynthAi do the rest through the plugin-command broker: action "questloot", the value one of
//   add <item> | remove <item> | clear | list | on | off     the quest loot list (QuestLootList.cs)
//   build|profile <quest>|<item>... | profile off             the quest's loot profile (RynthAiPlugin.QuestLootProfiles.cs)
//   have <item> | <item> ... / talk <names> / handin <names> | <item>...   (RynthAiPlugin.QuestNpc.cs)
//   dungeon patrol|goto|to|stop|enter ...                     the dungeon walk, portals (RynthAiPlugin.QuestDungeon.cs)
//   hunt start|stop / navload <name> / mobarea <monster>      a kill task hunt (RynthAiPlugin.QuestHunt.cs)
// The runner listens for "[RynthAi] Quest: got <item>." / "... (already in your pack)." and
// "[RynthAi] Quest: no portal right here." in chat. "/ra questloot <the same>" does each by hand.
// Nothing here runs unless a quest run (or the player) sends a verb: an empty list and no verb leave RynthAi as it was.
public sealed partial class RynthAiPlugin
{
    /// <summary>The broker action a quest run sends RynthAi's quest verbs with.</summary>
    internal const string QuestLootAction = "questloot";

    /// <summary>Milliseconds for the quest run's retries and scans (the tests move it by hand).</summary>
    internal static Func<long> QuestClock = () => Environment.TickCount64;

    /// <summary>One quest verb: what to say, and whether it worked.</summary>
    private (bool Ok, string Text) ApplyQuestLootVerb(string value)
    {
        value = (value ?? "").Trim();
        return TryQuestLootProfile(value) ?? TryQuestNpc(value) ?? TryQuestDungeon(value) ?? TryQuestHunt(value) ?? QuestLootList.Apply(value);
    }

    /// <summary>
    /// The broker's "questloot" action (ApplyRemoteCommand). The list's own verbs (add, remove, clear) are only
    /// logged; a profile switch, a talk, a hand-in, a "have" and a dungeon verb say what they do in chat;
    /// a failure always does.
    /// </summary>
    private void ApplyQuestLootBroker(string value)
    {
        value = (value ?? "").Trim();
        // A runner that sends the action's name again in the value ("questloot add X") is understood too.
        if (value.StartsWith(QuestLootAction + " ", StringComparison.OrdinalIgnoreCase)) value = value.Substring(QuestLootAction.Length + 1).Trim();
        var (ok, text) = ApplyQuestLootVerb(value);
        Host.Log(text);
        if (!ok) { ReplyFail(text); return; }
        int sp = value.IndexOf(' ');
        string verb = (sp < 0 ? value : value.Substring(0, sp)).ToLowerInvariant();
        if (verb is "profile" or "talk" or "handin" or "have" or "dungeon" or "hunt" or "navload" or "mobarea") ChatLine(text);
    }

    /// <summary>/ra questloot [verb ...] (the broker's verbs by hand; "list" when none).</summary>
    private void HandleQuestLootCommand(string[] parts)
    {
        string line = parts.Length > 2 ? string.Join(" ", parts, 2, parts.Length - 2) : "list";
        var (ok, text) = ApplyQuestLootVerb(line);
        if (ok) ReplyOk(text); else ReplyFail(text);
    }

    /// <summary>Each tick: a talk or hand-in waiting for its NPC, a step's portal not in sight yet or not taken.</summary>
    private void TickQuestRun()
    {
        TickQuestNpcRetry();
        TickQuestPortalScan();
    }

    /// <summary>
    /// Logout or unload, before the settings are saved: what a run changed goes back (Open Doors for its
    /// dungeon walk, the loot profile it switched to), so the saved profile is the player's own.
    /// </summary>
    private void PutBackQuestRunSettings()
    {
        var s = _dashboard?.Settings;
        if (s == null) return;
        if (_questDungeonActive && _questDungeonDoorsWas is bool doors) s.OpenDoors = doors;
        if (_questProfilePrevious != null && QuestLootProfiles.IsQuestProfile((s.CurrentLootPath ?? "").Trim().Trim('"'), QuestLootFolder))
            s.CurrentLootPath = _questProfilePrevious;
        _questProfilePrevious = null;
        _questProfileQuest = "";
    }

    /// <summary>
    /// Logout: the quest loot list and what the run had waiting are this session's (another character must not
    /// pick up its items).
    /// </summary>
    private void ResetQuestRun()
    {
        QuestLootList.Clear();
        QuestLootList.Enabled = true;
        _questNpcPending = string.Empty;
        _questNpcUntil = 0;
        _questPortalHints = null;
        _questPortalUseId = 0;
        _questProfilePrevious = null;
        _questProfileQuest = "";
        _questDungeonActive = false;
        _questDungeonKeys.Clear();
        _questDungeonRoute = null;
        _questDungeonPatrol = false;
        _questDungeonMacroWas = _questDungeonDoorsWas = null;
    }
}
