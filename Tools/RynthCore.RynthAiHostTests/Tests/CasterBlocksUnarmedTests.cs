using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using RynthCore.Loot;
using RynthCore.Plugin.RynthAi;
using RynthCore.Plugin.RynthAi.LegacyUi;
using RynthCore.Plugin.Shared;
using RynthCore.RynthAiHostTests.Fakes;
using RynthCore.RynthAiTests.Harness;

namespace RynthCore.RynthAiHostTests.Tests;

// 2026-11-29: no weapon for the monster in the active profile's Items list, a caster in hand, peace
// mode. Combat fights unarmed and asks for Melee, which the server refuses with a wand out: before,
// that went every ~2 s until the character died. Now it is said once in chat and Melee is asked for
// again only on a 15 / 30 / 60 s back-off (CasterBlocksUnarmed). Simulated clock.
internal static class CasterBlocksUnarmedTests
{
    private const uint Player = 0x50000C01;
    private const uint Monster = 0x80001001;
    private const uint Staff = 0x80000408, Sword = 0x80000401;
    private const int MeleeSlot = 0x00100000, HeldSlot = 0x01000000;

    public static void Register(Runner r)
    {
        r.Add("caster blocks unarmed: the back-off (at once, 15 s, 30 s, 60 s...) and the once-only chat", BackoffRules);
        r.Add("caster blocks unarmed: no weapon listed + a staff in hand in peace -> said once, Melee asked for on the back-off", CombatHoldsBack);
        r.Add("caster blocks unarmed: with nothing in hand Melee is still asked for as before", EmptyHandsUnchanged);
    }

    private static void BackoffRules()
    {
        var b = new CasterBlocksUnarmed();
        var list = new List<ItemRule>();
        Check.False(b.Due(0), "not in the state: nothing due");
        b.Note(1_000, list, 0);
        Check.True(b.Active, "in the state");
        Check.True(b.Due(1_000), "the first request goes at once");
        Check.True(b.ShouldTell(1_000), "said the first time");
        Check.False(b.ShouldTell(1_100), "and only once");
        Check.Eq(b.Sent(1_000), 15_000L, "then 15 s");
        Check.False(b.Due(15_999), "not before");
        Check.True(b.Due(16_000), "due at 15 s");
        Check.Eq(b.Sent(16_000), 30_000L, "then 30 s");
        Check.Eq(b.Sent(46_000), 60_000L, "then 60 s");
        Check.Eq(b.Sent(106_000), 60_000L, "and 60 s from then on");
        b.Note(107_000, list, 0);
        Check.False(b.Due(107_000), "noting the state again doesn't restart it");

        // Over (a weapon, the caster put away, a combat mode) and back soon: the back-off starts over
        // (the first request at once), but the chat line isn't repeated for the same list.
        b.Clear();
        Check.False(b.Active, "cleared");
        b.Note(120_000, list, 0);
        Check.True(b.Due(120_000), "a new episode asks at once");
        Check.False(b.ShouldTell(120_000), "not said again within 10 min for the same list");
        b.Clear();
        b.Note(1_000 + CasterBlocksUnarmed.TellAgainMs, list, 0);
        Check.True(b.ShouldTell(1_000 + CasterBlocksUnarmed.TellAgainMs), "10 min later: said again");

        // Another Items list (another profile) or an item added: over at once, said again.
        var other = new List<ItemRule>();
        b.Sent(1_000 + CasterBlocksUnarmed.TellAgainMs);
        b.Note(2_000 + CasterBlocksUnarmed.TellAgainMs, other, 0);
        Check.True(b.Due(2_000 + CasterBlocksUnarmed.TellAgainMs), "another list: asks at once");
        Check.True(b.ShouldTell(2_000 + CasterBlocksUnarmed.TellAgainMs), "another list: said");
        b.Note(3_000 + CasterBlocksUnarmed.TellAgainMs, other, 1);
        Check.True(b.ShouldTell(3_000 + CasterBlocksUnarmed.TellAgainMs), "an item added: said for that list");
    }

    // â”€â”€ The rig â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€

    private sealed class Rig : IDisposable
    {
        public readonly LegacyUiSettings S = new();
        public readonly CombatManager C;
        public readonly WorldObject Target;
        public int InHand;
        public double SimMs;
        private static readonly DateTime Epoch = new(2026, 11, 28, 20, 0, 0);
        private readonly MethodInfo _equip = typeof(CombatManager).GetMethod("EquipWeaponAndSetStance", BindingFlags.Instance | BindingFlags.NonPublic)!;

        public Rig()
        {
            FakeHost.Reset();
            ActionPacer.Enabled = false;
            ActionPacer.Reset();
            FakeHost.WeaponCalls = true;
            FakeHost.CombatModeCalls = true;
            FakeHost.CombatModeValue = CombatMode.NonCombat;
            RynthClock.TestNow = () => Epoch.AddMilliseconds(SimMs);
            Item(Staff, "Staff", 0x8000, HeldSlot);
            Item(Sword, "Long Sword", 0x1, MeleeSlot, combatUse: 1);
            FakeHost.Ints[(Staff, 10)] = HeldSlot;   // the staff is wielded
            FakeHost.Skills[(Player, 34)] = (0, 1);  // War Magic untrained
            FakeHost.Skills[(Player, 43)] = (0, 1);  // Void Magic untrained
            var host = FakeHost.Create();
            var cache = FakeHost.MakeCache(host, Player, new[] { Staff, Sword });
            C = new CombatManager(host, S, cache);
            C.SetPlayerId(Player);
            var skills = new CharacterSkills(host);
            skills.SetPlayerId(Player);
            C.SetCharacterSkills(skills);
            C.CanCastOverride = _ => false;
            InHand = unchecked((int)Staff);
            C.InHandOverride = () => InHand;
            S.WieldUnlistedWandWhenNoneListed = false;
            S.SelectedProfile = "Default";
            // The profile's Items list: the staff only (no melee weapon), as the Default profile had.
            S.ItemRules = new List<ItemRule> { new() { Id = unchecked((int)Staff), Name = "Staff", Element = "", ElementSource = "", Action = "Weapon" } };
            Target = new WorldObject(unchecked((int)Monster), "Test Dummy", AcObjectClass.Monster);
        }

        public static void Item(uint id, string name, uint itemType, int validSlots, int combatUse = 0)
        {
            FakeHost.Names[id] = name;
            FakeHost.ItemTypes[id] = itemType;
            FakeHost.Ints[(id, 9)] = validSlots;
            if (combatUse != 0) FakeHost.Ints[(id, 51)] = combatUse;
        }

        public bool Tick() => (bool)_equip.Invoke(C, new object[] { Target, "Auto" })!;

        /// <summary>Equip ticks every 100 ms for <paramref name="seconds"/>; false = it never said ready.</summary>
        public bool Run(double seconds)
        {
            bool ready = false;
            for (double end = SimMs + seconds * 1000; SimMs < end; SimMs += 100)
                ready |= Tick();
            return ready;
        }

        public void Dispose()
        {
            RynthClock.TestNow = null;
            ActionPacer.Enabled = false;
            ActionPacer.Reset();
        }
    }

    private static string[] Told() => FakeHost.Chat.Where(c => c.StartsWith("[RynthAi] Can't fight", StringComparison.Ordinal)).ToArray();

    private static void CombatHoldsBack()
    {
        using var rig = new Rig();
        bool ready = rig.Run(120);
        Check.False(ready, "never ready to attack: the server won't go to melee mode with the staff out");
        // Asked at 0, 15, 45 and 105 s: four requests in two minutes (it was one every 1-2 s).
        Check.Eq(string.Join(",", FakeHost.CombatModeRequests), string.Join(",", Enumerable.Repeat(CombatMode.Melee, 4)), "Melee asked for on the back-off only");
        string[] told = Told();
        Check.Eq(told.Length, 1, "said once");
        Check.True(told.Length == 1 && told[0].Contains("Test Dummy") && told[0].Contains("'Default' has no weapon for it in its Items list")
                   && told[0].Contains("Staff"), "names the monster, the profile's Items list and the caster: " + string.Join(" | ", told));

        // A new target with the same problem: no new chat line, and the back-off carries on.
        FakeHost.CombatModeRequests.Clear();
        rig.Run(30);
        Check.Eq(Told().Length, 1, "still said only once");
        Check.True(FakeHost.CombatModeRequests.Count <= 1, "at most one more request in 30 s: " + FakeHost.CombatModeRequests.Count);

        // The player adds a weapon to the Items list: the hold is over and the sword is wielded.
        FakeHost.CombatModeRequests.Clear();
        int usesBefore = FakeHost.Uses.Count + FakeHost.Wields.Count;
        rig.S.ItemRules.Add(new ItemRule { Id = unchecked((int)Sword), Name = "Long Sword", Element = "", ElementSource = "", Action = "Weapon" });
        rig.Run(1);
        Check.True(FakeHost.Uses.Count + FakeHost.Wields.Count > usesBefore, "the listed sword is wielded");
    }

    private static void EmptyHandsUnchanged()
    {
        using var rig = new Rig();
        rig.InHand = 0;
        FakeHost.Ints.Remove((Staff, 10));
        rig.S.ItemRules = new List<ItemRule>();
        rig.Run(1.5);
        Check.True(FakeHost.CombatModeRequests.Count >= 1 && FakeHost.CombatModeRequests.All(m => m == CombatMode.Melee), "bare hands: Melee asked for at once, as before");
        Check.Eq(Told().Length, 0, "nothing said");
    }
}
