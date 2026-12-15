using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using RynthCore.Plugin.RynthOracle;
using RynthCore.Plugin.RynthOracle.Data;
using RynthCore.Plugin.RynthOracle.Ui;
using RynthCore.Plugin.RynthOracle.Views;
using RynthCore.Plugin.Shared;

namespace RynthOracle.Tests
{
    /// <summary>
    /// The Guide tab's quest runs (2026-12-02): QuestRunProxy sends RynthQuest the quest, the step, the society and the
    /// stamps held ("run"), the stamps again as they change ("stamps"), "step", "stop", "show" and "state"; RynthQuest's
    /// "questrun" comes back and the Guide tab shows it. The guide is the made-up one of QuestGuideTests.
    /// </summary>
    internal static partial class Program
    {
        private static void QuestRuns()
        {
            OracleContext c = Context();
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            c.Flags.OnChatLine($"TestErrandStarted - 1 solves ({now - 3600})\"Started\" -1 72000", 1000);
            c.Flags.Tick(6000);
            c.UtcNow = DateTime.UtcNow;
            c.Wiki.Use(SampleGuide());
            GuideQuest daily = c.Wiki.Guide.Find("Test Daily Errand")!;

            var sent = new List<(string Action, string Value)>();
            bool loaded = true;
            var proxy = new QuestRunProxy(c, (a, v) => { if (loaded) sent.Add((a, v)); return loaded; }) { Society = () => "Eldrytch Web" };

            // Not loaded: says how to get it.
            loaded = false;
            Check(proxy.Start(daily, -1) == QuestRunProxy.NotLoaded && proxy.Running == null, "run: RynthQuest not loaded: says so");
            loaded = true;
            c.InWorld = false;
            Check(proxy.Start(daily, -1).StartsWith("Log in first") && sent.Count == 0, "run: not in the world: nothing sent");
            c.InWorld = true;
            Check(proxy.Start(new GuideQuest { Title = "No Steps" }, -1).Contains("no steps") && sent.Count == 0, "run: a quest without steps: nothing sent");

            string answer = proxy.Start(daily, -1);
            Check(answer.StartsWith("RynthQuest runs Test Daily Errand") && sent.Count == 1 && sent[0].Action == "run", "run: sent: " + answer);
            QuestRunRequest? r = QuestRunRequest.Parse(sent[0].Value);
            Check(r?.Quest?.Title == "Test Daily Errand" && r.Quest.Steps.Count == 3 && r.FromStep == -1 && r.Society == "Eldrytch Web" && !r.HandIn
                  && r.Stamps.SequenceEqual(new[] { "TestErrandStarted" }),
                "run: the quest, the first step not done, the society and the stamps held: " + string.Join(",", r?.Stamps ?? new List<string>()));
            Check(proxy.Running == null && !proxy.IsRunning(daily), "run: nothing shows as running until RynthQuest says so");

            // RynthQuest's state comes back.
            int rev = proxy.Revision;
            proxy.OnState(new QuestRunState { Active = true, Title = "Test Daily Errand", Step = 1, Steps = 3, Note = "Step 2: going to 12.3N, 45.6E" }.ToJson());
            Check(proxy.Revision == rev + 1 && ReferenceEquals(proxy.Running, daily) && proxy.IsRunning(daily) && proxy.Step == 1 && proxy.Steps == 3 && proxy.Note.StartsWith("Step 2"),
                "questrun: the run shows");
            proxy.OnState(new QuestRunState { Active = true, Title = "Test Daily Errand", Step = 1, Steps = 3, Note = "Step 2: going to 12.3N, 45.6E" }.ToJson());
            Check(proxy.Revision == rev + 1, "questrun: the same state again changes nothing");
            proxy.OnState("junk");
            Check(proxy.IsRunning(daily), "questrun: junk is ignored");

            // A stamp in chat (or a /myquests read) sends the run's stamps again; nothing when they're the same.
            sent.Clear();
            proxy.Tick();
            Check(sent.Count == 0, "stamps: nothing changed, nothing sent");
            c.OnGuideChatLine("You've stamped TestErrandFang!", c.UtcNow);
            proxy.Tick();
            QuestRunStamps? st = sent.Count == 1 && sent[0].Action == "stamps" ? QuestRunStamps.Parse(sent[0].Value) : null;
            Check(st != null && st.Title == "Test Daily Errand" && st.Stamps.SequenceEqual(new[] { "TestErrandStarted", "TestErrandFang" }),
                "stamps: the held set after a stamp line: " + string.Join(",", st?.Stamps ?? new List<string>()));
            c.SessionStampRevision++;
            proxy.Tick();
            Check(sent.Count == 1, "stamps: a revision with the same set sends nothing");

            sent.Clear();
            proxy.GoTo(2);
            proxy.Stop();
            Check(proxy.ShowWindow(), "show: sent");
            proxy.AskState();
            Check(sent.Select(s => s.Action + ":" + s.Value).SequenceEqual(new[] { "step:2", "stop:", "show:", "state:" }), "step, stop, show and state: " + string.Join(" | ", sent.Select(s => s.Action + ":" + s.Value)));
            Check(proxy.StartHandIn(daily).StartsWith("RynthQuest goes to hand") && QuestRunRequest.Parse(sent[^1].Value)?.HandIn == true, "go and hand in: sent as a hand-in run");

            // The run ended (or RynthOracle reloaded mid-run: a title it finds in the guide).
            proxy.OnState(new QuestRunState().ToJson());
            Check(proxy.Running == null && !proxy.IsRunning(daily) && proxy.Step == -1, "questrun: ended");
            var fresh = new QuestRunProxy(c, (a, v) => true) { Find = t => c.Wiki.Guide.Find(t) };
            fresh.OnState(new QuestRunState { Active = true, Title = "test daily errand", Step = 0, Steps = 3 }.ToJson());
            Check(ReferenceEquals(fresh.Running, daily) && fresh.IsRunning(daily), "questrun: a run RynthQuest already had is found by title");
            fresh.Reset();
            Check(fresh.Running == null, "logout: no run");

            // The Guide tab draws the controls with a runner set, and the run's step.
            var view = new OracleView(c);
            var host = new UiHost();
            UiWindow main = host.Add(new UiWindow("RynthOracle/Oracle", "Oracle") { Visible = true, DefaultWidth = 760, DefaultHeight = 600 });
            string Draw(string what)
            {
                main.Begin(); view.Draw(main); main.End();
                ParseAll(host, what, out int ops);
                Check(ops > 5 && ops < 1400, $"{what}: {ops} ops");
                string body = Encoding.UTF8.GetString(main.Body);
                main.MarkSubmitted(true);
                return body;
            }
            c.GuideRunner = proxy;
            view.ShowGuide(GuideList.All, "w:Test Daily Errand");
            string idle = Draw("Guide: run controls");
            Check(idle.Contains("Run this quest") && idle.Contains("Go and hand in") && idle.Contains("Run from step 2") && !idle.Contains("Running:"),
                "Guide: Run this quest, Go and hand in, Run from step N");
            sent.Clear();
            main.Begin(); view.Draw(main); main.End();
            Apply(host, Event(1, 900, main.Hash, main.KeyOf("g.s1.from"), new byte[] { 1, 0, 0 }));
            Check(sent.Count == 1 && QuestRunRequest.Parse(sent[0].Value)?.FromStep == 1, "Guide: Run from step 2 sends step 2");
            proxy.OnState(new QuestRunState { Active = true, Title = "Test Daily Errand", Step = 2, Steps = 3, Note = "Step 3: here." }.ToJson());
            string running = Draw("Guide: a run");
            Check(running.Contains("Running: step 3 of 3. Step 3: here.") && running.Contains("Stop") && running.Contains("Run window") && running.Contains("Do step 1")
                  && !running.Contains("Run this quest"), "Guide: the run's step and note, Stop, the window, Do step N");
            sent.Clear();
            main.Begin(); view.Draw(main); main.End();
            Apply(host, Event(1, 901, main.Hash, main.KeyOf("g.s0.from"), new byte[] { 1, 0, 0 }));
            Check(sent.Count == 1 && sent[0] == ("step", "0"), "Guide: Do step 1 sends step 0");
            c.GuideRunner = null;
        }
    }
}
