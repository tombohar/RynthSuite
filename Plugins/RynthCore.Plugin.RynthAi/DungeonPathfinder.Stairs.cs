// DungeonPathfinder, stairs that are placed objects (2026-12-11).
//
// The dungeon map's floors are the cells' own polygons. A staircase or a ramp the cells place (an EnvCell's stab,
// a Connector to DungeonGeometry) is no floor: its sides are walls on the map, the opening at its top is a ledge
// (floors 6 m apart) and is closed, and what it leads to can't be walked to. DreamWeave Thread 0x03A0 (Tom: "the
// threads dungeon nav is a total mess"): the boss's platform, 6 m over the hall, is reached by stairs 0x010000D6
// placed in the hall's cell 03A0010B. In two runs the hunt had no walk up (81 cells cut off, "nothing left it can
// find"), and Tom took the character up by hand both times. World-wide 229 of 2,594 dungeons have floor cut off
// behind such stairs (8,744 floor cells; 0x00EA: 710 of its 1,128).
//
// FindStairs looks at every ledge (as FindJumps does: an opening from a cell standing on its own floor to a side
// whose floor is more than LedgeMeters lower) and asks the map for a body's walk down from it on what is placed
// (DungeonGeometry.StairFinder). Each one found is two links, down and up, between the cell at its top and the
// cell its foot stands in: DungeonJump records with Stairs set, the walk's corners in Via. They go where the
// shortcut jumps go (DungeonRouteMaker.WalkDistances, FindPathWithJumps, BuildJumpPathPoints), costing their own
// length and no jump: the walk is laid to the stairs' near end, along them, and on from their far end.
//
// The graph is left as it is (the ledge stays closed in it): the patrol's lap, the explore and the stuck detours
// don't lay walks over stairs yet. The hunt does (RynthAiPlugin.DunHunt.cs).

using System;
using System.Collections.Generic;
using System.Linq;

namespace RynthCore.Plugin.RynthAi;

internal static partial class DungeonPathfinder
{
    /// <summary>A stairs link is one a walk can be on: within this of its line (flat) ...</summary>
    internal const double OnStairsMeters = 1.5;
    /// <summary>... and this far, at least, over its foot and under its top.</summary>
    internal const double OnStairsOffEnd = 0.4;

    /// <summary>Every staircase or ramp the cells place under a ledge, as two links each (down, then up).</summary>
    internal static List<DungeonJump> FindStairs(Dictionary<uint, DungeonNavNode> graph, DungeonGeometry geo)
    {
        var list = new List<DungeonJump>();
        var finder = geo.Stairs();
        if (graph.Count == 0 || finder.Count == 0) return list;
        double lowest = LowestLook(graph);
        var have = new HashSet<ulong>();
        foreach (var d in geo.AllDoorways)
            foreach (var (from, to) in new[] { (d.CellA, d.CellB), (d.CellB, d.CellA) })
            {
                if (!graph.ContainsKey(from) || !graph.ContainsKey(to)) continue;
                var (nx, ny) = d.NormalFrom(from);   // out of from, over the edge
                if (OwnFloorInside(geo, from, d, -nx, -ny) is not { } top) continue;
                if (!BodyFitsThrough(d, top)) continue;   // stairs under a window aren't walked to through it
                if (FloorInside(geo, to, d, nx, ny, LedgeFloorFallback ? lowest : double.NaN, near: from) is not { } low) continue;
                if (top - low <= LedgeMeters) continue;
                if (!finder.TryWalk(d.X, d.Y, nx, ny, d.Width, top, low, out var walk, out uint setup)) continue;
                var a = walk[0];
                var b = walk[^1];
                if (!geo.TryFloorCell(a.X, a.Y, a.Z, 0.5, out _, out uint topCell) || !graph.ContainsKey(topCell)) topCell = from;
                if (!geo.TryFloorCell(b.X, b.Y, b.Z, 0.5, out _, out uint footCell) || !graph.ContainsKey(footCell) || footCell == topCell) continue;
                if (!have.Add(EdgeKey(topCell, footCell))) continue;   // the same stairs from the next opening along
                var via = walk.Skip(1).Take(walk.Count - 2).ToArray();
                list.Add(new DungeonJump(topCell, footCell, a.X, a.Y, a.Z, nx, ny, b.X, b.Y, b.Z) { Stairs = true, Via = via, Setup = setup });
                list.Add(new DungeonJump(footCell, topCell, b.X, b.Y, b.Z, -nx, -ny, a.X, a.Y, a.Z) { Stairs = true, Via = via.Reverse().ToArray(), Setup = setup });
            }
        return list;
    }

    /// <summary>The stairs link's line, its start first: (X, Y, Z), the corners, (LandX, LandY, LandZ).</summary>
    internal static List<(double X, double Y, double Z)> StairLine(DungeonJump s)
    {
        var line = new List<(double, double, double)> { (s.X, s.Y, s.Z) };
        if (s.Via != null) line.AddRange(s.Via);
        line.Add((s.LandX, s.LandY, s.LandZ));
        return line;
    }

    /// <summary>
    /// The stairs a body at (x, y, z) is on, of <paramref name="stairs"/>: within <see cref="OnStairsMeters"/> of a
    /// link's line at about its height there, off both its ends' floors. <paramref name="leg"/>: the line's leg it is
    /// on (0: the first); <paramref name="left"/>: how far along the line it still is to the link's end.
    /// </summary>
    internal static bool TryOnStairs(IReadOnlyList<DungeonJump> stairs, double x, double y, double z, out DungeonJump on, out int leg, out double left)
    {
        on = default; leg = 0; left = 0;
        double best = double.MaxValue;
        foreach (var s in stairs)
        {
            if (!s.Stairs) continue;
            double lo = Math.Min(s.Z, s.LandZ), hi = Math.Max(s.Z, s.LandZ);
            if (z < lo + OnStairsOffEnd || z > hi - OnStairsOffEnd) continue;
            var line = StairLine(s);
            for (int i = 0; i + 1 < line.Count; i++)
            {
                var a = line[i]; var b = line[i + 1];
                double dx = b.X - a.X, dy = b.Y - a.Y, len2 = dx * dx + dy * dy;
                double t = len2 < 1e-9 ? 0 : Math.Clamp(((x - a.X) * dx + (y - a.Y) * dy) / len2, 0, 1);
                double px = a.X + dx * t, py = a.Y + dy * t, pz = a.Z + (b.Z - a.Z) * t;
                double d = Math.Sqrt((x - px) * (x - px) + (y - py) * (y - py));
                if (d > OnStairsMeters || Math.Abs(z - pz) > 1.5 || d >= best) continue;
                best = d; on = s; leg = i;
                left = Math.Sqrt(len2) * (1 - t);
                for (int k = i + 1; k + 1 < line.Count; k++)
                    left += Math.Sqrt((line[k + 1].X - line[k].X) * (line[k + 1].X - line[k].X) + (line[k + 1].Y - line[k].Y) * (line[k + 1].Y - line[k].Y));
            }
        }
        return best < double.MaxValue;
    }

    /// <summary>The same stairs the other way (its up link for a down link), or null.</summary>
    internal static DungeonJump? OtherWay(IReadOnlyList<DungeonJump> stairs, DungeonJump s)
    {
        foreach (var o in stairs)
            if (o.Stairs && o.From == s.Land && o.Land == s.From && Math.Abs(o.X - s.LandX) < 0.01 && Math.Abs(o.Y - s.LandY) < 0.01) return o;
        return null;
    }
}
