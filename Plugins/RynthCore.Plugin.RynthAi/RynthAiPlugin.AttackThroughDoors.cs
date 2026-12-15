using System;
using System.Collections.Generic;
using RynthCore.Plugin.RynthAi.LegacyUi;
using RynthCore.Plugin.Shared;

namespace RynthCore.Plugin.RynthAi;

/// <summary>
/// Attack Through Doors (2026-12-11, Tom: "a setting 'attack through doors' should be mandatory. If it's on and the
/// character hasn't moved or attacked in 3 seconds (running into the door) it opens it and continues").
///
/// The character is trying to get somewhere: a fight has the tick (the arbiter gave it to combat, which has a
/// target), or a walk holds forward. It has stood within <see cref="StuckAtDoorMovedM"/> of one spot for
/// <see cref="StuckAtDoorMs"/> and nothing it swung, shot or cast in that time hit or missed. When a closed door stands
/// in the way (a fight: within <see cref="StuckAtDoorReachM"/> on the target's side; a walk: on the path ahead, as
/// Only Doors On My Path finds it), the door opener is asked for it (RequestDoorOpen: Open Doors on or not, keys and
/// lockpicks by Auto-Unlock Doors as for any door).
///
/// In a fight combat holds while the opener is at it (CombatManager.DoorHold: no attack is sent and the server's own
/// is let go, or it keeps walking the character into the door under the use), and the opener runs on the fight's tick
/// (it ran only on navigation's). When the door is open, refused or cooling down, the fight goes on.
///
/// Where it adds something: outdoors and in buildings (a monster inside a house), and in a dungeon when the door gate
/// (RynthAiPlugin.DoorGate.cs) doesn't have the door (no map, a door on no opening of the map) or the monster stood at
/// the door and stepped back; a walk with Open Doors off and no stuck recovery to ask for the door. A door isn't asked
/// for twice within <see cref="FightDoorAgainMs"/>, nor one the server said is locked (the opener's own memory), nor
/// one opened a moment ago (a use of an open door closes it).
/// </summary>
public sealed partial class RynthAiPlugin
{
    /// <summary>This long without moving and without a swing that hit or missed (ms).</summary>
    internal const long StuckAtDoorMs = 3000;
    /// <summary>"Not moved": within this of where the wait began (m).</summary>
    internal const double StuckAtDoorMovedM = 0.75;
    /// <summary>"Running into the door": a closed door this close (m, flat), about on the character's level.</summary>
    internal const double StuckAtDoorReachM = 3.5;
    internal const double StuckAtDoorLevelM = 3.0;
    /// <summary>A walk: a closed door this far along the path ahead (the path search's own units).</summary>
    internal const float StuckAtDoorPathRange = 3.5f;
    /// <summary>A gap this long between watched ticks starts the wait over (ms).</summary>
    internal const long StuckAtDoorGapMs = 1000;
    /// <summary>Combat is held at most this long for one door (the opener's own limits are shorter).</summary>
    internal const long FightDoorHoldMaxMs = 12_000;
    /// <summary>The same door isn't asked for again within this.</summary>
    internal const long FightDoorAgainMs = 10_000;

    private double _atDoorX, _atDoorY, _atDoorZ;
    private long _atDoorStillSince;                 // 0: not watching
    private long _atDoorTickAt;                     // the last tick it was watched on
    private bool _fightDoorHold;
    private long _fightDoorHoldAt;
    private int _fightDoorId;                       // the door the opener is at for this (0: none)
    private readonly Dictionary<int, long> _fightDoorAsked = new();

    /// <summary>
    /// For combat (CombatManager.DoorHold): the door opener has the fight's turn. It ends by itself after
    /// <see cref="FightDoorHoldMaxMs"/>, whatever becomes of the tick step that clears it.
    /// </summary>
    internal bool FightDoorHolds => _fightDoorHold && DoorClock() - _fightDoorHoldAt <= FightDoorHoldMaxMs;

    /// <summary>
    /// Each tick after the arbiter's decision. <paramref name="fighting"/>: combat has the tick and a target.
    /// <paramref name="walking"/>: navigation has the tick and holds forward. <paramref name="msSinceSwing"/>: since
    /// the last swing, shot or cast that hit or missed.
    /// </summary>
    private void TickAttackThroughDoors(LegacyUiSettings s, bool fighting, bool walking, int targetId, double msSinceSwing)
    {
        long now = DoorClock();
        if (_fightDoorHold)
        {
            bool done = (_doorState == DoorState.None && _doorRequestedId == 0) || _doorState == DoorState.Cooldown;
            bool late = now - _fightDoorHoldAt >= FightDoorHoldMaxMs;
            if (done || late || !s.IsMacroRunning)
            {
                _fightDoorHold = false;
                _atDoorStillSince = 0;
                bool open = IsDoorOpen(_fightDoorId);
                Host.Log($"[RynthAi] Attack Through Doors: door 0x{(uint)_fightDoorId:X8} {(open ? "is open" : late ? "took too long" : "didn't open")} after {now - _fightDoorHoldAt} ms: the fight goes on");
            }
            return;
        }

        if (!s.AttackThroughDoors || !s.IsMacroRunning || !(fighting || walking) || ActionPacer.IsPortaling(Host)
            || !Host.TryGetPlayerPose(out uint pc, out float px, out float py, out float pz, out _, out _, out _, out _))
        {
            _atDoorStillSince = 0;
            return;
        }
        double x = ((pc >> 24) & 0xFF) * 192.0 + px, y = ((pc >> 16) & 0xFF) * 192.0 + py;
        // Ticks it wasn't watched on (buffing, a vendor, a scroll being read hold the tick): standing still then isn't
        // being stuck, the wait starts over.
        bool gap = now - _atDoorTickAt > StuckAtDoorGapMs;
        _atDoorTickAt = now;
        if (_atDoorStillSince == 0 || gap || Math.Abs(pz - _atDoorZ) > StuckAtDoorMovedM
            || Math.Sqrt((x - _atDoorX) * (x - _atDoorX) + (y - _atDoorY) * (y - _atDoorY)) > StuckAtDoorMovedM)
        {
            (_atDoorX, _atDoorY, _atDoorZ) = (x, y, pz);
            _atDoorStillSince = now;
            return;
        }
        if (now - _atDoorStillSince < StuckAtDoorMs || msSinceSwing < StuckAtDoorMs) return;
        if (_doorState != DoorState.None || _doorRequestedId != 0) return;   // the opener is at a door already

        int door = fighting ? ClosedDoorInTheWay(x, y, pz, targetId, now) : ClosedDoorOnTheWalk(now);
        if (door == 0) return;
        _fightDoorAsked[door] = now;
        _fightDoorId = door;
        RequestDoorOpen(door, "Attack Through Doors");
        string stuck = $"{(now - _atDoorStillSince) / 1000.0:0.0} s on one spot with no swing landing";
        if (fighting)
        {
            _fightDoorHold = true;
            _fightDoorHoldAt = now;
            Host.Log($"[RynthAi] Attack Through Doors: {stuck}, target 0x{(uint)targetId:X8}, closed door 0x{(uint)door:X8} in the way: opening it");
        }
        else
            Host.Log($"[RynthAi] Attack Through Doors: {stuck} on a walk, closed door 0x{(uint)door:X8} ahead: opening it");
        ChatLine("[RynthAi] Attack Through Doors: stuck at a closed door → opening it.");
    }

    /// <summary>
    /// The door asked for above on a tick navigation doesn't own: the opener runs until it is done with it (a cooldown
    /// included, or the next request would wait for a navigation tick to clear it), and no longer (it starts on no
    /// door of its own here).
    /// </summary>
    private void TickFightDoor()
    {
        if (_fightDoorId == 0) return;
        if (!_fightDoorHold && _doorState == DoorState.None && _doorRequestedId == 0) { _fightDoorId = 0; return; }
        TickDoorInteraction();
    }

    /// <summary>A walk: the closed door on the path ahead that wasn't asked for a moment ago; 0: none.</summary>
    private int ClosedDoorOnTheWalk(long now)
    {
        int door = FindClosedDoorOnPath(StuckAtDoorPathRange, now);
        return door != 0 && _fightDoorAsked.TryGetValue(door, out long askedAt) && now - askedAt < FightDoorAgainMs ? 0 : door;
    }

    /// <summary>
    /// A fight: the nearest closed door within <see cref="StuckAtDoorReachM"/> of (x, y, z) (world metres), on the
    /// target's side when the target's place is known; 0: none.
    /// </summary>
    private int ClosedDoorInTheWay(double x, double y, double z, int targetId, long now)
    {
        if (_objectCache == null || !Host.HasGetObjectPosition) return 0;
        bool haveTarget = false;
        double tx = 0, ty = 0;
        if (targetId != 0 && Host.TryGetObjectPosition(unchecked((uint)targetId), out uint tc, out float tlx, out float tly, out _))
        {
            tx = ((tc >> 24) & 0xFF) * 192.0 + tlx - x;
            ty = ((tc >> 16) & 0xFF) * 192.0 + tly - y;
            haveTarget = Math.Sqrt(tx * tx + ty * ty) > 1.0;
        }
        int best = 0;
        double bestM = double.MaxValue;
        foreach (var wo in _objectCache.GetLandscapeObjects())
        {
            uint uid = unchecked((uint)wo.Id);
            if (!DoorObjects.IsDoor(Host, uid, wo.Name)) continue;
            // By the time, not by the list alone: the opener prunes its lists only on the ticks it runs on.
            if (_doorLockedRecently.TryGetValue(wo.Id, out long lockedAt) && now - lockedAt < DoorLockedSkipMs) continue;
            if (_doorOpenedRecently.TryGetValue(wo.Id, out long openedAt) && now - openedAt < DoorOpenedSkipMs) continue;
            if (_fightDoorAsked.TryGetValue(wo.Id, out long askedAt) && now - askedAt < FightDoorAgainMs) continue;
            if (IsDoorOpen(wo.Id)) continue;
            if (!Host.TryGetObjectPosition(uid, out uint dc, out float dlx, out float dly, out float dz)) continue;
            double dx = ((dc >> 24) & 0xFF) * 192.0 + dlx - x, dy = ((dc >> 16) & 0xFF) * 192.0 + dly - y;
            double m = Math.Sqrt(dx * dx + dy * dy);
            if (m > StuckAtDoorReachM || Math.Abs(dz - z) > StuckAtDoorLevelM || m >= bestM) continue;
            if (haveTarget && m > 0.5 && dx * tx + dy * ty <= 0) continue;   // behind the character: not in the way
            best = wo.Id;
            bestM = m;
        }
        return best;
    }
}
