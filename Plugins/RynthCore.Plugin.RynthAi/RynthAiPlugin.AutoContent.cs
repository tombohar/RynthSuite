using System;
using System.Numerics;
using ImGuiNET;
using RynthCore.Plugin.RynthAi.Diagnostics;
using RynthCore.Plugin.Shared.RynthUi;
using RynthCore.PluginSdk;
using static RynthCore.Plugin.Shared.RynthUi.RynthUi;

namespace RynthCore.Plugin.RynthAi;

// Auto Content (2026-12-08, report R-20261201-172835-d875): one window for what runs by itself, a
// Patrol tab and a Hunt tab. Right-click the dashboard's Patrol or Hunt button opens it on that tab
// (left-click still starts them); /ra autocontent and /ra hunt panel too. The Patrol tab is the
// engine's patrol drawer body (Start patrol, the Dungeon Patrol settings, hazards, saved routes), the
// Hunt tab the controls the Outdoor Hunt window had. A plugin window (API v89, no bar button). On an
// engine without plugin windows, Patrol keeps its drawer and Hunt its own small window.
public sealed partial class RynthAiPlugin
{
    internal const string AutoContentTitle = "Auto Content", AutoContentSurface = "window:autocontent";
    internal const int AutoContentPatrol = 0, AutoContentHunt = 1;

    private volatile int _autoContentTab = AutoContentPatrol;
    private int _autoContentFailures;
    private float _patrolBodyWant;

    /// <summary>The window goes in the sections manifest on an engine with plugin windows (v89).</summary>
    private bool AutoContentWindowWanted => Host.HasUiTheme && Host.HasSetPanelOpen;

    /// <summary>The window is open on <paramref name="tab"/> (the dashboard lights that button). Any thread.</summary>
    internal bool AutoContentShowing(int tab) =>
        _autoContentTab == tab && Host.HasSetPanelOpen && Host.SetPanelOpen(AutoContentTitle, RynthPanelOpen.Ask) == 1;

    /// <summary>
    /// A right-click on Patrol or Hunt: opens the window on <paramref name="tab"/>, switches an open one
    /// to it, and closes one already showing it. False when this engine has no such window.
    /// </summary>
    internal bool ToggleAutoContent(int tab)
    {
        if (!Host.HasSetPanelOpen) return false;
        int open = Host.SetPanelOpen(AutoContentTitle, RynthPanelOpen.Ask);
        if (open < 0) return false;
        bool close = open == 1 && _autoContentTab == tab;
        _autoContentTab = tab;
        Host.SetPanelOpen(AutoContentTitle, close ? RynthPanelOpen.Close : RynthPanelOpen.Open);
        return true;
    }

    /// <summary>"/ra autocontent [patrol|hunt|close]": opens the window (on the tab named). Every form replies.</summary>
    private void HandleAutoContentCommand(string[] parts)
    {
        string arg = parts.Length > 2 ? parts[2].ToLowerInvariant() : "";
        if (arg is not ("" or "patrol" or "hunt" or "close" or "hide"))
        {
            ReplyFail("[RynthAi] Usage: /ra autocontent [patrol|hunt|close]");
            return;
        }
        if (!Host.HasSetPanelOpen) { ReplyFail("[RynthAi] The Auto Content window needs RynthCore with plugin windows (plugin API 89+)."); return; }
        if (arg == "patrol") _autoContentTab = AutoContentPatrol;
        else if (arg == "hunt") _autoContentTab = AutoContentHunt;
        bool hide = arg is "close" or "hide";
        int open = Host.SetPanelOpen(AutoContentTitle, hide ? RynthPanelOpen.Close : RynthPanelOpen.Open);
        if (open < 0) { ReplyFail("[RynthAi] The Auto Content window isn't there yet (RynthCore adds it a few seconds after login). Try again in a moment."); return; }
        ReplyOk(open == 1 ? "[RynthAi] Auto Content window open." : "[RynthAi] Auto Content window closed.");
    }

    // ── The window (render thread) ───────────────────────────────────────

    /// <summary>
    /// RynthPluginRenderEmbed "window:autocontent": the window's body, docked or popped out (the engine's
    /// current context). 1 drawn, 0 not ready, -2 failed (three draws in a row threw).
    /// </summary>
    internal int RenderAutoContent(bool popped, out Vector2 want)
    {
        want = default;
        if (!_initialized || Host.ImGuiContext == IntPtr.Zero) return 0;
        IntPtr previous = ImGui.GetCurrentContext();
        ImGui.SetCurrentContext(EmbedContext());
        try
        {
            want = DrawAutoContent();
            _autoContentFailures = 0;
            return 1;
        }
        catch (Exception ex)
        {
            RynthLog.Exception(LogCat.UI, ex, "RenderAutoContent");
            return ++_autoContentFailures >= 3 ? -2 : 0;
        }
        finally
        {
            ImGui.SetCurrentContext(previous);
        }
    }

    private Vector2 DrawAutoContent()
    {
        float k = Math.Max(0.5f, Font(RynthUiFont.Ui14).FontSize / 14f);
        Vector2 origin = ImGui.GetCursorScreenPos();
        Vector2 size = ImGui.GetContentRegionAvail();
        var want = new Vector2(400 * k, 520 * k);
        if (size.X < 60 || size.Y < 40) return want;
        ImDrawListPtr frame = ImGui.GetWindowDrawList();
        frame.AddRectFilled(origin, origin + size, Background, 4);

        float pad = 8 * k, w = size.X - 2 * pad, tabH = 28 * k, half = (w - 4 * k) / 2f;
        int tab = _autoContentTab;
        using (PushFont(RynthUiFont.UiBold14))
        {
            for (int i = AutoContentPatrol; i <= AutoContentHunt; i++)
            {
                ImGui.SetCursorScreenPos(origin + new Vector2(pad + i * (half + 4 * k), pad));
                bool chosen = tab == i;
                if (chosen) ImGui.PushStyleColor(ImGuiCol.Button, AccentFill);
                if (ImGui.Button(i == AutoContentPatrol ? "Patrol##autotab" : "Hunt##autotab", new Vector2(half, tabH)))
                    _autoContentTab = i;
                if (chosen) ImGui.PopStyleColor();
            }
        }

        Vector2 at = origin + new Vector2(pad, pad + tabH + 6 * k);
        float room = Math.Max(40 * k, origin.Y + size.Y - pad - at.Y);
        ImGui.SetCursorScreenPos(at);
        if (_autoContentTab == AutoContentPatrol) DrawAutoContentPatrol(w, room);
        else DrawAutoContentHunt(w, room, k);

        frame.AddRect(origin, origin + size, Border, 4);
        return want;
    }

    private void DrawAutoContentPatrol(float w, float room)
    {
        // The engine's rows (the patrol drawer's body): a value changed here is saved as it is there.
        float wanted = Host.HasSettingsDrawers ? Host.RenderSettingsDrawer("patrol", w, room) : -1f;
        if (wanted >= 0) { _patrolBodyWant = wanted; return; }
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + w);
        Label("The patrol settings need a newer RynthCore. They are in Settings > Navigation > Dungeon Patrol.", Mute);
        ImGui.PopTextWrapPos();
    }

    private void DrawAutoContentHunt(float w, float room, float k)
    {
        var s = _dashboard?.Settings;
        if (s == null) { Label("The hunt settings load once you are in the world.", Mute); return; }
        ImGui.BeginChild("##autohunt", new Vector2(w, room), ImGuiChildFlags.None, ImGuiWindowFlags.NoBackground);
        try
        {
            ImGui.PushStyleColor(ImGuiCol.Text, Text);
            using (PushFont(RynthUiFont.Ui14))
                HuntPanelBody(s, k);
            ImGui.PopStyleColor();
        }
        finally { ImGui.EndChild(); }
    }
}
