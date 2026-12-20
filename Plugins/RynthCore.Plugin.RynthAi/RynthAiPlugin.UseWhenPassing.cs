using System;
using System.Collections.Generic;
using RynthCore.Plugin.RynthAi.LegacyUi;
using RynthCore.Plugin.Shared;

namespace RynthCore.Plugin.RynthAi;

// Use When Passing (2026-12-09), the host side. NavUseWhenPassing.cs has the rules; this file feeds
// it the game.
//
// Setting: Settings > Navigation > Use When Passing (NavUseNames, empty = off; NavUseReachYards).
//
// Where it sits: the nav step of OnTick, only when the arbiter gave nav the tick, after the door
// opener and before NavigationEngine.Tick. While it holds (a use waiting to go out, or the route
// waiting for the server's answer) nav doesn't tick, as for a door.
public sealed partial class RynthAiPlugin
{
    private readonly NavUseWhenPassing _useWhenPassing = new();
    private long _useWhenPassingScanAt;
    private int _useWhenPassingSeqAtSend;

    /// <summary>Clock (ms) for Use When Passing; tests replace it.</summary>
    internal static Func<long> UseWhenPassingClock = static () => Environment.TickCount64;

    /// <summary>A route (not a follow) is being walked: the only time anything is used in passing.</summary>
    private static bool UseWhenPassingRouteRuns(LegacyUiSettings s)
    {
        var route = s.CurrentRoute;
        return s.IsMacroRunning && s.EnableNavigation && !s.FollowMode
            && route != null && route.Points.Count > 0 && route.RouteType != NavRouteType.Follow
            && !s.NavRouteFinished();
    }

    /// <summary>Nav owns the tick: true while a use in passing holds the route.</summary>
    private bool TickUseWhenPassing(LegacyUiSettings settings)
    {
        long now = UseWhenPassingClock();
        var use = _useWhenPassing;

        if (use.UsingId != 0)
        {
            int id = use.UsingId;
            bool gone = _objectCache?[id] == null;
            bool answered = UseWhenPassingAnswered();
            switch (use.Step(now, gone, answered))
            {
                case PassingUseStep.Send:
                    if (!ActionPacer.MayStart(Host, "UseWhenPassing", HealNeed.None, out _)) return true;
                    int seq = ActionPacer.UseDoneSeqNow(Host);
                    if (!Host.UseFor(unchecked((uint)id), "UseWhenPassing", $"Use When Passing: '{use.UsingName}' on the route")) return true;
                    _useWhenPassingSeqAtSend = seq;
                    use.Sent(now);
                    return true;
                case PassingUseStep.Wait:
                    return true;
                case PassingUseStep.Done:
                    if (use.DoneWhy == NavUseWhenPassing.NotSentWhy)
                        Host.Log($"[RynthAi] Use When Passing: '{use.UsingName}' 0x{(uint)id:X8} not used ({use.DoneWhy}), going on");
                    return false;
                default:
                    return false;
            }
        }

        if (string.IsNullOrWhiteSpace(settings.NavUseNames) || !UseWhenPassingRouteRuns(settings)) return false;
        if (now < _useWhenPassingScanAt) return false;
        _useWhenPassingScanAt = now + NavUseWhenPassing.ScanEveryMs;
        if (_objectCache == null || !Host.HasGetObjectPosition || ActionPacer.IsPortaling(Host)) return false;
        if (!Host.TryGetPlayerPose(out uint cell, out float px, out float py, out float pz, out _, out _, out _, out _)) return false;

        var names = NavUseWhenPassing.ParseNames(settings.NavUseNames);
        var near = new List<PassingObject>();
        foreach (var wo in _objectCache.GetLandscapeObjects())
        {
            if (!NavUseWhenPassing.IsListed(wo.Name, names)) continue;
            if (!Host.TryGetObjectPosition(unchecked((uint)wo.Id), out uint ocell, out float ox, out float oy, out float oz)) continue;
            near.Add(new PassingObject(wo.Id, wo.Name,
                ((ocell >> 24) & 0xFF) * 192.0 + ox, ((ocell >> 16) & 0xFF) * 192.0 + oy, oz));
        }
        if (near.Count == 0) return false;

        double ax = ((cell >> 24) & 0xFF) * 192.0 + px, ay = ((cell >> 16) & 0xFF) * 192.0 + py;
        if (use.Pick(near, settings.NavUseNames, settings.NavUseReachYards, ax, ay, pz, now, out double dist) is not PassingObject pick)
            return false;

        Host.Log($"[RynthAi] Use When Passing: using '{pick.Name}' 0x{(uint)pick.Id:X8} at {dist:0.0} m");
        use.Begin(pick, now);
        _navigationEngine?.Stop();
        if (Host.HasStopCompletely) Host.StopCompletelyBy("UseWhenPassing");
        return true;   // the use goes out on a later tick, once the stop has settled
    }

    /// <summary>The server answered the use since it went out (no UseDone on this engine: never; the wait runs out).</summary>
    private bool UseWhenPassingAnswered()
    {
        try { return Host.HasUseDoneSeq && Host.GetUseDoneSeq() != _useWhenPassingSeqAtSend; }
        catch { return false; }
    }
}
