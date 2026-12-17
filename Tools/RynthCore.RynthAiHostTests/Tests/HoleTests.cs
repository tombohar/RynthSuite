using System;
using System.Collections.Generic;
using System.IO;
using RynthCore.Plugin.RynthAi;
using RynthCore.Plugin.RynthAi.LegacyUi;
using RynthCore.Plugin.RynthAi.Raycasting;
using RynthCore.RynthAiTests.Harness;

namespace RynthCore.RynthAiHostTests.Tests;

// The explore walked over a hole (DungeonPathfinder.Holes.cs, 2026-11-15). DreamWeave Thread 0x039B:
// a walkway at z 6 through two square rooms, each with a 5 x 5 m pit in the middle (down to the z -6
// rooms) and a 2 m rim; the walk went doorway to doorway over both pits. And a corridor at -6 that
// opens into a round room whose floor (-12) is its other cells' (a floorless cell at the opening):
// a 6 m ledge the ledge finder didn't see.
internal static class HoleTests
{
    public static void Register(Runner r)
    {
        r.Add("holes: Thread 0x039B on the real dats - the explore walks round the walkway's two pits, not over them; its 6 m ledge is seen (if the dats are here)", Real039B);
        r.Add("holes: Thread 0x039B on the real dats - a walk to somewhere (the dungeon hunt's) goes round the walkway's pits, from the walkway and from the rim it stuck on (if the dats are here)", Real039BHuntWalks);
    }

    // 2026-12-12 ("This nav is STILL trying to run over top of big holes"): the dungeon hunt's walks (DungeonRouteMaker
    // .TryBuildRoute, as dunnav-to's and dunroute's) had no hole pass, only the explore had. Stuck twice in a minute at
    // the rim, at (87.6, -29.8) in 0189 and (107.7, -29.8) in 018E: just past the pit's edge on the map (no floor there),
    // so a walk round from there had no first step clear of the edge either.
    private static void Real039BHuntWalks()
    {
        string acDir = DunRouteTests.AcDir;
        if (!Directory.Exists(acDir)) { Console.WriteLine("    (no dats on this PC: skipped)"); return; }
        var loader = new GeometryLoader();
        if (!loader.Initialize(acDir)) { Console.WriteLine("    (geometry loader failed: " + loader.StatusMessage + ")"); return; }
        try
        {
            const uint lb = 0x039B;
            DungeonPathfinder.InvalidateCache();
            var graph = DungeonPathfinder.GetGraph(lb, loader.CellDat);
            var geo = DungeonPathfinder.GetGeometry(lb, loader.CellDat, loader.DungeonLOS)!;
            Check.NotNull(geo, "geometry");
            const double ox = 3 * 192.0, oy = 0x9B * 192.0;
            var goal = graph[0x039B0160];   // the room below (z -6) the hunt was walking to, down the ramp past both pits
            var target = new DunTarget(DunTargetKind.Position, X: DungeonGeometry.NavToWorld(goal.EW) - ox, Y: DungeonGeometry.NavToWorld(goal.NS) - oy, Z: goal.Z);
            // (local x, y, the client's cell, the pits the walk passes)
            foreach (var (x, y, cell, pits) in new[] { (85.0, -30.0, 0x039B0188u, 2), (87.6, -29.8, 0x039B0189u, 2), (100.0, -30.0, 0x039B018Du, 1), (107.7, -29.8, 0x039B018Eu, 1) })
            {
                Check.True(graph.ContainsKey(cell), $"{cell:X8} is on the map");
                // null = the walk as shipped (over the floor map); false / true = over the cells (the fallback), holes off / on.
                foreach (bool? holesOn in new bool?[] { null, false, true })
                {
                    bool on = holesOn ?? true;
                    DungeonPathfinder.FloorPatrolEnabled = holesOn == null;
                    DungeonPathfinder.HoleWalksEnabled = on;
                    var w = new DunRouteWorld { Landblock = lb, PlayerCell = cell, StartCell = cell, X = ox + x, Y = oy + y, Z = 6.0, Graph = graph, Geo = geo };
                    var b = DungeonRouteMaker.TryBuildRoute(w, target, out string err);
                    Check.NotNull(b, $"a walk from ({x}, {y}) ({err})");
                    if (b == null) continue;
                    var pts = b.Route.Points;
                    int over = 0;
                    for (int i = 0; i + 1 < pts.Count; i++)
                        if (pts[i].Z * 240.0 >= 4 && pts[i + 1].Z * 240.0 >= 4 && !DungeonPathfinder.LegOnFloor(geo, pts[i], pts[i + 1])) over++;
                    Console.WriteLine($"    from ({x}, {y}) in {cell:X8}, {(holesOn == null ? "floor map" : on ? "cells, holes on" : "cells, holes off")}: {pts.Count} points, {b.Yards:F0} yd, {over} walkway leg(s) off the floor");
                    if (on) Check.Eq(over, 0, $"from ({x}, {y}): no walkway leg over a pit");
                    // The wider wall distance (2.5 m, 2026-12-14) already steers round one of the two from the far rim.
                    else Check.True(over >= 1 && over <= pits, $"from ({x}, {y}): without the hole walk-round, over a pit ({over} of {pits})");
                }
            }
        }
        finally
        {
            DungeonPathfinder.HoleWalksEnabled = true;
            DungeonPathfinder.FloorPatrolEnabled = true;
            loader.Dispose();
            DungeonPathfinder.InvalidateCache();
        }
    }

    private static void Real039B()
    {
        string acDir = DunRouteTests.AcDir;
        if (!Directory.Exists(acDir)) { Console.WriteLine("    (no dats on this PC: skipped)"); return; }
        var loader = new GeometryLoader();
        if (!loader.Initialize(acDir)) { Console.WriteLine("    (geometry loader failed: " + loader.StatusMessage + ")"); return; }
        try
        {
            const uint lb = 0x039B;
            DungeonPathfinder.InvalidateCache();
            var graph = DungeonPathfinder.GetGraph(lb, loader.CellDat);
            var geo = DungeonPathfinder.GetGeometry(lb, loader.CellDat, loader.DungeonLOS)!;
            Check.NotNull(geo, "geometry");
            var ledges = DungeonPathfinder.FindLedges(graph, geo);
            Check.True(ledges.Exists(l => (l.High & 0xFFFF) == 0x014F && (l.Low & 0xFFFF) == 0x0143),
                       $"the corridor's 6 m ledge into the round room is seen ({ledges.Count} ledge(s))");

            var exit = new PatrolPortal { Id = 0x7039B3EB, Name = "Thread Exit", Cell = 0x039B015E, X = 665.9, Y = 29689.7, Z = -6.1 };
            foreach (bool holes in new[] { false, true })
            {
                DungeonPathfinder.HolesEnabled = holes;
                var route = DungeonPathfinder.BuildExploreRoute(graph, 0x039B0177, null, geo, DungeonPatrolOptions.Default with { WallClearance = 1.0 }, new[] { exit }, (606.0, 29720.0, 6.0), null, out _);
                int over = 0;
                var pts = route.Points;
                for (int i = 0; i + 1 < pts.Count; i++)
                {
                    double x0 = DungeonGeometry.NavToWorld(pts[i].EW), y0 = DungeonGeometry.NavToWorld(pts[i].NS), z0 = pts[i].Z * 240.0;
                    double x1 = DungeonGeometry.NavToWorld(pts[i + 1].EW), y1 = DungeonGeometry.NavToWorld(pts[i + 1].NS);
                    if (z0 < 4 || pts[i + 1].Z * 240.0 < 4) continue;   // legs along the walkway (z 6), not down its ramp
                    double len = Math.Sqrt((x1 - x0) * (x1 - x0) + (y1 - y0) * (y1 - y0));
                    int n = Math.Max(1, (int)Math.Ceiling(len / 0.5));
                    for (int s = 1; s < n; s++)
                    {
                        double t = (double)s / n, x = x0 + (x1 - x0) * t, y = y0 + (y1 - y0) * t;
                        if (!geo.TryFloorHeight(x, y, 6.0, 1.0, out _)) { over++; break; }
                    }
                }
                Console.WriteLine($"    holes {(holes ? "on" : "off")}: {pts.Count} points, {over} walkway leg(s) over missing floor; {DungeonPathfinder.MainRouteNote}");
                DungeonPathfinder.MainRouteNote = null;
                if (holes) Check.Eq(over, 0, "no walkway leg over a pit");
                else Check.True(over >= 2, $"as laid, the walk went over both pits ({over})");
            }
        }
        finally
        {
            DungeonPathfinder.HolesEnabled = true;
            loader.Dispose();
            DungeonPathfinder.InvalidateCache();
        }
    }
}
