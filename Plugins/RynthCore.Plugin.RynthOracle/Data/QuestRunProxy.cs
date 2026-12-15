// The Guide tab's quest runs (2026-12-02), run by the RynthQuest plugin. This side sends RynthQuest the quest, the step,
// the player's society and the quest's stamps the character holds ("run"), the stamps again whenever the flags or the
// session's stamps change during the run ("stamps"), and "stop"; RynthQuest answers with where the run stands
// ("questrun"), which the Guide tab shows. The messages: Plugins/Shared/QuestRunMessages.cs. SilentKelpie's "Run this
// quest" (Forgejo rynth PR #12) ran inside RynthOracle; re-implemented with the run in its own plugin.
// Pump thread only. Host-free (a sender is handed in): the tests drive it.
using System;
using System.Collections.Generic;
using RynthCore.Plugin.Shared;

namespace RynthCore.Plugin.RynthOracle.Data;

internal sealed class QuestRunProxy : IGuideQuestRunner
{
    internal const string NotLoaded = "RynthQuest isn't loaded: add it from the launcher's Available plugins (it runs the quests).";

    private readonly OracleContext _c;
    private readonly Func<string, string, bool> _send;
    private GuideQuest? _started;                 // the quest this side last asked RynthQuest to run
    private QuestRunState _state = new();
    private int _seenFlags = -1, _seenSession = -1;
    private string _sentStamps = "";

    /// <summary>The player's society ("Celestial Hand", "Eldrytch Web", "Radiant Blood"), "" none.</summary>
    public Func<string> Society = () => "";
    /// <summary>The guide's quest of a title (a run RynthQuest had before RynthOracle loaded), or null.</summary>
    public Func<string, GuideQuest?> Find = _ => null;

    /// <param name="c">The context: the flags, the session's stamps, whether in the world.</param>
    /// <param name="send">Sends RynthQuest an (action, value); false when RynthQuest isn't loaded.</param>
    public QuestRunProxy(OracleContext c, Func<string, string, bool> send)
    {
        _c = c;
        _send = send;
    }

    /// <summary>Goes up whenever the run's state changes (the Guide tab redraws).</summary>
    public int Revision { get; private set; }

    public QuestRunState State => _state;

    public GuideQuest? Running => !_state.Active ? null
        : _started != null && SameTitle(_started.Title, _state.Title) ? _started
        : Find(_state.Title);

    public bool IsRunning(GuideQuest q) => _state.Active && SameTitle(q.Title, _state.Title);

    public int Step => _state.Active ? _state.Step : -1;

    public int Steps => _state.Active ? _state.Steps : 0;

    public string Note => _state.Active ? _state.Note : "";

    public string Start(GuideQuest q, int fromStep) => Send(q, fromStep, handIn: false);

    public string StartHandIn(GuideQuest q) => Send(q, -1, handIn: true);

    private string Send(GuideQuest q, int fromStep, bool handIn)
    {
        if (!_c.InWorld) return "Log in first: a quest run starts in the world.";
        if (q.Steps.Count == 0) return "The guide has no steps for this quest, so there's nothing to run.";
        List<string> held = Held(q);
        var r = new QuestRunRequest { Quest = q, FromStep = fromStep, Society = Society(), Stamps = held, HandIn = handIn };
        if (!_send(QuestRunApi.ActionRun, r.ToJson())) return NotLoaded;
        _started = q;
        _sentStamps = string.Join("\n", held);
        _seenFlags = _c.Flags.Revision;
        _seenSession = _c.SessionStampRevision;
        return handIn
            ? $"RynthQuest goes to hand {q.Title} in: RynthNav to the person, RynthAi gives them the quest's items."
            : $"RynthQuest runs {q.Title}: RynthNav walks the steps, RynthAi talks, loots and hands in. Its Quest Run window follows along (/rq).";
    }

    public void GoTo(int step)
    {
        if (_state.Active && step >= 0) _send(QuestRunApi.ActionStep, step.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    public void Stop()
    {
        _send(QuestRunApi.ActionStop, "");
    }

    /// <summary>Opens RynthQuest's window; false when RynthQuest isn't loaded.</summary>
    public bool ShowWindow() => _send(QuestRunApi.ActionShow, "");

    /// <summary>Asks RynthQuest where its run stands (login, a reload): it answers with "questrun".</summary>
    public void AskState() => _send(QuestRunApi.ActionState, "");

    /// <summary>RynthQuest's "questrun".</summary>
    public void OnState(string? json)
    {
        if (QuestRunState.Parse(json) is not QuestRunState s) return;
        if (s.Active == _state.Active && s.Title == _state.Title && s.Step == _state.Step && s.Steps == _state.Steps && s.Note == _state.Note)
            return;
        if (!s.Active) _started = null;
        _state = s;
        Revision++;
    }

    /// <summary>Logout: no run (RynthQuest ends its own).</summary>
    public void Reset()
    {
        _started = null;
        _sentStamps = "";
        if (_state.Active) Revision++;
        _state = new QuestRunState();
    }

    /// <summary>
    /// During a run: the quest's stamps the character holds, sent again when the flags (a /myquests read) or the
    /// session's stamps changed them.
    /// </summary>
    public void Tick()
    {
        if (!_state.Active) return;
        if (_c.Flags.Revision == _seenFlags && _c.SessionStampRevision == _seenSession) return;
        _seenFlags = _c.Flags.Revision;
        _seenSession = _c.SessionStampRevision;
        if (Running is not GuideQuest q) return;
        List<string> held = Held(q);
        string key = string.Join("\n", held);
        if (key == _sentStamps) return;
        if (_send(QuestRunApi.ActionStamps, new QuestRunStamps { Title = q.Title, Stamps = held }.ToJson())) _sentStamps = key;
    }

    /// <summary>The quest's stamps that count as done now (as the guide writes them).</summary>
    internal List<string> Held(GuideQuest q)
    {
        var held = new List<string>();
        foreach (string st in q.AllStamps())
            if (_c.Progress.StateOf(q, st, _c.UtcNow) == StampState.Done) held.Add(st);
        return held;
    }

    private static bool SameTitle(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
