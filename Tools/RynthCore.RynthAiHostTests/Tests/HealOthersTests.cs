using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using RynthCore.Plugin.RynthAi;
using RynthCore.Plugin.RynthAi.LegacyUi;
using RynthCore.PluginSdk;
using RynthCore.PluginSdk.Net;
using RynthCore.PluginCore;
using RynthCore.RynthAiHostTests.Fakes;
using RynthCore.RynthAiTests.Harness;

namespace RynthCore.RynthAiHostTests.Tests;

// Heal Others (BuffManager.HealOthers.cs, 2026-12-14): Heal Other / Revitalize Other / Infuse Mana Other
// at fellowship members under the Recharge Helper lines, within Heal Others Range, with the switch on.
internal static class HealOthersTests
{
    private const uint Player = 0x50000B01;
    private const uint Bob = 0x50000C01;
    private const uint Ann = 0x50000C02;
    private const uint STypeLife = 33;
    private static readonly (uint Cell, float X, float Y, float Z) Me0 = (0xA9B40019u, 100f, 100f, 0f);

    public static void Register(Runner r)
    {
        r.Add("heal others: off by default; on, Heal Other goes at the member under Heal Others At", OffByDefaultThenHeals);
        r.Add("heal others: a member cast at waits for the server's next update before another cast", HeldUntilUpdate);
        r.Add("heal others: out of range or out of sight, dead, or ourselves: left alone", RangeSightDeadSelf);
        r.Add("heal others: health first, the lowest first; then stamina; infuse only while our mana can spare it", Order);
        r.Add("heal others: nothing castable backs off instead of holding the tick", NothingCastableBacksOff);
        r.Add("heal others: the switch, range and mana floor load from a profile; old profiles stay off", SettingsLoad);
        r.Add("heal others: the fellowship book follows full updates, member updates and departures", Book);
        r.Add("heal others: the buff heartbeat reaches it, after our own heal", Heartbeat);
        r.Add("follow: the fellowship leader comes from the server's fellowship events (rynth-host has no client memory)", FollowLeaderFromEvents);
    }

    // 12-17 (in a fellowship led by another character, on Mattekar): RynthAi said "not in a fellowship", because it only read the
    // retail client's memory. The leader now comes from the server's fellowship events on every client (the memory only until
    // the first event of a login), and goes with a disband, our own quit or a logout.
    private static void FollowLeaderFromEvents()
    {
        FakeHost.Reset(); FakeHost.Create(playerId: 0x50000005);
        var plugin = new RynthAiPlugin();
        var any = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
        typeof(RynthPluginBase).GetMethod("Attach", any)!.Invoke(plugin, new object[] { FakeHost.LastApi });
        Check.Eq(plugin.FellowshipLeaderId(), 0u, "no fellowship yet: no leader");
        plugin.NoteFellowshipEvent(GameEventType.FellowshipFullUpdate, FullUpdate(0x50000006, (0x50000006, "Fellow Leader"), (0x50000005, "Fellow Tester")));
        Check.Eq(plugin.FellowshipLeaderId(), 0x50000006u, "the leader from the full update");
        plugin.NoteFellowshipEvent(GameEventType.FellowshipDisband, Array.Empty<byte>());
        Check.Eq(plugin.FellowshipLeaderId(), 0u, "disbanded: no leader");
        plugin.NoteFellowshipEvent(GameEventType.FellowshipFullUpdate, FullUpdate(0x50000005, (0x50000005, "Fellow Tester")));
        Check.Eq(plugin.FellowshipLeaderId(), 0x50000005u, "we lead: the id is ours (follow leaves it alone)");
        plugin.OnLogout();
        Check.Eq(plugin.FellowshipLeaderId(), 0u, "after a logout nothing is kept: the next login's events say");
        plugin.NoteFellowshipEvent(GameEventType.FellowshipFullUpdate, FullUpdate(0x50000006, (0x50000006, "Fellow Leader"), (0x50000005, "Fellow Tester")));
        plugin.NoteFellowshipEvent(GameEventType.FellowshipQuit, BitConverter.GetBytes(0x50000005u));
        Check.Eq(plugin.FellowshipLeaderId(), 0u, "we quit: no leader");
    }

    /// <summary>A 0x02BE body as the server sends it: the fellows table, name, leader, four flags, empty departed and lock tables.</summary>
    private static byte[] FullUpdate(uint leader, params (uint Id, string Name)[] members)
    {
        var b = new List<byte>();
        void U16(int v) => b.AddRange(BitConverter.GetBytes((ushort)v));
        void U32(uint v) => b.AddRange(BitConverter.GetBytes(v));
        void Str(string s) { byte[] e = System.Text.Encoding.Latin1.GetBytes(s); U16(e.Length); b.AddRange(e); for (int i = (4 - ((2 + e.Length) & 3)) & 3; i > 0; i--) b.Add(0); }
        U16(members.Length); U16(16);
        foreach (var (id, name) in members) { U32(id); for (int i = 0; i < 9; i++) U32(100); U32(1); Str(name); }
        Str("Fellows"); U32(leader); U32(1); U32(1); U32(1); U32(0);
        U16(0); U16(0); U16(0); U16(0);
        return b.ToArray();
    }

    private static (BuffManager B, LegacyUiSettings S, PlayerVitalsCache V) Rig(Action<LegacyUiSettings>? set = null)
    {
        FakeHost.Reset();
        FakeHost.WeaponCalls = true;
        FakeHost.CombatModeValue = CombatMode.Magic;
        foreach (var row in SpellTable.Rows) FakeHost.Spellbook.Add((uint)row.Id);
        FakeHost.Skills[(Player, STypeLife)] = (400, 2);
        FakeHost.Positions[Player] = Me0;
        var host = FakeHost.Create(Player);
        var s = new LegacyUiSettings { IsMacroRunning = true, HealAt = 0, TopOffHP = 0, EmergencyHealAt = 0, StaminaToHealthAt = 0,
                                       GetManaAt = 0, TopOffMana = 0, RestamAt = 0, TopOffStam = 0, UsePotions = false,
                                       HealOthersAt = 50, RestamOthersAt = 40, InfuseOthersAt = 30 };
        set?.Invoke(s);
        var skills = new CharacterSkills(host);
        skills.SetPlayerId(Player);
        var sm = new SpellManager(host, s);
        sm.InitializeNatively();
        sm.SetCharacterSkills(skills);
        var v = new PlayerVitalsCache { MaxHealth = 500, CurrentHealth = 500, MaxStamina = 500, CurrentStamina = 500, MaxMana = 500, CurrentMana = 500 };
        var b = new BuffManager(host, s, sm, v) { InCombatOverride = () => false };
        b.SetCharacterSkills(skills);
        b.SetWorldObjectCache(FakeHost.MakeCache(host, Player, Array.Empty<uint>()));
        return (b, s, v);
    }

    private static void Member(BuffManager b, uint id, string name, int hpPct, int stPct = 100, int mnPct = 100, float dx = 5f, bool visible = true)
    {
        if (visible) FakeHost.Positions[id] = (Me0.Cell, Me0.X + dx, Me0.Y, Me0.Z);
        b.Fellows.Update(id, name, 400, 400, 400, (uint)(hpPct * 4), (uint)(stPct * 4), (uint)(mnPct * 4), RynthClock.Now);
    }

    // The spell's name: the test spell table's families are not the game's numbers.
    private static string NameOf(int spellId) => SpellTableStub.GetById(spellId)?.Name ?? $"id {spellId}";
    private static bool Is(int spellId, string baseName, string lore) =>
        NameOf(spellId) is string n && (n.StartsWith(baseName + " ", StringComparison.Ordinal) || n == "Incantation of " + baseName || n == lore);

    private static void OffByDefaultThenHeals()
    {
        Check.False(new LegacyUiSettings().HealOthersOn, "Heal Others is off in a new profile");
        var r = Rig();
        Member(r.B, Bob, "Bob", 30);
        Check.False(r.B.WantsVitalRecharge, "off: a member at 30% doesn't take the tick");
        Check.False(r.B.CheckOthersVitals(), "off: no step");
        Check.Eq(FakeHost.Casts.Count, 0, "off: nothing cast");

        r.S.HealOthersOn = true;
        Check.True(r.B.WantsVitalRecharge, "on: a member under Heal Others At takes the tick");
        Check.True(r.B.CheckOthersVitals(), "on: the step acts");
        Check.Eq(FakeHost.Casts.Count, 1, "one cast");
        Check.Eq(FakeHost.Casts[0].Target, Bob, "at Bob, not ourselves");
        Check.True(Is(FakeHost.Casts[0].SpellId, "Heal Other", "Adja's Gift"), "a Heal Other: " + NameOf(FakeHost.Casts[0].SpellId));
        Check.Eq(r.B.HealOthersCasts, 1, "counted");
        Check.Eq(r.B.BuffingLabel, BuffManager.LabelHealOthers, "the dashboard says Healing others while it is in flight");
    }

    private static void HeldUntilUpdate()
    {
        var r = Rig(s => s.HealOthersOn = true);
        Member(r.B, Bob, "Bob", 30);
        Check.True(r.B.CheckOthersVitals(), "first cast");
        Check.False(r.B.WantsHealOthersNow(), "held: Bob's 30% is from before the cast");
        Check.False(r.B.CheckOthersVitals(), "held: no second cast at the old number");
        Check.Eq(FakeHost.Casts.Count, 1, "still one cast");

        // The server sends Bob again (still low, e.g. the heal was resisted or he took more damage).
        System.Threading.Thread.Sleep(5);
        Member(r.B, Bob, "Bob", 35);
        Check.True(r.B.CheckOthersVitals(), "a fresh update under the line: cast again");
        Check.Eq(FakeHost.Casts.Count, 2, "two casts");

        System.Threading.Thread.Sleep(5);
        Member(r.B, Bob, "Bob", 90);
        Check.False(r.B.CheckOthersVitals(), "healed over the line: nothing");
    }

    private static void RangeSightDeadSelf()
    {
        var r = Rig(s => { s.HealOthersOn = true; s.HealOthersRange = 30; });
        Member(r.B, Bob, "Bob", 30, dx: 45f);
        Check.False(r.B.CheckOthersVitals(), "45 m with a 30 m range: left alone");
        r.S.HealOthersRange = 60;
        Check.True(r.B.CheckOthersVitals(), "range 60: healed");

        var r2 = Rig(s => s.HealOthersOn = true);
        Member(r2.B, Bob, "Bob", 30, visible: false);
        Check.False(r2.B.CheckOthersVitals(), "no position (out of sight): left alone");

        var r3 = Rig(s => s.HealOthersOn = true);
        Member(r3.B, Bob, "Bob", 0);
        Check.False(r3.B.CheckOthersVitals(), "dead (health 0): left alone");

        var r4 = Rig(s => s.HealOthersOn = true);
        Member(r4.B, Player, "Me", 10, dx: 0f);
        Check.False(r4.B.CheckOthersVitals(), "ourselves in the book: our own vitals step's job");
        Check.Eq(FakeHost.Casts.Count, 0, "nothing cast");
    }

    private static void Order()
    {
        var r = Rig(s => s.HealOthersOn = true);
        Member(r.B, Bob, "Bob", 45, stPct: 10);
        Member(r.B, Ann, "Ann", 20);
        Check.True(r.B.CheckOthersVitals(), "first step");
        Check.Eq(FakeHost.Casts[0].Target, Ann, "Ann at 20% health before Bob at 45%");
        Check.True(r.B.CheckOthersVitals(), "second step");
        Check.Eq(FakeHost.Casts[1].Target, Bob, "then Bob's health (45% under 50%)");
        Check.True(Is(FakeHost.Casts[1].SpellId, "Heal Other", "Adja's Gift"), "health before his 10% stamina: " + NameOf(FakeHost.Casts[1].SpellId));

        var st = Rig(s => s.HealOthersOn = true);
        Member(st.B, Bob, "Bob", 90, stPct: 10);
        Check.True(st.B.CheckOthersVitals(), "stamina step");
        Check.True(Is(FakeHost.Casts[0].SpellId, "Revitalize Other", "Replenish"), "Revitalize Other: " + NameOf(FakeHost.Casts[0].SpellId));

        var mn = Rig(s => { s.HealOthersOn = true; s.InfuseOthersMinOwnMana = 50; });
        Member(mn.B, Bob, "Bob", 90, mnPct: 10);
        mn.V.CurrentMana = 200;   // 40%: not over 50
        Check.False(mn.B.CheckOthersVitals(), "our mana 40% is under the floor: no infuse");
        mn.V.CurrentMana = 400;   // 80%
        Check.True(mn.B.CheckOthersVitals(), "our mana 80%: infuse");
        Check.True(Is(FakeHost.Casts[0].SpellId, "Infuse Mana Other", "Gift of Essence"), "Infuse Mana Other: " + NameOf(FakeHost.Casts[0].SpellId));

        var off = Rig(s => { s.HealOthersOn = true; s.RestamOthersAt = 0; });
        Member(off.B, Bob, "Bob", 90, stPct: 5);
        Check.False(off.B.CheckOthersVitals(), "Re-stam Others At 0: stamina never helped");
    }

    private static void NothingCastableBacksOff()
    {
        var r = Rig(s => s.HealOthersOn = true);
        BuffManager.ManaCostOverride = id => 10;   // every level costs 10 (FakeHost.Reset sets it back)
        r.V.CurrentMana = 5;                       // so no level is payable
        Member(r.B, Bob, "Bob", 30);
        bool acted = r.B.CheckOthersVitals();
        Check.False(acted, "nothing castable: not handled");
        Check.Eq(FakeHost.Casts.Count, 0, "nothing cast");
        Check.False(r.B.WantsHealOthersNow(), "backed off: the tick is not held");
        Check.True(r.B.HealOthersStatus().Contains("Bob"), "status names the member");
    }

    private static void SettingsLoad()
    {
        var old = JsonSerializer.Deserialize("{\"HealOthersAt\":45}", RynthAiJsonContext.Default.LegacyUiSettings)!;
        Check.True(!old.HealOthersOn && old.HealOthersAt == 45 && old.HealOthersRange == 30 && old.InfuseOthersMinOwnMana == 50,
            "an old profile: off, its line kept, range 30, mana floor 50");
        var on = JsonSerializer.Deserialize("{\"HealOthersOn\":true,\"HealOthersRange\":40,\"InfuseOthersMinOwnMana\":70}", RynthAiJsonContext.Default.LegacyUiSettings)!;
        Check.True(on.HealOthersOn && on.HealOthersRange == 40 && on.InfuseOthersMinOwnMana == 70, "saved values load");
        var bridge = new SettingsBridgePayload();
        Check.True(bridge.HealOthersOn == null && bridge.HealOthersRange == null && bridge.InfuseOthersMinOwnMana == null,
            "settings bridge: absent (unchanged) by default, for an engine without the controls");
    }

    private static void Book()
    {
        var book = new FellowVitalsBook();
        var now = DateTime.UtcNow;
        book.SetAll(new[] { (Bob, "Bob", 400u, 400u, 400u, 100u, 400u, 400u), (Ann, "Ann", 400u, 400u, 400u, 400u, 400u, 400u) }, now);
        Check.Eq(book.Count, 2, "full update: two members");
        Check.True(book.TryGet(Bob, out var bob) && bob.Pct(FellowVital.Health) == 25, "Bob at 25%");
        book.SetAll(new[] { (Ann, "Ann", 400u, 400u, 400u, 400u, 400u, 400u) }, now);
        Check.Eq(book.Count, 1, "a full update without Bob drops him");
        book.Update(Bob, "", 400, 400, 400, 200, 400, 400, now);
        Check.True(book.TryGet(Bob, out bob) && bob.Pct(FellowVital.Health) == 50 && bob.Name == "", "a member update adds him back");
        book.Remove(Bob);
        Check.Eq(book.Count, 1, "quit: gone");
        book.Clear();
        Check.Eq(book.Count, 0, "disband: empty");
    }

    private static void Heartbeat()
    {
        var r = Rig(s => { s.HealOthersOn = true; s.HealAt = 60; s.TopOffHP = 60; s.EnableBuffing = false; });   // out of a fight the Top Off HP line counts
        Member(r.B, Bob, "Bob", 30);
        FakeHost.ServerGates = true; FakeHost.LastUseDoneCalls = true;
        r.V.CurrentHealth = 200;   // ours at 40%, under Heal At 60
        r.B.MarkLiveBuffsReadyForTests();
        r.B.OnHeartbeat();
        Check.True(FakeHost.Casts.Count >= 1, "a cast went out: " + r.B.LastBuffSkipReason + " | " + string.Join(" | ", FakeHost.Logs.TakeLast(6)));
        if (FakeHost.Casts.Count == 0) return;
        Check.Eq(FakeHost.Casts[0].Target, Player, "our own heal first");

        var r2 = Rig(s => { s.HealOthersOn = true; s.EnableBuffing = false; });
        FakeHost.ServerGates = true; FakeHost.LastUseDoneCalls = true;
        Member(r2.B, Bob, "Bob", 30);
        r2.B.MarkLiveBuffsReadyForTests();
        r2.B.OnHeartbeat();
        Check.Eq(FakeHost.Casts.Count, 1, "our vitals fine: one cast");
        Check.Eq(FakeHost.Casts.Count > 0 ? FakeHost.Casts[0].Target : 0u, Bob, "at Bob");
    }
}
