using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using RynthCore.Plugin.RynthAi;
using RynthCore.Plugin.RynthAi.LegacyUi;
using RynthCore.Plugin.Shared;
using RynthCore.RynthAiHostTests.Fakes;
using RynthCore.RynthAiTests.Harness;

namespace RynthCore.RynthAiHostTests.Tests;

// Debuffs from a melee or missile weapon (2026-11-03, a missile character's report: Imperil and Vuln
// on the Monsters tab, "it just shoots"). The owner's rule: switch to the wand for them, and combat
// stops while it does. The whole fight runs through CombatManager.OnHeartbeat on a simulated clock
// (RynthClock.TestNow) against a simulated server: stance changes land after a short animation,
// item moves and wields after a round trip, a Held caster wielded in a combat mode puts the
// character in Magic by itself, and each cast is answered (UseDone, then "You cast ...").
internal static class DebuffSwapTests
{
    private const uint Player = 0x50000E01;
    private const uint Lb = 0xA9B40000;
    private const uint Mob = 0x80000E10, Mob2 = 0x80000E11;
    private const uint Bow = 0x80000E01, Arrows = 0x80000E02, Wand = 0x80000E03, Sword = 0x80000E04, Shield = 0x80000E05, Wand2 = 0x80000E06;
    private const int MeleeSlot = 0x00100000, ShieldSlot = 0x00200000, MissileSlot = 0x00400000, AmmoSlot = 0x00800000,
                      HeldSlot = 0x01000000, TwoHandedSlot = 0x02000000;
    private const int HandSlots = MeleeSlot | ShieldSlot | MissileSlot | HeldSlot | TwoHandedSlot;
    private const uint STypeCreature = 31, STypeWar = 34, STypeVoid = 43;
    private static int I(uint id) => unchecked((int)id);

    public static void Register(Runner r)
    {
        r.Add("debuff swap (a missile character's report, 2026-11-03): bow away, wand, Magic, Imperil + Vuln, bow back in Missile mode", MissileCycle);
        r.Add("debuff swap: no shot or swing goes out between the weapon going away and coming back", NoAttackDuringSwap);
        r.Add("debuff swap: a sword and shield both come back, in Melee mode", MeleeWithShield);
        r.Add("debuff swap: no wand on the Items list - no swap, one chat line saying why", NoWandListed);
        r.Add("debuff swap: no debuff spell known - no swap (it would swap forever)", NoSpellKnown);
        r.Add("debuff swap: the target dies with the wand out - the bow comes back", TargetDiesMidSwap);
        r.Add("debuff swap: the target dies, the next one wants debuffs too - the wand stays out, then the bow", NextTargetKeepsWand);
        r.Add("debuff swap: the debuffs on, the same target is not swapped for again", NoRepeatSwap);
        r.Add("debuff swap: Fast Weapon Swap off - combat's own wand branch, then the bow back", LegacySwapPath);
        r.Add("debuff swap: the macro stops with the wand out - nothing sent while stopped, the bow back when it runs again", MacroStopsMidSwap);
        r.Add("debuff swap: a wand the server never wields - gives up once for that target, the bow back, no loop", WandRefused);
        r.Add("debuff swap: Items Use for (2026-11-30 port): a caster set to Debuffs is the swap's wand; every row on Any keeps list order", UseForDebuffs);
    }

    // ── The simulated server ─────────────────────────────────────────────────

    private sealed class Server
    {
        public double AnswerMs = 60, StanceMs = 400, CastMs = 900;
        public bool WieldsWand = true;   // false: the server never answers the wand's wield
        private readonly List<(double At, Action Do)> _due = new();
        private int _moves, _wields, _modes, _uses, _casts;
        public CombatManager? C;

        public void Observe(double now)
        {
            while (FakeHost.CombatModeRequests.Count > _modes)
            {
                int mode = FakeHost.CombatModeRequests[_modes++];
                _due.Add((now + StanceMs, () => FakeHost.CombatModeValue = mode));
            }
            while (FakeHost.Moves.Count > _moves)
            {
                uint id = FakeHost.Moves[_moves++].Id;
                _due.Add((now + AnswerMs, () => Unwield(id)));
            }
            while (FakeHost.Wields.Count > _wields)
            {
                var w = FakeHost.Wields[_wields++];
                if (w.Id == Wand && !WieldsWand) continue;
                _due.Add((now + AnswerMs, () => WieldLanded(w.Id, (int)w.Mask)));
            }
            while (FakeHost.Uses.Count > _uses)
            {
                uint id = FakeHost.Uses[_uses++];
                if (id == Wand && !WieldsWand) continue;
                // The client's own use of a weapon: what's in the way comes off, the weapon goes on.
                _due.Add((now + AnswerMs * 3, () =>
                {
                    int slot = SlotOf(id);
                    if (slot == 0) return;
                    if (slot == HeldSlot)
                        foreach (uint other in FakeHost.Equipped.Where(kv => (kv.Value & HandSlots) != 0).Select(kv => kv.Key).ToList()) Unwield(other);
                    else if (slot != AmmoSlot)
                        foreach (uint other in FakeHost.Equipped.Where(kv => (kv.Value & (MeleeSlot | MissileSlot | HeldSlot | TwoHandedSlot)) != 0).Select(kv => kv.Key).ToList()) Unwield(other);
                    WieldLanded(id, slot);
                }));
            }
            while (FakeHost.Casts.Count > _casts)
            {
                var c = FakeHost.Casts[_casts++];
                string name = SpellTable.ById(c.SpellId)?.Name ?? $"spell {c.SpellId}";
                _due.Add((now + CastMs, () =>
                {
                    FakeHost.UseDone(0);
                    C?.HandleChatForDebuffs($"You cast {name} on Drudge Skulker");
                }));
            }
        }

        public void Answer(double now)
        {
            foreach (var d in _due.Where(d => d.At <= now).ToList()) { d.Do(); _due.Remove(d); }
        }

        private static void WieldLanded(uint id, int mask)
        {
            // ACE refuses a Held caster with anything still in a hand (CheckWeaponCollision).
            if (mask == HeldSlot && FakeHost.Equipped.Any(kv => kv.Key != id && (kv.Value & (MeleeSlot | ShieldSlot | MissileSlot | TwoHandedSlot)) != 0))
                return;
            Wield(id, mask);
            if (mask == HeldSlot && FakeHost.CombatModeValue != CombatMode.NonCombat)
                FakeHost.CombatModeValue = CombatMode.Magic;
        }
    }

    private static int SlotOf(uint id) => FakeHost.Ints.TryGetValue((id, 9), out int s) ? s : 0;

    private static void Wield(uint id, int slot)
    {
        FakeHost.Equipped[id] = (uint)slot;
        FakeHost.Ints[(id, 10)] = slot;
        EquippedState.Invalidate();
    }

    private static void Unwield(uint id)
    {
        FakeHost.Equipped.Remove(id);
        FakeHost.Ints.Remove((id, 10));
        EquippedState.Invalidate();
    }

    private static bool InHand(uint id, int slot) => FakeHost.Equipped.TryGetValue(id, out uint at) && (at & slot) != 0;

    // ── The rig ──────────────────────────────────────────────────────────────

    private sealed class Rig : IDisposable
    {
        public readonly LegacyUiSettings S;
        public readonly CombatManager C;
        public readonly WorldObjectCache Cache;
        public readonly Server Sv = new();
        public readonly WeaponSwapGate Gate;
        public double SimMs;
        private static readonly DateTime T0 = new(2026, 11, 3, 20, 0, 0);
        public DateTime Now => T0.AddMilliseconds(SimMs);
        public readonly List<string> Trace = new();
        private string _lastTrace = "";

        public Rig(bool melee = false, bool wandListed = true, bool spellsKnown = true, bool fastSwap = true, bool secondMob = false,
            bool twoWands = false, string? wandUseFor = null)
        {
            FakeHost.Reset();
            FakeHost.WeaponCalls = true;
            FakeHost.WieldCalls = true;
            FakeHost.EquippedCalls = true;
            FakeHost.CombatModeCalls = true;
            FakeHost.StopCalls = true;
            FakeHost.AttackSendCalls = true;
            FakeHost.CancelAttackCalls = true;
            FakeHost.ServerGates = true;

            RynthClock.TestNow = () => Now;
            EquippedState.Clock = () => (long)SimMs + 100_000;
            ActionPacer.Enabled = false;   // the pacer's rules have their own tests; this is the order of steps

            Item(Bow, "Longbow", 0x100, MissileSlot, combatUse: 2);
            FakeHost.Ints[(Bow, 50)] = 1;
            Item(Arrows, "Arrow", 0x100, AmmoSlot);
            FakeHost.Ints[(Arrows, 50)] = 1; FakeHost.Ints[(Arrows, 12)] = 100; FakeHost.Ints[(Arrows, 11)] = 250;
            Item(Wand, "Wand", 0x8000, HeldSlot);
            if (twoWands) Item(Wand2, "Fire Wand", 0x8000, HeldSlot);
            Item(Sword, "Long Sword", 0x1, MeleeSlot, combatUse: 1);
            Item(Shield, "Kite Shield", 0x2, ShieldSlot, combatUse: 4);
            if (melee) { Wield(Sword, MeleeSlot); Wield(Shield, ShieldSlot); FakeHost.CombatModeValue = CombatMode.Melee; }
            else { Wield(Bow, MissileSlot); Wield(Arrows, AmmoSlot); FakeHost.CombatModeValue = CombatMode.Missile; }

            Place(Player, "Me", 96, 96, creature: false);
            Place(Mob, "Drudge Skulker", 96, 99);
            if (secondMob) Place(Mob2, "Drudge Skulker", 99, 97);
            FakeHost.PlayerPose = (Lb | 0x1C, 96f, 96f, 0f);
            FakeHost.HeadingDeg = 0;

            if (spellsKnown)
                foreach (string n in new[] { "Imperil Other VI", "Fire Vulnerability Other VI" })
                    foreach (var row in SpellTable.Named(n)) FakeHost.Spellbook.Add((uint)row.Id);
            FakeHost.Skills[(Player, STypeCreature)] = (300, 2);
            FakeHost.Skills[(Player, STypeWar)] = (0, 1);     // no attack magic: the wand is no fighting weapon
            FakeHost.Skills[(Player, STypeVoid)] = (0, 1);

            S = new LegacyUiSettings
            {
                IsMacroRunning = true, EnableCombat = true, BotAction = "Combat", MonsterRange = 30,
                FastWeaponSwap = fastSwap, PeaceModeWhenIdle = false, WieldUnlistedWandWhenNoneListed = false,
                MinSkillLevelTier1 = 0, MinSkillLevelTier2 = 0, MinSkillLevelTier3 = 0, MinSkillLevelTier4 = 0,
                MinSkillLevelTier5 = 0, MinSkillLevelTier6 = 0, MinSkillLevelTier7 = 10000, MinSkillLevelTier8 = 10000,
            };
            S.MonsterRules = new List<MonsterRule>
            {
                new() { Name = "Default" },
                new() { Name = "Drudge Skulker", DamageType = "Fire", Imperil = true, Vuln = true },
            };
            var listed = new List<uint>();
            if (melee) listed.AddRange(new[] { Sword, Shield }); else listed.Add(Bow);
            if (wandListed) { if (twoWands) listed.Add(Wand2); listed.Add(Wand); }
            S.ItemRules = listed.Select(i => new ItemRule
            {
                Id = I(i), Name = FakeHost.Names[i], Element = "", ElementSource = "",
                Action = i == Shield ? WeaponList.ShieldAction : "Weapon",
                UseFor = i == Wand ? wandUseFor : null,
            }).ToList();

            var host = FakeHost.Create(Player);
            var ids = new List<uint> { Mob, Bow, Arrows, Wand, Sword, Shield };
            if (secondMob) ids.Add(Mob2);
            if (twoWands) ids.Add(Wand2);
            Cache = FakeHost.MakeCache(host, Player, ids);
            C = new CombatManager(host, S, Cache);
            C.SetPlayerId(Player);
            C.SetDamageStores(null, new RynthCore.Plugin.RynthAi.CreatureData.MonsterDamageStore());
            var skills = new CharacterSkills(host);
            skills.SetPlayerId(Player);
            C.SetCharacterSkills(skills);
            var sm = new SpellManager(host, S);
            sm.InitializeNatively();
            sm.SetCharacterSkills(skills);
            sm.RefreshKnownSpells();
            C.SetSpellManager(sm);
            C.Vitals = new PlayerVitalsCache { MaxHealth = 200, CurrentHealth = 200, MaxStamina = 200, CurrentStamina = 200, MaxMana = 300, CurrentMana = 300 };
            C.OpenPackOverride = () => I(Player);
            C.OffhandReadMs = 0;
            C.LastVitalCastAt = () => DateTime.MinValue;
            C.BuffingWantsTick = () => false;
            C.SwapBurstEnabled = () => false;
            Gate = new WeaponSwapGate { MinIntervalMs = 0, NowMs = () => (long)SimMs + 100_000 };
            C.SetWeaponSwapGate(Gate);
            Sv.C = C;
            FakeHost.UseDone(0);
        }

        public void Dispose()
        {
            RynthClock.TestNow = null;
            EquippedState.Clock = null;
            EquippedState.Invalidate();
            ActionPacer.Enabled = false;
            ActionPacer.Reset();
        }

        private static void Item(uint id, string name, uint itemType, int validSlots, int combatUse = 0)
        {
            FakeHost.Names[id] = name;
            FakeHost.ItemTypes[id] = itemType;
            FakeHost.Ints[(id, 9)] = validSlots;
            if (combatUse != 0) FakeHost.Ints[(id, 51)] = combatUse;
        }

        private static void Place(uint id, string name, float x, float y, bool creature = true)
        {
            FakeHost.Names[id] = name;
            FakeHost.Positions[id] = (Lb | 0x1C, x, y, 0f);
            if (creature) FakeHost.ItemTypes[id] = 0x10;
        }

        /// <summary>One plugin tick (25 ms of simulated time): the server's answers, then combat's heartbeat.</summary>
        public void Tick()
        {
            Sv.Answer(SimMs);
            C.OnHeartbeat();
            Sv.Observe(SimMs);
            string line = $"mode={FakeHost.CombatModeValue} hands={Hands()} skip={C.LastCombatSkipReason}";
            if (line != _lastTrace) { Trace.Add($"{SimMs:0} {line}"); _lastTrace = line; }
            SimMs += 25;
        }

        /// <summary>Ticks until <paramref name="until"/> holds (true) or <paramref name="maxMs"/> of simulated time pass (false).</summary>
        public bool RunUntil(Func<bool> until, double maxMs)
        {
            double end = SimMs + maxMs;
            while (SimMs <= end)
            {
                Tick();
                if (until()) return true;
            }
            return false;
        }

        public void Run(double ms) => RunUntil(() => false, ms);

        public bool Logged(string part) => FakeHost.Logs.Any(l => l.Contains(part, StringComparison.Ordinal));

        public string Why() =>
            Environment.NewLine + string.Join(Environment.NewLine, Trace.TakeLast(25)) + Environment.NewLine +
            string.Join(Environment.NewLine, FakeHost.Logs.Where(l => l.Contains("[CombatCast]") || l.Contains("[EquipDiag]") || l.Contains("DropTarget")).TakeLast(25));

        public static string Hands() =>
            string.Join(",", FakeHost.Equipped.Where(kv => (kv.Value & HandSlots) != 0).Select(kv => FakeHost.Names.TryGetValue(kv.Key, out string? n) ? n : $"{kv.Key:X8}"));

        public int CastsOf(string name) => FakeHost.Casts.Count(c => c.Target == Mob && SpellTable.ById(c.SpellId)?.Name == name);

        /// <summary>The swap is over: the debuffs went out and the weapon is back (combat logged it).</summary>
        public bool WeaponBack() => Logged("back in hand");

        public int WandWanted => (int)typeof(CombatManager).GetField("_debuffWandFor", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(C)!;
        public int WandId => (int)typeof(CombatManager).GetField("_debuffWandId", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(C)!;
    }

    // ── The tests ────────────────────────────────────────────────────────────

    private static void MissileCycle()
    {
        using var rig = new Rig();
        Check.True(rig.RunUntil(() => rig.WandWanted != 0, 2000), "the swap starts at once");
        double began = rig.SimMs;
        Check.True(rig.RunUntil(rig.WeaponBack, 20_000), "the swap goes round within 20 s:" + rig.Why());
        Console.WriteLine($"          (simulated: the bow back {rig.SimMs - began:0} ms after the swap began, both debuffs on)");

        Check.True(rig.Logged("[CombatCast] debuffs for 0x80000E10 'Drudge Skulker' (Imperil, Vuln:Fire"), "the swap is logged with the debuffs it is for");
        Check.True(FakeHost.CancelAttacks >= 1, "the server's shot loop was released first");
        Check.True(FakeHost.Moves.Any(m => m.Id == Bow), "the bow goes into the pack: " + string.Join(",", FakeHost.Moves.Select(m => $"{m.Id:X8}")));
        Check.False(FakeHost.Moves.Any(m => m.Id == Arrows), "the arrows stay on");
        Check.True(FakeHost.Wields.Any(w => w.Id == Wand && w.Mask == (uint)HeldSlot), "the wand into the Held slot");
        Check.True(rig.Trace.Any(t => t.Contains("mode=8 hands=Wand")), "Magic mode with the wand in hand:" + rig.Why());
        Check.Eq(rig.CastsOf("Imperil Other VI"), 1, "Imperil cast once at the target");
        Check.Eq(rig.CastsOf("Fire Vulnerability Other VI"), 1, "Fire Vulnerability cast once at the target");
        Check.True(FakeHost.Casts.All(c => c.Target == Mob), "only debuffs, only at the target (no attack spell)");
        int wandWield = FakeHost.Wields.FindIndex(w => w.Id == Wand);
        Check.True(FakeHost.Wields.FindIndex(w => w.Id == Bow) > wandWield, "the bow is wielded again after the wand");
        Check.True(FakeHost.Moves.Any(m => m.Id == Wand), "the wand goes back into the pack");
        Check.True(InHand(Bow, MissileSlot) && !InHand(Wand, HeldSlot), "the bow in hand, the wand not: " + Rig.Hands());
        Check.True(InHand(Arrows, AmmoSlot), "arrows still on");
        rig.RunUntil(() => FakeHost.CombatModeValue == CombatMode.Missile, 3000);
        Check.Eq(FakeHost.CombatModeValue, CombatMode.Missile, "Missile mode again");
        Check.Eq(rig.Gate.HeldBy, "", "the swap gate is free");

        int shots = FakeHost.AttackCalls.Count;
        rig.Run(3000);
        Check.True(FakeHost.AttackCalls.Skip(shots).Any(a => a.Kind == "missile" && a.Target == Mob), "and it shoots again" + rig.Why());
    }

    private static void NoAttackDuringSwap()
    {
        using var rig = new Rig();
        // Let it shoot first, as in the report: the debuffs come with the first ticks of a fight.
        Check.True(rig.RunUntil(() => rig.WandWanted != 0, 2000), "the swap starts");
        int atStart = FakeHost.AttackCalls.Count;
        bool wandSeen = false, attackWhileSwapped = false;
        Check.True(rig.RunUntil(() =>
        {
            if (InHand(Wand, HeldSlot)) wandSeen = true;
            if (!rig.WeaponBack() && FakeHost.AttackCalls.Count != atStart) attackWhileSwapped = true;
            return rig.WeaponBack();
        }, 20_000), "the swap goes round:" + rig.Why());
        Check.True(wandSeen, "the wand was in hand on the way");
        Check.False(attackWhileSwapped, "no missile attack between the swap-out and the bow back: " +
            string.Join(",", FakeHost.AttackCalls.Skip(atStart).Select(a => a.Kind)));
        Check.False(FakeHost.Casts.Count < 2, "while both debuffs went out");
    }

    private static void MeleeWithShield()
    {
        using var rig = new Rig(melee: true);
        Check.True(rig.RunUntil(rig.WeaponBack, 20_000), "the swap goes round within 20 s:" + rig.Why());
        Check.True(FakeHost.Moves.Any(m => m.Id == Sword) && FakeHost.Moves.Any(m => m.Id == Shield), "the sword and the shield go into the pack");
        Check.True(FakeHost.Wields.Any(w => w.Id == Wand && w.Mask == (uint)HeldSlot), "the wand into the Held slot");
        Check.Eq(rig.CastsOf("Imperil Other VI"), 1, "Imperil cast");
        Check.Eq(rig.CastsOf("Fire Vulnerability Other VI"), 1, "Fire Vulnerability cast");
        Check.True(InHand(Sword, MeleeSlot), "the sword is back in the main hand: " + Rig.Hands());
        Check.True(rig.RunUntil(() => InHand(Shield, ShieldSlot), 3000), "the shield is back in the off hand: " + Rig.Hands() + rig.Why());
        Check.False(InHand(Wand, HeldSlot), "the wand is not in hand");
        rig.RunUntil(() => FakeHost.CombatModeValue == CombatMode.Melee, 3000);
        Check.Eq(FakeHost.CombatModeValue, CombatMode.Melee, "Melee mode again");
        int swings = FakeHost.AttackCalls.Count;
        rig.Run(3000);
        Check.True(FakeHost.AttackCalls.Skip(swings).Any(a => a.Kind == "melee"), "and it swings again" + rig.Why());
    }

    private static void NoWandListed()
    {
        using var rig = new Rig(wandListed: false);
        rig.Run(6000);
        Check.False(FakeHost.Moves.Any(), "nothing goes into the pack");
        Check.False(FakeHost.Wields.Any(w => w.Id == Wand) || FakeHost.Uses.Contains(Wand), "no wand wield");
        Check.False(FakeHost.Casts.Any(), "no debuff cast");
        Check.True(FakeHost.AttackCalls.Any(a => a.Kind == "missile"), "it shoots, as before");
        var lines = FakeHost.Chat.Where(c => c.Contains("no wand on the Items list")).ToList();
        Check.Eq(lines.Count, 1, "one chat line says why: " + string.Join(" | ", lines));
        Check.False(FakeHost.Chat.Any(c => c.Contains("the wand swap doesn't work there")), "the old skip line is gone");

        // Another target: still one line for the session.
        Place(Mob2, "Drudge Skulker", 99, 97);
        rig.Cache.OnUpdateHealth(Mob, 0f);
        rig.Run(3000);
        Check.Eq(FakeHost.Chat.Count(c => c.Contains("no wand on the Items list")), 1, "said once only");
    }

    private static void Place(uint id, string name, float x, float y)
    {
        FakeHost.Names[id] = name;
        FakeHost.Positions[id] = (Lb | 0x1C, x, y, 0f);
        FakeHost.ItemTypes[id] = 0x10;
    }

    private static void NoSpellKnown()
    {
        using var rig = new Rig(spellsKnown: false);
        rig.Run(6000);
        Check.Eq(rig.WandWanted, 0, "no swap started");
        Check.False(FakeHost.Moves.Any(), "nothing goes into the pack");
        Check.False(FakeHost.Wields.Any(w => w.Id == Wand) || FakeHost.Uses.Contains(Wand), "no wand wield");
        Check.True(FakeHost.AttackCalls.Any(a => a.Kind == "missile"), "it shoots");
        Check.False(rig.Logged("[CombatCast] debuffs for"), "no swap logged");
    }

    private static void TargetDiesMidSwap()
    {
        using var rig = new Rig();
        Check.True(rig.RunUntil(() => InHand(Wand, HeldSlot), 8000), "the wand goes on:" + rig.Why());
        Check.Eq(FakeHost.Casts.Count, 0, "no debuff out yet");
        rig.Cache.OnUpdateHealth(Mob, 0f);   // it dies (another player's kill)
        Check.True(rig.RunUntil(() => InHand(Bow, MissileSlot) && !InHand(Wand, HeldSlot), 8000), "the bow comes back with no target left: " + Rig.Hands() + rig.Why());
        Check.True(rig.Logged("debuff swap for 0x80000E10 done (no target)"), "the swap's end is logged");
        Check.True(rig.Logged("weapons back after debuffs"), "the weapons-back swap says what it is for");
        Check.True(InHand(Arrows, AmmoSlot), "arrows on");
        rig.Run(3000);
        Check.False(InHand(Wand, HeldSlot), "and stays that way");
        Check.Eq(FakeHost.Wields.Count(w => w.Id == Wand), 1, "the wand went on once");
    }

    private static void NoRepeatSwap()
    {
        using var rig = new Rig();
        Check.True(rig.RunUntil(rig.WeaponBack, 20_000), "the swap goes round:" + rig.Why());
        int wandWields = FakeHost.Wields.Count(w => w.Id == Wand), bowMoves = FakeHost.Moves.Count(m => m.Id == Bow);
        // The debuffs come due again on the same monster (say a renewal): no second swap in this fight.
        typeof(CombatManager).GetField("_debuffs", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(rig.C, new DebuffTimers());
        rig.Run(10_000);
        Check.Eq(FakeHost.Wields.Count(w => w.Id == Wand), wandWields, "the wand went on once");
        Check.Eq(FakeHost.Moves.Count(m => m.Id == Bow), bowMoves, "the bow went away once");
        Check.Eq(rig.WandWanted, 0, "no swap under way");
        Check.True(InHand(Bow, MissileSlot), "the bow stays in hand");
    }

    private static void LegacySwapPath()
    {
        using var rig = new Rig(fastSwap: false);
        Check.True(rig.RunUntil(rig.WeaponBack, 25_000), "the swap goes round within 25 s:" + rig.Why());
        Check.True(FakeHost.Uses.Contains(Wand) || FakeHost.Wields.Any(w => w.Id == Wand), "the wand went on");
        Check.Eq(rig.CastsOf("Imperil Other VI"), 1, "Imperil cast");
        Check.Eq(rig.CastsOf("Fire Vulnerability Other VI"), 1, "Fire Vulnerability cast");
        Check.True(InHand(Bow, MissileSlot) && !InHand(Wand, HeldSlot), "the bow in hand again: " + Rig.Hands());
        rig.RunUntil(() => FakeHost.CombatModeValue == CombatMode.Missile, 3000);
        Check.Eq(FakeHost.CombatModeValue, CombatMode.Missile, "Missile mode again");
    }

    private static void WandRefused()
    {
        using var rig = new Rig();
        rig.Sv.WieldsWand = false;
        Check.True(rig.RunUntil(() => rig.Logged("gave up"), 30_000), "the swap gives up:" + rig.Why());
        Check.True(rig.RunUntil(() => InHand(Bow, MissileSlot), 10_000), "the bow comes back: " + Rig.Hands() + rig.Why());
        Check.Eq(FakeHost.Logs.Count(l => l.Contains("[CombatCast] debuff swap for 0x80000E10") && l.Contains("gave up:")), 1, "the give-up is logged once");
        int wandTries = FakeHost.Wields.Count(w => w.Id == Wand) + FakeHost.Uses.Count(u => u == Wand);
        int shots = FakeHost.AttackCalls.Count;
        rig.Run(15_000);
        Check.Eq(FakeHost.Wields.Count(w => w.Id == Wand) + FakeHost.Uses.Count(u => u == Wand), wandTries, "no more wand tries on this target");
        Check.Eq(FakeHost.Logs.Count(l => l.Contains("[CombatCast] debuffs for 0x80000E10")), 1, "one swap out for this target");
        Check.True(FakeHost.AttackCalls.Count > shots, "it fights on with the bow" + rig.Why());
        Check.Eq(FakeHost.Casts.Count, 0, "no debuff without the wand");
    }

    private static void MacroStopsMidSwap()
    {
        using var rig = new Rig();
        Check.True(rig.RunUntil(() => InHand(Wand, HeldSlot), 8000), "the wand goes on:" + rig.Why());
        rig.S.IsMacroRunning = false;
        int moves = FakeHost.Moves.Count, wields = FakeHost.Wields.Count, uses = FakeHost.Uses.Count, casts = FakeHost.Casts.Count;
        rig.Run(5000);
        Check.Eq(rig.WandWanted, 0, "the swap ended");
        Check.Eq((FakeHost.Moves.Count, FakeHost.Wields.Count, FakeHost.Uses.Count, FakeHost.Casts.Count), (moves, wields, uses, casts), "nothing sent while the macro is stopped");
        Check.Eq(FakeHost.Chat.Count(c => c.Contains("Macro stopped during the debuff wand swap")), 1, "said once in chat");
        // The macro runs again, the monster is gone meanwhile: the bow goes back before anything else.
        rig.Cache.OnUpdateHealth(Mob, 0f);
        rig.S.IsMacroRunning = true;
        Check.True(rig.RunUntil(() => InHand(Bow, MissileSlot) && !InHand(Wand, HeldSlot), 8000), "the bow is back: " + Rig.Hands() + rig.Why());
    }

    private static void NextTargetKeepsWand()
    {
        using var rig = new Rig(secondMob: true);
        Check.True(rig.RunUntil(() => InHand(Wand, HeldSlot), 8000), "the wand goes on:" + rig.Why());
        rig.Cache.OnUpdateHealth(Mob, 0f);
        Check.True(rig.RunUntil(() => FakeHost.Casts.Count(c => c.Target == Mob2) >= 2, 15_000), "both debuffs on the next monster:" + rig.Why());
        Check.Eq(FakeHost.Wields.Count(w => w.Id == Bow) + FakeHost.Uses.Count(u => u == Bow), 0, "no bow in between");
        Check.True(rig.Logged("the wand stays out"), "logged");
        Check.True(rig.RunUntil(() => InHand(Bow, MissileSlot) && FakeHost.CombatModeValue == CombatMode.Missile, 8000), "then the bow, in Missile mode: " + Rig.Hands() + rig.Why());
    }

    private static void UseForDebuffs()
    {
        using (var rig = new Rig(twoWands: true))
        {
            Check.True(rig.RunUntil(() => rig.WandWanted != 0, 2000), "every caster on Any: the swap starts");
            Check.Eq(rig.WandId, I(Wand2), "every caster on Any: the first listed caster, as before the port");
        }
        using (var rig = new Rig(twoWands: true, wandUseFor: "Debuffs"))
        {
            Check.True(rig.RunUntil(() => rig.WandWanted != 0, 2000), "one caster set to Debuffs: the swap starts");
            Check.Eq(rig.WandId, I(Wand), "Use for Debuffs: that caster, though listed second");
            Check.True(rig.RunUntil(() => FakeHost.Wields.Any(w => w.Id == Wand), 10000), "and it is the one wielded:" + rig.Why());
        }
        using (var rig = new Rig(twoWands: true, wandUseFor: "Buffs"))
        {
            Check.True(rig.RunUntil(() => rig.WandWanted != 0, 2000), "one caster set to Buffs: the swap starts");
            Check.Eq(rig.WandId, I(Wand2), "Use for Buffs: the debuff swap takes the Any caster");
        }
    }
}
