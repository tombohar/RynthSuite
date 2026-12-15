using System;
using System.Collections.Generic;
using System.Linq;
using RynthCore.Plugin.RynthAi.LegacyUi;
using RynthCore.Plugin.Shared;

namespace RynthCore.Plugin.RynthAi;

// A quest run inside a dungeon. Once the character is in a dungeon, the run has RynthAi walk the dungeon's map
// (fight, pick up the quest's items, open doors), sending through the "questloot" broker action:
//   "dungeon patrol [| key | key]"            the Dungeon Patrol (/ra dunnav-patrol) all over the dungeon
//   "dungeon goto <NS> <EW> [| key | key]"    the map's walk to that point (/ra dunnav)
//   "dungeon to <cell> [| key | key]"         the map's walk to that cell, any floor (/ra dunnav-to cell):
//                                             a quest's person inside the dungeon
//   "dungeon stop"                            the walk ends; the macro and Open Doors go back as they were
//   "dungeon enter [near] [word || word]"     outdoors at a step's place: the nearest portal is used (within
//                                             QuestPortalRange, one whose name has a word given first; "near":
//                                             only one right here, QuestPortalNearRange, no scan, and
//                                             "[RynthAi] Quest: no portal right here." when there's none)
// The walks are RynthAi's own (the macro on: fighting, looting the quest's loot, Open Doors on). A locked door
// tries the quest's keys first, then any carried key, then lockpicks (DoorInteractionController). No map (no
// dungeon cells here, the dats not loaded): the reply says so, and the run waits for the player. Pump thread.
public sealed partial class RynthAiPlugin
{
    private bool _questDungeonActive;
    private readonly List<string> _questDungeonKeys = new();
    private bool? _questDungeonMacroWas, _questDungeonDoorsWas;
    // The route the walk put in (a patrol rebuilds its own: _dunPatrolRoute then), so "dungeon stop" clears only
    // a route that is still the run's.
    private NavRouteParser? _questDungeonRoute;
    private bool _questDungeonPatrol;

    /// <summary>A quest dungeon verb's answer, or null when <paramref name="line"/> isn't one.</summary>
    private (bool Ok, string Text)? TryQuestDungeon(string line)
    {
        line = (line ?? "").Trim();
        if (!line.StartsWith("dungeon", StringComparison.OrdinalIgnoreCase)) return null;
        if (line.Length > 7 && !char.IsWhiteSpace(line[7]) && line[7] != '|') return null;
        string rest = line.Length > 7 ? line.Substring(7).Trim() : "";
        string[] parts = rest.Split('|');
        string[] words = parts[0].Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string verb = words.Length > 0 ? words[0].ToLowerInvariant() : "";
        var keys = new List<string>();
        for (int i = 1; i < parts.Length; i++) if (parts[i].Trim().Length > 0) keys.Add(parts[i].Trim());

        var settings = _dashboard?.Settings;
        if (settings == null) return (false, "[RynthAi] Quest: RynthAi's settings aren't loaded yet.");

        if (verb == "stop") return QuestDungeonStop();
        if (verb == "enter")
        {
            // "enter near [hints]": only a portal right here (QuestPortalNearRange), no scan (a step's place is a
            // dungeon's portal and the next step is inside it). The hints are the text after the verb as sent
            // ("Hidden || Keep"), not the '|'-split words (that would keep only the first).
            string hints = rest.Substring(words[0].Length).Trim();
            bool near = hints.StartsWith("near", StringComparison.OrdinalIgnoreCase)
                        && (hints.Length == 4 || char.IsWhiteSpace(hints[4]) || hints[4] == '|');
            if (near) hints = hints.Substring(4).Trim();
            return QuestDungeonEnter(hints, near: near);
        }
        if (verb is not ("patrol" or "goto" or "to"))
            return (false, "[RynthAi] questloot dungeon patrol | goto <NS> <EW> | to <cell> | stop | enter [near]  [| key | key] (a quest run sends these)");

        if (!Host.TryGetPlayerPose(out uint cell, out _, out _, out _, out _, out _, out _, out _) || (cell & 0xFFFF) < 0x0100)
            return (false, "[RynthAi] Quest: not inside a dungeon.");
        var cellDat = _raycast?.GeometryLoader?.CellDat;
        bool mapOverride = DungeonMapOverride != null;   // the tests' map
        if (!mapOverride && cellDat is not { IsLoaded: true })
            return (false, "[RynthAi] Quest: no map of this dungeon yet (the client's dats aren't loaded): walk it yourself, then Next.");
        // An indoor cell in a town's landblock is a building, not a dungeon.
        if (!mapOverride && _navPlanner != null && !_navPlanner.IsDungeonLandblock(cell >> 16, cellDat!))
            return (false, "[RynthAi] Quest: in a building, not a dungeon: nothing to patrol here.");

        uint toCell = 0;
        if (verb == "to")
        {
            string c = words.Length > 1 ? words[1] : "";
            if (c.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) c = c[2..];
            if (c.Length != 8 || !uint.TryParse(c, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out toCell)
                || (toCell & 0xFFFF) < 0x0100)
                return (false, "[RynthAi] questloot dungeon to <cell, 8 hex digits>");
            if (toCell >> 16 != cell >> 16)
                return (false, $"[RynthAi] Quest: cell {toCell:X8} isn't in this dungeon (0x{cell >> 16:X4}).");
        }
        if (verb == "goto" && words.Length < 3) return (false, "[RynthAi] questloot dungeon goto <NS> <EW>");

        // RynthNav's own walk inside (its go to someone in a dungeon hands "/ra dunnav-to cell ... walkonly" over
        // about 2.5 s after arriving) may already be under way: the run's walk replaces it. End it first, so its
        // switches (combat, looting, the macro) are the player's again before they are remembered below.
        if (_walkTrip != null) EndWalkTrip(settings, "a quest run's dungeon walk took over", stopMacro: true);

        // Remember how the macro and Open Doors were, once per run in the dungeon.
        bool wasActive = _questDungeonActive;
        if (!wasActive)
        {
            _questDungeonMacroWas = settings.IsMacroRunning;
            _questDungeonDoorsWas = settings.OpenDoors;
        }
        _questDungeonActive = true;
        _questDungeonKeys.Clear();
        _questDungeonKeys.AddRange(keys);
        settings.OpenDoors = true;
        string keyNote = keys.Count > 0 ? $"; keys first on locked doors: {string.Join(", ", keys)}" : "";

        if (verb == "to" && toCell == cell)
            return (true, $"[RynthAi] Quest: already in cell {toCell:X8}; opening doors{keyNote}.");

        // RynthAi's own walks, as a script's line: their working line goes to the log (this answer says it), a
        // refusal to chat. A walk that went in is a new route with navigation on.
        NavRouteParser? before = settings.CurrentRoute;
        using (settings.MacroSource($"a quest run (questloot dungeon {verb})"))
        {
            Reply.AsScript(() =>
            {
                if (verb == "to") HandleDunNavToCommand(new[] { "/ra", "dunnav-to", "cell", toCell.ToString("X8") });
                else if (verb == "goto") HandleDungeonNavCommand(new[] { "/ra", "dunnav", words[1], words[2] });
                else BuildDunPatrol(isRebuild: false);   // the fixed lap (this walk watches _dunPatrolRoute), whatever Patrol Follows Monsters says
                return true;
            });
        }
        bool walking = settings.CurrentRoute != null && !ReferenceEquals(settings.CurrentRoute, before)
                       && settings.EnableNavigation && settings.CurrentRoute.Points.Count > 0;
        if (!walking)
        {
            if (!wasActive) QuestDungeonForget(settings);
            return (false, $"[RynthAi] Quest: the dungeon walk ({verb}) didn't start (RynthAi's line before this says why): walk it yourself, then Next.");
        }
        _questDungeonRoute = settings.CurrentRoute;
        _questDungeonPatrol = verb == "patrol";

        if (verb == "to")
            return (true, $"[RynthAi] Quest: walking the dungeon's map to cell {toCell:X8}, fighting and looting on the way, opening doors{keyNote}.");
        if (verb == "goto")
            return (true, $"[RynthAi] Quest: walking the dungeon's map to {words[1]}, {words[2]}, fighting and looting on the way, opening doors{keyNote}.");
        return (true, $"[RynthAi] Quest: patrolling dungeon 0x{cell >> 16:X4} with its map: fighting, looting the quest's items, opening doors{keyNote}. The quest's stamp or Next ends it.");
    }

    /// <summary>How near the portal of an "Enter ..." step must be (metres).</summary>
    internal const double QuestPortalRange = 60.0;

    // A portal not in sight yet (drawn a moment after the run arrives, or just out of range) is looked for again
    // every QuestPortalRetryMs for QuestPortalScanMs; the one found is used (the server walks you to it and in).
    private string? _questPortalHints;
    private long _questPortalNextAt, _questPortalUntil;
    internal const long QuestPortalRetryMs = 1500, QuestPortalScanMs = 20000;
    internal const double QuestPortalNearRange = 15.0;

    // One use of the portal can be lost (a fight stops the server's walk to it, the portal still out of reach).
    // Used again every QuestPortalUseAgainMs while the character is still in the same landblock, up to
    // QuestPortalUses times.
    private uint _questPortalUseId, _questPortalUseLb;
    private int _questPortalUses;
    private long _questPortalUseAt;
    internal const long QuestPortalUseAgainMs = 7000;
    internal const int QuestPortalUses = 4;

    /// <summary>Each tick: the portal scan, when one is due. Pump thread.</summary>
    private void TickQuestPortalScan()
    {
        TickQuestPortalUse();
        if (_questPortalHints == null) return;
        long now = QuestClock();
        if (now < _questPortalNextAt) return;
        string hints = _questPortalHints;
        _questPortalHints = null;
        // A rescan keeps the first try's window (the last one must not start it over, or the scan never ends).
        var (_, text) = QuestDungeonEnter(hints, scanning: true);
        if (_questPortalHints == null) ChatLine(text);   // found it, or the scan ran out (quiet while scanning)
    }

    /// <summary>The portal used for the step: used again while we're still here (see QuestPortalUseAgainMs).</summary>
    private void TickQuestPortalUse()
    {
        if (_questPortalUseId == 0) return;
        long now = QuestClock();
        if (now - _questPortalUseAt < QuestPortalUseAgainMs) return;
        if (!Host.TryGetPlayerPose(out uint cell, out _, out _, out _, out _, out _, out _, out _) || (cell >> 16) != _questPortalUseLb)
        {
            _questPortalUseId = 0;   // through it (or teleported anyway)
            return;
        }
        if (_questPortalUses >= QuestPortalUses || _objectCache?.GetLandscapeObjects().Any(w => unchecked((uint)w.Id) == _questPortalUseId) != true)
        {
            ChatLine($"[RynthAi] Quest: the portal wasn't taken after {_questPortalUses} tries; walk into it, or Next.");
            _questPortalUseId = 0;
            return;
        }
        _questPortalUses++;
        _questPortalUseAt = now;
        Host.UseFor(_questPortalUseId, "Quest", $"quest run: the step's portal again (try {_questPortalUses})", UseKind.Asked);
    }

    /// <summary>
    /// "dungeon enter [word || word]": the nearest portal within QuestPortalRange, one whose name has more of the
    /// words the step gives ("Hidden", "Keep") before the others (a town hub's several look-alike portals).
    /// </summary>
    private (bool Ok, string Text) QuestDungeonEnter(string hints, bool scanning = false, bool near = false)
    {
        if (_objectCache == null) return (false, "[RynthAi] Quest: the object cache isn't ready.");
        var words = new List<string>();
        foreach (string h in (hints ?? "").Replace("||", "\u0001").Split('\u0001'))
            if (h.Trim().Length >= 3) words.Add(h.Trim());
        WorldObject? best = null;
        double bestDist = double.MaxValue;
        int bestScore = -1;
        foreach (WorldObject wo in _objectCache.GetLandscapeObjects())
        {
            if (wo.ObjectClass != RynthCore.Loot.AcObjectClass.Portal) continue;
            double d = _playerId != 0 ? _objectCache.Distance((int)_playerId, wo.Id) : double.MaxValue;
            if (d > (near ? QuestPortalNearRange : QuestPortalRange)) continue;
            int score = 0;
            foreach (string w in words)
                if (wo.Name.Contains(w, StringComparison.OrdinalIgnoreCase)) score++;
            if (best != null && (score < bestScore || (score == bestScore && d >= bestDist))) continue;
            best = wo; bestDist = d; bestScore = score;
        }
        if (best == null && near) return (true, QuestNoPortalHereLine);
        if (best == null)
        {
            // Not in sight yet: scan again for a while (the first try starts the clock).
            long now = QuestClock();
            if (!scanning) _questPortalUntil = now + QuestPortalScanMs;
            if (now < _questPortalUntil)
            {
                _questPortalHints = hints ?? "";
                _questPortalNextAt = now + QuestPortalRetryMs;
                return (true, $"[RynthAi] Quest: looking for the portal here (scanning for {QuestPortalScanMs / 1000} s).");
            }
            return (false, $"[RynthAi] Quest: no portal within {QuestPortalRange:F0} m here to go in by.");
        }
        _questPortalHints = null;
        Host.UseFor(unchecked((uint)best.Id), "Quest", "quest run: the step goes in by this portal", UseKind.Asked);
        _questPortalUseId = unchecked((uint)best.Id);
        _questPortalUses = 1;
        _questPortalUseAt = QuestClock();
        _questPortalUseLb = Host.TryGetPlayerPose(out uint pc, out _, out _, out _, out _, out _, out _, out _) ? pc >> 16 : 0;
        return (true, $"[RynthAi] Quest: going in by {best.Name} ({bestDist:F0} m).");
    }

    /// <summary>The answer to "dungeon enter near" with no portal right there (the quest run reads it).</summary>
    internal const string QuestNoPortalHereLine = "[RynthAi] Quest: no portal right here.";

    private (bool Ok, string Text) QuestDungeonStop()
    {
        _questPortalHints = null;   // a portal scan ends with the run's dungeon part
        _questPortalUseId = 0;
        if (!_questDungeonActive) return (true, "[RynthAi] Quest: no dungeon walk to stop.");
        var settings = _dashboard?.Settings;
        if (settings != null)
        {
            // Only a route that is still the run's walk comes off (a route loaded since stays).
            bool ours = _questDungeonPatrol
                ? _dunPatrolActive && ReferenceEquals(settings.CurrentRoute, _dunPatrolRoute)
                : _questDungeonRoute != null && ReferenceEquals(settings.CurrentRoute, _questDungeonRoute);
            if (ours)
            {
                if (_dunPatrolActive) StopPatrolForServer();
                else { settings.EnableNavigation = false; settings.CurrentRoute = new NavRouteParser(); _navigationEngine?.Stop(); }
            }
            if (_questDungeonMacroWas == false && settings.IsMacroRunning)
                settings.SetMacroRunning(false, "the quest run's dungeon walk ended (the macro was off before it)");
        }
        QuestDungeonForget(settings);
        return (true, "[RynthAi] Quest: the dungeon walk ended; the macro and Open Doors are as they were.");
    }

    /// <summary>The run's dungeon walk is over: Open Doors back as it was, and nothing remembered.</summary>
    private void QuestDungeonForget(LegacyUiSettings? settings)
    {
        if (settings != null && _questDungeonDoorsWas is bool doors) settings.OpenDoors = doors;
        _questDungeonActive = false;
        _questDungeonKeys.Clear();
        _questDungeonRoute = null;
        _questDungeonPatrol = false;
        _questDungeonMacroWas = _questDungeonDoorsWas = null;
    }
}
