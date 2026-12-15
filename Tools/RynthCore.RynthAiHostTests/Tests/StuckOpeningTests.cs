using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RynthCore.Plugin.RynthAi;
using RynthCore.Plugin.RynthAi.Raycasting;
using RynthCore.RynthAiTests.Harness;

namespace RynthCore.RynthAiHostTests.Tests;

// Stuck for good in an opening the map says is open (DungeonPathfinder.OpeningPairs, 2026-11-16). DreamWeave
// Thread 0x5456: cells 014F and 0150 have one centre at the big room's west edge, and both join 0148 through
// the one doorway at (16133, 16492). The explore, stuck in it (something in the doorway no dat has), closed
// 014F>0148, laid the walk again through 0150>0148, and was stuck in the same doorway again (three closings,
// the last an opening inside the big room). The same at 0177 (0173>0177 and 0174>0177) and 0157 (0158>0157
// and 0159>0157): each one doorway.
// 2026-12-12: the upper cell's piece of each of those doorways (0150>0148, 0174>0177, 0159>0157) is the top 0.75 m
// of the corridor's vault, 3 m over its floor, and no way through any more (DungeonPathfinder.Tight.cs): on
// today's map each doorway is one pair. The closing of a doorway whole is still tried on the map as it was.
internal static class StuckOpeningTests
{
    public static void Register(Runner r)
    {
        r.Add("stuck opening: Thread 0x5456 on the real dats - a doorway two stacked cells open into is closed whole; the walk laid again keeps out (on the map of 11-16; on today's the upper cell's piece is no way through) (if the dats are here)", Real5456);
    }

    private const uint C014F = 0x5456014F, C0150 = 0x54560150, C0148 = 0x54560148, C0147 = 0x54560147,
                       C0173 = 0x54560173, C0174 = 0x54560174, C0177 = 0x54560177;

    private static void Real5456()
    {
        string acDir = DunRouteTests.AcDir;
        if (!Directory.Exists(acDir)) { Console.WriteLine("    (no dats on this PC: skipped)"); return; }
        var loader = new GeometryLoader();
        if (!loader.Initialize(acDir)) { Console.WriteLine("    (geometry loader failed: " + loader.StatusMessage + ")"); return; }
        bool twinsWere = DungeonGeometry.TwinsFirst, tightWas = DungeonPathfinder.CloseTightOpeningsOnMap;
        try
        {
            const uint lb = 0x5456;
            // The map of 11-16: the upper cell's piece of the doorway a way through like the lower one's.
            DungeonGeometry.TwinsFirst = false;
            DungeonPathfinder.CloseTightOpeningsOnMap = false;
            DungeonPathfinder.InvalidateCache();
            var graph = DungeonPathfinder.GetGraph(lb, loader.CellDat);
            var geo = DungeonPathfinder.GetGeometry(lb, loader.CellDat, loader.DungeonLOS)!;
            Check.NotNull(geo, "geometry");
            ulong K(uint a, uint b) => DungeonPathfinder.OpeningKey(a, b);

            var west = DungeonPathfinder.OpeningPairs(graph, geo, C014F, C0148);
            Check.True(west.SetEquals(new[] { K(C014F, C0148), K(C0150, C0148) }),
                       $"the west doorway is 014F>0148 and 0150>0148 ({west.Count} pair(s))");
            var south = DungeonPathfinder.OpeningPairs(graph, geo, C0173, C0177);
            Check.True(south.SetEquals(new[] { K(C0173, C0177), K(C0174, C0177) }),
                       $"the doorway into 0177 is 0173>0177 and 0174>0177, 3 m over it ({south.Count} pair(s))");
            Check.Eq(DungeonPathfinder.OpeningPairs(graph, geo, C0148, C0147).Count, 1, "the next doorway (0148>0147, 2 m on) is one pair");
            var east = DungeonPathfinder.OpeningPairs(graph, geo, 0x54560158, 0x54560157);
            Check.True(east.SetEquals(new[] { K(0x54560158, 0x54560157), K(0x54560159, 0x54560157) }),
                       $"the doorway into 0157 is 0158>0157 and 0159>0157 (the third doorway it was stuck in: {east.Count} pair(s))");

            // A web where the character stood stuck (16148.0, 16506.4): that doorway, both pairs; the big room's middle: none.
            var web = DungeonPathfinder.DoorwayAt(graph, geo, 16148.0, 16506.6, -24.0, 1.5, out var webDoor);
            Check.True(web.SetEquals(east), $"a web at (16148, 16506.6) stands in the doorway into 0157 ({web.Count} pair(s), {webDoor?.CellA:X8}>{webDoor?.CellB:X8})");
            Check.Eq(DungeonPathfinder.DoorwayAt(graph, geo, 16150.0, 16470.0, -24.0, 1.5, out _).Count, 0, "one in the big room's middle stands in no doorway");

            // Laid again from 014F as it was (014F>0148 closed) and as it is now (the doorway's pairs closed).
            var (x, y) = (16137.0, 16492.0);
            foreach (bool whole in new[] { false, true })
            {
                var closed = whole ? west : new HashSet<ulong> { K(C014F, C0148) };
                var g = DungeonPathfinder.WithoutOpenings(graph, closed, C014F);
                var route = DungeonPathfinder.BuildExploreRoute(g, C014F, null, geo, null, null, (x, y, -24.0), null, out _);
                int behind = route.Points.Count(p => DungeonPathfinder.CellAt(graph, geo, p) is C0148 or C0147);
                Console.WriteLine($"    {(whole ? "whole doorway" : "014F>0148 only")} closed: {route.Points.Count} points, {behind} behind the doorway");
                DungeonPathfinder.MainRouteNote = null;
                if (whole) Check.Eq(behind, 0, "the doorway closed whole: the walk keeps out of the rooms behind it");
                else Check.True(behind > 0, $"as it was, the walk went back through the same doorway ({behind})");
            }

            // Today's map: each of the three doorways is one pair, and closing 014F>0148 alone keeps the walk out.
            DungeonGeometry.TwinsFirst = twinsWere;
            DungeonPathfinder.CloseTightOpeningsOnMap = true;
            DungeonPathfinder.InvalidateCache();
            var graphNow = DungeonPathfinder.GetGraph(lb, loader.CellDat);
            var geoNow = DungeonPathfinder.GetGeometry(lb, loader.CellDat, loader.DungeonLOS)!;
            Check.True(geoNow.TryGetDoorway(C0150, C0148, out var upper) && upper.ClearHeight < 0.9 && Math.Abs(upper.Z - -21.0) < 0.05,
                       $"0150>0148 is the top of the vault: {upper?.ClearHeight:F2} m tall, its foot at {upper?.Z:F1} (the floor is at -24)");
            Check.False(graphNow[C0150].Neighbors.Contains(C0148) || graphNow[C0148].Neighbors.Contains(C0150), "and no way through");
            Check.True(graphNow[C014F].Neighbors.Contains(C0148), "014F>0148, the doorway on the floor, is as it was");
            Check.Eq(DungeonPathfinder.OpeningPairs(graphNow, geoNow, C014F, C0148).Count, 1, "today the west doorway is one pair");
            Check.Eq(DungeonPathfinder.OpeningPairs(graphNow, geoNow, C0173, C0177).Count, 1, "the doorway into 0177 too");
            Check.Eq(DungeonPathfinder.OpeningPairs(graphNow, geoNow, 0x54560158, 0x54560157).Count, 1, "and the one into 0157");
            var gNow = DungeonPathfinder.WithoutOpenings(graphNow, new HashSet<ulong> { K(C014F, C0148) }, C014F);
            var routeNow = DungeonPathfinder.BuildExploreRoute(gNow, C014F, null, geoNow, null, null, (x, y, -24.0), null, out _);
            int behindNow = routeNow.Points.Count(p => DungeonPathfinder.CellAt(graphNow, geoNow, p) is C0148 or C0147);
            Console.WriteLine($"    today, 014F>0148 closed: {routeNow.Points.Count} points, {behindNow} behind the doorway");
            DungeonPathfinder.MainRouteNote = null;
            Check.Eq(behindNow, 0, "today, with 014F>0148 closed the walk keeps out of the rooms behind it");
        }
        finally
        {
            DungeonGeometry.TwinsFirst = twinsWere;
            DungeonPathfinder.CloseTightOpeningsOnMap = tightWas;
            loader.Dispose();
            DungeonPathfinder.InvalidateCache();
        }
    }
}
