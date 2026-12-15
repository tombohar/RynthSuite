using System;
using System.Collections.Concurrent;
using RynthCore.Plugin.RynthQuest.Data;
using RynthCore.Plugin.RynthQuest.Ui;
using RynthCore.Plugin.RynthQuest.Views;
using RynthCore.Plugin.Shared;
using RynthCore.PluginCore;

namespace RynthCore.Plugin.RynthQuest;

/// <summary>
/// RynthQuest (2026-12-02): runs a guide quest's walkthrough. RynthOracle's Guide tab starts a run ("run" over the
/// plugin-command broker, Plugins/Shared/QuestRunMessages.cs); RynthNav walks to each step ("rnav"), RynthAi talks,
/// loots, walks dungeons and hands in ("questloot"); the chat says when a step is done. Its window shows the run;
/// /rq steers it. Nothing runs unless the player starts a run. SilentKelpie's quest runs (Forgejo rynth PR #12, in his
/// RynthOracle), re-implemented as a plugin of their own.
///
/// Everything runs on the plugin pump (OnTick and the queues it drains) except OnChatBarEnter and the broker export,
/// which may run on another thread: they only queue.
/// </summary>
public sealed class RynthQuestPlugin : RynthPluginBase
{
    public const string Version = "0.1.0";
    internal const string Tag = QuestRunControl.OwnTag;
    internal const string WindowKey = "RynthQuest/Run";
    internal const string WindowTitle = "Quest Run";

    private readonly ConcurrentQueue<string> _commands = new();
    private readonly ConcurrentQueue<(string Action, string Value)> _remote = new();
    private readonly UiHost _ui = new();
    private CommandReply? _reply;
    private QuestRunControl? _control;
    private RunView? _view;
    private UiWindow? _window;
    private int _seenRevision = -1;
    private uint _lastOutdoorLandblock;

    public override int Initialize()
    {
        _reply = new CommandReply(Tag, (t, c) => Host.WriteToChat(t, c), t => Host.Log(t));
        _control = new QuestRunControl(
            line => Send("RynthNav", "rnav", line),
            line => Send("RynthAi", "questloot", line),
            t => _reply.Ok(t),
            t => _reply.Fail(t))
        {
            ShowWindow = SetWindow,
            WindowVisible = () => _window?.Visible ?? false,
            NoWindows = !Host.HasUi,
        };
        _view = new RunView(_control)
        {
            OpenGuide = title => Send(QuestRunApi.OraclePlugin, QuestRunApi.ActionGuide, title),
            Fail = t => _reply.Fail(t),
        };
        _control.Spots.Load();
        _ui.Log = msg => Host.Log(msg);
        _window = _ui.Add(new UiWindow(WindowKey, WindowTitle)
        {
            DefaultWidth = 420f, DefaultHeight = 460f, MinWidth = 300f, MinHeight = 160f,
        });
        Host.Log($"{Tag} {Version} initialized. Runs start from RynthOracle's Guide tab; /rq opens the window.");
        return 0;
    }

    private bool Send(string plugin, string action, string value) =>
        Host.HasSendPluginCommand && Host.SendPluginCommand(plugin, action, value);

    private void SetWindow(bool visible)
    {
        if (_window == null) return;
        _window.Visible = visible;
        _window.NeedsPass = true;
    }

    /// <summary>A broker message (RynthPluginApplyRemoteCommand). Any thread; applied on the tick.</summary>
    internal void EnqueueRemote(string action, string value)
    {
        if (QuestRunApi.IsQuestAction(action)) _remote.Enqueue((action, value));
    }

    public override void OnLoginComplete()
    {
        if (_control == null) return;
        _control.InWorld = true;
        _control.StateWanted = true;   // RynthOracle hears there's no run (a reload ended the last one)
        _lastOutdoorLandblock = 0;
        if (_window != null) { _window.Visible = false; _window.NeedsPass = true; }
    }

    public override void OnLogout()
    {
        _control?.OnLogout();
        if (_window != null) { _window.Visible = false; _window.NeedsPass = true; }
        _ui.SubmitEmpty(Host);
    }

    public override void Shutdown()
    {
        try
        {
            // A reload or unload ends the run: RynthNav stops, RynthAi's quest items and loot profile come off.
            if (_control?.Runner.Active == true)
            {
                _control.Runner.Stop("ended (RynthQuest unloaded)");
                Send(QuestRunApi.OraclePlugin, QuestRunApi.ActionQuestRun, _control.State().ToJson());
            }
            _reply?.Flush();
        }
        catch { }
        _ui.SubmitEmpty(Host);
    }

    // ── Chat ────────────────────────────────────────────────────────────────

    // Never eats a line: the run only listens.
    public override void OnChatWindowText(string? text, int chatType, ref int eat) => _control?.OnChat(text);

    // May run on AC's thread: classify and queue only.
    public override void OnChatBarEnter(string? text, ref int eat)
    {
        if (QuestCommandLine.Argument(text) is not string arg) return;
        eat = 1;
        _commands.Enqueue(arg);
    }

    // ── Tick ────────────────────────────────────────────────────────────────

    public override void OnTick()
    {
        if (_control == null) return;
        long now = Environment.TickCount64;
        while (_remote.TryDequeue(out var m)) _control.OnRemote(m.Action, m.Value);
        while (_commands.TryDequeue(out string? cmd)) _control.OnCommand(cmd);
        _control.Runner.Tick();

        if (_control.InWorld) TickWhere();

        if (_control.Runner.Revision != _seenRevision || _control.StateWanted)
        {
            _seenRevision = _control.Runner.Revision;
            _control.StateWanted = false;
            Send(QuestRunApi.OraclePlugin, QuestRunApi.ActionQuestRun, _control.State().ToJson());
            if (_window != null) _window.NeedsPass = true;
        }
        _reply?.Flush();

        if (!Host.HasUi || _window == null || _view == null) return;
        _ui.Poll(Host);
        Record(_window, now, 1000, _view.Draw);
        _ui.Submit(Host, now);
    }

    /// <summary>
    /// In or out of a dungeon, for the run (its dungeon steps). A dungeon is an indoor cell of another landblock than the
    /// one last walked outdoors (a building's rooms are indoor cells of the landblock walked in from), and never the
    /// Town Network (a portal hub on RynthNav's routes). Read while in the world, run or not: a run started inside a
    /// building doesn't take it for a dungeon, and one started in a dungeon knows it is in one.
    /// </summary>
    private void TickWhere()
    {
        if (!Host.HasGetPlayerPose || !Host.TryGetPlayerPose(out uint cell, out _, out _, out _, out _, out _, out _, out _) || cell == 0)
            return;
        (bool inDungeon, uint lb) = Where(cell, ref _lastOutdoorLandblock);
        // Without a run it only notes where the character is, so a run started inside a dungeon knows it.
        _control!.Runner.OnWhere(inDungeon, lb);
    }

    /// <summary>The dungeon test for a cell (see TickWhere); updates the last outdoor landblock. Internal for the tests.</summary>
    internal static (bool InDungeon, uint Landblock) Where(uint cell, ref uint lastOutdoorLandblock)
    {
        uint lb = cell >> 16;
        bool indoor = (cell & 0xFFFF) >= 0x0100;
        if (!indoor) lastOutdoorLandblock = lb;
        return (indoor && lb != QuestRunner.TownNetworkLandblock && lb != lastOutdoorLandblock, lb);
    }

    /// <summary>A pass when one is wanted, or every interval while the window is on screen.</summary>
    private void Record(UiWindow w, long now, long interval, Action<UiWindow> draw)
    {
        bool due = w.NeedsPass || (w.Visible && now >= w.NextPassMs);
        if (!due) return;
        w.NeedsPass = false;
        w.NextPassMs = now + interval;
        w.Begin();
        try
        {
            draw(w);
        }
        catch (Exception ex)
        {
            w.TextWrapped($"Something went wrong drawing this window: {ex.GetType().Name}: {ex.Message}");
            Host.Log($"{Tag} {w.Key} pass failed: {ex}");
        }
        w.End();
    }
}

/// <summary>The /rq chat command line (host-free, for the tests).</summary>
internal static class QuestCommandLine
{
    /// <summary>The argument of an /rq line, its first word lower case and the rest as typed (names keep their case; "" for a bare /rq), or null when it isn't one.</summary>
    public static string? Argument(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        string t = text.Trim();
        if (!t.StartsWith("/rq", StringComparison.OrdinalIgnoreCase) || (t.Length > 3 && !char.IsWhiteSpace(t[3]))) return null;
        if (t.Length <= 3) return "";
        string a = t.Substring(3).Trim();
        int sp = a.IndexOf(' ');
        return sp < 0 ? a.ToLowerInvariant() : a.Substring(0, sp).ToLowerInvariant() + a.Substring(sp);
    }
}
