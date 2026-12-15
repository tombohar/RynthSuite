using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using RynthCore.Plugin.RynthAi.LegacyUi;
using RynthCore.Plugin.Shared;

namespace RynthCore.Plugin.RynthAi;

/// <summary>
/// /ra dunhunt (2026-11-28): hunting in a dungeon (DungeonHunt: to the next monster, else to the spot that shows the
/// most cells not seen yet), and /ra hunt (the Hunt button) in a dungeon starts it. Each walk is a Once route laid on
/// the dungeon map like /ra dunroute's (DungeonRouteMaker: doorways taken straight on, portals kept out of), walked by
/// the navigation engine with the macro on, so fighting, looting and buffing take the character over as usual; the
/// hunt is asked again only when the arbiter's last decision was navigation or nothing.
///
/// Doors (Tom, 2026-11-28: "we want to attack if the monster is right up against it, otherwise we need to open the
/// door and go in"): a closed door the character can use is walked through: the walk goes to it and asks the door
/// opener for it (RequestDoorOpen, whatever Open Doors says), and combat leaves a monster behind it alone unless it
/// stands at the door (BehindClosedDoor, RynthAiPlugin.DoorGate.cs). A door it can't use (a lever opens it, locked,
/// a Thread puzzle gate) is shut: the explore's shut-door scan closes its openings, and what is behind is left out.
/// Things standing in doorways, openings it couldn't get through and spots it got stuck at: the explore's handling
/// (RynthAiPlugin.DunExplore.cs), kept in a run of its own.
///
/// radunhunt[] (JSON) tells a meta or a Lua script how it is going: threads.lua starts it in a dungeon Thread.
/// </summary>
public sealed partial class RynthAiPlugin
{
    internal enum DunHuntState { None = 0, Hunting = 1, Paused = 2, Waiting = 3, Stopped = 4 }

    private readonly DungeonHunt _dunHunt = new();
    /// <summary>The hunt's shut doors, things in doorways, openings it couldn't get through, spots it got stuck at.</summary>
    private DunExploreRun? _dunHuntRun;
    private NavRouteParser? _dunHuntRoute;
    private readonly List<OutdoorHunt.Candidate> _dunHuntMonsters = new();
    private DunHuntState _dunHuntState;
    private string _dunHuntEndNote = "";
    private string _dunHuntNoteLogged = "";
    private long _dunHuntStartedAt, _dunHuntEndedAt, _dunHuntCheckAt, _dunHuntDecideAt, _dunHuntDoorAskAt, _dunHuntJumpTriedAt;
    private int _dunHuntWalks, _dunHuntStuckSeq;
    private readonly HashSet<uint> _dunHuntPortalIds = new();
    // The openings the portals close (DungeonPathfinder.PortalClosedOpenings), for the portals and start cell they were made for.
    private HashSet<ulong> _dunHuntPortalEdges = new();
    private string _dunHuntPortalKey = "";
    // The dungeon's jump-downs (DungeonPathfinder.FindJumps: from the geometry, whatever the graph has closed), for the
    // landblock and map they were found on; and the last shortcut jump logged.
    private List<DungeonJump>? _dunHuntJumps;
    private uint _dunHuntJumpsLb;
    private DungeonGeometry? _dunHuntJumpsGeo;
    private string _dunHuntShortcutLogged = "";
    // Stairs and ramps the cells place (DungeonPathfinder.FindStairs), found once per landblock and map; the ones it
    // couldn't get over are left out for the rest of the run.
    private List<DungeonJump>? _dunHuntStairs;
    private List<DungeonJump> _dunHuntStairsOk = new();
    private uint _dunHuntStairsLb;
    private DungeonGeometry? _dunHuntStairsGeo;
    private readonly HashSet<ulong> _dunHuntBadStairs = new();

    // ── A jump down that leaves him where he was (2026-12-13) ──────────────────────
    // Dungeon 0x5745: the hunt's jump down out of a corridor went through a window 1.3 m tall (the map took it for a
    // ledge: DungeonPathfinder.Tight.cs), and the character hopped at the wall under it, west then east, about fifteen
    // times in a minute: each walk laid again took the same jump. Now, DunHuntJumpLandMs after a Jump waypoint fired
    // (NavigationEngine.JumpSeq), a character still within DunHuntJumpNearMeters of where it jumped and not a ledge's
    // height lower missed: the hunt's jumps at that spot count a miss, and at DunHuntJumpMisses one is left out of the
    // map for the rest of the run (as stairs it couldn't get over are).
    private readonly Dictionary<DungeonJump, int> _dunHuntJumpMisses = new();
    private readonly HashSet<DungeonJump> _dunHuntBadJumps = new();
    private int _dunHuntJumpSeqSeen;
    private long _dunHuntJumpCheckAt;   // 0: no jump waiting to be looked at
    /// <summary>A jump is looked at this long after it fired (the jumper settles in about 2.5 s).</summary>
    private const long DunHuntJumpLandMs = 3500;
    /// <summary>Still this near where it jumped (m, across) ...</summary>
    internal const double DunHuntJumpNearMeters = 3.0;
    /// <summary>... this many times: the jump is left out for the run.</summary>
    internal const int DunHuntJumpMisses = 2;

    internal bool DunHuntActive => _dunHunt.Active;

    /// <summary>Tests: the monsters combat would fight (null: combat's own hunt list).</summary>
    internal Func<List<OutdoorHunt.Candidate>>? DunHuntMonstersProbe;

    /// <summary>Monsters looked for this far (yd): the whole dungeon (one landblock) the client knows.</summary>
    private const double DunHuntRangeYd = 400;
    /// <summary>Portals, shut doors and things in doorways looked at this often.</summary>
    private const long DunHuntCheckMs = 1000;
    /// <summary>The next walk chosen at most this often (sooner when a walk ends or fails).</summary>
    private const long DunHuntDecideMs = 500;
    // Held by a fight, the loot or buffs on the last tick: the next walk is decided on the first free one (2026-12-05).
    private bool _dunHuntHeldBusy;
    /// <summary>A closed door on the walk ahead this close (metres) is asked to be opened.</summary>
    private const double DunHuntDoorAskM = 6.0;
    private const long DunHuntDoorAskMs = 2000;
    /// <summary>With nothing left, the jumps down are looked at this often.</summary>
    private const long DunHuntJumpEveryMs = 10_000;

    private const string DunHuntUsage = "[RynthAi] Usage: /ra dunhunt [start|rounds|stop|status]  — hunt this dungeon: to the next monster the client knows, else where the most rooms not seen yet show; rounds: it never waits, going back to where monsters were found as they come due";

    private void HandleDunHuntCommand(string[] parts)
    {
        string sub = parts.Length > 2 ? parts[2].Trim().ToLowerInvariant() : "";
        switch (sub)
        {
            case "":
                if (_dunHunt.Active) StopDunHunt("you stopped it", say: true); else StartDunHunt();
                return;
            case "start":
            case "on":
                if (_dunHunt.Active) { ReplyOk("[RynthAi] Dungeon hunt: already on. " + DunHuntStatusLine()); return; }
                StartDunHunt();
                return;
            case "rounds":
                // The rounds (2026-12-11): the hunt that never waits. On a hunt already running: from now on.
                // They are the patrol's farming, so off where a server's owners asked for the patrol to be off.
                if (ServerPolicy.PatrolOff(Host)) { ReplyFail(ServerPolicy.PatrolOffMessage); return; }
                if (_dunHunt.Active)
                {
                    if (_dunHunt.Rounds) { ReplyOk("[RynthAi] Dungeon hunt: already making its rounds. " + DunHuntStatusLine()); return; }
                    _dunHunt.Rounds = true;
                    _dunHuntDecideAt = 0;
                    ReplyOk("[RynthAi] Dungeon hunt: making its rounds from now on (back to where monsters were found as they come due; /ra dunhunt stop ends it).");
                    return;
                }
                StartDunHunt(rounds: true);
                return;
            case "stop":
            case "off":
                if (!_dunHunt.Active) { ReplyFail("[RynthAi] Dungeon hunt: nothing to stop (it isn't on)."); return; }
                StopDunHunt("you stopped it", say: true);
                return;
            case "status":
                ReplyOk(DunHuntStatusLine());
                return;
            default:
                ReplyFail(DunHuntUsage);
                return;
        }
    }

    private string DunHuntStatusLine()
    {
        if (_dunHuntState == DunHuntState.None) return "[RynthAi] Dungeon hunt: none yet. /ra dunhunt hunts the dungeon you are in.";
        string took = DunHuntTook();
        string seen = $"{_dunHunt.SeenCount} cell(s) seen, {_dunHuntWalks} walk(s), {took}"
                    + (_dunHunt.Rounds ? $", making its rounds of {_dunHunt.HauntCount} spot(s) monsters were found at" : "");
        return _dunHuntState switch
        {
            DunHuntState.Hunting => $"[RynthAi] Dungeon hunt: on in 0x{_dunHunt.Landblock:X4}, going to {DungeonHunt.Describe(_dunHunt.Current)}; {seen}.",
            DunHuntState.Paused  => $"[RynthAi] Dungeon hunt: paused (macro or navigation off); {seen}. Start the macro to carry on.",
            DunHuntState.Waiting => $"[RynthAi] Dungeon hunt: waiting in 0x{_dunHunt.Landblock:X4}: nothing left it can find ({_dunHunt.Note}); {seen}. A monster coming into view starts it again.",
            _                    => $"[RynthAi] Dungeon hunt: off ({_dunHuntEndNote}); {seen}.",
        };
    }

    private string DunHuntTook()
    {
        long end = _dunHuntEndedAt != 0 ? _dunHuntEndedAt : Environment.TickCount64;
        var t = TimeSpan.FromMilliseconds(Math.Max(0, end - _dunHuntStartedAt));
        return t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes} min {t.Seconds} s" : $"{t.Seconds} s";
    }

    /// <summary>/ra dunhunt, and /ra hunt (the Hunt button) in a dungeon.</summary>
    /// <summary>The hunt was started by Patrol (Patrol Follows Monsters): shown and named as the patrol.</summary>
    private bool _dunHuntAsPatrol;
    internal bool MonsterPatrolActive => _dunHunt.Active && _dunHuntAsPatrol;
    private string DunHuntName => _dunHuntAsPatrol ? "Dungeon Patrol" : "Dungeon hunt";

    /// <summary>
    /// Patrol with Patrol Follows Monsters on (the Patrol button, /ra dunnav-patrol, Patrol On Login, a meta's Patrol
    /// route; 2026-12-11, the owner: "patrol is meant to be a farming system for dungeons with respawns"): the dungeon
    /// hunt making its rounds, shown and named as the patrol. Asked for again while it runs in this dungeon (a script
    /// lays the patrol again when navigation reads off), it keeps what it has learnt and only sees to it that the
    /// macro and navigation are on.
    /// </summary>
    internal void StartMonsterPatrol()
    {
        var s = _dashboard?.Settings;
        if (s == null) { ReplyFail("[RynthAi] Settings not ready."); return; }
        if (ServerPolicy.PatrolOff(Host)) { ChatLine(ServerPolicy.PatrolOffMessage); return; }
        if (MonsterPatrolActive && _dunHunt.Rounds
            && Host.TryGetPlayerPose(out uint cell, out _, out _, out _, out _, out _, out _, out _) && (cell >> 16) == _dunHunt.Landblock)
        {
            if (!s.IsMacroRunning)
            {
                if (RefuseMacroStartForVTank()) return;   // one bot per client (Decal bridge)
                s.SetMacroRunning(true, "the dungeon patrol");
                _macroWasRunning = true;
            }
            s.EnableNavigation = true;
            ReplyOk("[RynthAi] Dungeon Patrol: already on its rounds here. " + DunHuntStatusLine());
            return;
        }
        StartDunHunt(rounds: true, asPatrol: true);
    }

    /// <summary>The dungeon a patrol making its rounds left (0: none): it carries on in the one the character goes into.</summary>
    private uint _monsterPatrolFromLb;
    private bool _monsterPatrolArrivedRunning;

    /// <summary>
    /// A patrol making its rounds whose character left its dungeon (a portal, a recall): on again in the dungeon the
    /// character is in next, by the fixed lap's rule (DecidePatrolFollow: not mid-portal, not into a building on the
    /// landscape, not after a death unless Keep Hunting After Death, not when the macro went off on the way; those say
    /// how to patrol there instead). Forgotten once something else is the mode: a hunt, a patrol, a route loaded.
    /// </summary>
    private void TickMonsterPatrolFollow()
    {
        if (_monsterPatrolFromLb == 0) return;
        var s = _dashboard?.Settings;
        if (s == null) return;
        if (_dunHunt.Active || _hunt.Active || _dunPatrolActive || !s.PatrolFollowsMonsters
            || s.CurrentRoute.Points.Count > 0 || s.CurrentNavPath.Length > 0)
        {
            _monsterPatrolFromLb = 0;
            return;
        }
        if (!s.IsMacroRunning) _monsterPatrolArrivedRunning = false;
        if (!Host.HasGetPlayerPose || !Host.TryGetPlayerPose(out uint cell, out _, out _, out _, out _, out _, out _, out _) || cell == 0) return;
        // A dungeon, not a building on the landscape (a test's own map stands in for the cell data, as in TryGetDunWorld).
        bool? known = DungeonMapOverride != null && (cell & 0xFFFF) >= 0x0100 ? DungeonMapOverride(cell >> 16) != null : InDungeonKnown(cell);
        if (known is not bool inDungeon) return;   // the cell data isn't loaded yet: asked again next tick
        bool portaling = (Host.HasIsPortaling && Host.IsPortaling()) || _deathHolding;
        long sinceDeath = _lastDeathAt == 0 ? -1 : Environment.TickCount64 - _lastDeathAt;
        // (No "its own dungeon" here: the hunt ended on the way out, so the same dungeon again is one to start in.)
        var what = DecidePatrolFollow(uint.MaxValue, cell, inDungeon, portaling, uint.MaxValue, sinceDeath, _monsterPatrolArrivedRunning,
                                      followAfterDeath: s.KeepHuntingAfterDeath);
        if (what == PatrolFollow.None) return;

        uint was = _monsterPatrolFromLb, lb = cell >> 16;
        _monsterPatrolFromLb = 0;
        if (what != PatrolFollow.Follow)
        {
            string how = what == PatrolFollow.AfterDeath ? "after a death" : "with the macro off on the way";
            Host.Log($"[RynthAi] Dungeon Patrol: in dungeon 0x{lb:X4} {how}; the patrol was for 0x{was:X4} - not following.");
            ChatLine($"[RynthAi] Dungeon Patrol: you are in dungeon 0x{lb:X4} ({how}); the patrol was for dungeon 0x{was:X4}. Press Patrol to patrol here.");
            return;
        }
        Host.Log($"[RynthAi] Dungeon Patrol: the character went from dungeon 0x{was:X4} into 0x{lb:X4} - patrolling here.");
        ChatLine($"[RynthAi] Dungeon Patrol: followed you into dungeon 0x{lb:X4}.");
        StartMonsterPatrol();
        if (!MonsterPatrolActive) ChatLine($"[RynthAi] Dungeon Patrol: couldn't start in dungeon 0x{lb:X4} from here. Press Patrol to try again.");
    }

    internal void StartDunHunt(bool rounds = false, bool asPatrol = false)
    {
        var s = _dashboard?.Settings;
        if (s == null) { ReplyFail("[RynthAi] Settings not ready."); return; }
        // (No ServerPolicy stop for the hunt itself on the PC build, as the explore: it runs in DreamWeave Threads.
        // Its rounds are the patrol's farming, and are held to the patrol's rule.)
        if (rounds && ServerPolicy.PatrolOff(Host)) { ChatLine(ServerPolicy.PatrolOffMessage); return; }
        var w = TryGetDunWorld(asPatrol ? "/ra dunnav-patrol" : "/ra dunhunt", asPatrol ? "Dungeon Patrol" : "Dungeon hunt", out _, out string error, out _);
        if (w == null) { ReplyFail(error); return; }
        if (!s.IsMacroRunning && RefuseMacroStartForVTank()) return;   // one bot per client (Decal bridge)

        if (_hunt.Active) StopHunt("the dungeon hunt took over");
        if (_dunExplore is { Active: true }) EndDunExplore(_dunExplore, DunExploreState.Stopped, "the dungeon hunt took over", clearRoute: false);
        _dunPatrolActive = false;   // the hunt's walks replace the patrol's route
        _dunPatrolRoute = null;

        _dunHunt.Start(w.Landblock, rounds);
        _dunHuntAsPatrol = asPatrol;
        _monsterPatrolFromLb = 0;
        _dunHuntRun = new DunExploreRun { Landblock = w.Landblock, StartedAt = Environment.TickCount64 };
        ScanShutDoorsInto(_dunHuntRun, w.Landblock, label: "Dungeon hunt");
        ScanBlockersInto(_dunHuntRun, w.Landblock, label: "Dungeon hunt");
        _dunHuntState = DunHuntState.Hunting;
        _dunHuntEndNote = "";
        _dunHuntNoteLogged = "";
        _dunHuntStartedAt = Environment.TickCount64;
        _dunHuntEndedAt = 0;
        _dunHuntCheckAt = 0;
        _dunHuntDecideAt = 0;
        _dunHuntJumpTriedAt = 0;
        _dunHuntWalks = 0;
        _dunHuntStuckSeq = _navigationEngine?.StuckSpotSeq ?? 0;
        _dunHuntPortalIds.Clear();
        foreach (var p in w.Portals) _dunHuntPortalIds.Add(p.Id);
        _dunHuntPortalKey = "";
        _dunHuntBadStairs.Clear();
        _dunHuntStairs = null;
        _dunHuntJumpMisses.Clear();
        _dunHuntBadJumps.Clear();
        _dunHuntJumpSeqSeen = _navigationEngine?.JumpSeq ?? 0;
        _dunHuntJumpCheckAt = 0;
        InstallDunHuntRoute(s, new NavRouteParser { RouteType = NavRouteType.Once, OutdoorHuntWalk = true });
        s.EnableNavigation = true;
        if (!s.IsMacroRunning)
        {
            s.SetMacroRunning(true, asPatrol ? "the dungeon patrol" : "the dungeon hunt");
            _macroWasRunning = true;   // no macro-start "nearest waypoint" pick: the hunt lays its own walks
        }
        int doors = _dunHuntRun.Doors.Count;
        Host.Log($"[RynthAi] Dungeon hunt: on in 0x{w.Landblock:X4} from cell {w.StartCell:X8}: {w.Graph.Count} cells, {w.Portals.Count} portal(s), {doors} shut door(s)"
                 + $", visible-cell lists {(w.Graph.Values.Any(n => n.Visible != null) ? "read" : "not on this map (next-door cells count as seen)")}");
        if (asPatrol)
            ChatLine($"[RynthAi] Dungeon Patrol on in dungeon 0x{w.Landblock:X4}, following the monsters: to the nearest one on foot, a look into the rooms not seen yet, "
                     + "then back to where monsters were found as they come due (rooms without monsters are left alone); "
                     + $"kept out of {w.Portals.Count} portal(s){(doors > 0 ? $", round {doors} shut door(s)" : "")}. Stop the macro or load a route to end it. "
                     + "The fixed lap through every room instead: Patrol Follows Monsters off.");
        else
        ChatLine($"[RynthAi] Dungeon hunt on: to the nearest monster on foot, else to where the most rooms not seen yet show; "
                 + (rounds ? "then back to where monsters were found as they come due (it never waits; places without monsters are left alone); " : "")
                 + $"kept out of {w.Portals.Count} portal(s){(doors > 0 ? $", round {doors} shut door(s)" : "")}. Fighting, looting and buffing follow your settings. /ra dunhunt stop ends it.");
    }

    private void StopDunHunt(string why, bool say = false, bool clearRoute = true)
    {
        if (!_dunHunt.Active) return;
        _dunHunt.Stop();
        _dunHuntState = DunHuntState.Stopped;
        _dunHuntEndNote = why;
        _dunHuntEndedAt = Environment.TickCount64;
        var s = _dashboard?.Settings;
        if (clearRoute && s != null && ReferenceEquals(s.CurrentRoute, _dunHuntRoute))
        {
            s.CurrentRoute = new NavRouteParser();
            s.ActiveNavIndex = 0;
            s.EnableNavigation = false;
            _navigationEngine?.Stop();
        }
        _dunHuntRoute = null;
        Host.Log($"[RynthAi] Dungeon hunt: off ({why}) in 0x{_dunHunt.Landblock:X4}: {_dunHunt.SeenCount} cells seen, {_dunHuntWalks} walks, {DunHuntTook()}");
        if (say) ChatLine($"[RynthAi] {DunHuntName} off ({why}): {_dunHunt.SeenCount} cell(s) seen, {_dunHuntWalks} walk(s) in {DunHuntTook()}.");
        _dunHuntAsPatrol = false;
    }

    private void InstallDunHuntRoute(LegacyUiSettings s, NavRouteParser route)
    {
        // Marked as a hunt's walk: Boost Nav Priority doesn't count it as a nav route (BoostNavRule).
        route.OutdoorHuntWalk = true;
        route.MadeBy = "the dungeon hunt";
        _dunHuntRoute = route;
        s.CurrentNavPath = string.Empty;
        s.CurrentRoute = route;
        s.ActiveNavIndex = 0;
        if (route.Points.Count > 0) s.EnableNavigation = true;
    }

    /// <summary>Each plugin tick: what the character sees, the doors, and (when nothing else wants it) the next walk.</summary>
    private void TickDunHunt()
    {
        if (!_dunHunt.Active) return;
        var s = _dashboard?.Settings;
        var run = _dunHuntRun;
        if (s == null || run == null) return;
        // The rounds where the patrol is off (a Thread entered while they ran, or the world name known only now): the
        // patrol is stood down; a hunt switched to rounds goes on without them (ServerPolicy, as TickDunPatrolHazardReroute).
        if (_dunHunt.Rounds && ServerPolicy.PatrolOff(Host))
        {
            ChatLine(ServerPolicy.PatrolOffMessage);
            if (_dunHuntAsPatrol) { StopDunHunt("the patrol is off here"); return; }
            _dunHunt.Rounds = false;
        }
        if (!ReferenceEquals(s.CurrentRoute, _dunHuntRoute) || s.CurrentNavPath.Length > 0)
        {
            StopDunHunt($"{PatrolReplacementName(s)} is the route now", say: true, clearRoute: false);
            return;
        }
        if (!Host.TryGetPlayerPose(out uint cell, out float lx, out float ly, out float lz, out _, out _, out _, out _) || cell == 0) return;
        if ((cell >> 16) != _dunHunt.Landblock || (cell & 0xFFFF) < 0x0100)
        {
            bool patrol = MonsterPatrolActive && _dunHunt.Rounds;
            uint from = _dunHunt.Landblock;
            StopDunHunt("you left the dungeon", say: true);
            // Patrolling is the mode: it carries on in the dungeon the character goes into (TickMonsterPatrolFollow).
            if (patrol) { _monsterPatrolFromLb = from; _monsterPatrolArrivedRunning = s.IsMacroRunning; }
            return;
        }
        var graph = DunHuntGraph(_dunHunt.Landblock, out var geo);
        if (graph == null) return;
        var now = RynthClock.Now;
        long ms = Environment.TickCount64;
        double wx = ((cell >> 24) & 0xFF) * 192.0 + lx, wy = ((cell >> 16) & 0xFF) * 192.0 + ly;
        var me = new OutdoorHunt.Vec(wx, wy, lz);

        // What the client is sent from here (the visible cells), and the monsters it knows.
        uint mapCell = graph.ContainsKey(cell) ? cell : DungeonPathfinder.NearestCell(graph, DungeonGeometry.WorldToNav(wy), DungeonGeometry.WorldToNav(wx), lz);
        _dunHunt.See(now, graph, mapCell, wx, wy, lz);
        _dunHuntMonsters.Clear();
        if (DunHuntMonstersProbe?.Invoke() is { } probed) _dunHuntMonsters.AddRange(probed);
        else _combatManager?.HuntCandidates(DunHuntRangeYd, _dunHuntMonsters);
        // Not one to fight any more: the client still has it (dead, ignored, left for now) or combat took it for dead.
        _dunHunt.Observe(now, _dunHuntMonsters, id => Host.TryGetObjectPosition(unchecked((uint)id), out _, out _, out _, out _)
                                                      || (_combatManager?.IsKillSuppressed(id) ?? false));

        // A walk that ran out: the nav engine turned nav off, as for any finished Once route. The hunt owns nav while it
        // runs: on again at once with an empty route (as the outdoor hunt, "nav keeps shutting off", 2026-11-16).
        if (s.NavRouteFinished())
        {
            InstallDunHuntRoute(s, new NavRouteParser { RouteType = NavRouteType.Once });
            s.EnableNavigation = true;
            _dunHuntDecideAt = 0;
        }
        bool running = s.IsMacroRunning && s.EnableNavigation;
        if (!running)
        {
            if (_dunHuntState == DunHuntState.Hunting || _dunHuntState == DunHuntState.Waiting) _dunHuntState = DunHuntState.Paused;
            return;
        }
        if (_dunHuntState == DunHuntState.Paused) _dunHuntState = _dunHunt.Done ? DunHuntState.Waiting : DunHuntState.Hunting;

        bool relay = false;
        // Portals, shut doors and things in doorways (a dungeon's objects stream in): the walk laid again round them.
        if (ms >= _dunHuntCheckAt)
        {
            _dunHuntCheckAt = ms + DunHuntCheckMs;
            foreach (var p in PatrolPortalsIn(_dunHunt.Landblock))
                if (_dunHuntPortalIds.Add(p.Id))
                {
                    Host.Log($"[RynthAi] Dungeon hunt: portal 0x{p.Id:X8} '{p.Name}' came into view at ({p.X:F1},{p.Y:F1},{p.Z:F1}) cell {p.Cell:X8}: walks kept out of it");
                    relay = true;
                }
            if (ScanShutDoorsInto(run, _dunHunt.Landblock, label: "Dungeon hunt")) relay = true;
            if (ScanBlockersInto(run, _dunHunt.Landblock, label: "Dungeon hunt")) relay = true;
        }

        // Stuck for good on stairs (or at their end, about to go over them): those stairs are left alone from here on.
        if (StuckForGood() && _dunHuntRoute is { Points.Count: > 0 } && TryLeaveStairs(s, wx, wy, lz, out string stairsNote))
        {
            ChatLine($"[RynthAi] Dungeon hunt: couldn't get over the stairs at {stairsNote} → it goes without them.");
            _dunHunt.GoalFailed(now, "couldn't get over the stairs");
            relay = true;
        }
        // Stuck for good where the map says the way is open: that opening (or the spot) is closed, the goal left.
        else if (StuckForGood() && run.StuckNotes.Count < DunExploreMaxStuckOpenings && _dunHuntRoute is { Points.Count: > 0 })
        {
            var closed = new HashSet<ulong>(run.StuckEdges.Concat(run.BlockedEdges).Concat(run.DoorEdges));
            if (TryFindStuckOpening(_dunHuntRoute, _dunHunt.Landblock, closed, run.StuckNotes.Count, s.ActiveNavIndex, cell, lx, ly, lz,
                                    "Dungeon hunt", out var keys, out string note, out _, out var spot))
            {
                if (spot != null) run.StuckSpots.Add(spot); else run.StuckEdges.UnionWith(keys);
                run.StuckNotes.Add(note);
                ChatLine($"[RynthAi] Dungeon hunt: couldn't get past something at {note} (not on the dungeon map) → going round it.");
                _dunHunt.GoalFailed(now, "couldn't get through");
                relay = true;
            }
        }

        // A closed door on the walk ahead, near: opened (Open Doors on or not: the walk goes through it).
        AskForDoorAhead(s, run, wx, wy, lz, ms);

        // Only when the arbiter's last decision left the character free (a fight, loot, buffs, salvage come first).
        if (_activity != BotActivity.Navigating && _activity != BotActivity.Idle) { _dunHunt.Busy(); _dunHuntHeldBusy = true; return; }
        // Lining up for a jump or in the air: no walk laid again under it (a shortcut's walk is re-laid as any other).
        if (_jumper?.IsBusy == true) return;
        // Free again (the owner, 2026-12-05: "It should already have the next move planned"): the next walk now, not up to
        // DunHuntDecideMs after the fight.
        if (_dunHuntHeldBusy) { _dunHuntHeldBusy = false; _dunHuntDecideAt = 0; }
        if (!relay && ms < _dunHuntDecideAt) { LogDunHuntNotes(); return; }
        _dunHuntDecideAt = ms + DunHuntDecideMs;

        var w = TryGetDunWorld("/ra dunhunt", "Dungeon hunt", out _, out string error, out var refusal);
        if (w == null)
        {
            if (refusal == DunBuildRefusal.NotInDungeon) StopDunHunt("you left the dungeon", say: true);
            return;
        }
        HuntWorldClosed(w, run);
        if (NoteDunHuntJumpMissed(w, ms)) relay = true;
        // The stairs and ramps the cells place are ways up and down (two-way links); the shortcut jumps are ways down.
        var stairs = w.Geo == null ? new List<DungeonJump>() : DunHuntStairs(w.Geo, graph);
        var shortcuts = w.Geo == null ? new List<DungeonJump>() : DungeonPathfinder.ShortcutJumps(w.Graph, DunHuntJumps(w.Geo, graph), w.Hazards, stairs);
        if (stairs.Count > 0) shortcuts.AddRange(stairs);
        // On stairs the map has no floor under the character: the walk is from the stairs' nearer end (LayDunHuntWalk
        // takes it on over the stairs when the way to the goal goes that way).
        DunHuntOnStairs? onStairs = stairs.Count == 0 ? null : OnDunHuntStairs(stairs, w);
        if (onStairs != null) w.StartCell = onStairs.NearCell;
        var firstHop = new Dictionary<uint, uint>();
        var walk = DungeonRouteMaker.WalkDistances(w.Graph, w.StartCell, w.Hazards, shortcuts, DungeonPathfinder.ShortcutJumpCostMeters, firstHop);
        var d = _dunHunt.Tick(now, graph, walk, w.StartCell, me, _dunHuntMonsters, fighting: false, firstHop);
        if (relay && d.Act == DungeonHunt.Act.Keep && _dunHunt.Current.Kind != DungeonHunt.GoalKind.None)
            d = new DungeonHunt.Decision(DungeonHunt.Act.Walk, _dunHunt.Current, Replan: true);

        switch (d.Act)
        {
            case DungeonHunt.Act.Keep:
                // Waiting at a haunt for its monsters to be back (the rounds): hunting, not "nothing left".
                if (_dunHuntState == DunHuntState.Waiting && _dunHunt.Current.Kind != DungeonHunt.GoalKind.None) _dunHuntState = DunHuntState.Hunting;
                break;
            case DungeonHunt.Act.Walk:
                if (!LayDunHuntWalk(s, w, d.Goal, shortcuts, onStairs, out string why))
                {
                    _dunHunt.GoalFailed(now, why);
                    _dunHuntDecideAt = 0;   // the next one at once
                }
                else _dunHuntState = DunHuntState.Hunting;
                break;
            case DungeonHunt.Act.Idle:
                if (TryDunHuntJump(s, w, walk, graph, me, now, ms, stairs)) { _dunHuntState = DunHuntState.Hunting; break; }
                if (_dunHuntRoute is { Points.Count: > 0 }) InstallDunHuntRoute(s, new NavRouteParser { RouteType = NavRouteType.Once });
                if (_dunHuntState != DunHuntState.Waiting)
                {
                    _dunHuntState = DunHuntState.Waiting;
                    ChatLine(_dunHunt.Rounds
                        ? $"[RynthAi] {DunHuntName}: no monster it can walk to found yet ({_dunHunt.SeenCount} cell(s) seen"
                          + (run.Doors.Count > 0 ? $"; {run.Doors.Count} shut door(s) it can't open" : "")
                          + $"). It looks round again as the rooms get {_dunHunt.RelookAfterSec / 60:0} min old; a monster coming into view starts it at once."
                        : $"[RynthAi] Dungeon hunt: nothing left it can find here ({_dunHunt.SeenCount} cell(s) seen"
                          + (run.Doors.Count > 0 ? $"; {run.Doors.Count} shut door(s) it can't open" : "")
                          + "). It waits; a monster coming into view starts it again.");
                }
                break;
        }
        LogDunHuntNotes();
    }

    private void LogDunHuntNotes()
    {
        foreach (string note in _dunHunt.PendingNotes)
        {
            if (note == _dunHuntNoteLogged) continue;
            _dunHuntNoteLogged = note;
            Host.Log("[RynthAi] Dungeon hunt: " + note);
        }
        _dunHunt.ClearNotes();
    }

    /// <summary>The dungeon's map for the hunt (the test map when there is one), or null before the dats are open.</summary>
    private Dictionary<uint, DungeonNavNode>? DunHuntGraph(uint landblock, out DungeonGeometry? geo)
    {
        var map = DungeonMapOverride?.Invoke(landblock);
        var cellDat = DungeonMapOverride == null ? _raycast?.GeometryLoader.CellDat : null;
        if (map != null) { geo = map.Value.Geo; return map.Value.Graph; }
        geo = null;
        if (cellDat is not { IsLoaded: true }) return null;
        geo = DungeonPathfinder.GetGeometry(landblock, cellDat, _raycast?.GeometryLoader?.DungeonLOS);   // closes the ledges first
        return DungeonPathfinder.GetGraph(landblock, cellDat);
    }

    /// <summary>
    /// The hunt's world: the shut doors' openings, things in doorways, openings it couldn't get through and the
    /// openings the portals close taken out of the graph; the spots it got stuck at walked round like portals.
    /// </summary>
    private void HuntWorldClosed(DunRouteWorld w, DunExploreRun run)
    {
        string key = string.Join(",", w.Portals.Select(p => p.Id.ToString("X8", CultureInfo.InvariantCulture))) + "@" + w.StartCell.ToString("X8", CultureInfo.InvariantCulture);
        if (key != _dunHuntPortalKey)
        {
            _dunHuntPortalKey = key;
            _dunHuntPortalEdges = w.Portals.Count == 0 ? new HashSet<ulong>()
                : DungeonPathfinder.PortalClosedOpenings(w.Graph, w.Geo, w.Hazards, w.Portals, w.StartCell, (w.X, w.Y, w.Z));
        }
        var closed = new HashSet<ulong>(run.DoorEdges);
        closed.UnionWith(run.StuckEdges);
        closed.UnionWith(run.BlockedEdges);
        closed.UnionWith(_dunHuntPortalEdges);
        if (closed.Count > 0) w.Graph = DungeonPathfinder.WithoutOpenings(w.Graph, closed, w.StartCell);
        if (run.StuckSpots.Count > 0) w.Portals = w.Portals.Concat(run.StuckSpots).ToList();
    }

    /// <summary>The dungeon's jump-downs, found once per landblock and map, less the ones that left it where it was.</summary>
    private List<DungeonJump> DunHuntJumps(DungeonGeometry geo, Dictionary<uint, DungeonNavNode> graph)
    {
        if (_dunHuntJumps == null || _dunHuntJumpsLb != _dunHunt.Landblock || !ReferenceEquals(_dunHuntJumpsGeo, geo))
        {
            _dunHuntJumps = DungeonPathfinder.FindJumps(graph, geo);
            _dunHuntJumpsLb = _dunHunt.Landblock;
            _dunHuntJumpsGeo = geo;
        }
        return _dunHuntBadJumps.Count == 0 ? _dunHuntJumps : _dunHuntJumps.Where(j => !_dunHuntBadJumps.Contains(j)).ToList();
    }

    /// <summary>
    /// The last jump fired (NavigationEngine.JumpSeq), DunHuntJumpLandMs on: the character (at <paramref name="w"/>'s
    /// x, y, z) still within DunHuntJumpNearMeters of where it jumped and less than a ledge lower missed it. Each of the
    /// hunt's jumps at that spot (its edge that near, its top within a step of that height) counts a miss; at
    /// DunHuntJumpMisses it is left out for the run. True when one was left out (the walk is laid again).
    /// </summary>
    private bool NoteDunHuntJumpMissed(DunRouteWorld w, long ms)
    {
        var nav = _navigationEngine;
        if (nav == null) return false;
        if (nav.JumpSeq != _dunHuntJumpSeqSeen)
        {
            _dunHuntJumpSeqSeen = nav.JumpSeq;
            _dunHuntJumpCheckAt = ms + DunHuntJumpLandMs;
            return false;
        }
        if (_dunHuntJumpCheckAt == 0 || ms < _dunHuntJumpCheckAt) return false;
        _dunHuntJumpCheckAt = 0;
        var (jNs, jEw, jz) = nav.LastJumpFrom;
        if (double.IsNaN(jz) || _dunHuntJumps == null || _dunHuntJumpsLb != _dunHunt.Landblock) return false;
        double jx = DungeonGeometry.NavToWorld(jEw), jy = DungeonGeometry.NavToWorld(jNs);
        if (w.Z < jz - DungeonPathfinder.LedgeMeters) return false;   // down: it went
        if (Math.Sqrt((w.X - jx) * (w.X - jx) + (w.Y - jy) * (w.Y - jy)) > DunHuntJumpNearMeters) return false;   // off somewhere else
        var missed = _dunHuntJumps.Where(j => !_dunHuntBadJumps.Contains(j)
                                              && Math.Sqrt((j.X - jx) * (j.X - jx) + (j.Y - jy) * (j.Y - jy)) <= DunHuntJumpNearMeters
                                              && Math.Abs(j.Z - jz) <= 1.0).ToList();
        if (missed.Count == 0) return false;
        var dropped = new List<DungeonJump>();
        foreach (var j in missed)
        {
            int n = _dunHuntJumpMisses.TryGetValue(j, out int c) ? c + 1 : 1;
            _dunHuntJumpMisses[j] = n;
            if (n >= DunHuntJumpMisses && _dunHuntBadJumps.Add(j)) dropped.Add(j);
        }
        var inv = CultureInfo.InvariantCulture;
        string at = string.Format(inv, "({0:F1}, {1:F1}, {2:F1})", jx, jy, jz);
        Host.Log(dropped.Count == 0
            ? $"[RynthAi] Dungeon hunt: the jump down at {at} left it where it was ({w.Z.ToString("F1", inv)} m up): a miss for {missed.Count} jump(s) there"
            : $"[RynthAi] Dungeon hunt: the jump down at {at} left it where it was again: left out of its map for this run: "
              + string.Join(", ", dropped.Select(j => string.Format(inv, "{0:X8}>{1:X8} {2:F1} m", j.From, j.Land, j.Drop))));
        if (dropped.Count == 0) return false;
        ChatLine($"[RynthAi] Dungeon hunt: the jump down at {at} didn't take it down → it goes without it.");
        return true;
    }

    /// <summary>The dungeon's stairs links, found once per landblock and map, less the ones it couldn't get over.</summary>
    private List<DungeonJump> DunHuntStairs(DungeonGeometry geo, Dictionary<uint, DungeonNavNode> graph)
    {
        if (_dunHuntStairs == null || _dunHuntStairsLb != _dunHunt.Landblock || !ReferenceEquals(_dunHuntStairsGeo, geo))
        {
            try { _dunHuntStairs = DungeonPathfinder.FindStairs(graph, geo); }
            catch (Exception e)
            {
                _dunHuntStairs = new List<DungeonJump>();
                Host.Log($"[RynthAi] Dungeon hunt: the stairs weren't looked at ({e.GetType().Name}: {e.Message})");
            }
            _dunHuntStairsLb = _dunHunt.Landblock;
            _dunHuntStairsGeo = geo;
            _dunHuntStairsOk = _dunHuntStairs.Where(x => !_dunHuntBadStairs.Contains(DungeonGeometry.EdgeKey(x.From, x.Land))).ToList();
            var down = _dunHuntStairs.Where(x => x.Drop > 0).ToList();
            if (down.Count > 0)
                Host.Log($"[RynthAi] Dungeon hunt: {down.Count} stairs or ramp(s) the cells place are ways up and down on its map: "
                         + string.Join(", ", down.Take(8).Select(x => string.Format(CultureInfo.InvariantCulture, "0x{0:X8} {1:X8}>{2:X8} {3:F1} m", x.Setup, x.From, x.Land, x.Drop)))
                         + (down.Count > 8 ? ", ..." : ""));
        }
        return new List<DungeonJump>(_dunHuntStairsOk);
    }

    /// <summary>The character on a staircase: the stairs (their down link), the end nearer along them and the other one.</summary>
    private sealed class DunHuntOnStairs
    {
        public DungeonJump Down;
        public List<(double X, double Y, double Z)> Line = new();   // top first
        public int Leg;                                             // the leg of Line it stands on
        public bool NearIsFoot;
        public uint NearCell => NearIsFoot ? Down.Land : Down.From;
        public uint FarCell => NearIsFoot ? Down.From : Down.Land;
        /// <summary>The line's points from where it stands to that end (the end last).</summary>
        public List<(double X, double Y, double Z)> To(bool foot)
        {
            var list = new List<(double, double, double)>();
            if (foot) for (int i = Leg + 1; i < Line.Count; i++) list.Add(Line[i]);
            else for (int i = Leg; i >= 0; i--) list.Add(Line[i]);
            return list;
        }
    }

    private static DunHuntOnStairs? OnDunHuntStairs(IReadOnlyList<DungeonJump> stairs, DunRouteWorld w)
    {
        if (!DungeonPathfinder.TryOnStairs(stairs, w.X, w.Y, w.Z, out var on, out int leg, out double left)) return null;
        // The down link of it (the line top first), and how far along it the character is.
        DungeonJump down = on;
        if (on.Drop < 0)
        {
            if (DungeonPathfinder.OtherWay(stairs, on) is not { } other) return null;
            down = other;
            if (!DungeonPathfinder.TryOnStairs(new[] { down }, w.X, w.Y, w.Z, out _, out leg, out left)) return null;
        }
        var line = DungeonPathfinder.StairLine(down);
        double all = 0;
        for (int i = 0; i + 1 < line.Count; i++)
            all += Math.Sqrt((line[i + 1].X - line[i].X) * (line[i + 1].X - line[i].X) + (line[i + 1].Y - line[i].Y) * (line[i + 1].Y - line[i].Y));
        return new DunHuntOnStairs { Down = down, Line = line, Leg = leg, NearIsFoot = left <= all - left };
    }

    /// <summary>Stuck for good on stairs, or within reach of their end with the walk's next point on them: those stairs are
    /// left out for the rest of the run. <paramref name="note"/>: where.</summary>
    private bool TryLeaveStairs(LegacyUiSettings s, double x, double y, double z, out string note)
    {
        note = "";
        var stairs = _dunHuntStairsOk;
        if (stairs.Count == 0 || _dunHuntRoute == null) return false;
        DungeonJump? hit = null;
        if (DungeonPathfinder.TryOnStairs(stairs, x, y, z, out var on, out _, out _)) hit = on;
        else if (s.ActiveNavIndex >= 0 && s.ActiveNavIndex < _dunHuntRoute.Points.Count)
        {
            var p = _dunHuntRoute.Points[s.ActiveNavIndex];
            double px = DungeonGeometry.NavToWorld(p.EW), py = DungeonGeometry.NavToWorld(p.NS);
            foreach (var st in stairs)
            {
                if (Math.Sqrt((x - st.X) * (x - st.X) + (y - st.Y) * (y - st.Y)) > 3.0 || Math.Abs(z - st.Z) > 1.5) continue;
                foreach (var q in DungeonPathfinder.StairLine(st))
                    if (Math.Abs(q.X - px) < 0.05 && Math.Abs(q.Y - py) < 0.05) { hit = st; break; }
                if (hit != null) break;
            }
        }
        if (hit is not { } h) return false;
        _dunHuntBadStairs.Add(DungeonGeometry.EdgeKey(h.From, h.Land));
        _dunHuntStairsOk = stairs.Where(o => !_dunHuntBadStairs.Contains(DungeonGeometry.EdgeKey(o.From, o.Land))).ToList();
        note = string.Format(CultureInfo.InvariantCulture, "{0:X8}/{1:X8} (model 0x{2:X8})", h.From, h.Land, h.Setup);
        Host.Log($"[RynthAi] Dungeon hunt: stuck for good on the stairs {note}: left out of its map for this run");
        return true;
    }

    /// <summary>Lays the walk to <paramref name="g"/> and installs it: by the stairs the cells place and by a shortcut jump
    /// down (one whose landing walks back up) when that saves more than DungeonPathfinder.ShortcutJumpCostMeters, else on
    /// foot. On stairs (<paramref name="onStairs"/>) the walk first goes along them to the end the way to the goal leaves
    /// by. False (with why) when there is no way there.</summary>
    private bool LayDunHuntWalk(LegacyUiSettings s, DunRouteWorld w, DungeonHunt.Goal g, IReadOnlyList<DungeonJump> shortcuts,
                                DunHuntOnStairs? onStairs, out string why)
    {
        why = "";
        List<NavPoint>? first = null;
        if (onStairs != null)
        {
            // Leaving by the far end when the cheapest way from the near one goes straight back over these stairs.
            bool far = false;
            if (w.Graph.ContainsKey(g.Cell) && w.Graph.ContainsKey(onStairs.NearCell))
            {
                var path = DungeonPathfinder.FindPathWithJumps(onStairs.NearCell, g.Cell, w.Graph, shortcuts, w.Hazards, DungeonPathfinder.ShortcutJumpCostMeters);
                far = path.Count > 1 && path[1].Jump is { Stairs: true } j && j.From == onStairs.NearCell && j.Land == onStairs.FarCell;
            }
            bool toFoot = onStairs.NearIsFoot != far;
            var along = onStairs.To(toFoot);
            if (along.Count > 0)
            {
                first = along.Select(q => new NavPoint { Type = NavPointType.Point, NS = DungeonGeometry.WorldToNav(q.Y), EW = DungeonGeometry.WorldToNav(q.X), Z = q.Z / 240.0, Doorway = true }).ToList();
                var end = along[^1];
                w.StartCell = toFoot ? onStairs.Down.Land : onStairs.Down.From;
                (w.X, w.Y, w.Z) = (end.X, end.Y, end.Z);
            }
        }
        if (shortcuts.Count > 0 && TryLayShortcutJumpWalk(s, w, g, shortcuts, first)) return true;
        var target = new DunTarget(DunTargetKind.Position, X: g.X - w.OriginX, Y: g.Y - w.OriginY, Z: g.Z);
        DunRouteBuild? b;
        string error;
        int holesRound, holesLeft;
        using (DungeonPathfinder.CountHoles())
        {
            b = DungeonRouteMaker.TryBuildRoute(w, target, out error);
            (holesRound, holesLeft) = (DungeonPathfinder.HolesWalkedRound, DungeonPathfinder.HolesLeft);
        }
        if (b == null || b.Route.Points.Count == 0) { why = error.Length > 0 ? error : "no walk laid"; return false; }
        // Round the holes in the floor (DungeonPathfinder.Holes.cs, 0x039B's walkway pits), or through placed objects.
        if (holesRound > 0)
            Host.Log($"[RynthAi] Dungeon hunt: the walk to {DungeonHunt.Describe(g)} goes round {holesRound} hole(s) in the floor or placed object(s)"
                     + (holesLeft > 0 ? $"; {holesLeft} leg(s) left as laid (no way round on their level)" : ""));
        var route = b.Route;
        // The character's own spot is the route's first point: walked from the next one.
        if (route.Points.Count > 1) route.Points.RemoveAt(0);
        if (first != null) route.Points.InsertRange(0, first);
        InstallDunHuntRoute(s, route);
        _dunHuntWalks++;
        return true;
    }

    /// <summary>The walk to <paramref name="g"/> with the shortcut jumps (each costing ShortcutJumpCostMeters of walk):
    /// installed, true, when the cheapest way there takes one.</summary>
    private bool TryLayShortcutJumpWalk(LegacyUiSettings s, DunRouteWorld w, DungeonHunt.Goal g, IReadOnlyList<DungeonJump> shortcuts,
                                        List<NavPoint>? first = null)
    {
        if (w.Geo == null || !w.Graph.ContainsKey(g.Cell)) return false;
        var path = DungeonPathfinder.FindPathWithJumps(w.StartCell, g.Cell, w.Graph, shortcuts, w.Hazards, DungeonPathfinder.ShortcutJumpCostMeters);
        if (path.Count == 0 || !path.Any(p => p.Jump != null)) return false;
        double sNs = DungeonGeometry.WorldToNav(w.Y), sEw = DungeonGeometry.WorldToNav(w.X);
        double dNs = DungeonGeometry.WorldToNav(g.Y), dEw = DungeonGeometry.WorldToNav(g.X);
        var pts = DungeonPathfinder.BuildJumpPathPoints(path, w.Graph, w.Geo, w.Hazards, sNs, sEw, w.Z, dNs, dEw, g.Z, out int n);
        pts.Add(new NavPoint { Type = NavPointType.Point, NS = dNs, EW = dEw, Z = g.Z / 240.0 });
        if (w.Portals.Count > 0) DungeonPathfinder.KeepOutOfPortals(pts, closed: false, w.Graph, w.Geo, w.Portals, null, w.Wall);
        if (first != null) pts.InsertRange(0, first);
        InstallDunHuntRoute(s, new NavRouteParser { RouteType = NavRouteType.Once, Points = pts });
        _dunHuntWalks++;
        var link = path.First(p => p.Jump != null).Jump!.Value;
        string key = $"{link.From:X8}>{link.Land:X8}";
        if (key != _dunHuntShortcutLogged)
        {
            _dunHuntShortcutLogged = key;
            Host.Log(link.Stairs
                ? $"[RynthAi] Dungeon hunt: to {DungeonHunt.Describe(g)} by the stairs 0x{link.Setup:X8} ({(link.Drop < 0 ? "up" : "down")} {Math.Abs(link.Drop):F1} m, {link.From:X8} to {link.Land:X8})"
                  + (n > 0 ? $" and {n} jump(s) down" : "")
                : $"[RynthAi] Dungeon hunt: to {DungeonHunt.Describe(g)} by a jump down ({n} jump(s), the first {link.Drop:F1} m off {link.From:X8} onto {link.Land:X8}; it walks back up from there)");
        }
        return true;
    }

    /// <summary>
    /// Nothing left on foot: a monster, a last-seen spot or cells not seen yet that only a jump down reaches
    /// (DungeonHunt.Beyond, nearest first), by the dungeon map's jumps (as /ra dunnav-to ... jump). One way, so only
    /// when nothing else is left, and looked at every DunHuntJumpEveryMs. True when a jump walk was installed.
    /// </summary>
    private bool TryDunHuntJump(LegacyUiSettings s, DunRouteWorld w, Dictionary<uint, double> walk, Dictionary<uint, DungeonNavNode> graph,
                                OutdoorHunt.Vec me, DateTime now, long ms, IReadOnlyList<DungeonJump>? stairs = null)
    {
        if (w.Geo == null || ms < _dunHuntJumpTriedAt) return false;
        _dunHuntJumpTriedAt = ms + DunHuntJumpEveryMs;
        var beyond = _dunHunt.Beyond(now, graph, walk, me, _dunHuntMonsters);
        if (beyond.Count == 0) return false;
        var jumps = DunHuntJumps(w.Geo, graph);
        if (jumps.Count == 0) return false;
        if (stairs is { Count: > 0 }) jumps = jumps.Concat(stairs).ToList();   // past the jump, the stairs are still ways on
        double sNs = DungeonGeometry.WorldToNav(w.Y), sEw = DungeonGeometry.WorldToNav(w.X);
        foreach (var g in beyond)
        {
            var path = DungeonPathfinder.FindPathWithJumps(w.StartCell, g.Cell, w.Graph, jumps, w.Hazards);
            if (path.Count == 0 || !path.Any(p => p.Jump is { Stairs: false })) continue;
            double dNs = DungeonGeometry.WorldToNav(g.Y), dEw = DungeonGeometry.WorldToNav(g.X);
            var pts = DungeonPathfinder.BuildJumpPathPoints(path, w.Graph, w.Geo, w.Hazards, sNs, sEw, w.Z, dNs, dEw, g.Z, out int n);
            pts.Add(new NavPoint { Type = NavPointType.Point, NS = dNs, EW = dEw, Z = g.Z / 240.0 });
            if (w.Portals.Count > 0) DungeonPathfinder.KeepOutOfPortals(pts, closed: false, w.Graph, w.Geo, w.Portals, null, w.Wall);
            InstallDunHuntRoute(s, new NavRouteParser { RouteType = NavRouteType.Once, Points = pts });
            _dunHuntWalks++;
            _dunHunt.JumpTo(now, g);
            var first = path.First(p => p.Jump is { Stairs: false }).Jump!.Value;
            ChatLine($"[RynthAi] Dungeon hunt: nothing left on foot → jumping down to {DungeonHunt.Describe(g)} ({n} jump(s), the first {first.Drop:F1} m off {first.From:X8}; no way back up).");
            LogDunHuntNotes();
            return true;
        }
        return false;
    }

    /// <summary>A closed door (one it can use) on the next legs of the walk, within DunHuntDoorAskM: the door opener asked for it.</summary>
    private void AskForDoorAhead(LegacyUiSettings s, DunExploreRun run, double wx, double wy, double z, long ms)
    {
        var route = _dunHuntRoute;
        if (route == null || route.Points.Count == 0 || ms < _dunHuntDoorAskAt) return;
        double ax = wx, ay = wy, left = DunHuntDoorAskM;
        for (int i = Math.Max(0, s.ActiveNavIndex); i < route.Points.Count && left > 0; i++)
        {
            var p = route.Points[i];
            double bx = DungeonGeometry.NavToWorld(p.EW), by = DungeonGeometry.NavToWorld(p.NS);
            double len = Math.Sqrt((bx - ax) * (bx - ax) + (by - ay) * (by - ay));
            if (len > left) { bx = ax + (bx - ax) * left / len; by = ay + (by - ay) * left / len; len = left; }
            int door = FindClosedDoorOnLeg(ax, ay, bx, by, z, PathDoorCorridorYd);
            if (door != 0 && !run.Doors.ContainsKey(unchecked((uint)door)))
            {
                _dunHuntDoorAskAt = ms + DunHuntDoorAskMs;
                RequestDoorOpen(door);
                Host.Log($"[RynthAi] Dungeon hunt: door 0x{(uint)door:X8} closed on the walk ahead: opening it");
                return;
            }
            left -= len;
            (ax, ay) = (bx, by);
        }
    }

    /// <summary>radunhunt[]: the hunt as JSON (state 0 none, 1 hunting, 2 paused, 3 waiting: nothing left it can find, 4 off).</summary>
    private string DunHuntInfoJson()
    {
        var g = _dunHunt.Current;
        var sb = new StringBuilder();
        sb.Append("{\"state\":").Append((int)_dunHuntState);
        sb.Append(",\"landblock\":\"").Append(_dunHunt.Landblock.ToString("X4", CultureInfo.InvariantCulture)).Append('"');
        sb.Append(",\"goal\":\"").Append(g.Kind.ToString().ToLowerInvariant()).Append('"');
        sb.Append(",\"target\":\"").Append(g.Id == 0 ? "" : ((uint)g.Id).ToString("X8", CultureInfo.InvariantCulture)).Append('"');
        sb.Append(",\"cell\":\"").Append(g.Cell == 0 ? "" : g.Cell.ToString("X8", CultureInfo.InvariantCulture)).Append('"');
        sb.Append(",\"seen\":").Append(_dunHunt.SeenCount);
        sb.Append(",\"remembered\":").Append(_dunHunt.RememberedCount);
        sb.Append(",\"haunts\":").Append(_dunHunt.HauntCount);
        sb.Append(",\"rounds\":").Append(_dunHunt.Rounds ? "true" : "false");
        sb.Append(",\"relooks\":").Append(_dunHunt.Relooks);
        sb.Append(",\"walks\":").Append(_dunHuntWalks);
        sb.Append(",\"shutdoors\":").Append(_dunHuntRun?.Doors.Count ?? 0);
        sb.Append(",\"secs\":").Append(((_dunHuntEndedAt != 0 ? _dunHuntEndedAt : Environment.TickCount64) - _dunHuntStartedAt) / 1000);
        sb.Append(",\"note\":").Append(JsonText(_dunHuntState == DunHuntState.Stopped ? _dunHuntEndNote : _dunHunt.Note));
        sb.Append('}');
        return sb.ToString();
    }
}
