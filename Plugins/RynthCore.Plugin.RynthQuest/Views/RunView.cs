// The Quest Run window (2026-12-02): the run RynthOracle's Guide tab started, step by step. The quest, the step under way
// and what the run is doing; Stop / Next / Back / Again; Go and hand in / Hand in here; the step's text, notes, stamps
// and items; every step with "Do step N". SilentKelpie's run controls (his Guide tab's, Forgejo rynth PR #12) in
// RynthQuest's own window; re-implemented here.
using System;
using System.Collections.Generic;
using RynthCore.Plugin.RynthQuest.Data;
using RynthCore.Plugin.RynthQuest.Ui;
using RynthCore.Plugin.Shared;

namespace RynthCore.Plugin.RynthQuest.Views;

internal sealed class RunView
{
    private const int ColText = 0;      // ImGuiCol_Text
    private const int MaxSteps = 40;
    internal const string NoOracle = "RynthOracle isn't loaded: its Guide tab starts quest runs.";

    private readonly QuestRunControl _c;
    /// <summary>Asks RynthOracle to open its Guide tab on a quest (a title, or ""); false when it isn't there.</summary>
    public Func<string, bool> OpenGuide = _ => false;
    /// <summary>A problem to chat.</summary>
    public Action<string> Fail = _ => { };

    public RunView(QuestRunControl c) => _c = c;

    public void Draw(UiWindow w)
    {
        QuestRunner run = _c.Runner;
        if (run.Quest is not GuideQuest q)
        {
            DrawIdle(w);
            return;
        }

        w.TextColored(UiColors.Gold, q.Title);
        if (run.SocietyName.Length > 0)
        {
            w.SameLine();
            w.TextDisabled("(" + run.SocietyName + ")");
        }
        w.Text(run.Step >= 0 ? $"Step {run.Step + 1} of {q.Steps.Count}" : $"{q.Steps.Count} steps");
        if (run.Note.Length > 0) w.TextColored(UiColors.Yellow, run.Note);

        w.Button("Stop", "r.stop", () => run.Stop());
        w.Tooltip("Ends the run: RynthNav stops, RynthAi's quest items and loot profile come off.");
        w.SameLine();
        w.Button("Next", "r.next", run.Next);
        w.Tooltip("This step is done (or skip it): on to the next place or step.");
        w.SameLine();
        w.Button("Back", "r.back", run.Back);
        w.Tooltip("Back one step (done or not).");
        w.SameLine();
        w.Button("Again", "r.again", run.Again);
        w.Tooltip("RynthNav goes to this step's place again (it stopped, or you wandered off); there RynthAi talks or hands in again.");

        w.Button("Go and hand in", "r.handin.go", _c.GoHandIn);
        w.Tooltip("The run goes to the quest's hand-in step: RynthNav to the person, then RynthAi gives them the quest's items.");
        w.SameLine();
        w.Button("Hand in here", "r.handin.here", _c.HandInHere);
        w.Tooltip("You're standing by them: RynthAi gives this step's people the quest's items got so far.");
        w.SameLine();
        w.SmallButton("Guide", "r.guide", () => { if (!OpenGuide(q.Title)) Fail(NoOracle); });
        w.Tooltip("Opens RynthOracle's Guide tab on this quest.");

        if (run.Step >= 0 && run.Step < q.Steps.Count) DrawStep(w, q, run.Step);

        if (run.LootAdded.Count > 0)
        {
            w.SeparatorText("Picking up");
            w.TextWrapped(string.Join(", ", run.LootAdded));
        }

        w.SeparatorText("Steps");
        for (int i = 0; i < q.Steps.Count && i < MaxSteps; i++) DrawStepRow(w, q, i);
        if (q.Steps.Count > MaxSteps) w.TextDisabled($"... {q.Steps.Count - MaxSteps} more steps in the guide.");
    }

    private void DrawIdle(UiWindow w)
    {
        w.TextWrapped("No quest run. Open RynthOracle's Guide tab, pick a quest and press Run this quest: RynthNav walks to each "
                      + "step, RynthAi talks to the people, picks up the quest's items and hands them in, and this window follows along.");
        w.Button("Open the Guide tab", "r.idle.guide", () => { if (!OpenGuide("")) Fail(NoOracle); });
        w.Tooltip("RynthOracle's window, on its Guide tab.");
        w.TextDisabled(QuestRunControl.Help);
    }

    private void DrawStep(UiWindow w, GuideQuest q, int i)
    {
        GuideStep s = q.Steps[i];
        w.SeparatorText("This step");
        w.TextWrapped(s.Text);
        foreach (string n in s.Notes)
        {
            w.PushStyleColor(ColText, UiColors.Grey);
            w.TextWrapped("   " + n);
            w.PopStyleColor();
        }
        if (QuestNames.IsKillStep(q, s))
            w.TextDisabled("Hunt spot: " + _c.Runner.HuntSpot.Summary() + " (/rq hunt to change)");
        if (s.Coords.Count > 0)
        {
            List<string> places = QuestRunner.Places(s);
            string at = places.Count > 1 ? $" (place {_c.Runner.Place + 1} of {places.Count})" : "";
            w.TextDisabled("At " + string.Join("; ", s.Coords) + at);
        }
        IReadOnlyList<string> targets = _c.Runner.Targets;
        if (targets.Count > 0) w.TextDisabled("Goes to " + string.Join(" or ", targets));
        foreach (string st in s.Stamps)
        {
            bool held = _c.Holds(st);
            w.TextColored(held ? UiColors.Green : UiColors.Grey, (held ? "   [x] " : "   [ ] ") + "You've stamped " + st + "!");
        }
        if (s.Items.Count > 0)
        {
            var parts = new List<string>();
            foreach (string it in s.Items)
                parts.Add(Got(it) ? it + " (got)" : it);
            w.TextWrapped("Items: " + string.Join(", ", parts));
        }
    }

    private bool Got(string item)
    {
        string bare = QuestRunner.BareItem(item);
        foreach (string g in _c.Runner.GotItems)
            if (g.Equals(bare, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private void DrawStepRow(UiWindow w, GuideQuest q, int i)
    {
        GuideStep s = q.Steps[i];
        bool current = i == _c.Runner.Step;
        bool done = _c.Runner.StepDone(s);
        // [>] the step under way, [x] stamped on this run, [ ] still to do.
        string mark = current ? "[>]" : done ? "[x]" : "[ ]";
        uint color = current ? UiColors.Yellow : done ? UiColors.Green : 0;
        if (color != 0) w.PushStyleColor(ColText, color);
        w.TextWrapped($"{mark} {i + 1}. {s.Text}");
        if (color != 0) w.PopStyleColor();
        if (!current && q.Steps.Count > 1)
        {
            int step = i;
            w.SmallButton($"Do step {i + 1}", $"r.s{i}.do", () => _c.Runner.GoTo(step));
            w.Tooltip("The run goes to this step now (done or not): RynthNav goes to its place, RynthAi does its part there.");
        }
    }
}
