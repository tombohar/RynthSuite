using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using RynthCore.Plugin.RynthAi;
using RynthCore.Plugin.RynthAi.Huds;
using RynthCore.PluginCore;
using RynthCore.PluginSdk;
using RynthCore.RynthAiHostTests.Fakes;
using RynthCore.RynthAiTests.Harness;

namespace RynthCore.RynthAiHostTests.Tests;

// Auto Content (2026-12-08): one window with a Patrol tab and a Hunt tab, opened by right-clicking the
// dashboard's Patrol or Hunt button, /ra autocontent and /ra hunt panel. The window in the sections
// manifest, open / switch tab / close, the commands, and the old way on an engine without plugin windows.
internal static class AutoContentTests
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    public static void Register(Runner r)
    {
        r.Add("auto content: the window is in the sections manifest without a bar button, and every RynthAi window still fits the engine's 12", Manifest);
        r.Add("auto content: a right-click opens it on its tab, the other button switches tabs, the same button closes it; /ra autocontent and /ra hunt panel", OpenSwitchClose);
        r.Add("auto content: with no plugin windows Patrol keeps its drawer and Hunt its small window", OlderEngine);
    }

    private static bool _open;
    private static readonly List<int> Modes = new();

    // The engine's SetPanelOpen: 0 ask, and it answers whether the panel is open afterwards.
    [System.Runtime.InteropServices.UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    private static unsafe int FakeSetPanelOpen(byte* key, int mode)
    {
        if (System.Runtime.InteropServices.Marshal.PtrToStringUTF8((IntPtr)key) != RynthAiPlugin.AutoContentTitle) return -1;
        Modes.Add(mode);
        if (mode == (int)RynthPanelOpen.Open) _open = true;
        else if (mode == (int)RynthPanelOpen.Close) _open = false;
        else if (mode == (int)RynthPanelOpen.Toggle) _open = !_open;
        return _open ? 1 : 0;
    }

    private static unsafe void PanelApi(ref RynthCoreApiNative api)
    {
        api.Version = Math.Max(api.Version, 89u);
        api.SetPanelOpenFn = (IntPtr)(delegate* unmanaged[Cdecl]<byte*, int, int>)&FakeSetPanelOpen;
    }

    private static void Manifest()
    {
        string without = SectionsManifest.Build(SectionsManifest.Views(), SectionsManifest.OwnSections);
        Check.False(without.Contains("autocontent"), "not asked for: not there");
        string all = SectionsManifest.Build(SectionsManifest.Views(), SectionsManifest.OwnSections, dashboard: true,
            monsterStats: true, timedCommands: true, activeGear: true, acMaps: true,
            commandButtons: true, tradeShop: true, dayNight: true, autoContent: true);
        using var doc = JsonDocument.Parse(all);
        var windows = doc.RootElement.GetProperty("windows").EnumerateArray().ToList();
        Check.True(windows.Count <= 12, "every RynthAi window fits the engine's 12 (" + windows.Count + ")");
        var win = windows.Single(w => w.GetProperty("id").GetString() == "autocontent");
        Check.Eq(win.GetProperty("title").GetString(), RynthAiPlugin.AutoContentTitle, "its title");
        Check.Eq(win.GetProperty("surface").GetString(), RynthAiPlugin.AutoContentSurface, "its surface");
        Check.False(win.GetProperty("bar").GetBoolean(), "no bar button");
    }

    private static RynthAiPlugin Plugin(bool windows)
    {
        FakeHost.Reset();
        Modes.Clear();
        _open = false;
        FakeHost.ConfigureApi = windows ? PanelApi : null;
        FakeHost.Create(0x50000F78);
        var p = new RynthAiPlugin();
        typeof(RynthPluginBase).GetMethod("Attach", Any)!.Invoke(p, new object[] { FakeHost.LastApi });
        return p;
    }

    private static T Call<T>(RynthAiPlugin p, string name, params object[] args) =>
        (T)typeof(RynthAiPlugin).GetMethod(name, Any)!.Invoke(p, args)!;

    private static object Field(RynthAiPlugin p, string name) => typeof(RynthAiPlugin).GetField(name, Any)!.GetValue(p)!;

    private static void OpenSwitchClose()
    {
        try
        {
            RynthAiPlugin p = Plugin(windows: true);
            const int patrol = RynthAiPlugin.AutoContentPatrol, hunt = RynthAiPlugin.AutoContentHunt;

            Check.True(Call<bool>(p, "ToggleAutoContent", patrol), "right-click Patrol is taken");
            Check.True(_open && (int)Field(p, "_autoContentTab") == patrol, "open on Patrol");
            Check.True(Call<bool>(p, "AutoContentShowing", patrol), "Patrol is lit");

            p.ToggleHuntPanel();   // right-click Hunt
            Check.True(_open && (int)Field(p, "_autoContentTab") == hunt, "right-click Hunt switches the open window to Hunt");
            Check.False((bool)Field(p, "_huntPanelOpen"), "no small Hunt window beside it");
            Check.False(Call<bool>(p, "AutoContentShowing", patrol), "Patrol is no longer lit");

            p.ToggleHuntPanel();
            Check.False(_open, "the same button again closes it");

            MethodInfo handle = typeof(RynthAiPlugin).GetMethod("HandleAutoContentCommand", Any)!;
            string Say(string line)
            {
                int before = FakeHost.Chat.Count;
                handle.Invoke(p, new object[] { line.Split(' ', StringSplitOptions.RemoveEmptyEntries) });
                return string.Join(" | ", FakeHost.Chat.Skip(before));
            }
            Check.True(Say("/ra autocontent").Contains("Auto Content window open"), "/ra autocontent opens it");
            Check.Eq(Modes.Last(), (int)RynthPanelOpen.Open, "(open, not toggle: Find a Feature's Open button runs it)");
            Check.True(Say("/ra autocontent patrol").Contains("window open"), "/ra autocontent patrol");
            Check.Eq((int)Field(p, "_autoContentTab"), patrol, "on Patrol");
            Check.True(Say("/ra autocontent close").Contains("window closed"), "close");
            Check.True(Say("/ra autocontent frobnicate").Contains("Usage: /ra autocontent"), "an unknown word gives the usage");
        }
        finally { FakeHost.ConfigureApi = null; }
    }

    private static void OlderEngine()
    {
        try
        {
            RynthAiPlugin p = Plugin(windows: false);
            Check.False(Call<bool>(p, "ToggleAutoContent", RynthAiPlugin.AutoContentPatrol), "Patrol falls back to its drawer");
            p.ToggleHuntPanel();
            Check.True((bool)Field(p, "_huntPanelOpen"), "Hunt opens its small window");
        }
        finally { FakeHost.ConfigureApi = null; }
    }
}
