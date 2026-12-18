using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RynthCore.Plugin.RynthAi;
using RynthCore.Plugin.RynthAi.LegacyUi;
using RynthCore.Plugin.RynthAi.Raycasting;
using RynthCore.RynthAiTests.Harness;

namespace RynthCore.RynthAiHostTests.Tests;

// Steps nav can't walk (DungeonPathfinder.Explore.cs, 2026-11-16). DreamWeave Thread 0x0278: the explore crossed a
// two-level room straight, from the doorway at its foot (z -42) to the opening on the level above (z -36), 1 m off
// on the map; nav took the upper point as reached and ran from the lower floor into the wall under the next one.
// 2026-12-12: that opening, corridor 012C into the air over the ramp (0155), is the top 0.65 m of the corridor's vault
// and no doorway any more (DungeonPathfinder.Tight.cs); the walk as laid has no such step. The closing of stacked
// steps is still tried on the map as it was then (the old doorway match, no size test).
internal static class StackedStepTests
{
    public static void Register(Runner r)
    {
        r.Add("stacked steps: Thread 0x0278's walk from where that run started has no step 6 m up in 1 m (on the map of 11-16: its doorway closed, the walk laid again, the rooms still walked; on today's: no such doorway); the stairs of 0x00B5 and 0x0185 are left as they are (if the dats are here)", RealDats);
    }

    private static int Stacked(List<NavPoint> pts, Dictionary<uint, DungeonNavNode> graph, DungeonGeometry geo)
    {
        DungeonPathfinder.StackedStepOpenings(pts, graph, geo, out int steps);
        return steps;
    }

    private static void RealDats()
    {
        string acDir = DunRouteTests.AcDir;
        if (!Directory.Exists(acDir)) { Console.WriteLine("    (no dats on this PC: skipped)"); return; }
        var loader = new GeometryLoader();
        if (!loader.Initialize(acDir)) { Console.WriteLine("    (geometry loader failed: " + loader.StatusMessage + ")"); return; }
        var before = DungeonPathfinder.StaticMeshSource;
        bool twinsWere = DungeonGeometry.TwinsFirst, tightWas = DungeonPathfinder.CloseTightOpeningsOnMap;
        try
        {
            DungeonPathfinder.StaticMeshSource = lb => loader.GetDungeonStaticMeshes(lb);
            // The map of 11-16: 012C > 0155 a doorway at the corridor's floor.
            DungeonGeometry.TwinsFirst = false;
            DungeonPathfinder.CloseTightOpeningsOnMap = false;
            DungeonPathfinder.InvalidateCache();
            var graph = DungeonPathfinder.GetGraph(0x0278, loader.CellDat);
            var geo = DungeonPathfinder.GetGeometry(0x0278, loader.CellDat, loader.DungeonLOS)!;

            DungeonPathfinder.CloseStackedSteps = false;
            DungeonPathfinder.MainRouteNote = null;
            var old = DungeonPathfinder.BuildExploreRoute(graph, 0x02780369, null, geo, DungeonPatrolOptions.Default with { WallClearance = 1.0 }, null, null, null, out var oldPlan);
            int oldStacked = Stacked(old.Points, graph, geo);
            DungeonPathfinder.CloseStackedSteps = true;
            DungeonPathfinder.MainRouteNote = null;
            var route = DungeonPathfinder.BuildExploreRoute(graph, 0x02780369, null, geo, DungeonPatrolOptions.Default with { WallClearance = 1.0 }, null, null, null, out var plan);
            string note = DungeonPathfinder.MainRouteNote ?? "";
            Console.WriteLine($"    0x0278: as laid {old.Points.Count} points, {oldStacked} stacked, {oldPlan.Order.Count} rooms; now {route.Points.Count} points, {plan.Order.Count} rooms; {note}");
            Check.True(oldStacked >= 1, "as laid, the walk has the step 6 m up in 1 m");
            Check.Eq(Stacked(route.Points, graph, geo), 0, "now it has none");
            Check.True(note.Contains("stacked steps:"), "and says so: " + note);
            Check.True(plan.Order.Count >= oldPlan.Order.Count * 0.9, $"the rooms still walked ({plan.Order.Count} of {oldPlan.Order.Count})");
            var keys = DungeonPathfinder.StackedStepOpenings(old.Points, graph, geo, out _);
            Check.True(keys.Contains(DungeonPathfinder.OpeningKey(0x0278012C, 0x02780155)) && keys.Contains(DungeonPathfinder.OpeningKey(0x0278012C, 0x02780156)),
                       "the doorway closed is the one at its foot, both cell pairs (012C>0155, 012C>0156)");

            // Today's map: the walk as laid has no such step, and nothing is closed for one.
            DungeonGeometry.TwinsFirst = twinsWere;
            DungeonPathfinder.CloseTightOpeningsOnMap = true;
            DungeonPathfinder.InvalidateCache();
            var graphNow = DungeonPathfinder.GetGraph(0x0278, loader.CellDat);
            var geoNow = DungeonPathfinder.GetGeometry(0x0278, loader.CellDat, loader.DungeonLOS)!;
            Check.True(geoNow.TryGetDoorway(0x0278012C, 0x02780155, out var sliver) && sliver.ClearHeight < 0.8 && Math.Abs(sliver.Z - -38.9) < 0.05,
                       $"012C > 0155 is the top of the vault: {sliver?.ClearHeight:F2} m tall, its foot at {sliver?.Z:F1} (the corridor's floor is at -42)");
            Check.False(graphNow[0x0278012C].Neighbors.Contains(0x02780155) || graphNow[0x02780155].Neighbors.Contains(0x0278012C), "and no way through");
            Check.True(graphNow[0x0278012C].Neighbors.Contains(0x02780156), "the ramp's own opening, 012C > 0156, is as it was");
            DungeonPathfinder.CloseStackedSteps = false;
            DungeonPathfinder.MainRouteNote = null;
            var laid = DungeonPathfinder.BuildExploreRoute(graphNow, 0x02780369, null, geoNow, DungeonPatrolOptions.Default with { WallClearance = 1.0 }, null, null, null, out var laidPlan);
            Console.WriteLine($"    0x0278 today: as laid {laid.Points.Count} points, {Stacked(laid.Points, graphNow, geoNow)} stacked, {laidPlan.Order.Count} rooms");
            Check.Eq(Stacked(laid.Points, graphNow, geoNow), 0, "today's walk as laid has no stacked step");
            Check.True(laidPlan.Order.Count >= oldPlan.Order.Count * 0.9, $"the rooms still walked ({laidPlan.Order.Count} of {oldPlan.Order.Count})");
            DungeonPathfinder.CloseStackedSteps = true;

            foreach (uint lb in new uint[] { 0x00B5, 0x0185 })
            {
                DungeonPathfinder.InvalidateCache();
                var g = DungeonPathfinder.GetGraph(lb, loader.CellDat);
                var gg = DungeonPathfinder.GetGeometry(lb, loader.CellDat, loader.DungeonLOS)!;
                DungeonPathfinder.MainRouteNote = null;
                var r = DungeonPathfinder.BuildExploreRoute(g, g.Keys.Min(), null, gg, null, null, null, null, out _);
                string n = DungeonPathfinder.MainRouteNote ?? "";
                Check.False(n.Contains("stacked steps:"), $"0x{lb:X4}: its stairs (3 m up over 2 m) are walkable steps: " + n);
            }
        }
        finally
        {
            DungeonGeometry.TwinsFirst = twinsWere;
            DungeonPathfinder.CloseTightOpeningsOnMap = tightWas;
            DungeonPathfinder.CloseStackedSteps = true;
            DungeonPathfinder.MainRouteNote = null;
            DungeonPathfinder.StaticMeshSource = before;
            loader.Dispose();
            DungeonPathfinder.InvalidateCache();
        }
    }
}
