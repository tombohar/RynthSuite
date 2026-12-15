using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using RynthCore.Loot;
using RynthCore.Plugin.RynthAi;
using RynthCore.Plugin.RynthAi.LegacyUi;
using RynthCore.Plugin.RynthAi.Vendor;
using RynthCore.PluginSdk;
using RynthCore.RynthAiHostTests.Fakes;
using RynthCore.RynthAiTests.Harness;

namespace RynthCore.RynthAiHostTests.Tests;

// 2026-11-28 (#rynthsuite): "a single item set to keep on an autovendor file makes autovendor not work,
// for mules on DW". A storage vendor (DreamWeave's mule) has buy and sell rates of 0, and everything it
// holds prices at 0 (the engine's VendorRatePolicy, the planner's PlayerPays since fc9c50ce). The
// planner read a price of 0 as UB's "No vendor price found" and ended the session at its first plan,
// before anything was handed over: with one Keep or Keep # rule matching something the vendor held,
// AutoVendor did nothing there. A profile with only Sell rules wanted nothing, so it worked.
//
// Now a vendor that charges nothing prices its items at 0 for real: the vendor's own profile takes the
// Keep items out (buys them for 0) and hands the Sell items over. default.utl takes nothing from such a
// vendor (as it sells nothing to one that pays nothing) and says so. A vendor that does charge and still
// prices an item at 0 is a misread and stops as before.
internal static unsafe class AutoVendorFreeVendorKeepTests
{
    private const uint Player = 0x50000F01;
    private const uint Vendor = 0x70000F01;
    private const uint Listed = 0x70000F02;                     // what the storage vendor holds
    private const uint Tapers = 0x80F00001, Gem = 0x80F00002;   // the player's
    private const uint TypeComp = 0x00001000, TypeGem = 0x00000800;
    private const string NoPrice = "No vendor price found";

    public static void Register(Runner r)
    {
        r.Add("autovendor free vendor: one Keep # rule and a Sell rule: the Keep item is taken out, the Sell item handed over", KeepAndSell);
        r.Add("autovendor free vendor: a profile of a single Keep rule takes the item out (no 'No vendor price found')", SingleKeepOnly);
        r.Add("autovendor free vendor: default.utl takes nothing out of a vendor that charges nothing, and says why", DefaultTakesNothing);
        r.Add("autovendor free vendor: TestMode shows the free buy as the next step", TestModeShowsFreeBuy);
        r.Add("autovendor planner: a vendor that charges nothing buys for 0 with no money; one that charges and prices 0 stops (UB)", PlannerFreePrice);
    }

    // ── The fake storage vendor ───────────────────────────────────────────────

    private static float _buyRate, _sellRate;
    private static int _listedAmount;
    private static uint _lastRequest;
    private static readonly List<(uint Id, int Amount)[]> Buys = new();
    private static readonly List<uint[]> Sells = new();

    private static void Configure(ref RynthCoreApiNative api)
    {
        api.Version = Math.Max(api.Version, 82u);
        api.GetVendorInfoFn        = (IntPtr)(delegate* unmanaged[Cdecl]<VendorInfoNative*, int>)&GetVendorInfo;
        api.GetVendorItemsFn       = (IntPtr)(delegate* unmanaged[Cdecl]<VendorItemNative*, int, int>)&GetVendorItems;
        api.VendorBuyFn            = (IntPtr)(delegate* unmanaged[Cdecl]<uint, VendorTradeEntryNative*, int, uint>)&VendorBuy;
        api.VendorSellFn           = (IntPtr)(delegate* unmanaged[Cdecl]<uint, uint*, int, uint>)&VendorSell;
        api.GetVendorTradeStatusFn = (IntPtr)(delegate* unmanaged[Cdecl]<VendorTradeStatusNative*, int>)&GetVendorTradeStatus;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static int GetVendorInfo(VendorInfoNative* info)
    {
        *info = default;
        info->VendorId = Vendor;
        info->ItemTypes = TypeComp | TypeGem;
        info->MaxValue = 1_000_000;
        info->BuyRate = _buyRate;
        info->SellRate = _sellRate;
        info->PlayerCoins = 0;   // a mule character carries no pyreals
        info->ItemCount = 1;
        info->Flags = 1;         // trading available
        byte[] name = Encoding.ASCII.GetBytes("Storage Vendor");
        for (int i = 0; i < name.Length; i++) info->Name[i] = name[i];
        return 1;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static int GetVendorItems(VendorItemNative* items, int max)
    {
        if (_listedAmount <= 0) return 0;
        if (items == null || max < 1) return 1;
        items[0] = default;
        items[0].ObjectId = Listed;
        items[0].ItemType = TypeComp;
        items[0].Amount = _listedAmount;   // a stored stack: limited
        items[0].StackSize = _listedAmount;
        items[0].MaxStackSize = 5000;
        items[0].Value = 100 * _listedAmount;
        items[0].UnitValue = 100;
        // The engine's price: 0 at a sell rate of 0 (VendorRatePolicy), else ACE's.
        items[0].UnitPrice = _sellRate == 0f ? 0 : (int)Math.Ceiling(100 * _sellRate - 0.1);
        items[0].Flags = 2;   // stackable, not unlimited
        byte[] name = Encoding.ASCII.GetBytes("Prismatic Taper");
        for (int i = 0; i < name.Length; i++) items[0].Name[i] = name[i];
        return 1;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static uint VendorBuy(uint vendor, VendorTradeEntryNative* entries, int count)
    {
        var list = new (uint, int)[count];
        for (int i = 0; i < count; i++) list[i] = (entries[i].ObjectId, entries[i].Amount);
        Buys.Add(list);
        // The vendor hands the units over: they join the player's stack.
        foreach (var (id, amount) in list)
            if (id == Listed) { _listedAmount -= amount; SetCount(Tapers, Count(Tapers) + amount, 100); }
        return ++_lastRequest;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static uint VendorSell(uint vendor, uint* ids, int count)
    {
        var list = new uint[count];
        for (int i = 0; i < count; i++) list[i] = ids[i];
        Sells.Add(list);
        foreach (uint id in list) { FakeHost.Containers.Remove(id); FakeHost.Names.Remove(id); }
        return ++_lastRequest;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static int GetVendorTradeStatus(VendorTradeStatusNative* status)
    {
        *status = default;
        if (_lastRequest == 0) return 0;
        status->RequestId = _lastRequest;
        status->State = (int)VendorTradeState.Done;
        status->Result = (int)VendorTradeResult.Accepted;
        status->VendorId = Vendor;
        return 1;
    }

    // ── World ─────────────────────────────────────────────────────────────────

    // The Keep # rule as "Add to loot profile" writes it: object class and exact name.
    private const string KeepTapers = "Keep 50 Prismatic Taper\r\n\r\n0;10;7;1\r\n50\r\n4\r\n12\r\n24\r\n^Prismatic Taper$\r\n1\r\n";
    private const string KeepAllTapers = "Keep Prismatic Taper\r\n\r\n0;1;7;1\r\n4\r\n12\r\n24\r\n^Prismatic Taper$\r\n1\r\n";
    private const string SellGem = "S: Amethyst\r\n\r\n0;3;1\r\n16\r\n^Amethyst$\r\n1\r\n";

    private static long _now;
    private static readonly FieldInfo ScanAt = typeof(WorldObjectCache).GetField("_lastDirectInventoryScan", BindingFlags.Instance | BindingFlags.NonPublic)!;

    private static void SetCount(uint id, int count, int unitValue)
    {
        FakeHost.Ints[(id, 12)] = count;
        FakeHost.Ints[(id, 19)] = count * unitValue;
    }

    private static int Count(uint id) => FakeHost.Ints.TryGetValue((id, 12), out int c) ? c : 0;

    private static void AddItem(uint id, string name, uint type, uint wcid, int count, int unitValue, int max)
    {
        FakeHost.Names[id] = name;
        FakeHost.ItemTypes[id] = type;
        FakeHost.Wcids[id] = wcid;
        FakeHost.Containers[id] = Player;
        SetCount(id, count, unitValue);
        FakeHost.Ints[(id, 11)] = max;
        FakeHost.Appraised.Add(id);
    }

    private sealed class Rig
    {
        public AutoVendorManager M = null!;
        public WorldObjectCache Cache = null!;
        public LegacyUiSettings Settings = null!;
    }

    /// <summary>A storage vendor holding 200 tapers; the player has 20 tapers and one Amethyst, no pyreals.</summary>
    private static Rig World(string profileFile, string rules, int ruleCount, float buy = 0f, float sell = 0f, bool testMode = false)
    {
        FakeHost.Reset();
        Buys.Clear(); Sells.Clear();
        _lastRequest = 0;
        _buyRate = buy; _sellRate = sell;
        _listedAmount = 200;
        FakeHost.WeaponCalls = true;    // RequestId, HasAppraisalData
        FakeHost.ContentsCalls = true;  // the pack walk
        FakeHost.Names[Player] = "Test Mule";
        FakeHost.Names[Vendor] = "Storage Vendor";
        AddItem(Tapers, "Prismatic Taper", TypeComp, 20631, 20, 100, 5000);
        AddItem(Gem, "Amethyst", TypeGem, 2413, 1, 100, 1);
        FakeHost.ConfigureApi = Configure;
        RynthCoreHost host = FakeHost.Create(Player);

        string root = Path.Combine(Program.TempRoot, "avfree-" + Guid.NewGuid().ToString("N")[..8]);
        string main = Path.Combine(root, "AutoVendor");
        string charDir = Path.Combine(root, "Char");
        Directory.CreateDirectory(main);
        Directory.CreateDirectory(Path.Combine(charDir, AutoVendorManager.ProfileSubfolder));
        AutoVendorManager.MainProfileDirOverride = main;
        string dir = profileFile == "default.utl" ? main : Path.Combine(charDir, AutoVendorManager.ProfileSubfolder);
        File.WriteAllText(Path.Combine(dir, profileFile), $"UTL\r\n1\r\n{ruleCount}\r\n" + rules);

        var rig = new Rig();
        rig.Cache = new WorldObjectCache(host);
        rig.Cache.SetPlayerId(Player);
        rig.Settings = new LegacyUiSettings
        {
            AutoVendorEnabled = true, AutoVendorEnableBuying = true, AutoVendorEnableSelling = true,
            AutoVendorTestMode = testMode, AutoVendorShowMerchantInfo = false,
        };
        rig.M = new AutoVendorManager(host, rig.Settings, rig.Cache, Player, () => charDir);
        return rig;
    }

    private static void Run(Rig rig, int ticks, long stepMs = 100)
    {
        for (int i = 0; i < ticks; i++)
        {
            _now += stepMs;
            ScanAt.SetValue(rig.Cache, DateTime.MinValue);
            rig.M.Tick(0);
        }
    }

    private static void Scoped(Action body)
    {
        var oldClock = AutoVendorManager.Clock;
        string? oldDir = AutoVendorManager.MainProfileDirOverride;
        _now = 70_000_000;
        AutoVendorManager.Clock = () => _now;
        try { body(); }
        finally { AutoVendorManager.Clock = oldClock; AutoVendorManager.MainProfileDirOverride = oldDir; FakeHost.ConfigureApi = null; }
    }

    private static bool Logged(string text) => FakeHost.Logs.Any(l => l.Contains(text, StringComparison.Ordinal));
    private static bool Said(string text) => FakeHost.Chat.Any(l => l.Contains(text, StringComparison.Ordinal));
    private static string AllLogs() => string.Join(" / ", FakeHost.Logs.Where(l => l.Contains("AutoVendor", StringComparison.Ordinal)));

    // ── Tests ─────────────────────────────────────────────────────────────────

    private static void KeepAndSell() => Scoped(() =>
    {
        var rig = World("Storage Vendor.utl", KeepTapers + SellGem, 2);
        rig.M.OnVendorOpen(Vendor);
        Run(rig, 40);

        Check.False(Logged(NoPrice), "no 'No vendor price found' stop: " + AllLogs());
        Check.Eq(Buys.Count, 1, "one buy (a withdrawal): " + AllLogs());
        Check.True(Buys.Count > 0 && Buys[0].SequenceEqual(new[] { (Listed, 30) }), "30 tapers: Keep # 50, 20 carried");
        Check.Eq(Count(Tapers), 50, "the player has 50 tapers");
        Check.Eq(Sells.Count, 1, "one sale (a deposit)");
        Check.True(Sells.Count > 0 && Sells[0].SequenceEqual(new[] { Gem }), "the Amethyst the Sell rule takes");
        Check.True(Logged("AutoVendor finished: Storage Vendor"), "the session ends normally");
        Check.False(Logged("AutoVendor Fatal"), "no Fatal at all");
    });

    private static void SingleKeepOnly() => Scoped(() =>
    {
        var rig = World("Storage Vendor.utl", KeepAllTapers, 1);
        rig.M.OnVendorOpen(Vendor);
        Run(rig, 40);

        Check.False(Logged(NoPrice), "no 'No vendor price found' stop: " + AllLogs());
        Check.Eq(Buys.Count, 1, "the Keep rule takes the stored tapers out: " + AllLogs());
        Check.True(Buys.Count > 0 && Buys[0].SequenceEqual(new[] { (Listed, 200) }), "all 200 stored (Keep is 'as many as you can')");
        Check.Eq(Count(Tapers), 220, "20 + 200");
        Check.Eq(Sells.Count, 0, "no Sell rule: nothing handed over");
        Check.True(Logged("AutoVendor finished: Storage Vendor"), "the session ends once the vendor holds none");
    });

    private static void DefaultTakesNothing() => Scoped(() =>
    {
        var rig = World("default.utl", KeepTapers + SellGem, 2);
        rig.M.OnVendorOpen(Vendor);
        Run(rig, 40);

        Check.False(Logged(NoPrice), "no 'No vendor price found' stop: " + AllLogs());
        Check.Eq(Buys.Count, 0, "default.utl takes nothing out of a vendor that charges nothing");
        Check.Eq(Sells.Count, 0, "and hands nothing to one that pays nothing (as before)");
        Check.True(Said("charges nothing") && Said("Storage Vendor.utl"), "chat says why and names the profile to make: " + string.Join(" / ", FakeHost.Chat));
        Check.Eq(FakeHost.Chat.Count(c => c.Contains("charges nothing", StringComparison.Ordinal)), 1, "said once");
        Check.True(Logged("AutoVendor finished: Storage Vendor"), "the session ends normally");
    });

    private static void TestModeShowsFreeBuy() => Scoped(() =>
    {
        var rig = World("Storage Vendor.utl", KeepTapers + SellGem, 2, testMode: true);
        rig.M.OnVendorOpen(Vendor);
        Run(rig, 10);

        Check.True(Said("TestMode is on"), "the TestMode session ran: " + string.Join(" / ", FakeHost.Chat));
        Check.True(Said("Prismatic Taper * 30"), "the buy list shows 30 tapers");
        Check.True(Said("Next step: buy 30x Prismatic Taper"), "the next step is the free buy, not a Fatal: " + string.Join(" / ", FakeHost.Chat));
        Check.Eq(Buys.Count + Sells.Count, 0, "TestMode trades nothing");
    });

    private static Listing Taper(int amount, int unitPrice) => new()
    {
        Id = Listed, Name = "Prismatic Taper", Class = AcObjectClass.SpellComponent, ItemType = TypeComp,
        Amount = amount, StackSize = amount, MaxStackSize = 5000, Value = 100 * amount, UnitPrice = unitPrice,
    };

    private static void PlannerFreePrice()
    {
        var free = new VendorView { Id = Vendor, BuyRate = 0f, SellRate = 0f, ItemTypes = TypeComp, MaxValue = 1_000_000 };
        var broke = new PackState { Funds = 0, FreeMainSlots = 50, FreeContainerSlots = 7 };
        Check.True(AutoVendorPlanner.ChargesNothing(free), "sell rate 0 charges nothing");

        var keepUpTo = new List<BuyWant> { new() { Item = Taper(200, 0), Amount = 30 } };
        VendorPlan p1 = AutoVendorPlanner.PlanNext(free, keepUpTo, new List<SellItem>(), broke);
        Check.Eq(p1.Kind, PlanKind.Buy, "free vendor, no money: a buy, not Fatal (" + p1.Message + ")");
        Check.True(p1.Buys.Count == 1 && p1.Buys[0].Amount == 30, "Keep # 30: 30");
        Check.Eq(p1.Total, 0L, "costs 0");

        var keepAll = new List<BuyWant> { new() { Item = Taper(200, 0), Amount = int.MaxValue } };
        VendorPlan p2 = AutoVendorPlanner.PlanNext(free, keepAll, new List<SellItem>(), broke);
        Check.True(p2.Kind == PlanKind.Buy && p2.Buys[0].Amount == 200, "Keep: everything the vendor holds (" + p2.Kind + ")");

        var full = new PackState { Funds = 0, FreeMainSlots = 1 };
        VendorPlan p3 = AutoVendorPlanner.PlanNext(free, keepUpTo, new List<SellItem>(), full);
        Check.Eq(p3.Kind, PlanKind.Done, "no room: done, not Fatal");
        Check.True(p3.Message.Contains("free main-pack slot", StringComparison.Ordinal), "and says it's the room: " + p3.Message);

        // A vendor that charges, with an item priced 0: a misread, UB's stop stays.
        var shop = new VendorView { Id = Vendor, BuyRate = 0.7f, SellRate = 1.15f, ItemTypes = TypeComp, MaxValue = 1_000_000 };
        var zeroValue = new Listing { Id = Listed, Name = "Broken", Class = AcObjectClass.SpellComponent, ItemType = TypeComp, Amount = -1, Value = 0, UnitPrice = 0 };
        VendorPlan p4 = AutoVendorPlanner.PlanNext(shop, new List<BuyWant> { new() { Item = zeroValue, Amount = 1 } }, new List<SellItem>(), new PackState { Funds = 1000, FreeMainSlots = 50 });
        Check.Eq(p4.Kind, PlanKind.Fatal, "a charging vendor's 0 price is still Fatal");
        Check.True(p4.Message.Contains(NoPrice, StringComparison.Ordinal), "with UB's text");
    }
}
