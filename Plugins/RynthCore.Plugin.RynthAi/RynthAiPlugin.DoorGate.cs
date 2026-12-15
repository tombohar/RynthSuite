using System;
using System.Collections.Generic;
using System.Linq;
using RynthCore.Plugin.Shared;

namespace RynthCore.Plugin.RynthAi;

/// <summary>
/// Monsters behind closed doors in a dungeon (2026-11-28, Tom: "another massive annoyance is the fact that he goes after
/// unreachable targets behind doors. We can melee strike between doors but if the monster is more than a few yards behind
/// the door we end up just running into a wall", and "we want to attack if the monster is right up against it, otherwise
/// we need to open the door and go in").
///
/// A door is an object, not a wall of the dungeon map: combat's line of sight goes through the doorway as if it were
/// open. Here, for combat (CombatManager.BehindClosedDoor): a monster whose cell the character can walk to with every
/// door open, but not with the closed ones shut, is behind a closed door; one standing within <see cref="AtDoorM"/> of a
/// closed door is at it, and melee strikes through. The rest are left to the walk that opens the door (the dungeon hunt
/// asks the door opener for it on the way, RynthAiPlugin.DunHunt.cs). The doors and the two reachable sets are kept for
/// <see cref="DoorGateRefreshMs"/>, so a scan pays a dictionary look-up per monster.
/// </summary>
public sealed partial class RynthAiPlugin
{
    /// <summary>A monster this close (metres, flat) to a closed door is at it: melee strikes it through the door.</summary>
    internal const double AtDoorM = 2.0;
    private const long DoorGateRefreshMs = 500;

    private sealed class DoorGate
    {
        /// <summary>The engine's cell it was made in (kept while the character stays there), and the map cell walked from.</summary>
        public uint Landblock, FromCell, MapFrom;
        public long At;
        /// <summary>The closed doors here: where they are (world metres, and their doorways' middles) and their openings.</summary>
        public readonly List<(uint Id, List<(double X, double Y, double Z)> Spots, HashSet<ulong> Edges)> Closed = new();
        public string ClosedKey = "";
        public HashSet<uint> ReachOpen = new(), ReachShut = new();
    }

    private DoorGate? _doorGate;

    /// <summary>For combat: is this monster behind a closed door, and not at it? (See the class summary.)</summary>
    private bool BehindClosedDoorNow(int monsterId)
    {
        try
        {
            var gate = DoorGateNow();
            if (gate == null || gate.Closed.Count == 0) return false;
            if (!Host.TryGetObjectPosition(unchecked((uint)monsterId), out uint cell, out float lx, out float ly, out float lz) || (cell >> 16) != gate.Landblock) return false;
            if (!gate.ReachOpen.Contains(cell) || gate.ReachShut.Contains(cell)) return false;
            double mx = ((cell >> 24) & 0xFF) * 192.0 + lx, my = ((cell >> 16) & 0xFF) * 192.0 + ly;
            foreach (var d in gate.Closed)
                foreach (var (x, y, z) in d.Spots)
                    if (Math.Sqrt((x - mx) * (x - mx) + (y - my) * (y - my)) <= AtDoorM && Math.Abs(z - lz) < 3.0) return false;
            return true;
        }
        catch (Exception ex)
        {
            Host.Log($"[RynthAi] Door gate failed: {ex.Message}");
            return false;
        }
    }

    /// <summary>The closed doors of the dungeon the character is in, and what it can walk to with and without them.</summary>
    private DoorGate? DoorGateNow()
    {
        if (!Host.TryGetPlayerPose(out uint pc, out float px, out float py, out float pz, out _, out _, out _, out _) || (pc & 0xFFFF) < 0x0100) return null;
        uint lb = pc >> 16;
        long ms = Environment.TickCount64;
        var gate = _doorGate;
        if (gate != null && gate.Landblock == lb && gate.FromCell == pc && ms - gate.At < DoorGateRefreshMs) return gate;
        if (_objectCache == null || !Host.HasGetObjectPosition) return null;
        var graph = DunHuntGraph(lb, out var geo);
        if (graph == null || graph.Count == 0) return null;
        if (!InDungeon(pc)) return null;

        var g = gate != null && gate.Landblock == lb ? gate : new DoorGate { Landblock = lb };
        g.At = ms;
        g.Closed.Clear();
        foreach (var wo in _objectCache.GetLandscapeObjects())
        {
            uint uid = unchecked((uint)wo.Id);
            if (!IsPuzzleGate(uid) && !IsDoorObject(wo, uid)) continue;
            if (IsDoorOpen(wo.Id)) continue;
            if (!Host.TryGetObjectPosition(uid, out uint cell, out float x, out float y, out float z) || (cell >> 16) != lb || (cell & 0xFFFF) < 0x0100) continue;
            double wx = ((cell >> 24) & 0xFF) * 192.0 + x, wy = ((cell >> 16) & 0xFF) * 192.0 + y;
            var edges = DungeonPathfinder.DoorOpenings(graph, geo, cell, wx, wy, z);
            if (edges.Count == 0) continue;
            var spots = new List<(double, double, double)> { (wx, wy, z) };
            if (geo != null)
                foreach (ulong e in edges)
                    if (geo.TryGetDoorway((uint)(e >> 32), (uint)e, out var dw)) spots.Add((dw.X, dw.Y, dw.Z));
            g.Closed.Add((uid, spots, edges));
        }
        uint from = graph.ContainsKey(pc) ? pc : DungeonPathfinder.NearestCell(graph, DungeonGeometry.WorldToNav(((pc >> 16) & 0xFF) * 192.0 + py),
                                                                             DungeonGeometry.WorldToNav(((pc >> 24) & 0xFF) * 192.0 + px), pz);
        string key = string.Join(",", g.Closed.Select(d => d.Id).OrderBy(i => i));
        if (from != g.MapFrom || key != g.ClosedKey)
        {
            g.MapFrom = from;
            g.ClosedKey = key;
            g.ReachOpen = g.Closed.Count == 0 ? new HashSet<uint>() : DungeonPathfinder.ReachableCells(graph, from, null);
            var shut = new HashSet<ulong>(g.Closed.SelectMany(d => d.Edges));
            g.ReachShut = g.Closed.Count == 0 ? new HashSet<uint>() : DungeonPathfinder.ReachableCells(DungeonPathfinder.WithoutOpenings(graph, shut, from), from, null);
        }
        g.FromCell = pc;
        _doorGate = g;
        return g;
    }
}
