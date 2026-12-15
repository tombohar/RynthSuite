using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RynthCore.Plugin.RynthAi;
using RynthCore.Plugin.RynthAi.LegacyUi;
using RynthCore.Plugin.RynthAi.Raycasting;
using RynthCore.RynthAiHostTests.Fakes;
using RynthCore.RynthAiTests.Harness;
using V3 = RynthCore.Plugin.RynthAi.Raycasting.Vector3;

namespace RynthCore.RynthAiHostTests.Tests;

// Stairs that are placed objects (DungeonPathfinder.Stairs.cs, DungeonGeometry.StairFinder, 2026-12-11). DreamWeave Thread
// 0x03A0 (Tom: "the threads dungeon nav is a total mess"): the boss's platform is 6 m over a hall, the one way up is a ramp
// the hall's cell places (model 0x010000D6). The map had its sides as walls and the opening at its top as a closed ledge:
// no walk up, in two runs, and Tom took the character up by hand.
//   - a hall, a platform 6 m over it and a ramp placed between: the ledge is closed and there is no walk on foot; the ramp
//     is two stairs links (down and up), straight down its middle from the platform's floor to the hall's; the walk
//     distances, the path and the laid walk take them (two tight points, no jump); a jump off the platform beside it is
//     a shortcut now (its landing walks back up the ramp);
//   - no ramp, a ramp that stops 2 m under the ledge, or a block too tall to step onto: no stairs;
//   - TryOnStairs: halfway up is on them, their foot's floor and the platform are not;
//   - the dungeon hunt walks up the ramp to a monster on the platform; on the ramp it goes on up (not back to the foot
//     first) or down, whichever way the monster is; stuck for good at them, the stairs are left out for the run;
//   - 0x03A0 on the real dats: one staircase, 03A00133 down to 03A0010B, and the hall walks to the boss room by it.
internal static class StairsTests
{
    public static void Register(Runner r)
    {
        r.Add("stairs: a ramp the cells place under a ledge is two links, down and up its middle; the walk distances, the path and the laid walk take them", Synthetic);
        r.Add("stairs: no ramp, one that stops short of the ledge, a block too tall to step onto: no stairs", NotStairs);
        r.Add("stairs: halfway up is on them; the floor at their foot and the platform are not", OnStairs);
        r.Add("stairs: the dungeon hunt walks up the ramp to a monster on the platform (it had no walk there)", HuntUp);
        r.Add("stairs: on the ramp the hunt goes on up or down by where the monster is, not back to the nearer end first", HuntFromTheRamp);
        r.Add("stairs: stuck for good at the ramp, the hunt leaves those stairs out for the run", HuntStuck);
        r.Add("stairs: Thread 0x03A0 on the real dats: one staircase (0133 down to 010B), the hall walks to the boss room by it (if the dats are here)", Real03A0);
    }

    private const uint RampModel = 0x7E000D60, BlockModel = 0x7E000D61;
    private const uint Rat = 0x7E7E9301;

    private sealed class Dungeon
    {
        public readonly Dictionary<uint, DungeonNavNode> Graph = new();
        public readonly List<(uint, V3[])> Portals = new(), Floors = new(), Walls = new();
        private uint _next;
        public readonly double Ox, Oy;
        public Dungeon(uint first, double ox, double oy) { _next = first; Ox = ox; Oy = oy; }

        public uint Cell(double x0, double y0, double x1, double y1, double z, bool floor = true)
        {
            uint id = _next++;
            Graph[id] = new DungeonNavNode { CellId = id, EW = DungeonGeometry.WorldToNav(Ox + (x0 + x1) / 2), NS = DungeonGeometry.WorldToNav(Oy + (y0 + y1) / 2), Z = (float)z };
            if (floor) Floors.Add((id, new[] { P(x0, y0, z), P(x1, y0, z), P(x1, y1, z), P(x0, y1, z) }));
            return id;
        }

        public V3 P(double x, double y, double z) => new((float)(Ox + x), (float)(Oy + y), (float)z);

        // An upright opening at y from x0 to x1, from z up 3 m.
        public void OpenY(uint a, uint b, double y, double x0, double x1, double z)
        {
            var quad = new[] { P(x0, y, z), P(x1, y, z), P(x1, y, z + 3), P(x0, y, z + 3) };
            Graph[a].Neighbors.Add(b);
            Graph[b].Neighbors.Add(a);
            Portals.Add((a, quad));
            Portals.Add((b, quad.Reverse().ToArray()));
        }

        // Cells stacked: a graph link only (a drop edge).
        public void Stack(uint upper, uint lower)
        {
            Graph[upper].Neighbors.Add(lower);
            Graph[lower].Neighbors.Add(upper);
        }

        // A ramp x0..x1 wide from the floor at y0 up to height h at y1, closed (base, slope, its high end, two sides).
        public V3[] Ramp(double x0, double y0, double x1, double y1, double z, double h)
        {
            V3 a = P(x0, y0, z), b = P(x1, y0, z), c = P(x1, y1, z), d = P(x0, y1, z), e = P(x0, y1, z + h), f = P(x1, y1, z + h);
            return new[] { a, c, b, a, d, c,      // base, facing down
                           a, b, f, a, f, e,      // slope
                           d, e, f, d, f, c,      // high end
                           a, e, d, b, c, f };    // the two sides
        }

        public V3[] Box(double x0, double y0, double z0, double x1, double y1, double z1)
            => PlacedObjectTests.Box(Ox + x0, Oy + y0, z0, Ox + x1, Oy + y1, z1);
    }

    // entry (0..10, -10..0) floor 0 | hall (0..10, 0..10) floor 0, air over it at 6 | platform (0..10, 10..20) floor 6.
    // The opening from the platform onto the air is a 6 m ledge. The ramp (x 4..6) climbs from y 2 to the ledge at y 10.
    private sealed class Fixture
    {
        public Dungeon D = null!;
        public DungeonGeometry Geo = null!;
        public uint Entry, Hall, Air, Plat;
    }

    private static Fixture Build(Func<Dungeon, (uint, V3[])?>? placed, uint first = 0x7E7E0100, double ox = 0, double oy = 0, bool ramp = true)
    {
        var d = new Dungeon(first, ox, oy);
        var f = new Fixture { D = d };
        f.Entry = d.Cell(0, -10, 10, 0, 0);
        f.Hall = d.Cell(0, 0, 10, 10, 0);
        f.Air = d.Cell(0, 0, 10, 10, 6, floor: false);
        f.Plat = d.Cell(0, 10, 10, 20, 6);
        d.OpenY(f.Entry, f.Hall, 0, 0, 10, 0);
        d.OpenY(f.Air, f.Plat, 10, 0, 10, 6);
        d.Stack(f.Air, f.Hall);
        f.Geo = DungeonGeometry.Build(d.Graph, d.Portals, d.Floors, d.Walls);
        var objects = new List<(uint, uint, V3[])>();
        if (ramp) objects.Add((RampModel, f.Hall, d.Ramp(4, 2, 6, 10, 0, 6)));
        if (placed?.Invoke(d) is { } extra) objects.Add((extra.Item1, f.Hall, extra.Item2));
        if (objects.Count > 0) f.Geo.AddPlacedObjects(objects);
        DungeonPathfinder.CloseLedges(d.Graph, DungeonPathfinder.FindLedges(d.Graph, f.Geo), out _, f.Geo.HasFloor);   // as GetGeometry
        foreach (var n in d.Graph.Values) n.Visible = d.Graph.Keys.ToArray();   // the hunt sees everything
        return f;
    }

    private static double X(NavPoint p) => DungeonGeometry.NavToWorld(p.EW);
    private static double Y(NavPoint p) => DungeonGeometry.NavToWorld(p.NS);

    private static void Synthetic()
    {
        var f = Build(null);
        var ramp = f.Geo.PlacedObjects.First(p => p.Setup == RampModel);
        Check.True(ramp.Class == PlacedClass.Connector && ramp.OnMap, $"the ramp is a connector, walls on the map ({ramp.Class})");
        Check.False(f.D.Graph[f.Plat].Neighbors.Contains(f.Air), "the ledge at its top is closed");
        Check.Eq(DungeonPathfinder.FindPath(f.Entry, f.Plat, f.D.Graph).Count, 0, "no walk on foot from the entry to the platform");

        var stairs = DungeonPathfinder.FindStairs(f.D.Graph, f.Geo);
        Check.Eq(stairs.Count, 2, "two links: down and up");
        var down = stairs.First(s => s.Drop > 0);
        var up = stairs.First(s => s.Drop < 0);
        Check.True(down.Stairs && up.Stairs && down.Setup == RampModel, "stairs links, on the ramp's model");
        Check.True(down.From == f.Plat && down.Land == f.Hall && up.From == f.Hall && up.Land == f.Plat, $"platform to hall and back ({down.From:X8}>{down.Land:X8}, {up.From:X8}>{up.Land:X8})");
        Check.True(Math.Abs(down.X - 5) < 0.25 && down.Y > 10.2 && down.Y < 11.2 && Math.Abs(down.Z - 6) < 0.01, $"its top on the platform's floor, in the middle ({down.X:F1}, {down.Y:F1}, {down.Z:F1})");
        Check.True(Math.Abs(down.LandX - 5) < 0.25 && down.LandY > 0.8 && down.LandY < 2.0 && Math.Abs(down.LandZ) < 0.01, $"its foot on the hall's floor, in the middle ({down.LandX:F1}, {down.LandY:F1}, {down.LandZ:F1})");
        Check.True(down.Via is not { Length: > 0 }, $"one straight flight ({down.Via?.Length ?? 0} corner(s))");
        Check.True(Math.Abs(up.X - down.LandX) < 0.01 && Math.Abs(up.LandY - down.Y) < 0.01, "the up link is the same line the other way");
        Check.False(f.Geo.InsidePlaced(down.LandX, down.LandY, 0), "the foot is clear of the ramp");

        var foot = DungeonRouteMaker.WalkDistances(f.D.Graph, f.Entry, null);
        var with = DungeonRouteMaker.WalkDistances(f.D.Graph, f.Entry, null, stairs, DungeonPathfinder.ShortcutJumpCostMeters);
        Check.True(!foot.ContainsKey(f.Plat) && with.TryGetValue(f.Plat, out double yd) && yd > 15 && yd < 40, $"the platform is walked to with the stairs ({(with.TryGetValue(f.Plat, out double v) ? v : -1):F0} yd)");

        var path = DungeonPathfinder.FindPathWithJumps(f.Entry, f.Plat, f.D.Graph, stairs, null, DungeonPathfinder.ShortcutJumpCostMeters);
        Check.True(path.Count == 3 && path[1].Cell == f.Hall && path[2].Cell == f.Plat && path[2].Jump is { Stairs: true }, $"entry, hall, the stairs, platform ({path.Count} cells)");
        var pts = DungeonPathfinder.BuildJumpPathPoints(path, f.D.Graph, f.Geo, null, DungeonGeometry.WorldToNav(-5), DungeonGeometry.WorldToNav(5), 0,
                                                        DungeonGeometry.WorldToNav(15), DungeonGeometry.WorldToNav(5), 6, out int jumps);
        Check.True(jumps == 0 && pts.All(p => p.Type == NavPointType.Point), "no jump: plain points");
        int at = pts.FindIndex(p => Math.Abs(X(p) - down.LandX) < 0.01 && Math.Abs(Y(p) - down.LandY) < 0.01);
        Check.True(at >= 0 && at + 1 < pts.Count && pts[at].Doorway, "the foot is a point of the walk, reached tightly");
        Check.True(Math.Abs(X(pts[at + 1]) - down.X) < 0.01 && Math.Abs(Y(pts[at + 1]) - down.Y) < 0.01 && Math.Abs(pts[at + 1].Z * 240 - 6) < 0.01 && pts[at + 1].Doorway,
                   "the next point is the top, on the platform");
        Check.True(pts.Take(at).All(p => p.Z * 240 < 0.5), "before the foot: the hall's floor");

        var back = DungeonPathfinder.FindPathWithJumps(f.Plat, f.Entry, f.D.Graph, stairs, null, DungeonPathfinder.ShortcutJumpCostMeters);
        Check.True(back.Count == 3 && back[1].Jump is { Stairs: true, Drop: > 0 }, "and back down by them");

        // A jump off the platform beside the ramp lands in the hall, which walks back up by the ramp: a shortcut now.
        var hop = new List<DungeonJump> { new(f.Plat, f.Hall, 2, 10, 6, 0, -1, 2, 8, 0) };
        Check.Eq(DungeonPathfinder.ShortcutJumps(f.D.Graph, hop, null).Count, 0, "a jump off the platform, without the stairs: one way, no shortcut");
        Check.Eq(DungeonPathfinder.ShortcutJumps(f.D.Graph, hop, null, stairs).Count, 1, "with them: a shortcut");
        Check.Eq(DungeonPathfinder.ShortcutJumps(f.D.Graph, stairs, null, stairs).Count, 0, "the stairs links themselves are no jumps");
    }

    private static void NotStairs()
    {
        var none = Build(null, ramp: false);
        Check.Eq(DungeonPathfinder.FindStairs(none.D.Graph, none.Geo).Count, 0, "no ramp: no stairs");

        // A ramp to 4 m: its top is 2 m under the ledge.
        var low = Build(d => (RampModel, d.Ramp(4, 2, 6, 10, 0, 4)), ramp: false);
        Check.Eq(DungeonPathfinder.FindStairs(low.D.Graph, low.Geo).Count, 0, "a ramp that stops 2 m under the ledge: no stairs");

        // A 6 m block against the ledge: nothing steps onto it from the hall.
        var block = Build(d => (BlockModel, d.Box(4, 6, 0, 6, 10, 6)), ramp: false);
        Check.Eq(DungeonPathfinder.FindStairs(block.D.Graph, block.Geo).Count, 0, "a block 6 m tall: no stairs");
    }

    private static void OnStairs()
    {
        var f = Build(null);
        var stairs = DungeonPathfinder.FindStairs(f.D.Graph, f.Geo);
        Check.True(DungeonPathfinder.TryOnStairs(stairs, 5, 6, 3, out var on, out int leg, out double left) && on.Stairs && leg == 0, "halfway up: on them");
        Check.True(left > 3 && left < 7, $"about half of it left ({left:F1} m)");
        Check.False(DungeonPathfinder.TryOnStairs(stairs, 5, 1.4, 0, out _, out _, out _), "at the foot, on the hall's floor: not on them");
        Check.False(DungeonPathfinder.TryOnStairs(stairs, 5, 10.6, 6, out _, out _, out _), "at the top, on the platform: not on them");
        Check.False(DungeonPathfinder.TryOnStairs(stairs, 8.5, 6, 3, out _, out _, out _), "2.5 m to the side: not on them");
        var down = stairs.First(s => s.Drop > 0);
        Check.True(DungeonPathfinder.OtherWay(stairs, down) is { Drop: < 0 } up && up.From == down.Land, "the other way of a down link is its up link");
    }

    private const double Up = 110, East = 100;   // clear of the rig's own rooms and portals

    private static (DunRouteTests.Rig Rig, Fixture F) HuntRig(string folder)
    {
        var rig = new DunRouteTests.Rig(folder, beforeCreate: () => FakeHost.WeaponCalls = true);
        var f = Build(null, (DunRouteTests.Lb << 16) | 0x0300, DunRouteTests.Ox + East, DunRouteTests.Oy + Up);
        rig.P.DungeonMapOverride = lb => lb == DunRouteTests.Lb ? (f.D.Graph, f.Geo) : null;
        FakeHost.Names[Rat] = "Threadbound Rat";
        return (rig, f);
    }

    private static void RatAt(DunRouteTests.Rig rig, uint cell, double x, double y, double z)
    {
        FakeHost.Positions[Rat] = (cell, (float)(East + x), (float)(Up + y), (float)z);
        rig.P.DunHuntMonstersProbe = () => new List<OutdoorHunt.Candidate>
            { new(unchecked((int)Rat), "Threadbound Rat", new OutdoorHunt.Vec(DunRouteTests.Ox + East + x, DunRouteTests.Oy + Up + y, z), 10, 1, cell) };
    }

    private static List<NavPoint> Walk(DunRouteTests.Rig rig)
    {
        rig.Set("_dunHuntDecideAt", 0L);
        rig.Call("TickDunHunt");
        return rig.S.CurrentRoute.Points;
    }

    private static double Lx(NavPoint p) => X(p) - DunRouteTests.Ox - East;
    private static double Ly(NavPoint p) => Y(p) - DunRouteTests.Oy - Up;

    private static void HuntUp()
    {
        var (rig, f) = HuntRig("NavProfiles-hunt-stairs");
        FakeHost.PlayerPose = (f.Entry, (float)(East + 5), (float)(Up - 5), 0f);
        RatAt(rig, f.Plat, 5, 15, 6);
        rig.Typed("/ra dunhunt");
        var pts = Walk(rig);
        Check.True(rig.S.EnableNavigation && pts.Count >= 3, $"a walk installed ({pts.Count} points)");
        Check.True(pts.All(p => p.Type == NavPointType.Point), "no jump in it");
        int foot = pts.FindIndex(p => Math.Abs(Lx(p) - 5) < 0.3 && Ly(p) > 0.8 && Ly(p) < 2.0 && p.Z * 240 < 0.1);
        Check.True(foot >= 0, "it goes to the ramp's foot: " + string.Join(" ", pts.Select(p => $"({Lx(p):F1},{Ly(p):F1},{p.Z * 240:F1})")));
        Check.True(foot + 1 < pts.Count && Math.Abs(Lx(pts[foot + 1]) - 5) < 0.3 && Ly(pts[foot + 1]) > 10.2 && Math.Abs(pts[foot + 1].Z * 240 - 6) < 0.1, "then straight up it onto the platform");
        var last = pts[^1];
        Check.True(Math.Abs(Lx(last) - 5) < 0.5 && Math.Abs(Ly(last) - 15) < 0.5, "it ends at the rat");
        Check.True(FakeHost.Logs.Any(l => l.Contains("Dungeon hunt: to") && l.Contains("by the stairs")), "the stairs logged");
        Check.True(FakeHost.Logs.Any(l => l.Contains("stairs or ramp(s) the cells place")), "and counted once for the run");
    }

    private static void HuntFromTheRamp()
    {
        var (rig, f) = HuntRig("NavProfiles-hunt-on-stairs");
        // A third of the way up (nearer the foot), the rat on the platform: on up, not down to the foot first.
        FakeHost.PlayerPose = (f.Hall, (float)(East + 5), (float)(Up + 4.5), 1.9f);
        RatAt(rig, f.Plat, 5, 15, 6);
        rig.Typed("/ra dunhunt");
        var pts = Walk(rig);
        Check.True(pts.Count >= 2, $"a walk installed ({pts.Count} points)");
        Check.True(Ly(pts[0]) > 10.2 && Math.Abs(pts[0].Z * 240 - 6) < 0.1 && pts[0].Doorway, $"first the ramp's top ({Lx(pts[0]):F1},{Ly(pts[0]):F1},{pts[0].Z * 240:F1})");
        Check.True(pts.All(p => Ly(p) > 4), "nothing laid back down the ramp");

        // Most of the way up (nearer the top), the rat down in the entry: down the ramp, not up onto the platform first.
        rig.Typed("/ra dunhunt stop");
        FakeHost.PlayerPose = (f.Hall, (float)(East + 5), (float)(Up + 8.5), 4.9f);
        RatAt(rig, f.Entry, 5, -5, 0);
        rig.S.IsMacroRunning = false;
        rig.Typed("/ra dunhunt");
        pts = Walk(rig);
        Check.True(pts.Count >= 2, $"a walk installed ({pts.Count} points)");
        Check.True(Ly(pts[0]) < 2.0 && pts[0].Z * 240 < 0.1 && pts[0].Doorway, $"first the ramp's foot ({Lx(pts[0]):F1},{Ly(pts[0]):F1},{pts[0].Z * 240:F1})");
        Check.True(pts.All(p => p.Z * 240 < 0.5), "nothing laid up on the platform");
        var last = pts[^1];
        Check.True(Math.Abs(Lx(last) - 5) < 0.5 && Math.Abs(Ly(last) + 5) < 0.5, "it ends at the rat");
    }

    private static void HuntStuck()
    {
        var (rig, f) = HuntRig("NavProfiles-hunt-stairs-stuck");
        bool stuck = false;
        rig.P.ExploreStuckProbe = () => stuck;
        FakeHost.PlayerPose = (f.Hall, (float)(East + 5), (float)(Up + 1.2), 0f);   // at the ramp's foot
        RatAt(rig, f.Plat, 5, 15, 6);
        rig.Typed("/ra dunhunt");
        var pts = Walk(rig);
        Check.True(pts.Any(p => Math.Abs(p.Z * 240 - 6) < 0.1), "a walk up the ramp");
        // The walk's next point is on the stairs and it can't get on.
        int next = pts.FindIndex(p => p.Doorway);
        rig.S.ActiveNavIndex = Math.Max(0, next);
        stuck = true;
        int chat = FakeHost.Chat.Count;
        pts = Walk(rig);
        Check.True(FakeHost.Logs.Any(l => l.Contains("stuck for good on the stairs")), "the stairs are given up, logged");
        Check.True(FakeHost.Chat.Skip(chat).Any(l => l.Contains("couldn't get over the stairs")), "and said");
        stuck = false;
        pts = Walk(rig);
        Check.True(pts.All(p => p.Z * 240 < 0.5), "no walk up them again this run: " + string.Join(" ", pts.Select(p => $"({Lx(p):F1},{Ly(p):F1},{p.Z * 240:F1})")));
    }

    private static void Real03A0()
    {
        string acDir = DunRouteTests.AcDir;
        if (!Directory.Exists(acDir)) { Console.WriteLine("    (no dats on this PC: skipped)"); return; }
        var loader = new GeometryLoader();
        if (!loader.Initialize(acDir)) { Console.WriteLine("    (geometry loader failed: " + loader.StatusMessage + ")"); return; }
        var before = DungeonPathfinder.StaticMeshSource;
        try
        {
            const uint lb = 0x03A0, hall = 0x03A0010C, footCell = 0x03A0010B, topCell = 0x03A00133, boss = 0x03A00130;
            DungeonPathfinder.StaticMeshSource = x => loader.GetDungeonStaticMeshes(x);
            DungeonPathfinder.InvalidateCache();
            var geo = DungeonPathfinder.GetGeometry(lb, loader.CellDat, loader.DungeonLOS)!;
            var graph = DungeonPathfinder.GetGraph(lb, loader.CellDat);
            Check.Eq(DungeonPathfinder.FindPath(hall, boss, graph).Count, 0, "on foot the hall has no walk to the boss room");
            var stairs = DungeonPathfinder.FindStairs(graph, geo);
            Console.WriteLine("    " + string.Join("; ", stairs.Where(s => s.Drop > 0).Select(s => $"0x{s.Setup:X8} {s.From:X8}>{s.Land:X8} {s.Drop:F1} m, {s.Via?.Length ?? 0} corner(s)")));
            Check.Eq(stairs.Count, 2, "one staircase: two links");
            var down = stairs.First(s => s.Drop > 0);
            Check.True(down.From == topCell && down.Land == footCell && down.Setup == 0x010000D6, $"0133 down to 010B on model 0x010000D6 ({down.From:X8}>{down.Land:X8})");
            Check.True(Math.Abs(down.Drop - 6) < 0.1 && down.Via is not { Length: > 0 }, $"6 m, one straight flight ({down.Drop:F1} m)");
            Check.True(Math.Abs(down.X - down.LandX) < 0.3, "straight down its middle");
            var path = DungeonPathfinder.FindPathWithJumps(hall, boss, graph, stairs, null, DungeonPathfinder.ShortcutJumpCostMeters);
            Check.True(path.Count > 2 && path.Count(p => p.Jump is { Stairs: true }) == 1 && path.All(p => p.Jump is not { Stairs: false }), $"the hall walks to the boss room by the stairs ({path.Count} cells)");
            var foot = DungeonRouteMaker.WalkDistances(graph, hall, null);
            var with = DungeonRouteMaker.WalkDistances(graph, hall, null, stairs, DungeonPathfinder.ShortcutJumpCostMeters);
            Check.True(!foot.ContainsKey(boss) && with.TryGetValue(boss, out double yd) && yd < 80, $"about {(with.TryGetValue(boss, out double v) ? v : -1):F0} yd");
        }
        finally
        {
            DungeonPathfinder.StaticMeshSource = before;
            loader.Dispose();
            DungeonPathfinder.InvalidateCache();
        }
    }
}
