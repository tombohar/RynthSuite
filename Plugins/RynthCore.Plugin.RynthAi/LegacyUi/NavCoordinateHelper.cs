using System;
using System.Collections.Generic;
using RynthCore.PluginSdk;

namespace RynthCore.Plugin.RynthAi.LegacyUi;

internal static class NavCoordinateHelper
{
    /// <summary>World Z from the player pose is divided by this to match nav-file height.</summary>
    public const double NavZScale = 240.0;

    public static bool TryGetNavCoords(RynthCoreHost host, out double northSouth, out double eastWest)
    {
        northSouth = 0;
        eastWest = 0;

        if (host.TryGetCurCoords(out northSouth, out eastWest))
            return true;

        if (host.TryGetPlayerPose(out uint fallbackCellId, out float fallbackX, out float fallbackY, out _, out _, out _, out _, out _))
            return TryConvertPoseToCoords(fallbackCellId, fallbackX, fallbackY, out northSouth, out eastWest);

        return false;
    }

    /// <summary>Current position as a waypoint would store it (NS/EW map coords + Z in nav units).</summary>
    public static bool TryGetNavPosition(RynthCoreHost host, out double northSouth, out double eastWest, out double navZ)
    {
        navZ = 0;
        if (!TryGetNavCoords(host, out northSouth, out eastWest))
            return false;
        if (host.HasGetPlayerPose && host.TryGetPlayerPose(out _, out _, out _, out float z, out _, out _, out _, out _))
            navZ = z / NavZScale;
        return true;
    }

    /// <summary>Indoors a waypoint's height difference counts this many times over (a floor 6 m apart as 24 m).</summary>
    public const double IndoorHeightWeight = 4.0;
    /// <summary>The nearest this many waypoints (by distance) are asked whether they're in sight, nearest first.</summary>
    public const int InSightTests = 24;

    /// <summary>
    /// In a dungeon: the straight walk from the character to a waypoint is in sight on the dungeon map (no wall across
    /// it, on the floor all the way, nothing placed in the way: NavRecoveryPlanner.StraightWalkInSight); null where the
    /// map can't say. Set by the plugin while it runs.
    /// </summary>
    internal static Func<NavPoint, bool?>? WaypointInSight;

    /// <summary>
    /// The route's waypoint a Circular or Linear route (and the nav editor) joins: in a dungeon the nearest plain
    /// waypoint the character can walk to in sight (<see cref="WaypointInSight"/>: nothing between, no floor above or
    /// below it in the way), else the nearest; indoors a waypoint's height difference counts
    /// <see cref="IndoorHeightWeight"/> times in "nearest". On the flat alone, Thread 0x039B's route was joined at a
    /// point 0.9 m away and 18 m below the walkway the character stood on (2026-12-12, "it's ignoring it to run into
    /// the hole"): the walk to it ran into the walkway's edge, the stuck detour along the walkway over its pits.
    /// 0 with no position.
    /// </summary>
    public static int NearestWaypoint(RynthCoreHost host, NavRouteParser? route)
    {
        if (route?.Points == null || route.Points.Count == 0) return 0;
        if (!TryGetNavCoords(host, out double ns, out double ew)) return 0;
        double weight = 0, navZ = 0;
        uint cell = 0;
        float z = 0;
        bool indoors = host.HasGetPlayerPose
                       && host.TryGetPlayerPose(out cell, out _, out _, out z, out _, out _, out _, out _)
                       && (cell & 0xFFFF) >= 0x0100;
        if (indoors)
        {
            weight = IndoorHeightWeight;
            navZ = z / NavZScale;
        }
        int best = NearestWaypoint(route, ns, ew, navZ, weight, indoors ? WaypointInSight : null, out int nearest, out bool? sight);
        if (best != nearest)
            host.Log($"Nav: joining the route at [{best}] ({Yd(route.Points[best], ns, ew):F0}yd, in sight on the dungeon map), not the nearest [{nearest}] ({Yd(route.Points[nearest], ns, ew):F0}yd, {HeightNote(route.Points[nearest], navZ)}not in sight)");
        else if (sight == false)
            host.Log($"Nav: joining the route at the nearest [{best}] ({Yd(route.Points[best], ns, ew):F0}yd): none of its nearest {InSightTests} waypoints is in sight on the dungeon map");
        return best;
    }

    private static double Yd(NavPoint p, double ns, double ew)
        => Math.Sqrt((p.NS - ns) * (p.NS - ns) + (p.EW - ew) * (p.EW - ew)) * 240.0;
    private static string HeightNote(NavPoint p, double navZ)
    {
        double dz = (p.Z - navZ) * NavZScale;
        return p.Z == 0.0 || Math.Abs(dz) < 2.0 ? string.Empty : $"{Math.Abs(dz):F0}m {(dz < 0 ? "below" : "above")}, ";
    }

    /// <summary>The plain waypoint nearest (ns, ew, navZ), its height difference counting <paramref name="heightWeight"/>
    /// times (0: on the flat).</summary>
    public static int NearestWaypoint(NavRouteParser route, double ns, double ew, double navZ, double heightWeight)
        => NearestWaypoint(route, ns, ew, navZ, heightWeight, null, out _, out _);

    /// <summary>
    /// The nearest plain waypoint <paramref name="inSight"/> says is in sight, of the <see cref="InSightTests"/> nearest
    /// (by distance, the height difference counting <paramref name="heightWeight"/> times), else the nearest
    /// (<paramref name="nearest"/>). <paramref name="sight"/>: what was found (true: one in sight; false: none of them;
    /// null: not asked, or the map can't say).
    /// </summary>
    public static int NearestWaypoint(NavRouteParser route, double ns, double ew, double navZ, double heightWeight,
                                      Func<NavPoint, bool?>? inSight, out int nearest, out bool? sight)
    {
        nearest = 0;
        sight = null;
        var order = new List<(double D, int I)>();
        for (int i = 0; i < route.Points.Count; i++)
        {
            NavPoint point = route.Points[i];
            if (!NavRouteParser.IsPlainWaypoint(point.Type)) continue;
            // A waypoint with no height recorded (Z 0, VirindiTank's) is taken at the character's.
            double dNS = point.NS - ns, dEW = point.EW - ew, dZ = point.Z == 0.0 ? 0.0 : (point.Z - navZ) * heightWeight;
            order.Add((dNS * dNS + dEW * dEW + dZ * dZ, i));
        }
        if (order.Count == 0) return 0;
        order.Sort((a, b) => a.D != b.D ? a.D.CompareTo(b.D) : a.I.CompareTo(b.I));
        nearest = order[0].I;
        if (inSight == null) return nearest;
        for (int k = 0; k < order.Count && k < InSightTests; k++)
        {
            bool? s;
            try { s = inSight(route.Points[order[k].I]); }
            catch { s = null; }
            if (s == null) return nearest;   // the map can't say (outdoors, off its floor, not loaded): by distance
            if (s == true) { sight = true; return order[k].I; }
            sight = false;
        }
        return nearest;
    }

    internal static bool TryConvertPoseToCoords(uint objCellId, float x, float y, out double northSouth, out double eastWest)
    {
        northSouth = 0;
        eastWest = 0;

        uint landblock = objCellId >> 16;
        if (landblock == 0)
            return false;

        int lbX = (int)((objCellId >> 24) & 0xFF);
        int lbY = (int)((objCellId >> 16) & 0xFF);

        // Match the classic radar/Coordinates() basis exactly:
        //   EW = ((Landcell >> 24) * 8 + X / 24 - 1019.5) / 10
        //   NS = (((Landcell >> 16) & 0xFF) * 8 + Y / 24 - 1019.5) / 10
        eastWest = (lbX * 8.0 + x / 24.0 - 1019.5) / 10.0;
        northSouth = (lbY * 8.0 + y / 24.0 - 1019.5) / 10.0;
        return !double.IsNaN(northSouth) && !double.IsNaN(eastWest) &&
               !double.IsInfinity(northSouth) && !double.IsInfinity(eastWest);
    }
}
