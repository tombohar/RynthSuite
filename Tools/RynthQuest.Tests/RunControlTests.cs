using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using RynthCore.Plugin.RynthQuest;
using RynthCore.Plugin.RynthQuest.Data;
using RynthCore.Plugin.RynthQuest.Ui;
using RynthCore.Plugin.RynthQuest.Views;
using RynthCore.Plugin.Shared;

namespace RynthQuest.Tests
{
    // RynthQuest's own parts (2026-12-02): RynthNav's goto lines, the broker messages with RynthOracle, /rq and the
    // remote actions, where a dungeon is, and the Quest Run window through the engine's parser.
    internal static partial class Program
    {
        /// <summary>A made-up quest of three steps: a talk, a loot, a hand-in.</summary>
        private static GuideQuest SampleRun() => new()
        {
            Title = "Lost Satchel",
            StartsWith = "Orla Venn",
            StartsAt = "Fort Brackwater",
            Loot = { "Worn Satchel" },
            Steps =
            {
                new GuideStep { Text = "Talk to Orla Venn in Fort Brackwater.", Stamps = { "SatchelStarted" } },
                new GuideStep { Text = "Kill the thief at 4.6N, 89.5W and loot the Worn Satchel.", Coords = { "4.6N, 89.5W" }, Items = { "Worn Satchel" }, Stamps = { "SatchelFound" } },
                new GuideStep { Text = "Return the satchel to Orla Venn.", Stamps = { "SatchelReturned" } },
            },
        };

        private static void NavLineTests()
        {
            (string Line, QuestRunner.NavGoto Want)[] lines =
            {
                ("[RynthNav] goto: arrived at Orla Venn", QuestRunner.NavGoto.Arrived),
                ("[RynthNav] goto: arrived", QuestRunner.NavGoto.Arrived),
                ("[RynthNav] goto: arrived inside the Hidden Keep", QuestRunner.NavGoto.Arrived),
                ("[RynthNav] goto: went through the Keep Gate", QuestRunner.NavGoto.Arrived),
                ("[RynthNav] goto: you're in the Warren: Gharrok is inside (Gharrok is in cell 01A20270)", QuestRunner.NavGoto.Arrived),
                ("[RynthNav] goto: you're in the Town Network and none of its exit portals is open to you", QuestRunner.NavGoto.Ended),
                ("[RynthNav] goto: the way over land is about 350 yd (straight line 300 yd)", QuestRunner.NavGoto.Progress),
                ("[RynthNav] goto: Gharrok is inside the Warren: going in by Warren Gate at 1.0N, 2.0E", QuestRunner.NavGoto.Progress),
                ("[RynthNav] goto: Gharrok is inside the Warren: casting Warren Recall - /rnav stop to cancel", QuestRunner.NavGoto.Progress),
                ("[RynthNav] goto: no walking route to Kesh from here (water or cliffs in the way); planning with portals and recalls", QuestRunner.NavGoto.Progress),
                ("[RynthNav] goto: switching to the second way", QuestRunner.NavGoto.Progress),
                ("[RynthNav] goto: stopped: no progress for 30 s, 40u short (stuck)", QuestRunner.NavGoto.Ended),
                ("[RynthNav] goto: recall step lost - stopped", QuestRunner.NavGoto.Ended),
                ("[RynthNav] goto: no walking route to Kesh: it's on another landmass (water or cliffs in the way)", QuestRunner.NavGoto.Ended),
                ("[RynthAi] Quest: got Worn Satchel.", QuestRunner.NavGoto.None),
            };
            foreach (var (line, want) in lines)
                Check(QuestRunner.GotoLine(line) == want, $"goto line: {want} for \"{line}\" (got {QuestRunner.GotoLine(line)})");

            // RynthNav's news on the way doesn't end the trip: the arrival still does the step.
            var nav = new List<string>(); var ai = new List<string>();
            var run = new QuestRunner(l => { nav.Add(l); return true; }, l => { ai.Add(l); return true; }, _ => { });
            run.OnWhere(false, 0);
            run.Start(SampleRun(), _ => false, loot: false);
            run.OnChat("[RynthNav] goto: the way over land is about 350 yd (straight line 300 yd)");
            Check(run.Travelling, "goto news: still travelling");
            run.OnChat("[RynthNav] goto: arrived at Orla Venn");
            Check(!run.Travelling && ai.Exists(l => l.StartsWith("talk Orla Venn")), "goto news: the arrival talks to the person: " + string.Join(" | ", ai));
            run.Stop();
            run.Start(SampleRun(), _ => false, loot: false);
            run.OnChat("[RynthNav] goto: stopped: no progress for 30 s, 40u short (stuck)");
            Check(!run.Travelling && run.Note.Contains("Again"), "goto stopped: the run says so, Again tries again: " + run.Note);
            run.Stop();

            // Where: a building's rooms are the landblock walked in from; the Town Network is never a quest dungeon.
            uint last = 0;
            Check(RynthQuestPlugin.Where(0xA9B40031, ref last) == (false, 0xA9B4u) && last == 0xA9B4, "where: outdoors");
            Check(!RynthQuestPlugin.Where(0xA9B40105, ref last).InDungeon, "where: a building's room is no dungeon");
            Check(RynthQuestPlugin.Where(0x01A20270, ref last) == (true, 0x01A2u), "where: an indoor cell of another landblock is a dungeon");
            Check(!RynthQuestPlugin.Where(0x00070150, ref last).InDungeon, "where: the Town Network is a hub, not a dungeon");
        }

        private static void MessageTests()
        {
            GuideQuest q = SampleRun();
            q.Title = "Ælfric's Lost Satchel";
            var r = new QuestRunRequest { Quest = q, FromStep = 1, Society = "Radiant Blood", Stamps = { "SatchelStarted" }, HandIn = true };
            string json = r.ToJson();
            Check(json.All(ch => ch < 128), "run: the JSON is ASCII (the broker's strings are ANSI): " + json.Substring(0, Math.Min(80, json.Length)));
            QuestRunRequest? back = QuestRunRequest.Parse(json);
            Check(back?.Quest is GuideQuest bq && bq.Title == q.Title && bq.Steps.Count == 3 && bq.Steps[1].Coords[0] == "4.6N, 89.5W"
                  && bq.Steps[1].Items[0] == "Worn Satchel" && bq.Steps[2].Stamps[0] == "SatchelReturned" && bq.StartsWith == "Orla Venn" && bq.Loot[0] == "Worn Satchel",
                "run: the quest comes through whole, its non-ASCII letters too");
            Check(back != null && back.FromStep == 1 && back.Society == "Radiant Blood" && back.Stamps.SequenceEqual(new[] { "SatchelStarted" }) && back.HandIn,
                "run: the step, the society, the stamps held and hand-in");
            QuestRunRequest? plain = QuestRunRequest.Parse(new QuestRunRequest { Quest = SampleRun() }.ToJson());
            Check(plain != null && plain.FromStep == -1 && plain.Society == "" && plain.Stamps.Count == 0 && !plain.HandIn, "run: the defaults");
            Check(QuestRunRequest.Parse(null) == null && QuestRunRequest.Parse("") == null && QuestRunRequest.Parse("not json") == null
                  && QuestRunRequest.Parse("{}") == null && QuestRunRequest.Parse(new QuestRunRequest().ToJson()) == null,
                "run: no quest, no request");
            Check(QuestRunRequest.Parse("{\"v\":9,\"guide\":" + new QuestGuide { Quests = { SampleRun() } }.ToJson() + ",\"later\":[1,2]}") is { FromStep: -1 },
                "run: a later version's extra fields are left alone");

            var st = QuestRunStamps.Parse(new QuestRunStamps { Title = "Lost Satchel", Stamps = { "A", "B" } }.ToJson());
            Check(st != null && st.Title == "Lost Satchel" && st.Stamps.SequenceEqual(new[] { "A", "B" }), "stamps: round trip");
            var state = QuestRunState.Parse(new QuestRunState { Active = true, Title = "Lost Satchel", Step = 2, Steps = 3, Note = "Step 3: going to Orla Venn" }.ToJson());
            Check(state != null && state.Active && state.Title == "Lost Satchel" && state.Step == 2 && state.Steps == 3 && state.Note.StartsWith("Step 3"), "state: round trip");
            Check(QuestRunState.Parse("{}") is { Active: false, Step: -1 } && QuestRunState.Parse("[]") == null, "state: defaults; not an object, none");
            Check(QuestRunApi.IsQuestAction("run") && QuestRunApi.IsQuestAction("stamps") && QuestRunApi.IsQuestAction("step") && QuestRunApi.IsQuestAction("stop")
                  && QuestRunApi.IsQuestAction("show") && QuestRunApi.IsQuestAction("state") && !QuestRunApi.IsQuestAction("questrun") && !QuestRunApi.IsQuestAction(null),
                "actions: RynthQuest's, and only those");
        }

        /// <summary>A control with recording senders.</summary>
        private sealed class Rig
        {
            public readonly List<string> Nav = new(), Ai = new(), Ok = new(), Fail = new();
            public readonly QuestRunControl C;
            public bool Window;
            public Rig()
            {
                C = new QuestRunControl(l => { Nav.Add(l); return true; }, l => { Ai.Add(l); return true; }, Ok.Add, Fail.Add)
                {
                    ShowWindow = v => Window = v,
                    WindowVisible = () => Window,
                };
                C.Runner.OnWhere(false, 0);
            }
            public string All => string.Join(" | ", Ok.Concat(Fail));
        }

        private static void ControlTests()
        {
            Check(QuestCommandLine.Argument("/rq") == "" && QuestCommandLine.Argument("  /RQ Status ") == "status" && QuestCommandLine.Argument("/rq step 2") == "step 2"
                  && QuestCommandLine.Argument("/rqx") == null && QuestCommandLine.Argument("/ra rq") == null && QuestCommandLine.Argument(null) == null,
                "/rq: the command line");

            var t = new Rig();
            string run = new QuestRunRequest { Quest = SampleRun() }.ToJson();
            t.C.OnRemote("run", run);
            Check(!t.C.Runner.Active && t.Fail.Exists(f => f.Contains("Log in first")) && t.C.StateWanted, "run: not in the world, refused (and Oracle hears the state)");

            t.C.InWorld = true;
            t.C.StateWanted = false;
            t.C.OnRemote("run", new QuestRunRequest { Quest = SampleRun(), Society = "Celestial Hand" }.ToJson());
            Check(t.C.Runner.Active && t.C.Runner.Step == 0 && t.Window && t.C.StateWanted && t.Nav.Count == 1 && t.Nav[0].StartsWith("go Orla Venn"),
                "run: started at the first step, the window shown: " + string.Join(" | ", t.Nav));
            Check(t.Ai.Contains("add Worn Satchel") && t.Ai.Exists(a => a.StartsWith("profile Lost Satchel|Worn Satchel")), "run: the quest's loot and profile: " + string.Join(" | ", t.Ai));
            Check(t.C.Runner.SocietyName == "Celestial Hand", "run: the society sent along");
            QuestRunState s = t.C.State();
            Check(s.Active && s.Title == "Lost Satchel" && s.Step == 0 && s.Steps == 3, "state: what the run is doing");

            // Stamps from RynthOracle's flags move the run on.
            t.C.OnRemote("stamps", new QuestRunStamps { Title = "Lost Satchel", Stamps = { "SatchelStarted" } }.ToJson());
            Check(t.C.Runner.Step == 1 && t.C.Holds("satchel started"), "stamps: the step's stamp held: on to step 2");
            t.C.OnRemote("stamps", new QuestRunStamps { Title = "Another Quest", Stamps = { "SatchelStarted", "SatchelFound" } }.ToJson());
            Check(t.C.Runner.Step == 1 && !t.C.Holds("SatchelFound"), "stamps: another quest's are ignored");
            // A stamp line in chat; RynthQuest's own lines quoting one aren't.
            t.C.OnChat("[RynthQuest] You've stamped SatchelFound!");
            Check(t.C.Runner.Step == 1, "chat: RynthQuest's own line is skipped");
            t.C.OnChat("You've stamped SatchelFound!");
            Check(t.C.Runner.Step == 2, "chat: the server's stamp line moves the run on");

            // /rq
            t.Ok.Clear(); t.Fail.Clear();
            t.C.OnCommand("status");
            Check(t.Ok.Count == 1 && t.Ok[0].StartsWith("Quest run: Lost Satchel (Celestial Hand), step 3 of 3."), "/rq status: " + t.All);
            t.C.OnCommand("back");
            Check(t.C.Runner.Step == 1, "/rq back");
            t.C.OnCommand("step 3");
            Check(t.C.Runner.Step == 2, "/rq step 3");
            t.Fail.Clear();
            t.C.OnCommand("step 9");
            Check(t.C.Runner.Step == 2 && t.Fail.Count == 1 && t.Fail[0].Contains("from 1 to 3"), "/rq step 9: refused: " + t.All);
            t.C.OnRemote("step", "0");
            Check(t.C.Runner.Step == 0, "step (Oracle's Do step N): the run goes to it");
            t.C.OnRemote("step", "7");
            Check(t.C.Runner.Step == 0, "step: out of range, ignored");
            t.C.OnCommand("handin");
            Check(t.C.Runner.Step == 2, "/rq handin: to the hand-in step");
            t.Ai.Clear();
            t.C.OnCommand("handin here");
            Check(t.Ai.Count == 1 && t.Ai[0] == "handin Orla Venn | Worn Satchel", "/rq handin here: RynthAi's give: " + string.Join(" | ", t.Ai));
            int navBefore = t.Nav.Count;
            t.C.OnCommand("again");
            Check(t.Nav.Count == navBefore + 1, "/rq again: RynthNav goes again");
            t.Fail.Clear();
            t.C.OnCommand("dance");
            Check(t.Fail.Count == 1 && t.Fail[0].Contains("Unknown /rq command"), "/rq: an unknown command says so");
            t.C.OnCommand("");
            Check(!t.Window && t.Ok[^1] == "Quest Run window hidden.", "/rq: toggles the window: " + t.Ok[^1]);
            t.C.OnCommand("show");
            Check(t.Window, "/rq show: shown");

            // Stop from RynthOracle: the loot list and profile come off.
            t.Ai.Clear();
            t.C.OnRemote("stop", "");
            Check(!t.C.Runner.Active && t.Ai.Contains("remove Worn Satchel") && t.Ai.Contains("profile off") && !t.C.State().Active, "stop: ended, loot and profile off: " + string.Join(" | ", t.Ai));
            t.Fail.Clear();
            t.C.OnCommand("next");
            Check(t.Fail.Count == 1 && t.Fail[0].StartsWith("No quest run"), "/rq next with no run: says so");

            // Go and hand in from RynthOracle: from the hand-in step, without the loot.
            t.Ai.Clear(); t.Nav.Clear();
            t.C.OnRemote("run", new QuestRunRequest { Quest = SampleRun(), HandIn = true }.ToJson());
            Check(t.C.Runner.Active && t.C.Runner.Step == 2 && !t.Ai.Exists(a => a.StartsWith("add ")) && t.Nav.Count == 1 && t.Nav[0].StartsWith("go Orla Venn"),
                "hand-in run: from the hand-in step, no loot: " + string.Join(" | ", t.Nav.Concat(t.Ai)));
            t.Fail.Clear();
            t.C.OnRemote("run", new QuestRunRequest { Quest = new GuideQuest { Title = "Walk", Steps = { new GuideStep { Text = "Walk about." } } }, HandIn = true }.ToJson());
            Check(t.Fail.Count == 1 && t.Fail[0].Contains("don't hand anything in") && t.C.Runner.Active && t.C.Runner.Quest!.Title == "Lost Satchel",
                "hand-in run: nothing to hand in: refused, the run goes on: " + t.All);

            // From a step; the step past the end is the first not done.
            t.C.OnRemote("run", new QuestRunRequest { Quest = SampleRun(), FromStep = 1 }.ToJson());
            Check(t.C.Runner.Step == 1, "run from step 2");
            t.C.OnRemote("run", new QuestRunRequest { Quest = SampleRun(), FromStep = 40 }.ToJson());
            Check(t.C.Runner.Step == 0, "run from a step past the end: the first");
            t.Fail.Clear();
            t.C.OnRemote("run", new QuestRunRequest { Quest = new GuideQuest { Title = "Empty" } }.ToJson());
            Check(t.Fail.Count == 1 && t.Fail[0].Contains("no steps"), "run: a quest without steps is refused: " + t.All);
            t.C.OnRemote("run", "garbage");
            Check(t.Fail[^1].Contains("didn't carry a quest"), "run: a broken request says so");
            t.C.StateWanted = false;
            t.C.OnRemote("state", "");
            Check(t.C.StateWanted, "state: Oracle's question is answered on the tick");
            t.C.OnLogout();
            Check(!t.C.Runner.Active && !t.C.InWorld && t.C.Held.Count == 0, "logout: the run ends");
        }

        private static void WindowTests()
        {
            var t = new Rig();
            t.C.InWorld = true;
            var view = new RunView(t.C);
            var host = new UiHost();
            UiWindow w = host.Add(new UiWindow("RynthQuest/Run", "Quest Run") { Visible = true, DefaultWidth = 420, DefaultHeight = 460 });
            string Draw(string what)
            {
                w.Begin(); view.Draw(w); w.End();
                ParseAll(host, what, out int ops);
                Check(ops > 3 && ops < 1400, $"{what}: {ops} ops");
                string body = Encoding.UTF8.GetString(w.Body);
                w.MarkSubmitted(true);
                return body;
            }
            string idle = Draw("window: no run");
            Check(idle.Contains("No quest run") && idle.Contains("Open the Guide tab"), "window: no run: how to start one");

            t.C.OnRemote("run", new QuestRunRequest { Quest = SampleRun(), Society = "Eldrytch Web" }.ToJson());
            string running = Draw("window: a run");
            Check(running.Contains("Lost Satchel") && running.Contains("Eldrytch Web") && running.Contains("Step 1 of 3") && running.Contains("Stop")
                  && running.Contains("Go and hand in") && running.Contains("Hand in here") && running.Contains("Do step 2") && running.Contains("Goes to Orla Venn")
                  && running.Contains("[ ] You've stamped SatchelStarted!") && running.Contains("Worn Satchel"),
                "window: the run, its controls, the step and its stamps");

            // Clicks come back as engine events.
            ushort seq = 1;
            void Click(string id) => Apply(host, Event(UiFormat.EvClicked, seq++, w.Hash, w.KeyOf(id), new byte[] { 1, 0, 0 }));
            Click("r.next");
            Check(t.C.Runner.Step == 1, "window: Next");
            Draw("window: step 2");
            Click("r.s2.do");
            Check(t.C.Runner.Step == 2, "window: Do step 3");
            Draw("window: step 3");
            Click("r.back");
            Check(t.C.Runner.Step == 1, "window: Back");
            Draw("window: back at 2");
            bool opened = false;
            view.OpenGuide = title => { opened = title == "Lost Satchel"; return true; };
            Click("r.guide");
            Check(opened, "window: Guide asks RynthOracle for the quest");
            Click("r.stop");
            Check(!t.C.Runner.Active, "window: Stop");
            Check(Draw("window: stopped").Contains("No quest run"), "window: stopped: no run");

            // A long quest stays within the engine's limits.
            var big = new GuideQuest { Title = "Long Road" };
            for (int i = 0; i < 70; i++) big.Steps.Add(new GuideStep { Text = $"Go to waypoint {i + 1} at {i % 90}.0N, 10.0E and look around.", Coords = { $"{i % 90}.0N, 10.0E" } });
            t.C.OnRemote("run", new QuestRunRequest { Quest = big }.ToJson());
            string bigBody = Draw("window: 70 steps");
            Check(bigBody.Contains("30 more steps"), "window: a long quest shows its first 40 steps");
        }
    }
}
