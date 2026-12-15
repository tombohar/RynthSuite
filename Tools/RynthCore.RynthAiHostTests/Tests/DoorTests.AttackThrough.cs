using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using RynthCore.Plugin.RynthAi;
using RynthCore.Plugin.RynthAi.LegacyUi;
using RynthCore.PluginCore;
using RynthCore.RynthAiHostTests.Fakes;
using RynthCore.RynthAiTests.Harness;

namespace RynthCore.RynthAiHostTests.Tests;

// Attack Through Doors (2026-12-11, the owner: "If it's on and the character hasn't moved or attacked in 3 seconds
// (running into the door) it opens it and continues"). RynthAiPlugin.AttackThroughDoors.cs has the rule; these check
// it on the door rig above (the plugin's own door opener, the fake server's answers) and combat's hold on a fight rig.
internal static partial class DoorTests
{
    private const uint Mob = 0x80000D41;
    private const uint Lb2 = 0xA9B40000;

    private static void RegisterAttackThrough(Runner r)
    {
        r.Add("attack through doors: 3 s on one spot in a fight with no swing landing, a closed door on the target's side: opened on the fight's tick (Open Doors off), combat held until it is", StuckInAFight);
        r.Add("attack through doors: not when off, moving, a swing landed, the door is behind, open or out of reach, the macro is off, or nothing is being done", NotStuckAtADoor);
        r.Add("attack through doors: a walk holding forward 3 s on one spot: the closed door ahead is opened, one beside the way is not; combat is not held", StuckOnAWalk);
        r.Add("attack through doors: a door the server calls locked: the fight goes on, the door is left for the locked wait, the opener's cooldown ends on the fight's ticks", LockedDoorInAFight);
        r.Add("attack through doors: a door that won't open holds combat 12 s at most and is not asked for again within 10 s", WontOpen);
        r.Add("attack through doors: combat holds for the door: no attack sent, the server's attack let go once; attacks again after", CombatHolds);
    }

    private static readonly MethodInfo WatchM = typeof(RynthAiPlugin).GetMethod("TickAttackThroughDoors", Any)!;
    private static readonly MethodInfo FightDoorM = typeof(RynthAiPlugin).GetMethod("TickFightDoor", Any)!;
    private static readonly PropertyInfo HoldsP = typeof(RynthAiPlugin).GetProperty("FightDoorHolds", Any)!;

    private static bool Holds(Bot b) => (bool)HoldsP.GetValue(b.P)!;
    private static int Asked() => FakeHost.Logs.Count(l => l.Contains("Attack Through Doors:") && l.Contains("opening it"));
    private static bool Logged(string part) => FakeHost.Logs.Any(l => l.Contains(part, StringComparison.Ordinal));

    /// <summary>The door rig with Open Doors off and a monster east of the character (the door is 2 m east).</summary>
    private static Bot FightBot(float mobEast = 6f, bool lockpick = true)
    {
        var b = new Bot(lockpick);
        b.S.OpenDoors = false;
        FakeHost.Names[Mob] = "Drudge Skulker";
        FakeHost.Positions[Mob] = (Me0.Cell, Me0.X + mobEast, Me0.Y, Me0.Z);
        return b;
    }

    /// <summary>A fight's ticks every 50 ms for <paramref name="ms"/>: the watch, then the fight's door (as OnTick does).</summary>
    private static void Fight(Bot b, long ms, double sinceSwing = double.MaxValue, bool fighting = true, Action<long>? each = null)
    {
        for (long t = 0; t < ms; t += 50)
        {
            b.Now += 50;
            each?.Invoke(t);
            WatchM.Invoke(b.P, new object[] { b.S, fighting, false, unchecked((int)Mob), sinceSwing });
            FightDoorM.Invoke(b.P, null);
        }
    }

    private static void StuckInAFight() => With(() =>
    {
        Check.True(new LegacyUiSettings().AttackThroughDoors, "Attack Through Doors: on by default");
        var b = FightBot();
        Fight(b, 2900);
        Check.False(Holds(b), "under 3 s: nothing yet");
        Check.Eq(DoorUses(), 0, "...and no use");
        Fight(b, 200);
        Check.True(Holds(b), "3 s on one spot, no swing landing, a closed door 2 m off on the target's side: combat holds");
        Check.Eq(Asked(), 1, "and the log says the door is being opened");
        Check.True(FakeHost.Logs.Any(l => l.Contains("asked for by Attack Through Doors")), "the opener's line names who asked");
        Fight(b, 600);
        Check.Eq(DoorUses(), 1, "the door is used on the fight's ticks, with Open Doors off");
        Check.True(Holds(b), "combat holds while the server hasn't answered");
        b.Answer(open: true);
        Fight(b, 200);
        Check.False(Holds(b), "the door open: the fight goes on");
        Check.True(Logged("is open after"), "and the log says so");
        Check.Eq(b.State, "None", "the opener is done");
        Fight(b, 6000);
        Check.Eq(DoorUses(), 1, "the open door is not used again (a use would close it)");
        Check.Eq(Asked(), 1, "nor asked for");
    });

    private static void NotStuckAtADoor() => With(() =>
    {
        void Nothing(Bot b, string what, double sinceSwing = double.MaxValue, bool fighting = true, Action<long>? each = null)
        {
            Fight(b, 6000, sinceSwing, fighting, each);
            Check.True(!Holds(b) && DoorUses() == 0 && Asked() == 0, what + ": the door is left alone");
        }

        var off = FightBot(); off.S.AttackThroughDoors = false;
        Nothing(off, "the setting off");

        var moving = FightBot();
        Nothing(moving, "moving (a metre every second)", each: t =>
            FakeHost.PlayerPose = (Me0.Cell, Me0.X, Me0.Y + ((t / 1000) % 2 == 0 ? 0f : 1f), Me0.Z));

        Nothing(FightBot(), "a swing landed a second ago", sinceSwing: 1000);
        Nothing(FightBot(mobEast: -6f), "the door behind (the target is the other way)");

        var open = FightBot(); FakeHost.ObjectStates[Door] = Closed | Ethereal;
        Nothing(open, "the door open");

        var far = FightBot(mobEast: 9f); MoveDoor(Door, 6f, 0f);
        Nothing(far, "the door 6 m off");

        var up = FightBot(); FakeHost.Positions[Door] = (Me0.Cell, Me0.X + 2f, Me0.Y, Me0.Z + 6f);
        Nothing(up, "the door a floor up");

        var stopped = FightBot(); stopped.S.IsMacroRunning = false;
        Nothing(stopped, "the macro off");

        Nothing(FightBot(), "no fight and no walk", fighting: false);
    });

    private static void StuckOnAWalk() => With(() =>
    {
        void Walk(Bot b, long ms)
        {
            for (long t = 0; t < ms; t += 50)
            {
                b.Now += 50;
                WatchM.Invoke(b.P, new object[] { b.S, false, true, 0, double.MaxValue });
                b.Tick();   // navigation's tick runs the opener itself
            }
        }

        FakeHost.HeadingDeg = 0;   // north
        var beside = new Bot(); beside.S.OpenDoors = false;   // the rig's door is 2 m east: beside the way
        Walk(beside, 6000);
        Check.True(DoorUses() == 0 && Asked() == 0, "a door beside the way is left shut");

        var b = new Bot(); b.S.OpenDoors = false;
        FakeHost.HeadingDeg = 0;
        MoveDoor(Door, 0f, 2f);   // straight ahead
        Walk(b, 2900);
        Check.Eq(DoorUses(), 0, "under 3 s: nothing yet (Open Doors is off)");
        Walk(b, 800);
        Check.Eq(Asked(), 1, "3 s holding forward on one spot: the closed door ahead is asked for");
        Check.True(Logged("on a walk, closed door"), "the log says it was a walk");
        Check.Eq(DoorUses(), 1, "and used");
        Check.False(Holds(b), "combat is not held for a walk's door");
        b.Answer(open: true);
        Walk(b, 200);
        Check.Eq(b.State, "None", "open: the opener is done and the walk goes on");
    });

    private static void LockedDoorInAFight() => With(() =>
    {
        var b = FightBot(lockpick: false);
        Fight(b, 3100);
        Fight(b, 1200);
        Check.Eq(DoorUses(), 1, "rig: the door was used");
        b.Say("The door is locked!");
        b.Answer(open: false);
        Fight(b, 200);
        Check.Eq(b.State, "Cooldown", "locked and no lockpick: the opener cools down");
        Check.False(Holds(b), "and the fight goes on at once");
        Check.True(Logged("didn't open after"), "the log says the door didn't open");
        Fight(b, 6000);
        Check.Eq(b.State, "None", "the cooldown ends on the fight's ticks (no navigation tick needed)");
        Fight(b, 20000);
        Check.Eq(DoorUses(), 1, "a door the server called locked is not used again for the locked wait");
        Check.Eq(Asked(), 1, "nor asked for");
        Fight(b, 12000);
        Check.Eq(Asked(), 2, "after the locked wait (30 s) it is tried again");
    });

    private static void WontOpen() => With(() =>
    {
        var b = FightBot();
        Fight(b, 3100);
        Check.True(Holds(b), "rig: asked, combat held");
        long heldFrom = b.Now;
        // The server never answers and the door never opens.
        while (Holds(b) && b.Now - heldFrom < 20000) Fight(b, 50);
        Check.True(b.Now - heldFrom <= 12100, $"combat is held 12 s at most ({b.Now - heldFrom} ms)");
        Check.False(Holds(b), "then the fight goes on");
        Check.Eq(Asked(), 1, "one ask so far");

        // The opener gives the door up; stuck again, the same door is asked for again, but not within 10 s of the first ask.
        var asks = new List<long>();
        int seen = Asked();
        for (int i = 0; i < 1200 && asks.Count == 0; i++)
        {
            Fight(b, 50);
            if (Asked() > seen) asks.Add(b.Now);
        }
        Check.True(asks.Count > 0, "still stuck at it: the door is asked for again");
        if (asks.Count > 0)
            Check.True(asks[0] - heldFrom >= 10000, $"...no sooner than 10 s after the first ask ({asks[0] - heldFrom} ms)");
    });

    // ── Combat's side ────────────────────────────────────────────────────────

    private static void CombatHolds()
    {
        const uint me = 0x50000F61, mob = 0x80000461;
        FakeHost.Reset();
        FakeHost.WeaponCalls = true;
        FakeHost.AttackSendCalls = true;
        FakeHost.CancelAttackCalls = true;
        FakeHost.CombatModeCalls = true;
        FakeHost.CombatModeValue = CombatMode.Melee;
        FakeHost.Names[me] = "Me";
        FakeHost.Positions[me] = (Lb2 | 0x1C, 96f, 96f, 0f);
        FakeHost.Names[mob] = "Drudge Skulker";
        FakeHost.Positions[mob] = (Lb2 | 0x1C, 96f, 97.5f, 0f);
        FakeHost.ItemTypes[mob] = 0x10;
        FakeHost.PlayerPose = (Lb2 | 0x1C, 96f, 96f, 0f);
        FakeHost.HeadingDeg = 0;
        var s = new LegacyUiSettings
        {
            MonsterRange = 50, IsMacroRunning = true, EnableCombat = true, BotAction = "Combat",
            MonsterRules = new List<MonsterRule> { new() { Name = "Default" } },
        };
        var host = FakeHost.Create(me);
        var cache = FakeHost.MakeCache(host, me, new[] { mob });
        var c = new CombatManager(host, s, cache);
        c.SetPlayerId(me);
        c.SetDamageStores(null, new RynthCore.Plugin.RynthAi.CreatureData.MonsterDamageStore());
        c.ScanNearbyTargets();
        var lastAttackCmd = typeof(CombatManager).GetField("lastAttackCmd", Any)!;
        bool hold = false;
        c.DoorHold = () => hold;

        bool TickToAttack()
        {
            int before = FakeHost.AttackCalls.Count;
            for (int i = 0; i < 40 && FakeHost.AttackCalls.Count == before; i++)
            {
                lastAttackCmd.SetValue(c, DateTime.MinValue);   // the attack cadence runs on the real clock
                c.OnHeartbeat();
            }
            return FakeHost.AttackCalls.Count > before;
        }

        Check.True(c.MsSinceSwingEvidence > 1e9, "no swing has landed yet: a very long time since one");
        Check.True(TickToAttack(), "rig: it fights");
        Check.False(c.DoorHeld, "not holding");

        hold = true;
        int attacks = FakeHost.AttackCalls.Count, cancels = FakeHost.CancelAttacks;
        for (int i = 0; i < 40; i++) { lastAttackCmd.SetValue(c, DateTime.MinValue); c.OnHeartbeat(); }
        Check.True(c.DoorHeld, "combat holds for the door");
        Check.Eq(FakeHost.AttackCalls.Count, attacks, "no attack is sent meanwhile");
        Check.Eq(FakeHost.CancelAttacks, cancels + 1, "the server's attack is let go, once");
        Check.True(FakeHost.Logs.Any(l => l.Contains("holding while a door is opened")), "the log says why");

        hold = false;
        Check.True(TickToAttack(), "the door done: it attacks again");
        Check.False(c.DoorHeld, "and holds no more");
    }
}
