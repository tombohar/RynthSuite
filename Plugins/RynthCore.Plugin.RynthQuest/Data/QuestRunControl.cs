// What RynthQuest does with RynthOracle's messages and the player's /rq commands (2026-12-02): starts, steers and stops
// the one quest run (QuestRunner), keeps the run's held stamps as RynthOracle last sent them, and says what happened.
// Host-free: the plugin hands it the broker's and chat's text and gives it its senders; the tests drive it the same way.
using System;
using System.Collections.Generic;
using System.Globalization;
using RynthCore.Plugin.Shared;

namespace RynthCore.Plugin.RynthQuest.Data;

internal sealed class QuestRunControl
{
    /// <summary>/rq help.</summary>
    internal const string Help =
        "/rq: the Quest Run window. /rq status, /rq stop, /rq next, /rq back, /rq again, /rq step N, /rq handin (go and hand the quest in), "
        + "/rq handin here (hand the step's items to the person by you). "
        + "/rq hunt [auto|here|coords <c>|dungeon <name>|nav <route>|return <person>] (where a kill task hunts). "
        + "Runs start from RynthOracle's Guide tab (Run this quest).";

    /// <summary>RynthQuest's chat tag (CommandReply's prefix on its own lines).</summary>
    internal const string OwnTag = "[RynthQuest]";

    private readonly Func<string, bool> _ai;
    /// <summary>Where each kill task hunts, by quest title (the plugin loads the file).</summary>
    public readonly KillHuntSpots Spots;
    private readonly Action<string> _ok;
    private readonly Action<string> _fail;
    // The running quest's stamps the character holds (GuideStamp keys), as RynthOracle last sent them.
    private readonly HashSet<string> _held = new(StringComparer.Ordinal);

    public readonly QuestRunner Runner;
    /// <summary>In the world (between login and logout): nothing starts at character select.</summary>
    public bool InWorld;
    /// <summary>RynthOracle asked for the run's state ("state"): the plugin answers on its tick.</summary>
    public bool StateWanted;
    /// <summary>Opens the window (a run started, "show", /rq).</summary>
    public Action<bool> ShowWindow = _ => { };
    /// <summary>The window is on screen (/rq toggles it).</summary>
    public Func<bool> WindowVisible = () => false;
    /// <summary>The engine can't draw plugin windows: /rq says so instead of opening one.</summary>
    public bool NoWindows;

    /// <param name="nav">Sends a RynthNav "rnav" line.</param>
    /// <param name="ai">Sends a RynthAi "questloot" line.</param>
    /// <param name="ok">A line to chat.</param>
    /// <param name="fail">A refusal or problem to chat.</param>
    public QuestRunControl(Func<string, bool> nav, Func<string, bool> ai, Action<string> ok, Action<string> fail, KillHuntSpots? spots = null)
    {
        _ai = ai;
        Spots = spots ?? new KillHuntSpots();
        _ok = ok;
        _fail = fail;
        Runner = new QuestRunner(nav, ai, ok);
    }

    /// <summary>The run's held stamps (GuideStamp keys), for the tests.</summary>
    internal IReadOnlyCollection<string> Held => _held;

    /// <summary>Holds this stamp now (RynthOracle's last "run" or "stamps").</summary>
    public bool Holds(string stamp) => _held.Contains(GuideStamp.Key(stamp));

    /// <summary>Where the run stands, for RynthOracle ("questrun").</summary>
    public QuestRunState State()
    {
        GuideQuest? q = Runner.Quest;
        return new QuestRunState
        {
            Active = q != null,
            Title = q?.Title ?? "",
            Step = q != null ? Runner.Step : -1,
            Steps = q?.Steps.Count ?? 0,
            Note = q != null ? Runner.Note : "",
        };
    }

    // ── RynthOracle's messages ──────────────────────────────────────────────

    /// <summary>A broker message (any action; those that aren't RynthQuest's are ignored). Pump thread.</summary>
    public void OnRemote(string? action, string? value)
    {
        switch (action)
        {
            case QuestRunApi.ActionRun:
                StartFrom(QuestRunRequest.Parse(value));
                break;
            case QuestRunApi.ActionStamps:
                if (QuestRunStamps.Parse(value) is { } st && Runner.Quest is GuideQuest running
                    && (st.Title.Length == 0 || st.Title.Equals(running.Title, StringComparison.OrdinalIgnoreCase)))
                {
                    SetHeld(st.Stamps);
                    Runner.OnFlagsChanged();
                }
                break;
            case QuestRunApi.ActionStep:
                if (Runner.Quest is GuideQuest q && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int step)
                    && step >= 0 && step < q.Steps.Count)
                    Runner.GoTo(step);
                break;
            case QuestRunApi.ActionStop:
                if (Runner.Active) Runner.Stop();
                StateWanted = true;
                break;
            case QuestRunApi.ActionShow:
                ShowWindow(true);
                break;
            case QuestRunApi.ActionState:
                StateWanted = true;
                break;
        }
    }

    private void StartFrom(QuestRunRequest? r)
    {
        StateWanted = true;   // RynthOracle hears the outcome either way
        if (r?.Quest is not GuideQuest q)
        {
            _fail("The quest run request didn't carry a quest (RynthOracle and RynthQuest from different releases?).");
            return;
        }
        if (!InWorld)
        {
            _fail("Log in first: a quest run starts in the world.");
            return;
        }
        if (q.Steps.Count == 0)
        {
            _fail($"{q.Title}: the guide has no steps to run.");
            return;
        }
        SetHeld(r.Stamps);
        var society = new SocietyStanding(r.Society);
        if (r.HandIn)
        {
            if (QuestHandIn.HandInOf(q) is not { } h)
            {
                _fail($"{q.Title}: the guide's steps don't hand anything in, so who takes the items isn't known.");
                return;
            }
            Runner.Start(h.Quest, Holds, loot: false, fromStep: h.Step, society: society, huntSpot: Spots.Get(h.Quest.Title));
        }
        else
        {
            int from = r.FromStep >= 0 && r.FromStep < q.Steps.Count ? r.FromStep : -1;
            Runner.Start(q, Holds, loot: true, fromStep: from, society: society, huntSpot: Spots.Get(q.Title));
        }
        if (Runner.Active) ShowWindow(true);
    }

    private void SetHeld(List<string> stamps)
    {
        _held.Clear();
        foreach (string s in stamps)
        {
            string k = GuideStamp.Key(s);
            if (k.Length > 0) _held.Add(k);
        }
    }

    // ── /rq ─────────────────────────────────────────────────────────────────

    /// <summary>An /rq command, without "/rq" (lower case). Pump thread.</summary>
    public void OnCommand(string arg)
    {
        string a = (arg ?? "").Trim();
        int sp = a.IndexOf(' ');
        string verb = sp < 0 ? a : a.Substring(0, sp);
        string rest = sp < 0 ? "" : a.Substring(sp + 1).Trim();
        switch (verb)
        {
            case "":
            case "show":
            case "window":
                if (NoWindows) { _fail("This RynthCore draws no plugin windows: /rq status tells where the run stands."); return; }
                bool show = verb.Length > 0 || !WindowVisible();
                ShowWindow(show);
                _ok(CommandReply.Shown("Quest Run window", show));
                return;
            case "status":
                _ok(Status());
                return;
            case "help":
            case "?":
                _ok(Help);
                return;
        }
        if (!Runner.Active)
        {
            _fail("No quest run: start one from RynthOracle's Guide tab (Run this quest).");
            return;
        }
        switch (verb)
        {
            case "stop":
                Runner.Stop();
                break;
            case "next":
                Runner.Next();
                _ok(Status());
                break;
            case "back":
                if (Runner.Step <= 0) { _fail("The run is at its first step."); return; }
                Runner.Back();
                _ok(Status());
                break;
            case "again":
                Runner.Again();
                _ok(Status());
                break;
            case "step":
            case "goto":
                if (!int.TryParse(rest, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) || n < 1 || n > Runner.Quest!.Steps.Count)
                {
                    _fail($"/rq step N: a step from 1 to {Runner.Quest!.Steps.Count}.");
                    return;
                }
                Runner.GoTo(n - 1);
                break;
            case "hunt":
                HuntCommand(rest);
                break;
            case "handin":
                if (rest == "here") HandInHere(); else GoHandIn();
                break;
            default:
                _fail($"Unknown /rq command \"{verb}\". {Help}");
                break;
        }
    }

    /// <summary>
    /// "/rq hunt [auto | here | coords 28.5S, 90.9W | dungeon Name | nav Route | return Person]": where the running kill task
    /// hunts (saved by quest title). Nothing says the choice now. It is used from the quest's next kill step (Again on the
    /// step it is on).
    /// </summary>
    public void HuntCommand(string rest)
    {
        GuideQuest? q = Runner.Quest;
        if (q == null) { _fail("No quest run: the hunt spot is set for the quest that is running."); return; }
        rest = (rest ?? "").Trim();
        int sp = rest.IndexOf(' ');
        string word = (sp < 0 ? rest : rest.Substring(0, sp)).ToLowerInvariant();
        string value = sp < 0 ? "" : rest.Substring(sp + 1).Trim();
        KillHuntSpot spot = Spots.Get(q.Title);
        switch (word)
        {
            case "":
                _ok($"Kill hunt spot for {q.Title}: {spot.Summary()}. /rq hunt auto | here | coords <c> | dungeon <name> | nav <route> | return <person>.");
                return;
            case "auto":
                spot.Mode = KillHuntMode.Auto;
                spot.Value = "";
                break;
            case "here":
                spot.Mode = KillHuntMode.HuntHere;
                spot.Value = "";
                break;
            case "coords":
            case "dungeon":
            case "nav":
                if (value.Length == 0) { _fail($"/rq hunt {word} <{(word == "coords" ? "28.5S, 90.9W" : word == "nav" ? "route name" : "dungeon name")}>."); return; }
                if (word == "coords" && !QuestRunner.TrySignedCoords(value, out _, out _)) { _fail("Coordinates like 28.5S, 90.9W."); return; }
                spot.Mode = word == "coords" ? KillHuntMode.Coords : word == "dungeon" ? KillHuntMode.Dungeon : KillHuntMode.NavRoute;
                spot.Value = value;
                break;
            case "return":
                spot.ReturnNpc = value;
                break;
            default:
                _fail($"/rq hunt: auto, here, coords <c>, dungeon <name>, nav <route> or return <person> (not \"{word}\").");
                return;
        }
        Spots.Set(q.Title, spot);
        Runner.SetHuntSpot(spot);
        _ok($"Kill hunt spot for {q.Title}: {spot.Summary()}.");
    }

    /// <summary>"Quest run: X, step 2 of 5 - going to ..." or "No quest run."</summary>
    public string Status()
    {
        GuideQuest? q = Runner.Quest;
        if (q == null) return "No quest run. Start one from RynthOracle's Guide tab (Run this quest).";
        string step = Runner.Step >= 0 ? $"step {Runner.Step + 1} of {q.Steps.Count}" : $"{q.Steps.Count} steps";
        string society = Runner.SocietyName.Length > 0 ? $" ({Runner.SocietyName})" : "";
        return $"Quest run: {q.Title}{society}, {step}." + (Runner.Note.Length > 0 ? " " + Runner.Note : "");
    }

    /// <summary>
    /// "Hand in here": RynthAi gives the current step's people near the player the quest's items got so far
    /// ("questloot handin A || B | item | item").
    /// </summary>
    public void HandInHere()
    {
        GuideQuest? q = Runner.Quest;
        if (q == null || Runner.Step < 0 || Runner.Step >= q.Steps.Count) { _fail("No quest run step to hand in at."); return; }
        if (QuestHandIn.HereLine(q, Runner.Step) is not string line)
        {
            _fail("The step doesn't name who takes the items: go to them and use Again, or hand them in yourself.");
            return;
        }
        if (_ai(line)) _ok("RynthAi hands the quest's items to " + string.Join(" or ", QuestNames.TargetsAt(q, Runner.Step)) + " near you.");
        else _fail("RynthAi isn't loaded (it does the give).");
    }

    /// <summary>
    /// "Go and hand in": the run goes to the quest's hand-in step (RynthNav to the person, RynthAi's "questloot handin"
    /// there), or, for a quest whose steps hand nothing in but whose rewards are for items, to the person it starts with.
    /// </summary>
    public void GoHandIn()
    {
        GuideQuest? q = Runner.Quest;
        if (q == null) { _fail("No quest run to hand in."); return; }
        if (QuestHandIn.HandInOf(q) is not { } h)
        {
            _fail($"{q.Title}: the guide's steps don't hand anything in, so who takes the items isn't known.");
            return;
        }
        if (ReferenceEquals(h.Quest, q)) Runner.GoTo(h.Step);
        else Runner.Start(h.Quest, Holds, loot: false, fromStep: h.Step, society: new SocietyStanding(Runner.SocietyName), huntSpot: Spots.Get(h.Quest.Title));
    }

    /// <summary>
    /// A chat line for the run: a stamp, RynthNav's or RynthAi's answers. Every plugin hears every plugin's lines,
    /// RynthQuest's own included (they quote steps and RynthNav's words): those are skipped.
    /// </summary>
    public void OnChat(string? line)
    {
        if (!Runner.Active || string.IsNullOrEmpty(line)) return;
        string l = line.TrimEnd('\r', '\n');
        if (l.StartsWith(OwnTag, StringComparison.Ordinal)) return;
        Runner.OnChat(l);
    }

    /// <summary>Logout: the run ends (RynthNav and RynthAi's parts stop with it).</summary>
    public void OnLogout()
    {
        InWorld = false;
        if (Runner.Active) Runner.Stop("ended at logout");
        _held.Clear();
    }
}
