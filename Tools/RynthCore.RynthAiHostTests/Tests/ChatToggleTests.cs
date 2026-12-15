using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using RynthCore.Plugin.RynthAi;
using RynthCore.Plugin.RynthAi.LegacyUi;
using RynthCore.RynthAiHostTests.Fakes;
using RynthCore.RynthAiTests.Harness;

namespace RynthCore.RynthAiHostTests.Tests;

// Settings > General > Chat Messages (players found RynthAi's chat too busy, 2026-12-08): four
// checkboxes for the routine lines, all on by default. The looting itself is tested with them off
// in LootNothingLineTests; here, the settings and the writer they share.
internal static class ChatToggleTests
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    public static void Register(Runner r)
    {
        r.Add("chat messages: on by default, saved, copied on a profile load, sent to the panel and set by it", Settings);
        r.Add("chat messages: a line that is off goes to the log, not to chat", OffGoesToLog);
    }

    private static bool[] Four(LegacyUiSettings s) => new[] { s.ChatLootPickups, s.ChatLootDetails, s.ChatCasting, s.ChatStatus };

    private static LegacyUiSettings AllOff() => new()
    {
        ChatLootPickups = false, ChatLootDetails = false, ChatCasting = false, ChatStatus = false,
    };

    private static void Settings()
    {
        const string on = "True,True,True,True", off = "False,False,False,False";
        string Read(LegacyUiSettings s) => string.Join(",", Four(s));

        Check.Eq(Read(new LegacyUiSettings()), on, "on by default");
        var old = JsonSerializer.Deserialize("{\"EnableAutostack\":true}", RynthAiJsonContext.Default.LegacyUiSettings)!;
        Check.Eq(Read(old), on, "a profile from before the settings: on");
        var saved = JsonSerializer.Deserialize(
            JsonSerializer.Serialize(AllOff(), RynthAiJsonContext.Default.LegacyUiSettings),
            RynthAiJsonContext.Default.LegacyUiSettings)!;
        Check.Eq(Read(saved), off, "off saves and loads");

        var copy = typeof(LegacyDashboardRenderer).GetMethod("CopySettings", BindingFlags.NonPublic | BindingFlags.Static)!;
        var dst = new LegacyUiSettings();
        copy.Invoke(null, new object[] { AllOff(), dst });
        Check.Eq(Read(dst), off, "a profile switch copies them");

        var s = AllOff();
        var dash = (LegacyDashboardRenderer)RuntimeHelpers.GetUninitializedObject(typeof(LegacyDashboardRenderer));
        typeof(LegacyDashboardRenderer).GetField("_profileLoaded", Any)!.SetValue(dash, true);   // a stand-in with its profile in memory
        typeof(LegacyDashboardRenderer).GetField("_settings", Any)!.SetValue(dash, s);
        typeof(LegacyDashboardRenderer).GetField("_advancedSettingsUi", Any)!.SetValue(dash, new LegacyAdvancedSettingsUi(s));
        var sent = JsonSerializer.Deserialize(dash.BuildSettingsJson(), RynthAiJsonContext.Default.SettingsBridgePayload)!;
        Check.True(sent.ChatLootPickups == false && sent.ChatLootDetails == false && sent.ChatCasting == false && sent.ChatStatus == false,
            "sent to the engine's panel");
        dash.ApplySettingsJson("{\"PatrolOnLogin\":false}");
        Check.Eq(Read(s), off, "an engine save without the fields leaves them");
        dash.ApplySettingsJson("{\"ChatLootPickups\":true,\"ChatCasting\":true}");
        Check.Eq(Read(s), "True,False,True,False", "an engine save sets just what it sends");

        var ms = new LegacyUiSettings();
        var e = ExpressionTests.Engine(settings: ms);
        foreach (string name in new[] { "ChatLootPickups", "ChatLootDetails", "ChatCasting", "ChatStatus" })
        {
            e.Evaluate($"vtsetsetting[{name}, 0]");
            Check.Eq(e.Evaluate($"vtgetsetting[{name}]"), "0", $"metas can turn off {name}");
        }
        Check.Eq(Read(ms), off, "and it takes");
    }

    private static void OffGoesToLog()
    {
        FakeHost.Reset();
        var host = FakeHost.Create();
        RoutineChat.Write(host, show: false, "[RynthAi] Casting: Strength Self I", 5);
        Check.False(FakeHost.Chat.Contains("[RynthAi] Casting: Strength Self I"), "not in chat");
        Check.True(FakeHost.Logs.Contains("[RynthAi] Casting: Strength Self I"), "in the log");
        RoutineChat.Write(host, show: true, "[RynthAi] Casting: Focus Self I", 5);
        Check.True(FakeHost.Chat.Contains("[RynthAi] Casting: Focus Self I"), "on: in chat as before");
    }
}
