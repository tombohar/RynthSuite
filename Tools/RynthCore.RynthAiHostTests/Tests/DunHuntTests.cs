using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using RynthCore.Plugin.RynthAi;
using RynthCore.Plugin.RynthAi.LegacyUi;
using RynthCore.RynthAiHostTests.Fakes;
using RynthCore.RynthAiTests.Harness;

namespace RynthCore.RynthAiHostTests.Tests;

// The dungeon hunt (2026-11-28): /ra dunhunt (and /ra hunt in a dungeon) goes to the next monster on foot, else to
// where the most cells not seen yet show (the visible-cell lists: what the server sends the client), else waits
// (DungeonHunt.cs, RynthAiPlugin.DunHunt.cs). A monster behind a closed door is left to the walk that opens it unless
// it stands at the door (RynthAiPlugin.DoorGate.cs). On DunRouteTests' hand-built dungeon (a 3x3 hall, a corridor north
// to a nook with the Surface Portal, east to a side room with the Portal to the Depths, west to a room), with
// visible-cell lists: each piece sees the pieces next to it and the hall sees all of itself.
internal static class DunHuntTests
{
    public static void Register(Runner r)
    {
        r.Add("nav panel: the Follow tab knows players: the one selected, who is around", FollowTabKnowsPlayers);
        r.Add("dun hunt: the visible cells read from cell.dat are kept apart from the walking neighbours", VisibleNotNeighbours);
        r.Add("dun hunt: with nothing known it looks from where the most unseen cells show, sees everything in fewer walks than rooms, then waits", LooksThenWaits);
        r.Add("dun hunt: the monster with the shortest walk first, a higher Priority before it; one not on foot is left (and listed for a jump)", MonsterOrder);
        r.Add("dun hunt: a monster the client dropped out of sight is gone to where it was last seen; one gone in view close by is forgotten", LastSeen);
        r.Add("dun hunt: dropped by the client in view but not close by, a monster is kept until the character is by its spot; one combat left that then goes is dead (12-11)", KeptUntilVisited);
        r.Add("dun hunt: the monster walked to is dropped by the client: the goal stays (its last spot); listed again it is the monster again (12-11)", GoalStaysWhenDropped);
        r.Add("dun hunt: a remembered monster and a listed one: the listed one first unless its walk is more than SwitchShorterYd longer (12-11)", RememberedOrListed);
        r.Add("dun hunt: at a monster with no fight for a while it is left; a walk that fails leaves the goal", NoFightAndFail);
        r.Add("dun hunt: plugin: /ra dunhunt starts with the macro on, walks to the monster, out of the portals; radunhunt[]; status; stop", PluginStartWalk);
        r.Add("dun hunt: plugin: /ra hunt in a dungeon starts the dungeon hunt, and stops it", PluginHuntButton);
        r.Add("dun hunt: plugin: another route ends it, leaving the dungeon ends it", PluginEnds);
        r.Add("dun hunt: plugin: free again after a fight, the next walk is decided on that tick (12-05)", PluginNextWalkAtOnce);
        r.Add("dun hunt: door gate: behind a closed door and away from it = behind; at the door, or the door open = not", DoorGate);
        r.Add("dun hunt: plugin: walks through a closed door it can use to a monster behind it, asking for the door on the way", PluginThroughDoor);
        r.Add("dun hunt: plugin: a monster behind a door it can't use is left; it says nothing is left and waits", PluginShutDoor);
        r.Add("dun hunt rounds: everything looked at, it goes back to where a monster was found and waits there for it; due and empty = due later; cold cells only with time to spare; without rounds it waits as before", RoundsGoBack);
        r.Add("dun hunt rounds: found full again = how long it takes at most; back sooner than it was once seen empty drops that wait; the same monster back is no respawn", RoundsLearn);
        r.Add("dun hunt rounds: of two spots due, the one straight on before the nearer one back the way it came", RoundsStraightOn);
        r.Add("dun hunt rounds: plugin: /ra dunhunt rounds never says nothing is left: after the kill and the looks it is on its way back to the spot; a plain hunt is switched to rounds", PluginRounds);
        r.Add("dun hunt rounds: with no monster found anywhere it looks again as often as the rooms get old, never 'nothing left' for good", RoundsKeepLooking);
        r.Add("patrol follows monsters: on by default; /ra dunnav-patrol starts the hunt's rounds as the patrol (panel: patrol, not hunt); asked again it keeps what it learnt; the Hunt button takes over; off = the fixed lap", PluginMonsterPatrol);
        r.Add("patrol follows monsters: out of its dungeon it ends; back in a dungeon with the macro running it is on again; with the macro off on the way it says how instead; the plain hunt doesn't follow", PluginMonsterPatrolFollows);
        r.Add("patrol follows monsters: where the server keeps the patrol off, the patrol and the rounds are refused and running ones stood down; the plain hunt still runs", PluginMonsterPatrolPolicy);
        r.Add("dun hunt: Tiny Hive 0x0289 on the real dats: visible-cell lists read; the look-outs see the reachable cells for fewer yards than the explore (if the dats are here)", TinyHiveRealDats);
    }

    /// <summary>
    /// The look-outs alone (no monsters) from <paramref name="start"/>, walked as the plugin walks them: cell by cell
    /// along the walk, seeing from each cell on the way and asking the hunt again there (a goal whose cells were seen on
    /// the way is dropped). The cells reachable on foot seen, the goals chosen, and the yards walked (centre to centre).
    /// </summary>
    internal static (int Seen, int Reachable, int Walks, double Yards) SimulateLooks(Dictionary<uint, DungeonNavNode> graph, uint start,
                                                                                     Action<DungeonHunt>? tune = null)
    {
        var hunt = new DungeonHunt();
        tune?.Invoke(hunt);
        hunt.Start(start >> 16);
        var now = new DateTime(2026, 11, 28, 12, 0, 0);
        var none = new List<OutdoorHunt.Candidate>();
        var reach = DungeonRouteMaker.WalkDistances(graph, start, null);
        uint at = start;
        int walks = 0;
        double yards = 0;
        var goal = DungeonHunt.Goal.Nothing;
        var path = new List<uint>();
        int step0 = 0;
        for (int i = 0; i < 20000; i++)
        {
            var n = graph[at];
            double x = DungeonGeometry.NavToWorld(n.EW), y = DungeonGeometry.NavToWorld(n.NS);
            hunt.See(now, graph, at, x, y);
            var walk = DungeonRouteMaker.WalkDistances(graph, at, null);
            var dec = hunt.Tick(now, graph, walk, at, new OutdoorHunt.Vec(x, y, n.Z), none, false);
            if (dec.Act == DungeonHunt.Act.Idle) break;
            if (dec.Act == DungeonHunt.Act.Walk)
            {
                // A walk laid once per goal, as the plugin lays its route (re-planning each cell ping-pongs across
                // junction pieces with one origin: zero-length steps).
                goal = dec.Goal;
                walks++;
                path = DungeonPathfinder.FindPath(at, goal.Cell, graph, null);
                step0 = 0;
            }
            // One cell along the walk to the goal.
            if (step0 + 1 >= path.Count) { at = goal.Cell; path.Clear(); continue; }
            step0++;
            var o = graph[path[step0]];
            double step = Math.Sqrt(Math.Pow((o.NS - n.NS) * 240.0, 2) + Math.Pow((o.EW - n.EW) * 240.0, 2)) + Math.Abs(o.Z - n.Z);
            yards += step;
            at = path[step0];
            now = now.AddSeconds(step / 4);   // about 4 yd a second
        }
        return (reach.Keys.Count(hunt.IsSeen), reach.Count, walks, yards);
    }

    private static void TinyHiveRealDats()
    {
        if (!System.IO.Directory.Exists(DunRouteTests.AcDir)) { Console.WriteLine("    (no dats on this PC: skipped)"); return; }
        var loader = new RynthCore.Plugin.RynthAi.Raycasting.GeometryLoader();
        if (!loader.Initialize(DunRouteTests.AcDir)) { Console.WriteLine("    (geometry loader failed: " + loader.StatusMessage + ")"); return; }
        try
        {
            const uint lb = 0x0289, start = 0x028902A5;
            DungeonPathfinder.InvalidateCache();
            var graph = DungeonPathfinder.GetGraph(lb, loader.CellDat);
            var geo = DungeonPathfinder.GetGeometry(lb, loader.CellDat, loader.DungeonLOS);
            int withList = graph.Values.Count(n => n.Visible != null);
            Check.Eq(withList, graph.Count, $"every cell's visible list read ({withList} of {graph.Count})");
            var s = graph[start];
            Check.True(s.Visible!.Length > s.Neighbors.Count, $"the arrival cell sees more than its neighbours ({s.Visible.Length} vs {s.Neighbors.Count})");
            Check.True(s.Visible.All(graph.ContainsKey), "every listed cell is on the map");
            Check.False(s.Visible.Contains(start), "not itself");

            var (seen, reachable, walks, yards) = SimulateLooks(graph, start);
            var at = (DungeonGeometry.NavToWorld(s.EW), DungeonGeometry.NavToWorld(s.NS), (double)s.Z);
            var route = DungeonPathfinder.BuildExploreRoute(graph, start, null, geo, null, new List<PatrolPortal>(), at, null, out var plan);
            double exploreYards = 0;
            for (int i = 0; i + 1 < route.Points.Count; i++)
                exploreYards += Math.Sqrt(Math.Pow(route.Points[i + 1].NS - route.Points[i].NS, 2) + Math.Pow(route.Points[i + 1].EW - route.Points[i].EW, 2)) * 240.0;
            Console.WriteLine($"    look-outs: {seen} of {reachable} reachable cells seen in {walks} walks, {yards:F0} yd; the explore: {plan.PlanRooms.Count} rooms, {exploreYards:F0} yd");
            Check.True(seen >= reachable * 0.98, $"the reachable cells seen ({seen} of {reachable})");
            Check.True(yards < exploreYards, $"for fewer yards than the explore ({yards:F0} vs {exploreYards:F0})");
        }
        finally
        {
            DungeonPathfinder.InvalidateCache();
        }
    }

    private const double Ox = DunRouteTests.Ox, Oy = DunRouteTests.Oy;
    private const uint DoorId = 0x7E7E9003;
    private const uint BfDoor = 0x1000, DoorClosed = 0x00010018, DoorEthereal = 0x4;
    private const int UsableRemote = 0x20;
    private const uint MobA = 0x80E0F001, MobB = 0x80E0F002;

    /// <summary>The sample's visible-cell lists: each piece sees its neighbours, the hall all of itself and what it opens on.</summary>
    private static void SeeNeighbours(DunRouteTests.Sample d)
    {
        var hall = new HashSet<uint>();
        foreach (uint c in d.Hall) hall.Add(c);
        foreach (var (id, n) in d.Graph)
        {
            var v = new HashSet<uint>(n.Neighbors);
            if (hall.Contains(id)) v.UnionWith(hall);
            v.Remove(id);
            n.Visible = v.ToArray();
        }
    }

    private static (double X, double Y, double Z) Mid(DunRouteTests.Sample d, uint cell)
    {
        var n = d.Graph[cell];
        return (DungeonGeometry.NavToWorld(n.EW), DungeonGeometry.NavToWorld(n.NS), n.Z);
    }

    private static OutdoorHunt.Vec V(DunRouteTests.Sample d, uint cell) { var (x, y, z) = Mid(d, cell); return new OutdoorHunt.Vec(x, y, z); }

    private static OutdoorHunt.Candidate Mob(uint id, string name, uint cell, double lx, double ly, int priority = 1)
        => new(unchecked((int)id), name, new OutdoorHunt.Vec(Ox + lx, Oy + ly, 0), 10, priority, cell);

    private static void VisibleNotNeighbours()
    {
        // The real parse is covered on the dats (when here); this checks the copies keep the list.
        var d = new DunRouteTests.Sample();
        SeeNeighbours(d);
        var copy = DungeonPathfinder.WithoutOpenings(d.Graph, new HashSet<ulong> { DungeonGeometry.EdgeKey(d.Hall[0, 2], d.W1) }, d.Start);
        Check.True(copy[d.W1].Visible != null && copy[d.W1].Visible!.Contains(d.Hall[0, 2]), "a copied node keeps its visible cells");
        Check.False(copy[d.W1].Neighbors.Contains(d.Hall[0, 2]), "while the closed opening is gone from its neighbours");
    }

    private static void LooksThenWaits()
    {
        var d = new DunRouteTests.Sample();
        SeeNeighbours(d);
        var hunt = new DungeonHunt();
        hunt.Start(DunRouteTests.Lb);
        var now = new DateTime(2026, 11, 28, 12, 0, 0);
        uint at = d.Start;
        var none = new List<OutdoorHunt.Candidate>();
        int walks = 0;
        var walkedTo = new List<uint>();
        for (int i = 0; i < 40; i++)
        {
            var (x, y, _) = Mid(d, at);
            hunt.See(now, d.Graph, at, x, y);
            hunt.Observe(now, none, _ => false);
            var walk = DungeonRouteMaker.WalkDistances(d.Graph, at, null);
            var dec = hunt.Tick(now, d.Graph, walk, at, V(d, at), none, fighting: false);
            if (dec.Act == DungeonHunt.Act.Idle) break;
            Check.Eq(dec.Goal.Kind, DungeonHunt.GoalKind.Look, "a look-out");
            walks++;
            walkedTo.Add(dec.Goal.Cell);
            at = dec.Goal.Cell;   // walked there
            now = now.AddSeconds(5);
        }
        Check.True(hunt.Done, "it ends waiting");
        Check.True(d.Graph.Keys.All(hunt.IsSeen), "every cell seen: unseen " + string.Join(",", d.Graph.Keys.Where(c => !hunt.IsSeen(c)).Select(c => c.ToString("X8"))));
        Check.False(walkedTo.Contains(d.Nook), "the nook (the Surface Portal's) is seen from the corridor, not walked into");
        Check.False(walkedTo.Contains(d.West) && walkedTo.Contains(d.W1), "the west room is looked into from its corridor, not both walked");
        Check.True(walks <= 6, $"fewer walks than the 7 rooms: {walks} ({string.Join(" ", walkedTo.Select(c => c.ToString("X4")))})");
    }

    private static void MonsterOrder()
    {
        var d = new DunRouteTests.Sample();
        SeeNeighbours(d);
        var hunt = new DungeonHunt();
        hunt.Start(DunRouteTests.Lb);
        var now = new DateTime(2026, 11, 28, 12, 0, 0);
        var (x, y, _) = Mid(d, d.Start);
        hunt.See(now, d.Graph, d.Start, x, y);
        var mobs = new List<OutdoorHunt.Candidate> { Mob(MobA, "West Mob", d.West, -18, 25), Mob(MobB, "Side Mob", d.Side, 45, 0) };
        hunt.Observe(now, mobs, _ => true);
        var walk = DungeonRouteMaker.WalkDistances(d.Graph, d.Start, null);
        var dec = hunt.Tick(now, d.Graph, walk, d.Start, V(d, d.Start), mobs, false);
        Check.Eq(dec.Act, DungeonHunt.Act.Walk, "walks");
        uint nearer = walk[d.West] < walk[d.Side] ? MobA : MobB;
        Check.Eq((uint)dec.Goal.Id, nearer, $"the shorter walk (west {walk[d.West]:0} yd, side {walk[d.Side]:0} yd)");

        var hunt2 = new DungeonHunt();
        hunt2.Start(DunRouteTests.Lb);
        var pri = new List<OutdoorHunt.Candidate> { Mob(MobA, "West Mob", d.West, -18, 25, 1), Mob(MobB, "Side Mob", d.Side, 45, 0, 5) };
        dec = hunt2.Tick(now, d.Graph, walk, d.Start, V(d, d.Start), pri, false);
        Check.Eq((uint)dec.Goal.Id, MobB, "a higher Priority first, farther or not");

        // The west room closed off (a shut door): its monster isn't walked to, and Beyond has it.
        var closed = DungeonPathfinder.WithoutOpenings(d.Graph, new HashSet<ulong> { DungeonGeometry.EdgeKey(d.Hall[0, 2], d.W1) }, d.Start);
        var walk3 = DungeonRouteMaker.WalkDistances(closed, d.Start, null);
        var hunt3 = new DungeonHunt();
        hunt3.Start(DunRouteTests.Lb);
        var onlyWest = new List<OutdoorHunt.Candidate> { Mob(MobA, "West Mob", d.West, -18, 25) };
        dec = hunt3.Tick(now, d.Graph, walk3, d.Start, V(d, d.Start), onlyWest, false);
        Check.True(dec.Goal.Kind != DungeonHunt.GoalKind.Monster, "the monster behind it isn't a goal: " + dec.Goal.Kind);
        var beyond = hunt3.Beyond(now, d.Graph, walk3, V(d, d.Start), onlyWest);
        Check.True(beyond.Count > 0 && (uint)beyond[0].Id == MobA, "it is listed for a jump down");
    }

    private static void LastSeen()
    {
        var d = new DunRouteTests.Sample();
        SeeNeighbours(d);
        var hunt = new DungeonHunt();
        hunt.Start(DunRouteTests.Lb);
        var now = new DateTime(2026, 11, 28, 12, 0, 0);
        // Seen in the west room from its corridor, then the character goes back to the hall's far corner (out of view).
        var (wx, wy, _) = Mid(d, d.W1);
        hunt.See(now, d.Graph, d.W1, wx, wy);
        var mobs = new List<OutdoorHunt.Candidate> { Mob(MobA, "West Mob", d.West, -18, 25) };
        hunt.Observe(now, mobs, _ => true);
        var (hx, hy, _) = Mid(d, d.Hall[2, 0]);
        now = now.AddSeconds(30);
        hunt.See(now, d.Graph, d.Hall[2, 0], hx, hy);
        hunt.Observe(now, new List<OutdoorHunt.Candidate>(), _ => false);   // dropped by the client
        Check.Eq(hunt.RememberedCount, 1, "remembered");
        var walk = DungeonRouteMaker.WalkDistances(d.Graph, d.Hall[2, 0], null);
        var dec = hunt.Tick(now, d.Graph, walk, d.Hall[2, 0], V(d, d.Hall[2, 0]), new List<OutdoorHunt.Candidate>(), false);
        Check.Eq(dec.Goal.Kind, DungeonHunt.GoalKind.LastSeen, "goes to where it was last seen");
        Check.Eq(dec.Goal.Cell, d.West, "in the west room");
        // There, and it isn't: forgotten after a moment in view.
        now = now.AddSeconds(20);
        var (rx, ry, _) = Mid(d, d.West);
        hunt.See(now, d.Graph, d.West, rx, ry);
        hunt.Observe(now, new List<OutdoorHunt.Candidate>(), _ => false);
        now = now.AddSeconds(4);
        hunt.See(now, d.Graph, d.West, rx, ry);
        hunt.Observe(now, new List<OutdoorHunt.Candidate>(), _ => false);
        Check.Eq(hunt.RememberedCount, 0, "its cell in view and it not back: forgotten");

        // One that goes while its cell is in view died there: not remembered.
        var hunt2 = new DungeonHunt();
        hunt2.Start(DunRouteTests.Lb);
        hunt2.See(now, d.Graph, d.W1, wx, wy);
        hunt2.Observe(now, mobs, _ => true);
        hunt2.Observe(now.AddSeconds(1), new List<OutdoorHunt.Candidate>(), _ => false);
        Check.Eq(hunt2.RememberedCount, 0, "gone in view: dead, not remembered");
        // And one the client still knows (dead, or left out by combat): not remembered either.
        var hunt3 = new DungeonHunt();
        hunt3.Start(DunRouteTests.Lb);
        hunt3.See(now, d.Graph, d.W1, wx, wy);
        hunt3.Observe(now, mobs, _ => true);
        hunt3.See(now, d.Graph, d.Hall[2, 0], hx, hy);
        hunt3.Observe(now.AddSeconds(1), new List<OutdoorHunt.Candidate>(), _ => true);
        Check.Eq(hunt3.RememberedCount, 0, "still known to the client: not one to fight, not remembered");
    }

    // Thread 0x03A0 (12-11): golems 60 to 110 yd off were dropped by the client and listed again within the minute. Each
    // drop forgot the monster when its cell counted as in view, and the walk turned round for another goal.
    private static void KeptUntilVisited()
    {
        var d = new DunRouteTests.Sample();
        SeeNeighbours(d);
        var now = new DateTime(2026, 12, 11, 12, 0, 0);
        var mobs = new List<OutdoorHunt.Candidate> { Mob(MobA, "West Mob", d.West, -18, 25) };
        var (wx, wy, _) = Mid(d, d.W1);   // the corridor: 13 m from the monster, its room in view

        var hunt = new DungeonHunt { GoneNearM = 10 };
        hunt.Start(DunRouteTests.Lb);
        hunt.See(now, d.Graph, d.W1, wx, wy, 0);
        hunt.Observe(now, mobs, _ => true);
        hunt.Observe(now.AddSeconds(1), None, _ => false);
        Check.Eq(hunt.RememberedCount, 1, "dropped with its cell in view from 13 m (close by = 10 m): kept");
        hunt.See(now.AddSeconds(6), d.Graph, d.W1, wx, wy, 0);
        hunt.Observe(now.AddSeconds(6), None, _ => false);
        Check.Eq(hunt.RememberedCount, 1, "and still kept after a while in view from there");
        // By its spot: gone for good after a moment.
        var (rx, ry, _) = Mid(d, d.West);
        hunt.See(now.AddSeconds(10), d.Graph, d.West, rx, ry, 0);
        hunt.Observe(now.AddSeconds(10), None, _ => false);
        Check.Eq(hunt.RememberedCount, 1, "by its spot: not at once");
        hunt.See(now.AddSeconds(14), d.Graph, d.West, rx, ry, 0);
        hunt.Observe(now.AddSeconds(14), None, _ => false);
        Check.Eq(hunt.RememberedCount, 0, "by its spot a few seconds and it not back: forgotten");

        // The same 13 m, but from another level: not close by.
        var up = new DungeonHunt();
        up.Start(DunRouteTests.Lb);
        up.See(now, d.Graph, d.W1, wx, wy, 10);
        up.Observe(now, mobs, _ => true);
        up.Observe(now.AddSeconds(1), None, _ => false);
        Check.Eq(up.RememberedCount, 1, "10 m over it: kept");

        // Combat left it (a kill: the scan is kept off it), its body is listed once more, then the client drops it: dead,
        // however far. One that goes long after combat left it is out of sight again.
        var kill = new DungeonHunt { GoneNearM = 10 };
        kill.Start(DunRouteTests.Lb);
        kill.See(now, d.Graph, d.W1, wx, wy, 0);
        kill.Observe(now, mobs, _ => true);
        kill.Observe(now.AddSeconds(1), None, _ => true);
        Check.Eq(kill.RememberedCount, 0, "left by combat: not remembered");
        kill.Observe(now.AddSeconds(5), mobs, _ => true);
        kill.Observe(now.AddSeconds(6), None, _ => false);
        Check.Eq(kill.RememberedCount, 0, "listed again and gone 5 s after combat left it: dead, not remembered");
        kill.Observe(now.AddSeconds(60), mobs, _ => true);
        kill.Observe(now.AddSeconds(61), None, _ => false);
        Check.Eq(kill.RememberedCount, 1, "gone a minute after: out of sight, kept");
    }

    private static void GoalStaysWhenDropped()
    {
        var d = new DunRouteTests.Sample();
        SeeNeighbours(d);
        var now = new DateTime(2026, 12, 11, 12, 0, 0);
        var hunt = new DungeonHunt();
        hunt.Start(DunRouteTests.Lb);
        var a = new List<OutdoorHunt.Candidate> { Mob(MobA, "West Mob", d.West, -18, 25) };
        uint at = d.Start;
        SeeFrom(hunt, d, now, at);
        hunt.Observe(now, a, _ => true);
        var walk = DungeonRouteMaker.WalkDistances(d.Graph, at, null);
        var dec = hunt.Tick(now, d.Graph, walk, at, V(d, at), a, false);
        Check.True(dec.Act == DungeonHunt.Act.Walk && dec.Goal.Kind == DungeonHunt.GoalKind.Monster && (uint)dec.Goal.Id == MobA, "walking to the monster");

        // The client drops it (its room isn't in view from the hall): the same goal, its last spot, no walk laid again.
        now = now.AddSeconds(2);
        SeeFrom(hunt, d, now, at);
        hunt.Observe(now, None, _ => false);
        dec = hunt.Tick(now, d.Graph, walk, at, V(d, at), None, false);
        Check.Eq(dec.Act, DungeonHunt.Act.Keep, "the walk goes on");
        Check.True(hunt.Current.Kind == DungeonHunt.GoalKind.LastSeen && (uint)hunt.Current.Id == MobA && hunt.Current.Cell == d.West, $"to where it was last seen ({hunt.Current.Kind})");
        dec = hunt.Tick(now.AddSeconds(1), d.Graph, walk, at, V(d, at), None, false);
        Check.True(dec.Act == DungeonHunt.Act.Keep && hunt.Current.Kind == DungeonHunt.GoalKind.LastSeen, "and on");

        // Listed again, a few metres from where it was: the monster again, the walk laid to where it is now.
        now = now.AddSeconds(4);
        var moved = new List<OutdoorHunt.Candidate> { Mob(MobA, "West Mob", d.West, -22, 30) };
        hunt.Observe(now, moved, _ => true);
        dec = hunt.Tick(now, d.Graph, walk, at, V(d, at), moved, false);
        Check.True(dec.Act == DungeonHunt.Act.Walk && dec.Replan, "the walk laid again");
        Check.True(dec.Goal.Kind == DungeonHunt.GoalKind.Monster && (uint)dec.Goal.Id == MobA && Math.Abs(dec.Goal.X - (Ox - 22)) < 0.01, "to the monster, where it is now");

        // Dropped again after it moved on (the walk was laid to another spot): laid again to its last one.
        now = now.AddSeconds(2);
        var on = new List<OutdoorHunt.Candidate> { Mob(MobA, "West Mob", d.West, -12, 20) };
        hunt.Observe(now, on, _ => true);
        now = now.AddSeconds(0.2);
        hunt.Observe(now, None, _ => false);
        dec = hunt.Tick(now, d.Graph, walk, at, V(d, at), None, false);
        Check.True(dec.Act == DungeonHunt.Act.Walk && dec.Replan && dec.Goal.Kind == DungeonHunt.GoalKind.LastSeen && Math.Abs(dec.Goal.X - (Ox - 12)) < 0.01,
                   $"its last spot isn't where the walk ends: laid again ({dec.Act}, {dec.Goal.Kind})");

        // There and it isn't: forgotten, the next goal.
        var (rx, ry, _) = Mid(d, d.West);
        var here = new OutdoorHunt.Vec(Ox - 12, Oy + 20, 0);
        now = now.AddSeconds(10);
        hunt.See(now, d.Graph, d.West, here.X, here.Y, 0);
        var walk2 = DungeonRouteMaker.WalkDistances(d.Graph, d.West, null);
        dec = hunt.Tick(now, d.Graph, walk2, d.West, here, None, false);
        Check.True(hunt.RememberedCount == 0 && dec.Goal.Kind != DungeonHunt.GoalKind.LastSeen, $"at its spot and it isn't there: forgotten ({dec.Goal.Kind})");
    }

    private static void RememberedOrListed()
    {
        var d = new DunRouteTests.Sample();
        SeeNeighbours(d);
        var now = new DateTime(2026, 12, 11, 12, 0, 0);
        var both = new List<OutdoorHunt.Candidate> { Mob(MobA, "West Mob", d.West, -18, 25), Mob(MobB, "Side Mob", d.Side, 45, 5) };
        var side = new List<OutdoorHunt.Candidate> { both[1] };

        // West Mob remembered (dropped, its room out of view), Side Mob listed.
        DungeonHunt Fresh(uint from)
        {
            var h = new DungeonHunt();
            h.Start(DunRouteTests.Lb);
            SeeFrom(h, d, now, from);
            h.Observe(now, both, _ => true);
            h.Observe(now.AddSeconds(1), side, _ => false);
            Check.Eq(h.RememberedCount, 1, "the west one remembered");
            return h;
        }

        // From the hall's middle the two walks are about the same: the listed one.
        uint mid = d.Start;
        var walkMid = DungeonRouteMaker.WalkDistances(d.Graph, mid, null);
        var hunt = Fresh(mid);
        var dec = hunt.Tick(now.AddSeconds(1), d.Graph, walkMid, mid, V(d, mid), side, false);
        Check.True(dec.Goal.Kind == DungeonHunt.GoalKind.Monster && (uint)dec.Goal.Id == MobB,
                   $"about as far (west {walkMid[d.West]:0} yd, side {walkMid[d.Side]:0} yd): the listed one ({dec.Goal.Kind})");

        // From the hall's west edge the remembered one is much the nearer: it first.
        uint edge = d.Hall[0, 2];
        var walkEdge = DungeonRouteMaker.WalkDistances(d.Graph, edge, null);
        Check.True(walkEdge[d.West] + hunt.SwitchShorterYd < walkEdge[d.Side], $"west {walkEdge[d.West]:0} yd, side {walkEdge[d.Side]:0} yd");
        hunt = Fresh(mid);
        dec = hunt.Tick(now.AddSeconds(1), d.Graph, walkEdge, edge, V(d, edge), side, false);
        Check.True(dec.Goal.Kind == DungeonHunt.GoalKind.LastSeen && (uint)dec.Goal.Id == MobA, $"much the nearer: the remembered one ({dec.Goal.Kind})");
        // ... unless the listed one is the higher Priority.
        hunt = Fresh(mid);
        var boss = new List<OutdoorHunt.Candidate> { Mob(MobB, "Side Mob", d.Side, 45, 5, 5) };
        dec = hunt.Tick(now.AddSeconds(1), d.Graph, walkEdge, edge, V(d, edge), boss, false);
        Check.True(dec.Goal.Kind == DungeonHunt.GoalKind.Monster && (uint)dec.Goal.Id == MobB, "a higher Priority listed one first, farther or not");

        // On the way to the remembered one (from the hall's middle, nothing else known), the other is listed. As on the
        // way to a monster: it takes over only when its walk is shorter by more than SwitchShorterYd (from the hall's
        // east corner); about as far (from the middle), the walk isn't turned round for it. (Taking over whenever it
        // wasn't much farther sent the walk back and forth between two monsters each seen only from near the other.)
        uint corner = d.Hall[2, 0];
        var walkCorner = DungeonRouteMaker.WalkDistances(d.Graph, corner, null);
        Check.True(walkCorner[d.Side] + hunt.SwitchShorterYd < walkCorner[d.West], $"from the east corner: side {walkCorner[d.Side]:0} yd, west {walkCorner[d.West]:0} yd");
        foreach (bool near in new[] { false, true })
        {
            var h = new DungeonHunt();
            h.Start(DunRouteTests.Lb);
            var west = new List<OutdoorHunt.Candidate> { both[0] };
            SeeFrom(h, d, now, mid);
            h.Observe(now, west, _ => true);
            h.Observe(now.AddSeconds(1), None, _ => false);
            dec = h.Tick(now.AddSeconds(1), d.Graph, walkMid, mid, V(d, mid), None, false);
            Check.True(dec.Goal.Kind == DungeonHunt.GoalKind.LastSeen, "on the way to where it was last seen");
            uint at = near ? corner : mid;
            SeeFrom(h, d, now.AddSeconds(3), at);
            h.Observe(now.AddSeconds(3), side, _ => false);
            dec = h.Tick(now.AddSeconds(3), d.Graph, near ? walkCorner : walkMid, at, V(d, at), side, false);
            if (near) Check.True(dec.Act == DungeonHunt.Act.Walk && dec.Goal.Kind == DungeonHunt.GoalKind.Monster && (uint)dec.Goal.Id == MobB, $"the listed one much the nearer: it takes over ({dec.Goal.Kind})");
            else Check.True(dec.Act == DungeonHunt.Act.Keep && h.Current.Kind == DungeonHunt.GoalKind.LastSeen, $"about as far: kept, no turning round ({h.Current.Kind})");
        }

        // Two monsters, each listed only while the other isn't (seen from near the other's spot): the goal doesn't flip.
        var flip = new DungeonHunt();
        flip.Start(DunRouteTests.Lb);
        var onlyWest = new List<OutdoorHunt.Candidate> { both[0] };
        SeeFrom(flip, d, now, mid);
        flip.Observe(now, onlyWest, _ => true);
        dec = flip.Tick(now, d.Graph, walkMid, mid, V(d, mid), onlyWest, false);
        Check.True(dec.Goal.Kind == DungeonHunt.GoalKind.Monster && (uint)dec.Goal.Id == MobA, "walking to the west one");
        int changes = 0;
        for (int i = 1; i <= 8; i++)
        {
            var list = i % 2 == 1 ? side : onlyWest;
            var t = now.AddSeconds(i);
            SeeFrom(flip, d, t, mid);
            flip.Observe(t, list, _ => false);
            flip.Tick(t, d.Graph, walkMid, mid, V(d, mid), list, false);
            if ((uint)flip.Current.Id != MobA) changes++;
        }
        Check.Eq(changes, 0, "the list flipping between the two: still on its way to the first");
    }

    private static void NoFightAndFail()
    {
        var d = new DunRouteTests.Sample();
        SeeNeighbours(d);
        var hunt = new DungeonHunt();
        hunt.Start(DunRouteTests.Lb);
        var now = new DateTime(2026, 11, 28, 12, 0, 0);
        var mobs = new List<OutdoorHunt.Candidate> { Mob(MobA, "West Mob", d.West, -18, 25) };
        var walk = DungeonRouteMaker.WalkDistances(d.Graph, d.Start, null);
        var dec = hunt.Tick(now, d.Graph, walk, d.Start, V(d, d.Start), mobs, false);
        Check.Eq((uint)dec.Goal.Id, MobA, "to the monster");
        // At it, no fight: kept for NoFightSec, then left.
        var at = new OutdoorHunt.Vec(Ox - 18, Oy + 25.5, 0);
        var walkW = DungeonRouteMaker.WalkDistances(d.Graph, d.West, null);
        dec = hunt.Tick(now, d.Graph, walkW, d.West, at, mobs, false);
        Check.Eq(dec.Act, DungeonHunt.Act.Keep, "at it: kept");
        dec = hunt.Tick(now.AddSeconds(hunt.NoFightSec + 0.5), d.Graph, walkW, d.West, at, mobs, false);
        Check.True(dec.Goal.Kind != DungeonHunt.GoalKind.Monster, "no fight for a while: left (" + dec.Goal.Kind + ")");
        Check.True(hunt.PendingNotes.Any(n => n.Contains("no fight")), "and says so: " + string.Join(" | ", hunt.PendingNotes));

        // A walk that can't be laid: the goal is left, the next one chosen.
        var hunt2 = new DungeonHunt();
        hunt2.Start(DunRouteTests.Lb);
        dec = hunt2.Tick(now, d.Graph, walk, d.Start, V(d, d.Start), mobs, false);
        hunt2.GoalFailed(now, "no walk laid");
        dec = hunt2.Tick(now, d.Graph, walk, d.Start, V(d, d.Start), mobs, false);
        Check.True(dec.Goal.Kind != DungeonHunt.GoalKind.Monster || (uint)dec.Goal.Id != MobA, "the failed monster isn't chosen again at once");
    }

    // ── The rounds (2026-12-11) ─────────────────────────────────────────────

    private const uint MobC = 0x80E0F003;
    private static readonly DateTime T0 = new(2026, 12, 11, 12, 0, 0);
    private static readonly List<OutdoorHunt.Candidate> None = new();

    private static void SeeFrom(DungeonHunt hunt, DunRouteTests.Sample d, DateTime now, uint cell)
    {
        var (x, y, _) = Mid(d, cell);
        hunt.See(now, d.Graph, cell, x, y);
    }

    /// <summary>The look-outs walked at once (5 s each) until the hunt asks for something else: that decision.</summary>
    private static DungeonHunt.Decision LookAll(DungeonHunt hunt, DunRouteTests.Sample d, ref DateTime now, ref uint at)
    {
        for (int i = 0; i < 40; i++)
        {
            SeeFrom(hunt, d, now, at);
            hunt.Observe(now, None, _ => false);
            var dec = hunt.Tick(now, d.Graph, DungeonRouteMaker.WalkDistances(d.Graph, at, null), at, V(d, at), None, fighting: false);
            if (dec.Goal.Kind != DungeonHunt.GoalKind.Look) return dec;
            at = dec.Goal.Cell;
            now = now.AddSeconds(5);
        }
        throw new InvalidOperationException("the look-outs never ended");
    }

    private static void RoundsGoBack()
    {
        var d = new DunRouteTests.Sample();
        SeeNeighbours(d);
        foreach (bool rounds in new[] { false, true })
        {
            var hunt = new DungeonHunt();
            hunt.Start(DunRouteTests.Lb, rounds);
            var now = T0;
            // From the west corridor: a monster in the west room. It dies in view.
            SeeFrom(hunt, d, now, d.W1);
            hunt.Observe(now, new List<OutdoorHunt.Candidate> { Mob(MobA, "West Mob", d.West, -18, 25) }, _ => true);
            Check.Eq(hunt.HauntCount, 1, "where a monster is found is kept");
            var h = hunt.HauntAt(d.West)!;
            Check.Eq(h.Live, 1, "one there");
            now = now.AddSeconds(10);
            SeeFrom(hunt, d, now, d.W1);
            hunt.Observe(now, None, _ => false);
            Check.True(h.Live == 0 && h.EmptySince == now, "it died in view: its spot stands empty from then");
            var killedAt = now;

            uint at = d.W1;
            var dec = LookAll(hunt, d, ref now, ref at);
            Check.True(d.Graph.Keys.All(hunt.IsSeen), "what wasn't seen yet comes first (the spot isn't due for minutes)");
            if (!rounds)
            {
                Check.Eq(dec.Act, DungeonHunt.Act.Idle, "no rounds: nothing left");
                Check.True(hunt.Done, "it waits, as before");
                continue;
            }
            Check.Eq(dec.Act, DungeonHunt.Act.Walk, "rounds: a walk");
            Check.Eq(dec.Goal.Kind, DungeonHunt.GoalKind.Haunt, "to where the monster was found");
            Check.Eq(dec.Goal.Cell, d.West, "the west room");
            Check.False(hunt.Done, "not done");
            Check.False(hunt.PendingNotes.Any(n => n.Contains("looking again")), "the cells without monsters aren't looked at again: " + string.Join(" | ", hunt.PendingNotes));

            // There before it is due: it waits at it.
            var spot = new OutdoorHunt.Vec(Ox - 18, Oy + 25, 0);
            var walkW = DungeonRouteMaker.WalkDistances(d.Graph, d.West, null);
            now = now.AddSeconds(20);
            hunt.See(now, d.Graph, d.West, spot.X, spot.Y);
            hunt.Observe(now, None, _ => false);
            dec = hunt.Tick(now, d.Graph, walkW, d.West, spot, None, false);
            Check.Eq(dec.Act, DungeonHunt.Act.Keep, "there before it is due: kept (it waits at it)");

            // Due, and the room in view is empty: due later. Nothing else to go to: it stays.
            double before = hunt.RespawnSec(h);
            Check.Eq(before, hunt.DefaultRespawnSec, "never seen to come back: the default");
            now = killedAt.AddSeconds(before + 1);
            hunt.See(now, d.Graph, d.West, spot.X, spot.Y);
            hunt.Observe(now, None, _ => false);
            dec = hunt.Tick(now, d.Graph, walkW, d.West, spot, None, false);
            Check.True(hunt.RespawnSec(h) > before, $"due and empty: due later ({before:0} s -> {hunt.RespawnSec(h):0} s)");
            Check.True(dec.Act == DungeonHunt.Act.Keep && dec.Goal.Kind == DungeonHunt.GoalKind.Haunt, $"still its goal, no walk laid again ({dec.Act} {dec.Goal.Kind})");

            // A quarter of an hour on, due and empty again, the next time minutes off: the cells seen that long ago are looked at meanwhile.
            now = killedAt.AddSeconds(1000);
            hunt.ClearNotes();
            hunt.See(now, d.Graph, d.West, spot.X, spot.Y);
            hunt.Observe(now, None, _ => false);
            dec = hunt.Tick(now, d.Graph, walkW, d.West, spot, None, false);
            Check.Eq(dec.Goal.Kind, DungeonHunt.GoalKind.Look, "time to spare: a look at what was seen long ago");
            Check.True(hunt.PendingNotes.Any(n => n.Contains("looking again while nothing is due back")), "and says so: " + string.Join(" | ", hunt.PendingNotes));
        }
    }

    private static void RoundsLearn()
    {
        var d = new DunRouteTests.Sample();
        SeeNeighbours(d);
        var hunt = new DungeonHunt();
        hunt.Start(DunRouteTests.Lb, rounds: true);
        var now = T0;
        SeeFrom(hunt, d, now, d.W1);
        hunt.Observe(now, new List<OutdoorHunt.Candidate> { Mob(MobA, "West Mob", d.West, -18, 25) }, _ => true);
        now = now.AddSeconds(10);
        SeeFrom(hunt, d, now, d.W1);
        hunt.Observe(now, None, _ => false);
        var h = hunt.HauntAt(d.West)!;
        var k1 = now;

        // Due (300 s) and seen empty from the corridor: it takes longer than that.
        now = k1.AddSeconds(301);
        SeeFrom(hunt, d, now, d.W1);
        hunt.Observe(now, None, _ => false);
        hunt.Tick(now, d.Graph, DungeonRouteMaker.WalkDistances(d.Graph, d.W1, null), d.W1, V(d, d.W1), None, false);
        Check.True(Math.Abs(h.LoSec - 301) < 0.01 && Math.Abs(hunt.RespawnSec(h) - 301 * 1.25) < 0.01, $"seen empty at 301 s: due a quarter later (lo {h.LoSec:0}, {hunt.RespawnSec(h):0} s)");

        // Another monster there 400 s after the kill: it takes 400 s at most; the guess is between the two.
        now = k1.AddSeconds(400);
        SeeFrom(hunt, d, now, d.W1);
        hunt.Observe(now, new List<OutdoorHunt.Candidate> { Mob(MobB, "West Mob", d.West, -18, 25) }, _ => true);
        Check.True(h.Live == 1 && Math.Abs(h.HiSec - 400) < 0.01, $"found full again 400 s after (hi {h.HiSec:0})");
        Check.True(Math.Abs(hunt.RespawnSec(h) - 350.5) < 0.01, $"between seen empty (301) and found full (400): {hunt.RespawnSec(h):0.0} s");
        Check.True(hunt.DueAt(h) == null, "one there: nothing due");

        // It dies; the next is there 120 s later, sooner than the spot was once seen empty: that wait is dropped.
        now = now.AddSeconds(10);
        SeeFrom(hunt, d, now, d.W1);
        hunt.Observe(now, None, _ => false);
        now = now.AddSeconds(120);
        SeeFrom(hunt, d, now, d.W1);
        hunt.Observe(now, new List<OutdoorHunt.Candidate> { Mob(MobC, "West Mob", d.West, -18, 25) }, _ => true);
        Check.True(h.LoSec == 0 && Math.Abs(h.HiSec - 120) < 0.01, $"back after 120 s (lo {h.LoSec:0}, hi {h.HiSec:0})");
        Check.True(Math.Abs(hunt.RespawnSec(h) - 96) < 0.01, $"gone back to a little sooner than that: {hunt.RespawnSec(h):0} s");

        // The same monster left out by combat for a moment and back (the client knew it all along): no respawn.
        now = now.AddSeconds(5);
        hunt.Observe(now, None, _ => true);
        Check.Eq(h.Live, 0, "left out: not counted there");
        now = now.AddSeconds(5);
        hunt.Observe(now, new List<OutdoorHunt.Candidate> { Mob(MobC, "West Mob", d.West, -18, 25) }, _ => true);
        Check.True(h.Live == 1 && Math.Abs(h.HiSec - 120) < 0.01 && h.Found == 3, $"the same one back: no respawn learnt (hi {h.HiSec:0}, found {h.Found})");
    }

    private static void RoundsStraightOn()
    {
        var d = new DunRouteTests.Sample();
        SeeNeighbours(d);
        uint mid = d.Hall[1, 1], north = d.Hall[1, 2];
        foreach (bool hops in new[] { true, false })
        {
            var hunt = new DungeonHunt();
            hunt.Start(DunRouteTests.Lb, rounds: true);
            var now = T0;
            foreach (uint c in d.Graph.Keys) SeeFrom(hunt, d, now, c);
            // One found and killed in the nook (seen from its corridor), one in the side room (from its corridor).
            SeeFrom(hunt, d, now, d.C2);
            hunt.Observe(now, new List<OutdoorHunt.Candidate> { Mob(MobA, "Nook Mob", d.Nook, 15, 52) }, _ => true);
            hunt.Observe(now.AddSeconds(1), None, _ => false);
            SeeFrom(hunt, d, now, d.E1);
            hunt.Observe(now.AddSeconds(2), new List<OutdoorHunt.Candidate> { Mob(MobB, "Side Mob", d.Side, 45, 5) }, _ => true);
            hunt.Observe(now.AddSeconds(3), None, _ => false);
            Check.Eq(hunt.HauntCount, 2, "two spots");

            // Both due. In the hall's middle, come down from its north cell (the nook's way).
            now = now.AddSeconds(400);
            SeeFrom(hunt, d, now, north);
            SeeFrom(hunt, d, now, mid);
            hunt.Observe(now, None, _ => false);
            var hop = new Dictionary<uint, uint>();
            var walk = DungeonRouteMaker.WalkDistances(d.Graph, mid, null, null, 0, hop);
            Check.True(walk[d.Nook] < walk[d.Side], $"the nook is the nearer ({walk[d.Nook]:0} yd, the side room {walk[d.Side]:0} yd)");
            Check.True(hop[d.Nook] == north && hop[d.Side] != north, $"and its walk starts back north ({hop[d.Nook]:X8}); the side room's doesn't ({hop[d.Side]:X8})");
            var dec = hunt.Tick(now, d.Graph, walk, mid, V(d, mid), None, false, hops ? hop : null);
            Check.Eq(dec.Goal.Kind, DungeonHunt.GoalKind.Haunt, "a spot due");
            if (hops) Check.Eq(dec.Goal.Cell, d.Side, "straight on: the side room, though the nook is a little nearer");
            else Check.Eq(dec.Goal.Cell, d.Nook, "the way it came not known: the nearer");
        }
    }

    private static void RoundsKeepLooking()
    {
        var d = new DunRouteTests.Sample();
        SeeNeighbours(d);
        var hunt = new DungeonHunt();
        hunt.Start(DunRouteTests.Lb, rounds: true);
        var now = T0;
        uint at = d.Start;
        for (int round = 0; round < 5; round++)
        {
            var dec = LookAll(hunt, d, ref now, ref at);
            Check.Eq(dec.Act, DungeonHunt.Act.Idle, $"round {round}: everything looked at a moment ago, nothing to go to yet");
            now = now.AddSeconds(hunt.RelookAfterSec + 20);
            SeeFrom(hunt, d, now, at);
            hunt.Observe(now, None, _ => false);
            dec = hunt.Tick(now, d.Graph, DungeonRouteMaker.WalkDistances(d.Graph, at, null), at, V(d, at), None, fighting: false);
            Check.Eq(dec.Goal.Kind, DungeonHunt.GoalKind.Look, $"round {round}: the rooms are {hunt.RelookAfterSec + 20:0} s old: looked at again");
            Check.False(hunt.Done, "not done");
        }
        Check.Eq(hunt.Relooks, 0, "none of them one of the plain hunt's two");
    }

    // ── The plugin ──────────────────────────────────────────────────────────

    private static DunRouteTests.Rig HuntRig(string folder, int doorUsable = -1)
    {
        bool door = doorUsable != -1;
        var rig = new DunRouteTests.Rig(folder, beforeCreate: () =>
        {
            FakeHost.WeaponCalls = true;
            if (door)
            {
                FakeHost.Bitfields[DoorId] = BfDoor;
                FakeHost.ObjectStates[DoorId] = DoorClosed;
            }
        });
        SeeNeighbours(rig.D);
        if (door)
        {
            FakeHost.Names[DoorId] = "Door";
            FakeHost.Positions[DoorId] = (rig.D.Hall[0, 2], 0.3f, 25f, 0f);
            FakeHost.Ints[(DoorId, 16u)] = doorUsable;
            rig.Cache.OnCreateObject(DoorId);
            for (int i = 0; i < 3; i++) rig.Cache.Tick();
        }
        return rig;
    }

    private static void Tick(DunRouteTests.Rig rig) { rig.Set("_dunHuntDecideAt", 0L); rig.Call("TickDunHunt"); }
    private static void StandAt(DunRouteTests.Rig rig, double lx, double ly, uint cell) => rig.At(lx, ly, cell);
    private static JsonElement Info(DunRouteTests.Rig rig) => JsonDocument.Parse((string)rig.Call("DunHuntInfoJson")!).RootElement.Clone();
    private static string Show(List<string> lines) => lines.Count == 0 ? "(nothing)" : string.Join(" | ", lines);

    private static List<string> Said(Action a)
    {
        int before = FakeHost.Chat.Count;
        a();
        return FakeHost.Chat.Skip(before).ToList();
    }

    private static uint LastCell(DunRouteTests.Rig rig)
        => DungeonPathfinder.CellAt(rig.D.Graph, rig.Geo, rig.S.CurrentRoute.Points[^1]);

    // 2026-12-05, the owner: "It should already have the next move planned": the hunt decided at most every DunHuntDecideMs, so
    // the walk after a fight could wait half a second more.
    private static void PluginNextWalkAtOnce()
    {
        var rig = HuntRig("NavProfiles-hunt-next");
        FakeHost.Names[MobA] = "West Mob";
        FakeHost.Positions[MobA] = (rig.D.West, -18f, 25f, 0f);
        rig.P.DunHuntMonstersProbe = () => new List<OutdoorHunt.Candidate> { Mob(MobA, "West Mob", rig.D.West, -18, 25) };
        rig.Typed("/ra dunhunt");
        Tick(rig);
        Check.Eq(LastCell(rig), rig.D.West, "to the west room, where the monster is");

        // A fight (the arbiter gave Combat the tick): the hunt waits. The monster dies (its body still with the client, no
        // longer one to fight: gone from the client with no kill of combat's it would be gone to first, since 12-11);
        // another stands in the side room.
        rig.Set("_activity", BotActivity.Combat);
        rig.Call("TickDunHunt");
        FakeHost.Names[MobB] = "Side Mob";
        FakeHost.Positions[MobB] = (rig.D.Side, 45f, 0f, 0f);
        rig.P.DunHuntMonstersProbe = () => new List<OutdoorHunt.Candidate> { Mob(MobB, "Side Mob", rig.D.Side, 45, 0) };
        long soon = Environment.TickCount64 + 60_000;
        rig.Set("_dunHuntDecideAt", soon);                   // it decided just before the fight
        rig.Set("_dunHuntCheckAt", soon);                    // and no door or portal scan lays the walk again
        rig.Set("_activity", BotActivity.Idle);
        rig.Call("TickDunHunt");
        Check.Eq(LastCell(rig), rig.D.Side, "free again: the walk to the side room's monster on that tick");
    }

    private static void PluginStartWalk()
    {
        var rig = HuntRig("NavProfiles-hunt-start");
        FakeHost.Names[MobA] = "West Mob";
        FakeHost.Positions[MobA] = (rig.D.West, -18f, 25f, 0f);
        rig.P.DunHuntMonstersProbe = () => new List<OutdoorHunt.Candidate> { Mob(MobA, "West Mob", rig.D.West, -18, 25) };
        var said = rig.Typed("/ra dunhunt");
        Check.True(said.Any(l => l.Contains("Dungeon hunt on") && l.Contains("kept out of 2 portal(s)")), "it starts: " + Show(said));
        Check.True(rig.S.IsMacroRunning, "the macro on");
        Tick(rig);
        Check.True(rig.S.EnableNavigation && rig.S.CurrentRoute.Points.Count > 0, "a walk installed");
        Check.Eq(LastCell(rig), rig.D.West, "to the west room, where the monster is");
        foreach (var p in new[] { rig.D.Surface(), rig.D.Depths() })
        {
            double near = DungeonPathfinder.NearestApproach(rig.S.CurrentRoute.Points, closed: false, p);
            Check.True(near >= p.Radius - 0.05, $"kept out of {p.Name} ({near:F1} m)");
        }
        var info = Info(rig);
        Check.Eq(info.GetProperty("state").GetInt32(), 1, "radunhunt[]: hunting");
        Check.Eq(info.GetProperty("goal").GetString(), "monster", "its goal a monster");
        Check.Eq(info.GetProperty("target").GetString(), MobA.ToString("X8"), "that one");
        Check.True(info.GetProperty("seen").GetInt32() >= 9, "the hall seen: " + info.GetProperty("seen").GetInt32());

        said = rig.Typed("/ra dunhunt status");
        Check.True(said.Count == 1 && said[0].Contains("going to 'West Mob'"), "status: " + Show(said));

        // It dies (gone, in view from the west room): the hunt looks on, then waits with nothing left.
        rig.P.DunHuntMonstersProbe = () => new List<OutdoorHunt.Candidate>();
        FakeHost.Positions.Remove(MobA);
        StandAt(rig, -17.5, 25, rig.D.West);
        Tick(rig);
        for (int i = 0; i < 20 && Info(rig).GetProperty("state").GetInt32() == 1; i++)
        {
            // Walk the laid look-out at once.
            uint c = rig.S.CurrentRoute.Points.Count > 0 ? LastCell(rig) : rig.D.Start;
            var (x, y, _) = Mid(rig.D, c);
            StandAt(rig, x - Ox, y - Oy, c);
            rig.S.ActiveNavIndex = rig.S.CurrentRoute.Points.Count;
            Tick(rig);
        }
        Check.Eq(Info(rig).GetProperty("state").GetInt32(), 3, "waiting: nothing left it can find");
        Check.True(rig.S.EnableNavigation, "navigation kept on (the hunt owns it)");

        said = rig.Typed("/ra dunhunt stop");
        Check.True(said.Any(l => l.Contains("Dungeon hunt off")), "stop: " + Show(said));
        Check.Eq(Info(rig).GetProperty("state").GetInt32(), 4, "off");
        Check.False(rig.S.EnableNavigation, "navigation off");
    }

    private static void PluginRounds()
    {
        var rig = HuntRig("NavProfiles-hunt-rounds");
        FakeHost.Names[MobA] = "West Mob";
        FakeHost.Positions[MobA] = (rig.D.West, -18f, 25f, 0f);
        rig.P.DunHuntMonstersProbe = () => new List<OutdoorHunt.Candidate> { Mob(MobA, "West Mob", rig.D.West, -18, 25) };
        var said = rig.Typed("/ra dunhunt rounds");
        Check.True(said.Any(l => l.Contains("Dungeon hunt on") && l.Contains("it never waits")), "it starts, saying so: " + Show(said));
        Tick(rig);
        Check.Eq(LastCell(rig), rig.D.West, "to the west room, where the monster is");
        Check.True(Info(rig).GetProperty("rounds").GetBoolean(), "radunhunt[]: rounds");

        // It dies in view. The looks, then back to its spot: hunting all along, never "nothing left".
        int chatBefore = FakeHost.Chat.Count;
        rig.P.DunHuntMonstersProbe = () => new List<OutdoorHunt.Candidate>();
        FakeHost.Positions.Remove(MobA);
        StandAt(rig, -17.5, 25, rig.D.West);
        Tick(rig);
        for (int i = 0; i < 20 && Info(rig).GetProperty("goal").GetString() == "look"; i++)
        {
            uint c = rig.S.CurrentRoute.Points.Count > 0 ? LastCell(rig) : rig.D.Start;
            var (x, y, _) = Mid(rig.D, c);
            StandAt(rig, x - Ox, y - Oy, c);
            rig.S.ActiveNavIndex = rig.S.CurrentRoute.Points.Count;
            Tick(rig);
        }
        var info = Info(rig);
        Check.Eq(info.GetProperty("state").GetInt32(), 1, "hunting still");
        Check.Eq(info.GetProperty("goal").GetString(), "haunt", "its goal the spot the monster was found at");
        Check.Eq(info.GetProperty("cell").GetString(), rig.D.West.ToString("X8"), "the west room");
        Check.Eq(info.GetProperty("haunts").GetInt32(), 1, "one spot");
        Check.Eq(LastCell(rig), rig.D.West, "a walk back to it laid");
        Check.False(FakeHost.Chat.Skip(chatBefore).Any(l => l.Contains("nothing left")), "never 'nothing left': " + Show(FakeHost.Chat.Skip(chatBefore).ToList()));
        said = rig.Typed("/ra dunhunt status");
        Check.True(said.Count == 1 && said[0].Contains("making its rounds of 1 spot"), "status: " + Show(said));
        rig.Typed("/ra dunhunt stop");

        // A plain hunt, then /ra dunhunt rounds: the same hunt, rounds from then on.
        said = rig.Typed("/ra dunhunt");
        Check.False(Info(rig).GetProperty("rounds").GetBoolean(), "/ra dunhunt: no rounds (scripts wait for its 'nothing left')");
        said = rig.Typed("/ra dunhunt rounds");
        Check.True(said.Any(l => l.Contains("making its rounds from now on")), "switched: " + Show(said));
        Check.True(Info(rig).GetProperty("rounds").GetBoolean() && Info(rig).GetProperty("state").GetInt32() != 4, "the hunt goes on, with rounds");
    }

    private static NavBridgePayload Panel(DunRouteTests.Rig rig)
    {
        var p = new NavBridgePayload();
        rig.Call("FillNavPanelState", p);
        return p;
    }

    /// <summary>The Follow tab: the fellowship leader, whoever is selected and who is around, with players as the game sends
    /// them (creatures by type: the cache files them as Monster, and the tab knew none of them, 2026-12-20).</summary>
    private static void FollowTabKnowsPlayers()
    {
        const uint Friend = 0x50000077;
        var rig = HuntRig("NavProfiles-follow-tab");
        FakeHost.Positions[(uint)rig.Get("_playerId")!] = FakeHost.PlayerPose;
        FakeHost.Names[Friend] = "Fellow Leader";
        FakeHost.ItemTypes[Friend] = 0x10;
        FakeHost.Positions[Friend] = FakeHost.PlayerPose;
        FakeHost.Names[MobA] = "West Mob";
        FakeHost.ItemTypes[MobA] = 0x10;
        FakeHost.Positions[MobA] = FakeHost.PlayerPose;
        var cache = (WorldObjectCache)rig.Get("_objectCache")!;
        cache.OnCreateObject(Friend); cache.OnCreateObject(MobA);
        for (int i = 0; i < 5; i++) cache.Tick();

        FakeHost.SelectedItem = MobA;
        Check.Eq(Panel(rig).SelectedName, "", "a monster selected: nobody to follow");
        FakeHost.SelectedItem = Friend;
        var p = Panel(rig);
        Check.Eq(p.SelectedName, "Fellow Leader", "a player selected: offered by name");
        Check.Eq(string.Join(",", p.Nearby.Select(n => n.Name)), "Fellow Leader", "who is around: the player, not the monster");
        Check.Eq(p.LeaderName, "", "no fellowship: no leader");
        rig.P.HandleNavPanelCommand(new NavCommand { Cmd = "follow", Text = "target" });
        Check.True(rig.S.FollowMode && rig.S.FollowNamedTargetId == Friend, "Follow with them selected: on, after them");
    }

    private static void PluginMonsterPatrol()
    {
        Check.True(new LegacyUiSettings().PatrolFollowsMonsters, "Patrol Follows Monsters: on by default");
        var rig = HuntRig("NavProfiles-monster-patrol");
        FakeHost.Names[MobA] = "West Mob";
        FakeHost.Positions[MobA] = (rig.D.West, -18f, 25f, 0f);
        rig.P.DunHuntMonstersProbe = () => new List<OutdoorHunt.Candidate> { Mob(MobA, "West Mob", rig.D.West, -18, 25) };
        var said = rig.Typed("/ra dunnav-patrol");
        Check.True(said.Any(l => l.Contains("Dungeon Patrol on") && l.Contains("following the monsters")), "the patrol starts, saying how: " + Show(said));
        Check.False((bool)rig.Get("_dunPatrolActive")!, "no fixed lap laid");
        Check.True(rig.P.MonsterPatrolActive, "the hunt's rounds, as the patrol");
        Check.True(Info(rig).GetProperty("rounds").GetBoolean() && Info(rig).GetProperty("state").GetInt32() == 1, "radunhunt[]: hunting, rounds");
        Check.True(rig.S.IsMacroRunning && rig.S.EnableNavigation, "macro and navigation on");
        Tick(rig);
        Check.Eq(LastCell(rig), rig.D.West, "to the monster");
        var panel = Panel(rig);
        Check.True(panel.PatrolOn && !panel.HuntOn && panel.Mode == "patrol", $"the panel: patrol on, hunt off, mode patrol (patrol {panel.PatrolOn}, hunt {panel.HuntOn}, mode {panel.Mode})");

        // The monster dies. Patrol asked for again (a script does when navigation reads off): what it learnt is kept.
        rig.P.DunHuntMonstersProbe = () => new List<OutdoorHunt.Candidate>();
        FakeHost.Positions.Remove(MobA);
        StandAt(rig, -17.5, 25, rig.D.West);
        Tick(rig);
        Check.Eq(Info(rig).GetProperty("haunts").GetInt32(), 1, "the spot is kept");
        rig.S.SetMacroRunning(false, "a test");
        said = rig.Typed("/ra dunnav-patrol");
        Check.True(said.Count == 1 && said[0].Contains("already on its rounds here"), "asked again: " + Show(said));
        Check.Eq(Info(rig).GetProperty("haunts").GetInt32(), 1, "the spot is still kept");
        Check.True(rig.S.IsMacroRunning && rig.S.EnableNavigation, "and the macro is on again");

        // The Hunt button over the patrol: the plain hunt takes its place.
        rig.Call("ToggleHunt");
        Check.True(Info(rig).GetProperty("state").GetInt32() == 1 && !Info(rig).GetProperty("rounds").GetBoolean() && !rig.P.MonsterPatrolActive,
                   "Hunt over the patrol: the hunt, without rounds: " + Info(rig).GetRawText());
        panel = Panel(rig);
        Check.True(!panel.PatrolOn && panel.HuntOn && panel.Mode == "hunt", "the panel: hunt");

        // Off: the fixed lap, as before; the hunt ends on its next tick (another route).
        rig.S.PatrolFollowsMonsters = false;
        StandAt(rig, 15, 15, rig.D.Start);
        said = rig.Typed("/ra dunnav-patrol");
        Check.True(said.Any(l => l.Contains("circular patrol started")), "Patrol Follows Monsters off: " + Show(said));
        Check.True((bool)rig.Get("_dunPatrolActive")! && rig.S.CurrentRoute.RouteType == NavRouteType.Circular, "the fixed lap");
        Tick(rig);
        Check.Eq(Info(rig).GetProperty("state").GetInt32(), 4, "the hunt is off");
        Check.True(Panel(rig).PatrolOn, "the panel: patrol");
    }

    private static void PluginMonsterPatrolFollows()
    {
        var rig = HuntRig("NavProfiles-monster-patrol-follow");
        const uint outside = (DunRouteTests.Lb << 16) | 0x0021;
        void Follow() => rig.Call("TickMonsterPatrolFollow");

        // Out of the dungeon with the macro running (a portal out), and in again: the patrol is on again.
        rig.Typed("/ra dunnav-patrol");
        Check.True(rig.P.MonsterPatrolActive, "the patrol runs");
        rig.At(15, 15, outside);
        var said = Said(() => Tick(rig));
        Check.True(said.Any(l => l.Contains("Dungeon Patrol off (you left the dungeon)")) && !rig.P.MonsterPatrolActive, "out of the dungeon: it ends: " + Show(said));
        said = Said(Follow);
        Check.True(said.Count == 0 && !rig.P.MonsterPatrolActive, "on the landscape: nothing: " + Show(said));
        rig.At(15, 15, rig.D.Start);
        said = Said(Follow);
        Check.True(said.Any(l => l.Contains("followed you into dungeon")) && rig.P.MonsterPatrolActive, "in a dungeon again: patrolling there: " + Show(said));
        Check.True(Info(rig).GetProperty("rounds").GetBoolean() && rig.S.IsMacroRunning && rig.S.EnableNavigation, "its rounds, macro and navigation on");

        // The macro off on the way: it says how to patrol here, and doesn't start.
        rig.At(15, 15, outside);
        Tick(rig);
        rig.S.SetMacroRunning(false, "a test");
        Follow();
        rig.S.SetMacroRunning(true, "a test");
        rig.At(15, 15, rig.D.Start);
        said = Said(Follow);
        Check.True(said.Count == 1 && said[0].Contains("with the macro off on the way") && said[0].Contains("Press Patrol"), "the macro was off on the way: " + Show(said));
        Check.False(rig.P.MonsterPatrolActive, "not started");
        Check.True(Said(Follow).Count == 0, "said once");

        // The plain hunt: ends out of the dungeon, and stays ended.
        rig.Typed("/ra dunhunt");
        rig.At(15, 15, outside);
        Tick(rig);
        rig.At(15, 15, rig.D.Start);
        said = Said(Follow);
        Check.True(said.Count == 0 && Info(rig).GetProperty("state").GetInt32() == 4, "the hunt doesn't follow: " + Show(said));
    }

    private static void PluginMonsterPatrolPolicy()
    {
        var rig = new DunRouteTests.Rig("NavProfiles-monster-patrol-policy", world: "DreamWeave", beforeCreate: () => FakeHost.WeaponCalls = true);
        SeeNeighbours(rig.D);
        const string realm = "[REALM] id=0 inst=7841 eph=1 name=Base World";
        try
        {
            // Outside a Thread the patrol runs. The character is in a Thread now: stood down on the tick.
            var said = rig.Typed("/ra dunnav-patrol");
            Check.True(rig.P.MonsterPatrolActive, "outside a Thread: the patrol runs: " + Show(said));
            ServerPolicy.NoteChat(realm, rig.D.Start);
            said = Said(() => Tick(rig));
            Check.True(said.Any(l => l.Contains("turned off in Threads")), "in a Thread: told why: " + Show(said));
            Check.True(!rig.P.MonsterPatrolActive && Info(rig).GetProperty("state").GetInt32() == 4, "and stood down");

            // In the Thread: the patrol and the rounds are refused; the plain hunt runs (as it did).
            said = rig.Typed("/ra dunnav-patrol");
            Check.True(said.Count == 1 && said[0].Contains("turned off in Threads") && Info(rig).GetProperty("state").GetInt32() == 4, "the patrol is refused: " + Show(said));
            said = rig.Typed("/ra dunhunt rounds");
            Check.True(said.Count == 1 && said[0].Contains("turned off in Threads") && Info(rig).GetProperty("state").GetInt32() == 4, "the rounds are refused: " + Show(said));
            said = rig.Typed("/ra dunhunt");
            Check.True(Info(rig).GetProperty("state").GetInt32() == 1 && !Info(rig).GetProperty("rounds").GetBoolean(), "the plain hunt runs: " + Show(said));

            // A hunt whose rounds were on from before: it goes on without them.
            ((DungeonHunt)rig.Get("_dunHunt")!).Rounds = true;
            said = Said(() => Tick(rig));
            Check.True(said.Any(l => l.Contains("turned off in Threads")), "told why: " + Show(said));
            Check.True(Info(rig).GetProperty("state").GetInt32() != 4 && !Info(rig).GetProperty("rounds").GetBoolean(), "the hunt goes on, its rounds off");
        }
        finally { ServerPolicy.Forget(); }
    }

    private static void PluginHuntButton()
    {
        var rig = HuntRig("NavProfiles-hunt-button");
        rig.P.DunHuntMonstersProbe = () => new List<OutdoorHunt.Candidate>();
        var said = rig.Typed("/ra hunt");
        Check.True(said.Any(l => l.Contains("Dungeon hunt on")), "/ra hunt in a dungeon: the dungeon hunt: " + Show(said));
        Check.True((bool)typeof(RynthAiPlugin).GetProperty("HuntActive", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(rig.P)!,
                   "the Hunt button reads on");
        said = rig.Typed("/ra hunt");
        Check.True(said.Any(l => l.Contains("Dungeon hunt off")), "again: off: " + Show(said));
    }

    private static void PluginEnds()
    {
        var rig = HuntRig("NavProfiles-hunt-ends");
        rig.P.DunHuntMonstersProbe = () => new List<OutdoorHunt.Candidate> { Mob(MobA, "West Mob", rig.D.West, -18, 25) };
        rig.Typed("/ra dunhunt");
        Tick(rig);
        rig.S.CurrentRoute = new NavRouteParser { RouteType = NavRouteType.Circular };
        var said = Said(() => Tick(rig));
        Check.True(said.Any(l => l.Contains("Dungeon hunt off") && l.Contains("is the route now")), "another route: off: " + Show(said));

        rig.Typed("/ra dunhunt");
        Tick(rig);
        rig.At(42.1, 33.6, 0xA9B4002Fu);
        said = Said(() => Tick(rig));
        Check.True(said.Any(l => l.Contains("Dungeon hunt off") && l.Contains("left the dungeon")), "out of the dungeon: off: " + Show(said));
    }

    private static void DoorGate()
    {
        var rig = HuntRig("NavProfiles-hunt-gate", doorUsable: UsableRemote);
        bool Behind(uint id) => (bool)rig.Call("BehindClosedDoorNow", unchecked((int)id))!;
        FakeHost.Positions[MobA] = (rig.D.West, -18f, 25f, 0f);   // far in the west room
        FakeHost.Positions[MobB] = (rig.D.W1, -1.2f, 25f, 0f);    // right behind the door
        Check.True(Behind(MobA), "the west room's monster is behind the closed door");
        Check.False(Behind(MobB), "one up against the door is not (melee strikes through)");
        FakeHost.Positions[MobA] = (rig.D.Hall[2, 2], 25f, 25f, 0f);
        rig.Set("_doorGate", null);
        Check.False(Behind(MobA), "one in the hall is not");
        FakeHost.Positions[MobA] = (rig.D.West, -18f, 25f, 0f);
        FakeHost.ObjectStates[DoorId] = DoorClosed | DoorEthereal;   // open
        rig.Set("_doorGate", null);
        Check.False(Behind(MobA), "the door open: not");
    }

    private static void PluginThroughDoor()
    {
        var rig = HuntRig("NavProfiles-hunt-door", doorUsable: UsableRemote);
        FakeHost.Names[MobA] = "West Mob";
        FakeHost.Positions[MobA] = (rig.D.West, -18f, 25f, 0f);
        rig.P.DunHuntMonstersProbe = () => new List<OutdoorHunt.Candidate> { Mob(MobA, "West Mob", rig.D.West, -18, 25) };
        var said = rig.Typed("/ra dunhunt");
        Check.False(said.Any(l => l.Contains("shut door")), "a door it can use isn't shut: " + Show(said));
        Tick(rig);
        Check.Eq(LastCell(rig), rig.D.West, "the walk goes to the monster behind the door");
        // Near the door, walking to it: the door opener is asked for it.
        StandAt(rig, 4, 25, rig.D.Hall[0, 2]);
        rig.S.ActiveNavIndex = 0;
        for (int i = 0; i < rig.S.CurrentRoute.Points.Count; i++)
        {
            double px = DungeonGeometry.NavToWorld(rig.S.CurrentRoute.Points[i].EW) - Ox;
            if (px < 4) { rig.S.ActiveNavIndex = i; break; }
        }
        rig.Set("_dunHuntDoorAskAt", 0L);
        rig.Call("TickDunHunt");
        Check.Eq(rig.Get("_doorRequestedId"), unchecked((int)DoorId), "the door is asked for (Open Doors on or not)");
    }

    private static void PluginShutDoor()
    {
        var rig = HuntRig("NavProfiles-hunt-shut", doorUsable: 1);   // ItemUseable without Remote: a lever opens it
        FakeHost.Names[MobA] = "West Mob";
        FakeHost.Positions[MobA] = (rig.D.West, -18f, 25f, 0f);
        rig.P.DunHuntMonstersProbe = () => new List<OutdoorHunt.Candidate> { Mob(MobA, "West Mob", rig.D.West, -18, 25) };
        var said = rig.Typed("/ra dunhunt");
        Check.True(said.Any(l => l.Contains("round 1 shut door(s)")), "the shut door is known: " + Show(said));
        Tick(rig);
        bool west(NavPoint p) { uint c = DungeonPathfinder.CellAt(rig.D.Graph, rig.Geo, p); return c == rig.D.W1 || c == rig.D.West; }
        Check.False(rig.S.CurrentRoute.Points.Any(west), "no walk through the shut door");
        Check.True(Info(rig).GetProperty("goal").GetString() != "monster", "the monster behind it isn't the goal");
        for (int i = 0; i < 20 && Info(rig).GetProperty("state").GetInt32() == 1; i++)
        {
            uint c = rig.S.CurrentRoute.Points.Count > 0 ? LastCell(rig) : rig.D.Start;
            var (x, y, _) = Mid(rig.D, c);
            StandAt(rig, x - Ox, y - Oy, c);
            rig.S.ActiveNavIndex = rig.S.CurrentRoute.Points.Count;
            said = Said(() => Tick(rig));
        }
        Check.Eq(Info(rig).GetProperty("state").GetInt32(), 3, "waiting");
        Check.True(FakeHost.Chat.Any(l => l.Contains("nothing left it can find") && l.Contains("1 shut door(s) it can't open")), "and says so");
    }
}
