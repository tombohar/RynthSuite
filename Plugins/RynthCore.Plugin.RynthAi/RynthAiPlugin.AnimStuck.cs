using System;

namespace RynthCore.Plugin.RynthAi;

public sealed partial class RynthAiPlugin
{
    private readonly AnimStuckWatch _animStuck = new();

    /// <summary>
    /// A client animation queue still busy well after the fight ended (R-20261206-042328-4073):
    /// log it, save the flight recorder once, and log how long it lasted when it clears.
    /// </summary>
    private void TickAnimStuck()
    {
        bool busy;
        try { busy = Host.HasGetCastBusyState && Host.GetCastBusyState() != 0; } catch { return; }
        bool hasTarget = _combatManager?.IsActivelyEngaged == true;
        long now = Environment.TickCount64;
        switch (_animStuck.Sample(now, busy, hasTarget, out bool dump, out long busyMs))
        {
            case AnimStuckWatch.Step.Stuck:
                Host.Log($"[AnimStuck] the character's animation queue has read busy for {busyMs} ms with nothing to fight " +
                         $"(macro {(_dashboard?.Settings.IsMacroRunning == true ? "on" : "off")})" +
                         (dump ? " - flight recorder saved" : " - flight recorder already saved recently"));
                if (dump) FlightRecorderSignal.Dump(Host, "animation queue busy with nothing to fight");
                break;
            case AnimStuckWatch.Step.Cleared:
                Host.Log($"[AnimStuck] the animation queue reads clear after {busyMs} ms");
                break;
        }
    }
}
