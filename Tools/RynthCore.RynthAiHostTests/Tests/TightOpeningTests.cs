using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RynthCore.Plugin.RynthAi;
using RynthCore.Plugin.RynthAi.Raycasting;
using RynthCore.RynthAiTests.Harness;
using V3 = RynthCore.Plugin.RynthAi.Raycasting.Vector3;

namespace RynthCore.RynthAiHostTests.Tests;

// Tight openings (DungeonPathfinder.Tight.cs, 2026-12-12). The owner, 2026-12-11: "It tries to walk through
// windows which it obviously cannot get through." A link between two cells never said a body fits through the
// opening: wall niches and see-through windows 1.3 m tall, slits 0.7 m wide, strips into the air under a vault
// were all walked as doorways. Now an opening under a body's size is closed in the dungeon graph, unless it is the
// only way between two cells a body can stand in. And the doorway between two cells is the polygon both have
// (it was a nearer polygon of each, leading elsewhere, for 27,000 doorways), measured whole.
//   - a slit, a crawl hole, a niche and a window with a sill are found; a door and a step down are not;
//   - one with another way round is closed; the only way between two rooms stays; a niche is closed off;
//   - the doorway is the polygon both cells have, not a nearer one of each (6245's hall and its vault);
//   - an opening cut in two on one side (Thread 0x0192's corridors) is one opening with its foot on the floor;
//   - a side cut in two towards two neighbours is as wide as the whole;
//   - the doorway into a cell stacked over another has its foot at that cell's floor;
//   - standing room: a room, a strip, a recess, a cell with no floor;
//   - 0x0011 (24 wall niches) and Thread 0x0192 (none) on the real dats.
internal static class TightOpeningTests
{
    public static void Register(Runner r)
    {
        r.Add("tight openings: a slit, a crawl hole, a wall niche and a window with a sill are found; a door and a step down are not", Found);
        r.Add("tight openings: closed where there is another way; the only way between two rooms stays open; a niche with nowhere to stand is closed off", ClosedOrKept);
        r.Add("tight openings: the doorway between two cells is the polygon both have, not a nearer one of each (6245's hall and vault)", TwinsFirst);
        r.Add("tight openings: an opening cut in two on one side only is one opening, its foot on the floor (Thread 0x0192's corridors: no window 3 m up)", CutInTwoAcross);
        r.Add("tight openings: a side cut in two towards two neighbours is as wide as the whole, not as its narrow piece", CutInTwoAlong);
        r.Add("tight openings: the doorway into a cell stacked over another has its foot at that cell's floor, not the lower one's", StackedFoot);
        r.Add("tight openings: standing room: a room has it; a strip 0.5 m wide, a recess 0.5 m deep and a cell with no floor don't", StandingRoom);
        r.Add("tight openings: 0x0011 on the real dats: its wall niches are closed off, every cell a body can stand in still reached; Thread 0x0192 has none (if the dats are here)", RealDats);
        r.Add("tight openings: 0x5745 on the real dats: no jump down out of the corridor through its windows into the hall; the hall is walked to (if the dats are here)", RealWindowJumps);
    }

    private sealed class Dungeon
    {
        public readonly Dictionary<uint, DungeonNavNode> Graph = new();
        public readonly List<(uint, V3[])> Portals = new();
        public readonly List<(uint, V3[])> Floors = new();
        public readonly List<(uint, V3[])> Walls = new();
        private uint _next = 0x7E7F0100;

        public uint Cell(double x0, double y0, double x1, double y1, double z = 0)
        {
            uint id = Air(x0, y0, x1, y1, z);
            Floors.Add((id, new[] { P(x0, y0, z), P(x1, y0, z), P(x1, y1, z), P(x0, y1, z) }));
            return id;
        }

        // A cell with no floor of its own (the air under a vault).
        public uint Air(double x0, double y0, double x1, double y1, double z = 0)
        {
            uint id = _next++;
            Graph[id] = new DungeonNavNode { CellId = id, EW = DungeonGeometry.WorldToNav((x0 + x1) / 2), NS = DungeonGeometry.WorldToNav((y0 + y1) / 2), Z = (float)z };
            return id;
        }

        public void Link(uint a, uint b)
        {
            Graph[a].Neighbors.Add(b);
            Graph[b].Neighbors.Add(a);
        }

        // One cell's portal polygon: a rectangle in the plane x = const.
        public void PolyX(uint cell, double x, double y0, double y1, double z0, double z1)
            => Portals.Add((cell, new[] { P(x, y0, z0), P(x, y1, z0), P(x, y1, z1), P(x, y0, z1) }));

        public void Poly(uint cell, params V3[] v) => Portals.Add((cell, v));

        // The same rectangle in both cells, and the link between them.
        public void OpenX(uint a, uint b, double x, double y0, double y1, double z0, double z1)
        {
            Link(a, b);
            PolyX(a, x, y0, y1, z0, z1);
            PolyX(b, x, y1, y0, z0, z1);
        }

        public DungeonGeometry Geo() => DungeonGeometry.Build(Graph, Portals, Floors, Walls);
    }

    private static V3 P(double x, double y, double z) => new((float)x, (float)y, (float)z);

    private static DungeonTightOpening? Of(List<DungeonTightOpening> tight, uint a, uint b)
    {
        foreach (var t in tight)
            if ((t.A == a && t.B == b) || (t.A == b && t.B == a)) return t;
        return null;
    }

    // A hall with six cells off its east wall.
    private static void Found()
    {
        var d = new Dungeon();
        uint hall = d.Cell(0, 0, 10, 30);
        uint door = d.Cell(10, 0, 20, 5); d.OpenX(hall, door, 10, 1, 4, 0, 3);                 // 3 m wide, 3 m tall
        uint slit = d.Cell(10, 5, 20, 10); d.OpenX(hall, slit, 10, 7, 7.6, 0, 3);              // 0.6 m wide
        uint crawl = d.Cell(10, 10, 20, 15); d.OpenX(hall, crawl, 10, 11, 14, 0, 1.2);         // 1.2 m tall
        uint window = d.Cell(10, 15, 20, 20); d.OpenX(hall, window, 10, 16, 19, 1, 3);         // 2 m tall, its sill 1 m up
        uint lower = d.Cell(10, 20, 20, 25, -1); d.OpenX(hall, lower, 10, 21, 24, 0, 3);       // a 1 m step down past it
        uint niche = d.Cell(10, 25, 11.3, 30, 0.8); d.OpenX(hall, niche, 10, 26, 28.9, 0.8, 2.1);   // 0x0011's: 2.9 x 1.3 m, 0.8 m up
        var geo = d.Geo();

        var tight = DungeonPathfinder.FindTightOpenings(d.Graph, geo);
        Check.Eq(tight.Count, 4, "four of the six");
        Check.True(Of(tight, hall, door) == null, "the door is not one");
        Check.True(Of(tight, hall, lower) == null, "a step down from the opening's foot is no sill");

        var s = Of(tight, hall, slit);
        Check.True(s is { Narrow: true }, "the slit: narrow");
        Check.Near(s!.Value.Width, 0.6, 0.01, "0.6 m wide");
        var c = Of(tight, hall, crawl);
        Check.True(c is { Narrow: false, Low: true }, "the crawl hole: low");
        Check.Near(c!.Value.Height, 1.2, 0.01, "1.2 m tall");
        var n = Of(tight, hall, niche);
        Check.True(n is { Narrow: false, Low: true }, "the niche: low");
        Check.Near(n!.Value.Height, 1.3, 0.01, "1.3 m tall");
        var w = Of(tight, hall, window);
        Check.True(w is { Narrow: false, Low: false, Window: true }, "the window: wide and tall enough, but a sill");
        Check.Near(w!.Value.Sill, 1.0, 0.01, "its sill 1 m over both floors");
    }

    private static void ClosedOrKept()
    {
        var d = new Dungeon();
        uint hall = d.Cell(0, 0, 10, 30);
        // A room reached by a slit and by a door: the slit goes.
        uint two = d.Cell(10, 0, 20, 10);
        d.OpenX(hall, two, 10, 1, 1.6, 0, 3);
        uint lobby = d.Cell(10, 10, 20, 14);
        d.OpenX(hall, lobby, 10, 11, 13, 0, 3);
        d.Link(two, lobby);   // (a plain link: no doorway measured, never tight)
        // A room reached only by a crawl hole: it stays.
        uint far = d.Cell(10, 15, 20, 20);
        d.OpenX(hall, far, 10, 16, 19, 0, 1.2);
        // A niche 0.5 m deep behind a low opening: closed off.
        uint niche = d.Cell(10, 25, 10.5, 28, 0.8);
        d.OpenX(hall, niche, 10, 25, 28, 0.8, 2.1);
        var geo = d.Geo();

        var tight = DungeonPathfinder.FindTightOpenings(d.Graph, geo);
        Check.Eq(tight.Count, 3, "the slit, the crawl hole and the niche");
        Check.Eq(DungeonPathfinder.FindPath(hall, two, d.Graph).Count, 2, "before: straight through the slit");

        var kept = DungeonPathfinder.CloseTightOpenings(d.Graph, tight, out int closed, c => geo.HasStandingRoom(c, DungeonPathfinder.TightWidthMeters));
        Check.Eq(closed, 2, "two closed");
        Check.Eq(kept.Count, 1, "one kept");
        Check.True(kept[0].A == hall && kept[0].B == far || kept[0].A == far && kept[0].B == hall, "the crawl hole, the only way into its room");
        Check.False(d.Graph[hall].Neighbors.Contains(two) || d.Graph[two].Neighbors.Contains(hall), "the slit is gone both ways");
        var round = DungeonPathfinder.FindPath(hall, two, d.Graph);
        Check.True(round.Count == 3 && round[1] == lobby, "after: by the door and the lobby");
        Check.True(d.Graph[hall].Neighbors.Count(c => c == far) == 1 && d.Graph[far].Neighbors.Count(c => c == hall) == 1, "the crawl hole as it was (one link each way)");
        Check.False(d.Graph[hall].Neighbors.Contains(niche) || d.Graph[niche].Neighbors.Contains(hall), "the niche is closed off");
        Check.Eq(DungeonPathfinder.FindPath(hall, niche, d.Graph).Count, 0, "no way into the niche");

        // With no standing test every cell counts: the niche's opening is its only way and stays too.
        var d2 = new Dungeon();
        uint h2 = d2.Cell(0, 0, 10, 10);
        uint n2 = d2.Cell(10, 2, 10.5, 5, 0.8);
        d2.OpenX(h2, n2, 10, 2, 5, 0.8, 2.1);
        var kept2 = DungeonPathfinder.CloseTightOpenings(d2.Graph, DungeonPathfinder.FindTightOpenings(d2.Graph, d2.Geo()), out int closed2);
        Check.True(closed2 == 0 && kept2.Count == 1 && d2.Graph[h2].Neighbors.Contains(n2), "no standing test: the only way stays");
    }

    // 6245: hall 0124 and side room 012A share a 5 x 4.5 m opening, and each also opens into the vault over it
    // through its own polygon, the two 0.45 m apart and nearer the line between the cells' middles.
    private static void TwinsFirst()
    {
        bool was = DungeonGeometry.TwinsFirst;
        try
        {
            DungeonGeometry Build(out uint hall, out uint side)
            {
                var d = new Dungeon();
                hall = d.Cell(0, 0, 10, 10);
                side = d.Cell(10, 0, 20, 10);
                uint vault = d.Air(5, 0, 15, 10, 4.5);
                d.OpenX(hall, side, 10, 0, 5, 0, 4.5);          // the opening both have: its middle at y 2.5
                d.Link(hall, vault); d.Link(side, vault);
                d.PolyX(hall, 9.8, 4.5, 5.5, 4.5, 5.5);         // hall > vault
                d.PolyX(vault, 9.8, 5.5, 4.5, 4.5, 5.5);
                d.PolyX(side, 10.2, 4.5, 5.5, 4.5, 5.5);        // side room > vault
                d.PolyX(vault, 10.2, 5.5, 4.5, 4.5, 5.5);
                return d.Geo();
            }

            DungeonGeometry.TwinsFirst = true;
            var geo = Build(out uint hall, out uint side);
            Check.True(geo.TryGetDoorway(hall, side, out var door), "a doorway");
            Check.Near(door.Y, 2.5, 0.01, "at the opening both cells have");
            Check.Near(door.Z, 0, 0.01, "on the floor");
            Check.Near(door.Width, 5.0, 0.01, "5 m wide");
            Check.Near(door.ClearHeight, 4.5, 0.01, "4.5 m tall");

            DungeonGeometry.TwinsFirst = false;
            geo = Build(out hall, out side);
            Check.True(geo.TryGetDoorway(hall, side, out door), "a doorway (the old match)");
            Check.Near(door.Y, 5.0, 0.01, "the old match: on the hall's opening into the vault");
            Check.Near(door.Z, 4.5, 0.01, "4.5 m over the floor");
        }
        finally { DungeonGeometry.TwinsFirst = was; }
    }

    // Thread 0x0192, corridor 0143 > 014A: 0143 has the mouth as a rectangle to 3 m and a trapezoid over it, 014A as
    // one polygon. No two polygons are the same; the upper piece was the doorway, a "window" with its sill 3 m up.
    private static void CutInTwoAcross()
    {
        var d = new Dungeon();
        uint a = d.Cell(0, 0, 10, 4), b = d.Cell(10, 0, 20, 4);
        d.Link(a, b);
        d.Poly(a, P(10, 0.3, 3), P(10, 1.7, 4.75), P(10, 2.3, 4.75), P(10, 3.7, 3));                      // the trapezoid (first: the old match took it)
        d.PolyX(a, 10, 0.3, 3.7, 0, 3);                                                                     // the rectangle
        d.Poly(b, P(10, 3.7, 3), P(10, 2.3, 4.75), P(10, 1.7, 4.75), P(10, 0.3, 3), P(10, 0.3, 0), P(10, 3.7, 0));   // the whole mouth
        var geo = d.Geo();

        Check.True(geo.TryGetDoorway(a, b, out var door), "a doorway");
        Check.Near(door.Z, 0, 0.01, "its foot on the floor");
        Check.Near(door.ClearWidth, 3.4, 0.01, "3.4 m wide");
        Check.Near(door.ClearHeight, 4.75, 0.01, "4.75 m tall: both pieces");
        Check.Eq(DungeonPathfinder.FindTightOpenings(d.Graph, geo).Count, 0, "not a window");
    }

    // A hall's east side cut in two: 0.7 m of it into a strip of a cell, the rest into a room.
    private static void CutInTwoAlong()
    {
        var d = new Dungeon();
        uint hall = d.Cell(0, 0, 10, 4);
        uint strip = d.Cell(10, 0, 20, 0.7), room = d.Cell(10, 0.7, 20, 4);
        d.OpenX(hall, strip, 10, 0, 0.7, 0, 3);
        d.OpenX(hall, room, 10, 0.7, 4, 0, 3);
        var geo = d.Geo();

        Check.True(geo.TryGetDoorway(hall, strip, out var door), "a doorway");
        Check.Near(door.Width, 0.7, 0.01, "its own piece 0.7 m wide");
        Check.Near(door.ClearWidth, 4.0, 0.01, "the opening 4 m wide");
        Check.Eq(DungeonPathfinder.FindTightOpenings(d.Graph, geo).Count, 0, "not a slit");

        // The same 0.7 m piece with a wall beside it is one.
        var d2 = new Dungeon();
        uint h2 = d2.Cell(0, 0, 10, 4), s2 = d2.Cell(10, 0, 20, 0.7), r2 = d2.Cell(10, 0.7, 20, 4);
        d2.OpenX(h2, s2, 10, 0, 0.7, 0, 3);
        d2.OpenX(h2, r2, 10, 1.5, 4, 0, 3);   // 0.8 m of wall between the two
        var tight = DungeonPathfinder.FindTightOpenings(d2.Graph, d2.Geo());
        Check.True(tight.Count == 1 && Of(tight, h2, s2) is { Narrow: true }, "apart from the next opening: a slit");
    }

    // A hall with a corridor at its floor and another stacked on that, both through one hole in its east wall.
    private static void StackedFoot()
    {
        var d = new Dungeon();
        uint hall = d.Cell(0, 0, 10, 4);
        uint lower = d.Cell(10, 0, 20, 4), upper = d.Cell(10, 0, 20, 4, 3);
        d.OpenX(hall, lower, 10, 0.5, 3.5, 0, 3);
        d.OpenX(hall, upper, 10, 0.5, 3.5, 3, 6);
        var geo = d.Geo();

        Check.True(geo.TryGetDoorway(hall, upper, out var up), "a doorway into the upper one");
        Check.Near(up.Z, 3, 0.01, "its foot at the upper floor");
        Check.Near(up.ClearHeight, 3, 0.01, "3 m tall from there");
        Check.True(geo.TryGetDoorway(hall, lower, out var low), "a doorway into the lower one");
        Check.Near(low.Z, 0, 0.01, "its foot at the hall's floor");
        Check.Eq(DungeonPathfinder.FindTightOpenings(d.Graph, geo).Count, 0, "neither is tight (the upper one is the ledges' business)");
    }

    private static void StandingRoom()
    {
        var d = new Dungeon();
        uint room = d.Cell(0, 0, 10, 10), strip = d.Cell(10, 0, 10.5, 4), recess = d.Cell(20, 0, 21, 0.5), square = d.Cell(30, 0, 31, 1), air = d.Air(40, 0, 50, 10);
        var geo = d.Geo();
        Check.True(geo.HasStandingRoom(room, 0.9), "a room");
        Check.True(geo.HasStandingRoom(square, 0.9), "a floor 1 m square");
        Check.False(geo.HasStandingRoom(strip, 0.9), "a strip 0.5 m wide");
        Check.False(geo.HasStandingRoom(recess, 0.9), "a recess 0.5 m deep");
        Check.False(geo.HasStandingRoom(air, 0.9), "no floor");
        Check.True(geo.HasStandingRoom(strip, 0.4), "the strip, for a body 0.4 m wide");
    }

    private static void RealDats()
    {
        string acDir = DunRouteTests.AcDir;
        if (!Directory.Exists(acDir)) { Console.WriteLine("    (no dats on this PC: skipped)"); return; }
        var loader = new GeometryLoader();
        if (!loader.Initialize(acDir)) { Console.WriteLine("    (geometry loader failed: " + loader.StatusMessage + ")"); return; }
        bool was = DungeonPathfinder.CloseTightOpeningsOnMap;
        try
        {
            // 0x0011: niche 01CD between room 01C8 and the hall's air 01CB, a 2.9 x 1.3 m opening 0.8 m up on each side.
            const uint lb = 0x0011, niche = 0x001101CD, roomA = 0x001101C8, hallAir = 0x001101CB;
            DungeonPathfinder.CloseTightOpeningsOnMap = false;
            DungeonPathfinder.InvalidateCache();
            var open = DungeonPathfinder.GetGraph(lb, loader.CellDat);
            var geoOpen = DungeonPathfinder.GetGeometry(lb, loader.CellDat, loader.DungeonLOS);
            Check.NotNull(geoOpen, "geometry");
            Check.True(open[niche].Neighbors.Contains(roomA) && open[niche].Neighbors.Contains(hallAir), "without the size test: the niche is a way through");
            Check.Eq(DungeonPathfinder.FindPath(roomA, hallAir, open).Count, 3, "and the walk from the room into the hall's air is laid through it");
            var standing = open.Keys.Where(c => geoOpen!.HasStandingRoom(c, DungeonPathfinder.TightWidthMeters)).ToList();
            int Reached(Dictionary<uint, DungeonNavNode> g)
            {
                var seen = new HashSet<uint> { roomA };
                var q = new Queue<uint>(); q.Enqueue(roomA);
                while (q.Count > 0)
                {
                    uint c = q.Dequeue();
                    foreach (uint nb in g[c].Neighbors)
                        if (g.TryGetValue(nb, out var o) && !DungeonPathfinder.IsDropEdge(g[c], o) && seen.Add(nb)) q.Enqueue(nb);
                }
                return standing.Count(seen.Contains);
            }
            int before = Reached(open);

            DungeonPathfinder.CloseTightOpeningsOnMap = true;
            DungeonPathfinder.InvalidateCache();
            var graph = DungeonPathfinder.GetGraph(lb, loader.CellDat);
            var geo = DungeonPathfinder.GetGeometry(lb, loader.CellDat, loader.DungeonLOS);
            Check.NotNull(geo, "geometry");
            Console.WriteLine("    " + DungeonPathfinder.TightNote);
            Check.True(DungeonPathfinder.TightNoteLandblock == lb && DungeonPathfinder.TightNote != null
                       && DungeonPathfinder.TightNote.StartsWith("66 opening(s)") && DungeonPathfinder.TightNote.Contains("66 closed") && !DungeonPathfinder.TightNote.Contains("left open"),
                       "66 openings a body doesn't fit through, all closed");
            Check.True(geo!.TryGetDoorway(niche, roomA, out var door), "the niche's doorway");
            Check.True(Math.Abs(door.ClearWidth - 2.88) < 0.05 && Math.Abs(door.ClearHeight - 1.3) < 0.05, $"2.9 x 1.3 m ({door.ClearWidth:F2} x {door.ClearHeight:F2})");
            Check.Eq(graph[niche].Neighbors.Count, 0, "the niche is closed off");
            Check.False(graph[roomA].Neighbors.Contains(niche) || graph[hallAir].Neighbors.Contains(niche), "neither side opens into it");
            Check.False(DungeonPathfinder.FindPath(roomA, hallAir, graph).Contains(niche), "no walk is laid through it");
            Check.Eq(Reached(graph), before, "every cell a body can stand in is still reached");

            // Thread 0x0192: its corridor mouths are cut in two on one side; none is a window.
            DungeonPathfinder.InvalidateCache();
            DungeonPathfinder.GetGraph(0x0192, loader.CellDat);
            var thread = DungeonPathfinder.GetGeometry(0x0192, loader.CellDat, loader.DungeonLOS);
            Check.NotNull(thread, "Thread's geometry");
            Check.True(DungeonPathfinder.TightNoteLandblock == 0x0192 && DungeonPathfinder.TightNote == null, "Thread 0x0192: no tight opening (" + DungeonPathfinder.TightNote + ")");
            Check.True(thread!.TryGetDoorway(0x01920143, 0x0192014A, out var mouth), "corridor 0143 > 014A");
            Check.Near(mouth.Z, -18.0, 0.05, "its foot on the floor (it was 3 m up)");
            Check.True(Math.Abs(mouth.ClearWidth - 3.33) < 0.05 && Math.Abs(mouth.ClearHeight - 4.75) < 0.05, $"3.3 x 4.75 m ({mouth.ClearWidth:F2} x {mouth.ClearHeight:F2})");
        }
        finally
        {
            DungeonPathfinder.CloseTightOpeningsOnMap = was;
            loader.Dispose();
            DungeonPathfinder.InvalidateCache();
        }
    }

    // 0x5745 (2026-12-13): the hunt went for a monster in the hall (0161, floor 6) "by a jump down, 6.1 m off 5745020A",
    // and hopped at the corridor's wall for minutes: 020A/020B (floor 12.1) open into window niches 0212/0215 and 0210/0213,
    // 2.88 x 1.30 m, their sill 0.70-0.75 m up, and the niches over the hall.
    private static void RealWindowJumps()
    {
        string acDir = DunRouteTests.AcDir;
        if (!Directory.Exists(acDir)) { Console.WriteLine("    (no dats on this PC: skipped)"); return; }
        var loader = new GeometryLoader();
        if (!loader.Initialize(acDir)) { Console.WriteLine("    (geometry loader failed: " + loader.StatusMessage + ")"); return; }
        bool was = DungeonPathfinder.CloseTightOpeningsOnMap;
        try
        {
            const uint lb = 0x5745, corridor = 0x5745020A, hall = 0x57450161;
            var windowSide = new HashSet<uint> { 0x5745020A, 0x5745020B, 0x57450210, 0x57450212, 0x57450213, 0x57450215 };
            DungeonPathfinder.InvalidateCache();
            var graph = DungeonPathfinder.GetGraph(lb, loader.CellDat);
            var geo = DungeonPathfinder.GetGeometry(lb, loader.CellDat, loader.DungeonLOS);
            Check.NotNull(geo, "geometry");
            Check.True(geo!.TryGetDoorway(corridor, 0x57450215, out var window), "the corridor's west window");
            Check.True(window.ClearHeight < DungeonPathfinder.TightHeightMeters, $"1.3 m tall ({window.ClearHeight:F2})");
            Check.False(DungeonPathfinder.BodyFitsThrough(window, 12.05), "a body doesn't fit through it");

            DungeonPathfinder.CloseTightOpeningsOnMap = false;
            var before = DungeonPathfinder.FindJumps(graph, geo);
            DungeonPathfinder.CloseTightOpeningsOnMap = true;
            var after = DungeonPathfinder.FindJumps(graph, geo);
            Console.WriteLine($"    jumps: {before.Count} as it was, {after.Count} now");
            Check.True(before.Any(j => j.From == corridor && j.Land == hall), "as it was: a jump off 020A onto the hall (the one it hopped at)");
            Check.Eq(after.Count(j => windowSide.Contains(j.From)), 0, "now: none out of the corridor or its window niches");
            Check.Eq(after.Count, 0, "none at all: every one of 0x5745's went out through a window");
            Check.True(DungeonRouteMaker.WalkDistances(graph, corridor, null).ContainsKey(hall), "the hall is walked to from the corridor");
        }
        finally
        {
            DungeonPathfinder.CloseTightOpeningsOnMap = was;
            loader.Dispose();
            DungeonPathfinder.InvalidateCache();
        }
    }
}
