// ============================================================================
//  RynthCore.Plugin.RynthAi - NavigationEngine.Follow.cs
//  Following a character (fellowship follow, or a follow nav): the follower walks the leader's
//  footsteps instead of heading straight at them, turns by real time (the same on retail and on
//  rynth-host, whose nav tick runs far slower than 30 Hz), stops and turns only for sharp turns,
//  and takes the portal the leader took.
//
//  The rules come from a follower built up against real misses:
//   - footsteps: the leader's spots every yard; steer for the first spot 3 yd ahead on that way, so
//     the follower goes round corners and through doorways as the leader did;
//   - a running leader's spot only updates every few yards: while it keeps changing they are still
//     running, so never stop on a stale spot (that was the stop-start every second);
//   - the leader vanishes next to a portal, or their spot jumps 30 yd or more: they took a portal.
//     Find it along the way they were going (15 yd), walk their way to the portal itself, use it
//     (every 3 s, 4 tries, 40 s); back in sight where they were = no portal after all;
//   - portals the leader ran past are passed 4 yd wide;
//   - no progress for 1.5 s: walk their exact footsteps for 10 s (aiming ahead cut a curve round a
//     rock into it); stuck again: a hop.
// ============================================================================

using System;
using System.Collections.Generic;
using RynthCore.Plugin.RynthAi.LegacyUi;
using RynthCore.PluginSdk;
using RynthCore.Plugin.Shared;

namespace RynthCore.Plugin.RynthAi;

internal sealed partial class NavigationEngine
{
    private const double FlLookYd = 3.0, FlExactLookYd = 1.0, FlJumpYd = 30.0;
    private const double FlStopExtraYd = 1.5, FlResumeExtraYd = 3.0;   // past "Stay within": stop, and go again
    private const double FlPivotDeg = 65.0, FlPivotExitDeg = 20.0;      // stop and turn past 65 deg, run again under 20
    private const double FlFarBehindYd = 15.0, FlFarPivotDeg = 120.0;   // far behind outdoors: turn while running
    private const long   FlLeaderRunMs = 1500;                          // their spot changed this recently: still running
    private const double FlReckonSec = 1.5;                             // put a running leader at most this far on
    private const double FlPortalFindYd = 15.0, FlPortalUseYd = 5.0, FlPortalPassYd = 4.0;
    private const long   FlPortalRetryMs = 3000, FlPortalGiveUpMs = 40000;
    private const int    FlPortalTries = 4;
    private const long   FlStuckMs = 1000, FlExactMs = 10000, FlLostMs = 30000, FlLogMs = 2000;
    private const double FlClearAlongYd = 15.0;      // on a dungeon map: look this far along their way for a straight walk
    private const long   FlAimEveryMs = 150, FlPlanEveryMs = 500;

    private readonly FollowTrail _flTrail = new();
    private uint _flTarget;
    private long _flLastTick;
    private bool _flClose, _flPivot;
    private bool _flMeHave; private double _flMeNs, _flMeEw, _flMeZ;
    private bool _flLeadSeen; private double _flLeadNs, _flLeadEw, _flLeadZ; private long _flLeadAt, _flLeadMovedAt;
    private double _flLeadDirNs, _flLeadDirEw, _flLeadYdPerSec;
    private uint _flPortal; private int _flPortalTriesDone; private long _flPortalAt, _flPortalUntil;
    private long _flLostSince = -1, _flExactUntil, _flLogAt;
    private double _flProgNs, _flProgEw; private long _flProgAt; private int _flStucks; private long _flStuckFirstAt;
    private readonly List<(uint Id, double Ns, double Ew, double Z)> _flPortals = new();
    private long _flPortalsAt = long.MinValue;
    private long _flAimAt, _flPlanAt; private double _flAimNs, _flAimEw; private bool _flAimHave, _flAimClear;

    private void FollowReset()
    {
        _flTrail.Clear();
        _flClose = _flPivot = _flMeHave = _flLeadSeen = false;
        _flPortal = 0; _flPortalTriesDone = 0;
        _flLostSince = -1; _flExactUntil = 0; _flStucks = 0; _flProgAt = 0;
        _flLeadMovedAt = 0; _flLeadYdPerSec = 0; _flAimHave = false;
    }

    private void FollowTarget(uint targetId)
    {
        long now = Now;
        double dt = _flLastTick == 0 ? 0.033 : Math.Clamp((now - _flLastTick) / 1000.0, 0.0, 0.5);
        _flLastTick = now;
        if (targetId != _flTarget) { FollowReset(); _flTarget = targetId; }
        if (!TryGetPos(out double ns, out double ew)) return;
        double z = FollowPlayerZ();
        NoteSlide(ns, ew);

        // our own jump (we went through a portal): the old way is no use, look for the leader here
        if (_flMeHave && FlDist(ns, ew, z, _flMeNs, _flMeEw, _flMeZ) > FlJumpYd)
        {
            _host.Log("Follow: we jumped (a portal): looking for the leader here");
            _flTrail.Clear(); _flPortal = 0; _flLeadSeen = false; _flLostSince = now; _flPivot = false;
            StopMovement();
        }
        (_flMeNs, _flMeEw, _flMeZ, _flMeHave) = (ns, ew, z, true);

        bool seen = TryFollowLeader(targetId, out double tNs, out double tEw, out double tZ);
        if (seen)
        {
            _flLostSince = -1;
            if (_flPortal != 0 && _flLeadSeen && FlDist(tNs, tEw, tZ, _flLeadNs, _flLeadEw, _flLeadZ) <= FlJumpYd)
            { _flPortal = 0; _host.Log("Follow: the leader is back in sight: no portal after all"); }
            bool had = _flLeadSeen;
            double jNs = _flLeadNs, jEw = _flLeadEw, jZ = _flLeadZ;
            if (had)
            {
                double moved = NavYd(tNs - _flLeadNs, tEw - _flLeadEw);
                if (moved > 0.3 && moved <= FlJumpYd)
                {
                    double sec = (now - _flLeadAt) / 1000.0;
                    (_flLeadDirNs, _flLeadDirEw) = ((tNs - _flLeadNs) * 240.0 / moved, (tEw - _flLeadEw) * 240.0 / moved);
                    if (sec is > 0.2 and < 2.5) _flLeadYdPerSec = Math.Clamp(moved / sec, 1.0, 15.0);
                    _flLeadMovedAt = now;
                }
            }
            if (_flTrail.AddLeader(tNs, tEw, tZ))
            {
                // they jumped: a portal next to where they jumped from (the client may still show them a moment at the far end)
                FollowReckon(now, out double rNs, out double rEw);
                uint jp = had ? FollowFindPortal(now, jNs, jEw, jZ, rNs, rEw) : 0;
                if (jp != 0)
                {
                    if (jp != _flPortal) { FollowStartPortal(now, jp); _host.Log($"Follow: the leader jumped by portal 0x{jp:X8}"); }
                    _flTrail.Clear(); _flTrail.AddLeader(jNs, jEw, jZ); FollowTrailToPortal(jp);
                }
                else _host.Log("Follow: the leader jumped: their way starts over");
                _flLeadMovedAt = 0;
            }
            if (_flPortal != 0) seen = false;   // going for their portal: their new spot is the far side
            else if (!had || NavYd(tNs - _flLeadNs, tEw - _flLeadEw) > 0.05 || tZ != _flLeadZ)
            { (_flLeadNs, _flLeadEw, _flLeadZ, _flLeadAt, _flLeadSeen) = (tNs, tEw, tZ, now, true); }
            else _flLeadSeen = true;
        }
        else if (_flLeadSeen && _flPortal == 0)
        {
            // just lost them: gone through a portal by where they were last (their spot can be a run's step short of it)?
            _flLeadSeen = false;
            FollowReckon(now, out double rNs, out double rEw);
            uint p = FollowFindPortal(now, _flLeadNs, _flLeadEw, _flLeadZ, rNs, rEw);
            if (p != 0) { FollowStartPortal(now, p); FollowTrailToPortal(p); _host.Log($"Follow: the leader left by portal 0x{p:X8}"); }
            else _host.Log($"Follow: lost sight of the leader, no portal within {FlPortalFindYd:F0} yd of their way");
        }

        bool leadRunning = seen && _flLeadMovedAt != 0 && now - _flLeadMovedAt < FlLeaderRunMs;
        bool coast = false;
        if (seen)
        {
            double flat = NavYd(tNs - ns, tEw - ew);
            if (leadRunning) { FollowReckon(now, out double rNs, out double rEw); flat = NavYd(rNs - ns, rEw - ew); }
            double stopYd = Math.Max(FollowArrival, 1.5) + FlStopExtraYd + _slideSec * _runYdPerSec;
            bool close = !leadRunning && (_flClose ? flat <= stopYd + FlResumeExtraYd : flat <= stopYd);
            if (close != _flClose) _host.Log($"Follow: {(close ? "close, waiting" : "going")} ({flat:F1} yd from the leader)");
            _flClose = close;
            _settings.NavStatusLine = $"Follow: {flat:F0}yd";
            if (close)
            {
                // keep their last spot (not an empty way), so a portal jump right after is still recognised
                _flTrail.Clear(); _flTrail.AddLeader(tNs, tEw, tZ); _flPivot = false; _flProgAt = 0;
                StopMovement();
                return;
            }
            // near their last real spot while they run on: steer at where they are now (the way has no more)
            coast = leadRunning && NavYd(tNs - ns, tEw - ew) < 4.0;
        }

        // the portal they took: walk their way to it, then use it
        if (!seen && _flPortal != 0)
        {
            if (!FollowPortalSpot(_flPortal, out double oNs, out double oEw, out double oZ) || now > _flPortalUntil || _flPortalTriesDone >= FlPortalTries)
            {
                _host.Log($"Follow: gave up on the portal (tries {_flPortalTriesDone})");
                _flPortal = 0;
            }
            else
            {
                _settings.NavStatusLine = "Follow: to the leader's portal";
                double pd = FlDist(ns, ew, z, oNs, oEw, oZ);
                if (pd <= FlPortalUseYd || _flTrail.AtEnd(ns, ew, z))
                {
                    _flPivot = false;
                    StopMovement();
                    if (now - _flPortalAt >= FlPortalRetryMs)
                    {
                        _flPortalAt = now; _flPortalTriesDone++;
                        bool sent = _host.UseFor(_flPortal, "Nav", "follow: the leader's portal");
                        _host.Log($"Follow: use the leader's portal 0x{_flPortal:X8} ({pd:F1} yd, try {_flPortalTriesDone}{(sent ? "" : ", not sent")})");
                    }
                    return;
                }
            }
        }

        _flTrail.LookYd = now < _flExactUntil ? FlExactLookYd : FlLookYd;
        bool aim = FollowPickAim(now, ns, ew, z, seen, coast, tNs, tEw, tZ, out double aNs, out double aEw);
        if (!aim)
        {
            _flPivot = false; _flProgAt = 0;
            StopMovement();
            if (!seen && _flPortal == 0)
            {
                _settings.NavStatusLine = "Follow: leader out of range";
                if (_flLostSince < 0) _flLostSince = now;
                if (now - _flLostSince > FlLostMs && now - _flLogAt >= FlLostMs) { _flLogAt = now; _host.Log("Follow: the leader has been out of sight for 30 s"); }
            }
            return;
        }
        FollowPassPortals(now, ns, ew, z, ref aNs, ref aEw);

        if (now >= _flLogAt)
        {
            _flLogAt = now + FlLogMs;
            _host.Log($"Follow: {(seen ? $"leader {NavYd(tNs - ns, tEw - ew):F1} yd{(leadRunning ? " running" : "")}" : "leader not seen")}, aim {NavYd(aNs - ns, aEw - ew):F1} yd, way {_flTrail.Count} spots{(now < _flExactUntil ? ", exact steps" : "")}");
        }

        // steer: turn by real time; stop and turn only past FlPivotDeg (far behind outdoors: turn while running)
        double want = Math.Atan2(aEw - ew, aNs - ns) * (180.0 / Math.PI);
        if (want < 0) want += 360.0;
        if (!_host.HasTurnToHeading) { StartForward(); return; }
        if (!TryGetQuaternionHeading(out float cur)) { _host.TurnToHeadingBy("Nav", (float)want); StartForward(); return; }
        double err = NormalizeAngle(want - cur);
        double pivotDeg = FlPivotDeg;
        if (seen && NavYd(tNs - ns, tEw - ew) > FlFarBehindYd && FollowOutdoors()) pivotDeg = FlFarPivotDeg;
        _flPivot = _flPivot ? Math.Abs(err) > Math.Min(FlPivotExitDeg, pivotDeg) : Math.Abs(err) > pivotDeg;
        double rate = Math.Max(90.0, _settings.NavTurnRateDegPerSec);
        double step = Math.Clamp(err, -rate * dt, rate * dt);
        if (Math.Abs(err) > 0.5)
        {
            double h = cur + step;
            if (h >= 360.0) h -= 360.0; else if (h < 0.0) h += 360.0;
            _host.TurnToHeadingBy("Nav", (float)h);
        }
        if (_flPivot) { if (_isMovingForward) StopForward(); _flProgAt = 0; return; }
        StartForward();
        FollowCheckStuck(now, ns, ew);
    }

    /// <summary>
    /// Where to steer. On a dungeon map: the farthest of their next spots (up to 15 yd along their way, and where a running
    /// leader is now when close behind them) the character can walk to straight, so it never cuts a corner into a wall; when
    /// none is, a walk round on the map to the next spot goes in front of their way. Where the map can't say (outdoors): the
    /// first spot 3 yd ahead, or where a running leader is now. Worked out every 150 ms.
    /// </summary>
    private bool FollowPickAim(long now, double ns, double ew, double z, bool seen, bool coast, double tNs, double tEw, double tZ, out double aNs, out double aEw)
    {
        (aNs, aEw) = (_flAimNs, _flAimEw);
        if (_flAimHave && now - _flAimAt < FlAimEveryMs && NavYd(aNs - ns, aEw - ew) >= 1.0) return true;
        _flAimAt = now; _flAimHave = false; _flAimClear = false;
        _flTrail.DropBehind(ns, ew, z);
        var c = _flTrail.Ahead(FlClearAlongYd);
        c.RemoveAll(q => NavYd(q.Ns - ns, q.Ew - ew) < FlExactLookYd);   // a spot it stands on is reached (on a ramp too)
        if (coast && now >= _flExactUntil) { FollowReckon(now, out double rNs, out double rEw); c.Add((rNs, rEw, tZ)); }
        else if (seen && c.Count == 0) c.Add((tNs, tEw, tZ));
        if (c.Count == 0) return false;
        bool exact = now < _flExactUntil;
        bool? far = FollowClear(c[^1]);
        int pick = -1;
        if (far == null)
        {
            // no map here: the first spot LookYd ahead, else the farthest
            pick = c.Count - 1;
            for (int i = 0; i < c.Count; i++) if (NavYd(c[i].Ns - ns, c[i].Ew - ew) >= _flTrail.LookYd) { pick = i; break; }
        }
        else if (far == true && !exact) { pick = c.Count - 1; _flAimClear = true; }
        else
        {
            // the farthest clear one (at most 6 asked); after a stuck, the nearest a yard or more away
            int stride = Math.Max(1, (c.Count - 1) / 5);
            for (int i = c.Count - 2; i >= 0 && pick < 0; i -= stride)
            {
                if (exact && i > 0 && NavYd(c[i - 1].Ns - ns, c[i - 1].Ew - ew) >= FlExactLookYd) continue;
                bool? ok = FollowClear(c[i]);
                if (ok != false) { pick = i; _flAimClear = ok == true; }
            }
            if (pick < 0 && now - _flPlanAt >= FlPlanEveryMs && _planner != null)
            {
                // nothing straight: the map's walk round to their next spot, walked like their footsteps
                _flPlanAt = now;
                var plan = _planner.TryPlan(FollowNavPoint(c[0]), out _);
                if (plan != null && plan.Points.Count > 1)   // one point is no way round: their footsteps as they are
                {
                    var walk = new List<(double Ns, double Ew, double Z)>();
                    foreach (var q in plan.Points) walk.Add((q.NS, q.EW, q.Z != 0 ? q.Z * 240.0 : c[0].Z));
                    _flTrail.InsertFront(walk);
                    _host.Log($"Follow: no straight walk to their next spot: {walk.Count} points round on the map");
                    var first = walk.Find(q => NavYd(q.Ns - ns, q.Ew - ew) >= FlExactLookYd);
                    c.Insert(0, first == default ? walk[^1] : first);
                }
            }
            if (pick < 0)
            {
                // the map knows no way: their footsteps as they are, the first LookYd ahead
                pick = c.Count - 1;
                for (int i = 0; i < c.Count; i++) if (NavYd(c[i].Ns - ns, c[i].Ew - ew) >= _flTrail.LookYd) { pick = i; break; }
            }
        }
        (aNs, aEw) = (c[pick].Ns, c[pick].Ew);
        (_flAimNs, _flAimEw, _flAimHave) = (aNs, aEw, true);
        return true;
    }

    /// <summary>The dungeon map's answer: a straight walk from here to the spot is clear (null: it can't say).</summary>
    private bool? FollowClear((double Ns, double Ew, double Z) s) => _planner?.StraightWalkInSight(FollowNavPoint(s));

    private static NavPoint FollowNavPoint((double Ns, double Ew, double Z) s) =>
        new() { Type = NavPointType.Point, NS = s.Ns, EW = s.Ew, Z = s.Z / 240.0 };

    /// <summary>No progress (half a yard) for 1.5 s while running: their exact footsteps for 10 s; again: a hop too.</summary>
    private void FollowCheckStuck(long now, double ns, double ew)
    {
        if (_flProgAt == 0 || NavYd(ns - _flProgNs, ew - _flProgEw) >= 0.5) { (_flProgNs, _flProgEw, _flProgAt) = (ns, ew, now); return; }
        if (now - _flProgAt < FlStuckMs) return;
        _flProgAt = now;
        if (now - _flStuckFirstAt > 20000) { _flStucks = 0; _flStuckFirstAt = now; }
        _flStucks++;
        _flExactUntil = now + FlExactMs;
        _host.Log($"Follow: stuck (x{_flStucks}): walking their exact footsteps{(_flStucks >= 2 ? ", with a hop" : "")}");
        if (_flStucks >= 2)
        {
            if (Jump != null && TryGetQuaternionHeading(out float h)) Jump(h, false, 300);
            else _host.JumpNonAutonomous(0.3f);
        }
    }

    private bool TryFollowLeader(uint id, out double ns, out double ew, out double z)
    {
        ns = ew = z = 0;
        if (id == 0 || !_host.HasGetObjectPosition || !_host.TryGetObjectPosition(id, out uint cell, out float x, out float y, out float oz) || cell == 0) return false;
        if (!NavCoordinateHelper.TryConvertPoseToCoords(cell, x, y, out ns, out ew)) return false;
        z = oz;
        return true;
    }

    /// <summary>Where a running leader is now: their last real spot carried on the way they were going (at most 1.5 s).</summary>
    private void FollowReckon(long now, out double ns, out double ew)
    {
        (ns, ew) = (_flLeadNs, _flLeadEw);
        if (_flLeadMovedAt == 0 || now - _flLeadMovedAt >= FlLeaderRunMs || _flLeadYdPerSec <= 0) return;
        double sec = Math.Min(FlReckonSec, (now - _flLeadAt) / 1000.0), yd = _flLeadYdPerSec * Math.Max(0, sec);
        ns += _flLeadDirNs * yd / 240.0; ew += _flLeadDirEw * yd / 240.0;
    }

    private double FollowArrival => _settings.FollowNavMin;

    private double FollowPlayerZ() =>
        _host.HasGetPlayerPose && _host.TryGetPlayerPose(out _, out _, out _, out float z, out _, out _, out _, out _) ? z : 0.0;

    private bool FollowOutdoors() =>
        _host.HasGetPlayerPose && _host.TryGetPlayerPose(out uint cell, out _, out _, out _, out _, out _, out _, out _) && (cell & 0xFFFF) < 0x100;

    private static double FlDist(double ns1, double ew1, double z1, double ns2, double ew2, double z2)
    {
        double flat = NavYd(ns1 - ns2, ew1 - ew2), dz = z1 - z2;
        return Math.Sqrt(flat * flat + dz * dz);
    }

    private void FollowStartPortal(long now, uint id)
    {
        _flPortal = id; _flPortalTriesDone = 0; _flPortalAt = 0; _flPortalUntil = now + FlPortalGiveUpMs;
        _flLeadMovedAt = 0;
    }

    private void FollowTrailToPortal(uint id)
    {
        if (FollowPortalSpot(id, out double ns, out double ew, out double z)) _flTrail.AddLeader(ns, ew, z, force: true);
    }

    private bool FollowPortalSpot(uint id, out double ns, out double ew, out double z)
    {
        ns = ew = z = 0;
        if (!_host.TryGetObjectPosition(id, out uint cell, out float x, out float y, out float oz) || cell == 0) return false;
        if (!NavCoordinateHelper.TryConvertPoseToCoords(cell, x, y, out ns, out ew)) return false;
        z = oz;
        return true;
    }

    /// <summary>The portals the client knows around (refreshed every 2 s).</summary>
    private List<(uint Id, double Ns, double Ew, double Z)> FollowPortals(long now)
    {
        if (now - _flPortalsAt < 2000) return _flPortals;
        _flPortalsAt = now;
        _flPortals.Clear();
        if (_objectCache == null || !_host.HasGetObjectPosition) return _flPortals;
        foreach (var wo in _objectCache.GetLandscapeObjects())
        {
            uint id = unchecked((uint)wo.Id);
            if (wo.ObjectClass != AcObjectClass.Portal) continue;
            if (FollowPortalSpot(id, out double ns, out double ew, out double z)) _flPortals.Add((id, ns, ew, z));
        }
        return _flPortals;
    }

    /// <summary>
    /// The portal the leader took: the nearest within 15 yd of the way from their last real spot to where they were
    /// reckoned to be (a running leader's last spot can be a step short of the portal), within 6 yd of their height.
    /// </summary>
    private uint FollowFindPortal(long now, double ns, double ew, double z, double toNs, double toEw)
    {
        uint best = 0; double bestD = FlPortalFindYd;
        foreach (var p in FollowPortals(now))
        {
            if (Math.Abs(p.Z - z) > 6.0) continue;
            double d = FollowSegYd(p.Ns, p.Ew, ns, ew, toNs, toEw);
            if (d < bestD) { bestD = d; best = p.Id; }
        }
        return best;
    }

    /// <summary>Steer 4 yd past a portal on the way to the aim that isn't the one being followed.</summary>
    private void FollowPassPortals(long now, double ns, double ew, double z, ref double aNs, ref double aEw)
    {
        double vNs = aNs - ns, vEw = aEw - ew, l2 = vNs * vNs + vEw * vEw;
        if (l2 * 240.0 * 240.0 < 1.0) return;
        foreach (var p in FollowPortals(now))
        {
            if (p.Id == _flPortal || Math.Abs(p.Z - z) > 6.0) continue;
            double t = ((p.Ns - ns) * vNs + (p.Ew - ew) * vEw) / l2;
            if (t <= 0 || t >= 1) continue;                                   // behind us, or past the aim
            if (NavYd(aNs - p.Ns, aEw - p.Ew) < FlPortalPassYd) continue;     // the aim itself is by it
            double cNs = ns + vNs * t, cEw = ew + vEw * t, d = NavYd(cNs - p.Ns, cEw - p.Ew);
            if (d >= FlPortalPassYd) continue;
            double oNs, oEw;
            if (d > 0.01) { oNs = (cNs - p.Ns) / (d / 240.0); oEw = (cEw - p.Ew) / (d / 240.0); }
            else { double l = Math.Sqrt(l2); oNs = -vEw / l; oEw = vNs / l; }   // dead on: go to its right
            aNs = p.Ns + oNs * FlPortalPassYd / 240.0; aEw = p.Ew + oEw * FlPortalPassYd / 240.0;
            return;
        }
    }

    /// <summary>Flat distance (yd) from a point to the segment a-b, all in nav coordinates.</summary>
    private static double FollowSegYd(double pNs, double pEw, double aNs, double aEw, double bNs, double bEw)
    {
        double vNs = bNs - aNs, vEw = bEw - aEw, l2 = vNs * vNs + vEw * vEw;
        double t = l2 > 1e-14 ? Math.Clamp(((pNs - aNs) * vNs + (pEw - aEw) * vEw) / l2, 0, 1) : 0;
        return NavYd(aNs + vNs * t - pNs, aEw + vEw * t - pEw);
    }
}

/// <summary>
/// The leader's footsteps: their spots a yard apart; the follower steers for the first spot <see cref="LookYd"/> ahead of it
/// on that way, so it goes round corners the way the leader did instead of cutting at them. Nav coordinates (NS/EW), z in yd.
/// </summary>
internal sealed class FollowTrail
{
    public double StepYd = 1.0, LookYd = 3.0, JumpYd = 30.0;
    /// <summary>Only this much of the way (from its start) is searched for the follower's nearest spot, so a way that
    /// loops back past a wall is never short-cut.</summary>
    public double SearchYd = 25.0;
    public int Max = 2000;
    private readonly List<(double Ns, double Ew, double Z)> _c = new();

    public int Count => _c.Count;
    public void Clear() => _c.Clear();

    public bool Last(out double ns, out double ew, out double z)
    {
        (ns, ew, z) = _c.Count > 0 ? _c[^1] : (0, 0, 0);
        return _c.Count > 0;
    }

    /// <summary>Keeps the leader's spot. True if it was a jump (the way starts over).</summary>
    public bool AddLeader(double ns, double ew, double z, bool force = false)
    {
        if (_c.Count > 0 && !force)
        {
            double d = Dist(_c[^1], (ns, ew, z));
            if (d > JumpYd) { _c.Clear(); _c.Add((ns, ew, z)); return true; }
            if (d < StepYd) return false;
        }
        _c.Add((ns, ew, z));
        if (_c.Count > Max) _c.RemoveAt(0);
        return false;
    }

    /// <summary>Where to steer from here: the first spot LookYd ahead along the way; spots behind are dropped. False when
    /// the way is used up.</summary>
    public bool Aim(double ns, double ew, double z, out double aNs, out double aEw)
    {
        aNs = aEw = 0;
        if (_c.Count == 0) return false;
        var me = (ns, ew, z);
        int near = 0; double nd = double.MaxValue, along = 0;
        for (int i = 0; i < _c.Count; i++)
        {
            if (i > 0) along += Dist(_c[i], _c[i - 1]);
            if (along > SearchYd) break;
            double d = Dist(me, _c[i]);
            if (d < nd) { nd = d; near = i; }
        }
        // already past the nearest spot (nearer the next one than that spot is): drop it too, or with spots far apart
        // the follower aims back at it, then ahead, back and forth
        if (near + 1 < _c.Count && Flat(me, _c[near + 1]) < Flat(_c[near], _c[near + 1])) near++;
        if (near > 0) _c.RemoveRange(0, near);
        foreach (var c in _c)
            if (Flat(me, c) >= LookYd) { (aNs, aEw) = (c.Ns, c.Ew); return true; }
        return false;
    }

    /// <summary>Drops the spots the follower is past (as <see cref="Aim"/> does).</summary>
    public void DropBehind(double ns, double ew, double z)
    {
        if (_c.Count == 0) return;
        var me = (ns, ew, z);
        int near = 0; double nd = double.MaxValue, along = 0;
        for (int i = 0; i < _c.Count; i++)
        {
            if (i > 0) along += Dist(_c[i], _c[i - 1]);
            if (along > SearchYd) break;
            double d = Dist(me, _c[i]);
            if (d < nd) { nd = d; near = i; }
        }
        if (near + 1 < _c.Count && Flat(me, _c[near + 1]) < Flat(_c[near], _c[near + 1])) near++;
        if (near > 0) _c.RemoveRange(0, near);
    }

    /// <summary>The spots ahead, in order, up to <paramref name="alongYd"/> along the way from the first.</summary>
    public List<(double Ns, double Ew, double Z)> Ahead(double alongYd)
    {
        var r = new List<(double Ns, double Ew, double Z)>();
        double along = 0;
        for (int i = 0; i < _c.Count; i++)
        {
            if (i > 0) along += Dist(_c[i], _c[i - 1]);
            if (along > alongYd) break;
            r.Add(_c[i]);
        }
        return r;
    }

    /// <summary>Puts a walk (the map's way round) in front of the way.</summary>
    public void InsertFront(List<(double Ns, double Ew, double Z)> walk) => _c.InsertRange(0, walk);

    /// <summary>At (or within a yard and a half of) the way's last spot, or no way at all.</summary>
    public bool AtEnd(double ns, double ew, double z) => _c.Count == 0 || Dist((ns, ew, z), _c[^1]) <= Math.Max(StepYd, 1.5);

    private static double Flat((double Ns, double Ew, double Z) a, (double Ns, double Ew, double Z) b)
    {
        double dNs = (a.Ns - b.Ns) * 240.0, dEw = (a.Ew - b.Ew) * 240.0;
        return Math.Sqrt(dNs * dNs + dEw * dEw);
    }

    private static double Dist((double Ns, double Ew, double Z) a, (double Ns, double Ew, double Z) b)
    {
        double f = Flat(a, b), dz = a.Z - b.Z;
        return Math.Sqrt(f * f + dz * dz);
    }
}
