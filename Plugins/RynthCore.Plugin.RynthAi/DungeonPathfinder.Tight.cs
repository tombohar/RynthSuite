// DungeonPathfinder, tight openings half (2026-12-12).
//
// The owner, 2026-12-11: "It tries to walk through windows which it obviously cannot get through."
//
// A graph edge says two cells share a portal polygon; it never said a body fits through it. On the real dats
// (3,074 dungeons of 5 cells and more, 709,212 openings) 17,731 openings in 876 dungeons are under a body's
// size:
//   - the top 0.65 to 0.8 m of a corridor's vault where it ends at the foot of a ramp, the corridor's only piece
//     of opening into the cell over the ramp (4,421 openings are 0.6 to 0.8 m tall: Thread 0x0278's
//     012C > 0155, whose walk went from the corridor's floor to the level above "6 m up in 1 m"; Tiny Hive has 37);
//   - wall niches and see-through windows 2.9 m wide and 1.3 m tall with their sill 0.8 m up (0x0011 has 24
//     niche cells; 01CD opens into room 01C8 on one side and the air of the hall beyond, 01CB, on the other);
//   - slits 0.7 m wide beside a pillar, strips 0.3 to 1.6 m tall into the air under a vault, crawl holes 3 to
//     5 m wide and 1.1 to 1.5 m tall.
// Every walk laid on the map (patrol, explore, the hunt, the stuck detours) took them as doorways.
//
// The character is the human Setup 0x02000001: two 0.48 m spheres, the upper one centred 1.35 m up. It is
// 0.96 m wide and 1.83 m tall, and steps up 0.60 m. A TIGHT opening is one of:
//   - narrower than TightWidthMeters (a little under the body's 0.96 m: the polygons are measured, not walked);
//   - lower than TightHeightMeters (a little under its 1.83 m);
//   - a window: its sill more than SillMeters over the floor just inside it on BOTH sides (a step down from a
//     higher floor is no sill; a drop over LedgeMeters is the ledges' business). None of the 3,074 dungeons has
//     one once an opening is measured whole: their windows are too low or too narrow, or no opening at all.
// The size is the whole opening's (DungeonDoorway.ClearWidth/ClearHeight: an opening cut into several portal
// polygons is one opening), its height from the doorway's foot.
//
// GetGeometry closes every tight opening in the cached graph (both ways, as if it were a wall), before the
// ledges. One whose closing would part cells a body can stand in (DungeonGeometry.HasStandingRoom) that have
// no other way between them stays as it was (the map may have measured it wrong, and a walk that worked before
// must not be lost) and TightNote names it: 215 of the 17,731, in 37 dungeons. A side with nowhere to stand is
// closed off: a niche is a cell with a floor that no body goes into (2,163 such cells left the walkable part of
// 261 dungeons). No cell with standing room left any dungeon's walkable part. Tiny Hive's patrol lap went from
// 355 points and 2,691 m to 252 and 2,023 m: each sliver was a loop to walk round.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace RynthCore.Plugin.RynthAi;

/// <summary>An opening a body doesn't fit through. Sill: how far its lowest edge stands over the higher of the two floors inside it (0: none).</summary>
internal readonly record struct DungeonTightOpening(uint A, uint B, double Width, double Height, double Sill, double X, double Y, double Z)
{
    public bool Narrow => Width < DungeonPathfinder.TightWidthMeters;
    public bool Low => Height < DungeonPathfinder.TightHeightMeters;
    public bool Window => Sill > DungeonPathfinder.SillMeters;
}

internal static partial class DungeonPathfinder
{
    /// <summary>The body: two 0.48 m spheres, the upper centred 1.35 m up (human Setup 0x02000001).</summary>
    internal const double BodyWidthMeters = 0.96, BodyHeightMeters = 1.83;

    /// <summary>An opening narrower than this is no way through.</summary>
    internal const double TightWidthMeters = 0.9;
    /// <summary>... or lower than this.</summary>
    internal const double TightHeightMeters = 1.7;
    /// <summary>... or with its sill more than this over the floor on both sides (the step-up is 0.60 m).</summary>
    internal const double SillMeters = 0.7;

    /// <summary>Off: tight openings stay open (tests compare).</summary>
    internal static bool CloseTightOpeningsOnMap = true;

    /// <summary>What closing the tight openings did in the last dungeon (one line, for the build log), or null.</summary>
    internal static string? TightNote;
    internal static uint TightNoteLandblock;

    /// <summary>Every opening of the graph a body doesn't fit through (one entry per pair of cells).</summary>
    internal static List<DungeonTightOpening> FindTightOpenings(Dictionary<uint, DungeonNavNode> graph, DungeonGeometry geo)
    {
        var list = new List<DungeonTightOpening>();
        var seen = new HashSet<ulong>();
        foreach (var n in graph.Values)
            foreach (uint nb in n.Neighbors)
            {
                if (!graph.ContainsKey(nb) || !seen.Add(EdgeKey(n.CellId, nb))) continue;
                if (!geo.TryGetDoorway(n.CellId, nb, out var d) || d.ClearWidth <= 0 || d.ClearHeight <= 0) continue;
                bool narrow = d.ClearWidth < TightWidthMeters, low = d.ClearHeight < TightHeightMeters;
                double sill = 0;
                if (!narrow && !low)
                {
                    // A window: the floor just inside it on each side, the cell's own (OwnFloorInside, the jumps';
                    // none there: no window).
                    var (nx, ny) = d.NormalFrom(n.CellId);
                    if (OwnFloorInside(geo, n.CellId, d, -nx, -ny) is not { } fa || OwnFloorInside(geo, nb, d, nx, ny) is not { } fb) continue;
                    sill = d.Z - Math.Max(fa, fb);
                    if (sill <= SillMeters) continue;
                }
                list.Add(new DungeonTightOpening(n.CellId, nb, d.ClearWidth, d.ClearHeight, Math.Max(0, sill), d.X, d.Y, d.Z));
            }
        return list;
    }

    /// <summary>
    /// Closes each tight opening in <paramref name="graph"/> (both ways) unless that parts two cells a body can stand
    /// in (<paramref name="standable"/>; null: any cell) that have no other way between them; those are returned,
    /// still open. A side with nowhere to stand (a recess, a pillar's own cell, the air under a vault) is closed
    /// off. The graph is changed in place.
    /// </summary>
    internal static List<DungeonTightOpening> CloseTightOpenings(Dictionary<uint, DungeonNavNode> graph, IReadOnlyList<DungeonTightOpening> tight,
                                                                 out int closed, Func<uint, bool>? standable = null)
    {
        closed = 0;
        var kept = new List<DungeonTightOpening>();
        // The tightest first: where two tight openings are each other's way round, the roomier one is the one kept.
        foreach (var t in tight.OrderBy(t => Math.Min(t.Width / BodyWidthMeters, t.Height / BodyHeightMeters)))
        {
            if (!graph.TryGetValue(t.A, out var a) || !graph.TryGetValue(t.B, out var b)) continue;
            int aLinks = a.Neighbors.RemoveAll(c => c == t.B);
            int bLinks = b.Neighbors.RemoveAll(c => c == t.A);
            if (aLinks + bLinks == 0) continue;
            if (Linked(graph, t.A, t.B)) { closed++; continue; }
            if (standable != null && (!Walked(graph, t.A).Any(standable) || !Walked(graph, t.B).Any(standable))) { closed++; continue; }
            for (int i = 0; i < aLinks; i++) a.Neighbors.Add(t.B);
            for (int i = 0; i < bLinks; i++) b.Neighbors.Add(t.A);
            kept.Add(t);
        }
        return kept;
    }

    // ── Jumps and stairs through a window (2026-12-13) ──────────────────────────────
    // Dungeon 0x5745: the hunt went for a monster in the hall under a corridor (020A/020B, floor 12.1) by "a jump down,
    // 6.1 m off 5745020A onto 57450161", and hopped at the corridor wall, west then east, for minutes. Both sides of the
    // corridor are windows into the hall: niche cells 0212/0215 (and 0210/0213), 2.88 m wide and 1.30 m tall, their sill
    // 0.70-0.75 m over the corridor's floor. The graph had closed them (too low); the jumps and the stairs are found
    // from the map's openings themselves (a ledge is closed in the graph too), and took each window as a ledge. On the
    // real dats 4,224 of 23,519 jump-downs (1,720 dungeons) went out through an opening a body can't: 1,936 through a
    // window whose sill stands over SillMeters above the floor jumped from (100 dungeons; 0x0002's are 3 m up), 2,288
    // through one too low or too narrow (88). Now a jump and a stairs link take an opening a body fits through
    // (BodyFitsThrough) only.

    /// <summary>
    /// A body standing on a floor at <paramref name="floorZ"/> gets through <paramref name="d"/>: not narrower than
    /// TightWidthMeters, not lower than TightHeightMeters (unmeasured: either fits), and its foot no more than SillMeters
    /// over that floor. Always true with <see cref="CloseTightOpeningsOnMap"/> off.
    /// </summary>
    internal static bool BodyFitsThrough(DungeonDoorway d, double floorZ)
    {
        if (!CloseTightOpeningsOnMap) return true;
        if (d.ClearWidth > 0 && d.ClearWidth < TightWidthMeters) return false;
        if (d.ClearHeight > 0 && d.ClearHeight < TightHeightMeters) return false;
        return d.Z - floorZ <= SillMeters;
    }

    /// <summary>GetGeometry's step: the cached graph of <paramref name="landblockKey"/> loses its tight openings.</summary>
    private static void CloseTightOpeningsOf(uint landblockKey, Dictionary<uint, DungeonNavNode> graph, DungeonGeometry geo)
    {
        TightNoteLandblock = landblockKey;
        TightNote = null;
        if (!CloseTightOpeningsOnMap) return;
        try
        {
            var tight = FindTightOpenings(graph, geo);
            if (tight.Count == 0) return;
            var kept = CloseTightOpenings(graph, tight, out int closed, c => geo.HasStandingRoom(c, TightWidthMeters));
            var inv = CultureInfo.InvariantCulture;
            TightNote = string.Format(inv, "{0} opening(s) a body doesn't fit through ({1} under {2:0.0#} m wide, {3} under {4:0.0#} m tall, {5} window(s) with a sill over {6:0.0#} m): {7} closed, walked round",
                    tight.Count, tight.Count(t => t.Narrow), TightWidthMeters, tight.Count(t => !t.Narrow && t.Low), TightHeightMeters,
                    tight.Count(t => !t.Narrow && !t.Low), SillMeters, closed)
                + (kept.Count == 0 ? "" : string.Format(inv, "; {0} left open, the only way on: {1}", kept.Count,
                    string.Join(", ", kept.Take(6).Select(k => string.Format(inv, "{0:X8}>{1:X8} {2:F1} x {3:F1} m", k.A, k.B, k.Width, k.Height)))));
        }
        catch (Exception e)
        {
            TightNote = "opening sizes not looked at: " + e.GetType().Name;
        }
    }
}
