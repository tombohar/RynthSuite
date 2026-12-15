using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RynthCore.Plugin.RynthQuest;
using RynthCore.Plugin.RynthQuest.Data;
using RynthCore.Plugin.Shared;

namespace RynthQuest.Tests
{
    // A kill task's hunt step (2026-12-13; the idea is Silentkelpie's Kill Tasks Auto route, rynth/RynthSuite PR #12): the
    // run goes where the monster was seen (RynthAi's "mobarea"), else the guide's "Head to X", else hunts where it is;
    // the player's hunt spot (coords, dungeon, nav route, hunt here) and return person; the kill line ends the hunt.
    internal static partial class Program
    {
        private static GuideQuest KillTaskQuest(string killText = "Kill 100 Drudge Lurkers.") => new()
        {
            Title = "Drudge Lurker Kill Task",
            KillTask = "Yes",
            StartsWith = "Orla Venn",
            StartsAt = "Fort Brackwater",
            Steps =
            {
                new GuideStep { Text = "Talk to Orla Venn in Fort Brackwater." },
                new GuideStep { Text = killText },
                new GuideStep { Text = "Return to Orla Venn for your reward." },
            },
        };

        private sealed class KillRig
        {
            public readonly List<string> Nav = new(), Ai = new(), Said = new();
            public bool AiThere = true;
            public long Now;
            public readonly QuestRunner Run;
            public KillRig()
            {
                Run = new QuestRunner(l => { Nav.Add(l); return true; }, l => { if (AiThere) Ai.Add(l); return AiThere; }, Said.Add) { Clock = () => Now };
                Run.OnWhere(false, 0);
            }
            /// <summary>Starts at the kill step (index 1).</summary>
            public void Start(GuideQuest q, KillHuntSpot? spot = null) => Run.Start(q, _ => false, loot: false, fromStep: 1, huntSpot: spot);
            public string LastAi => Ai.Count > 0 ? Ai[^1] : "";
            public string LastNav => Nav.Count > 0 ? Nav[^1] : "";
        }

        private static void QuestKillHuntTests()
        {
            // The step helpers: which step hunts, what it hunts, where the guide sends it.
            var kq = KillTaskQuest();
            Check(!QuestNames.IsKillStep(kq, kq.Steps[0]) && QuestNames.IsKillStep(kq, kq.Steps[1]) && !QuestNames.IsKillStep(kq, kq.Steps[2]),
                "kill step: the talk and the return aren't one, the kill is");
            var plain = KillTaskQuest(); plain.KillTask = "No"; plain.Title = "Lost Satchel";
            Check(!QuestNames.IsKillStep(plain, plain.Steps[1]), "kill step: a quest that isn't a kill task has none");
            Check(QuestNames.KillCreatureName(kq, kq.Steps[1]) == "Drudge Lurkers", "creature: " + QuestNames.KillCreatureName(kq, kq.Steps[1]));
            var head = KillTaskQuest("Head to the Rynthid Infested Plains and kill 25 Rynthid Minions.");
            Check(QuestNames.KillCreatureName(head, head.Steps[1]) == "Rynthid Minions", "creature after a Head to: " + QuestNames.KillCreatureName(head, head.Steps[1]));
            List<string> places = QuestNames.HuntPlaces(head, head.Steps[1]);
            Check(places.Count > 0 && places[0] == "Rynthid Infested Plains" && !places.Contains("Rynthid Minions"),
                "hunt places: the guide's place, never the monster: " + string.Join(" | ", places));
            Check(QuestNames.HuntPlaces(kq, kq.Steps[1]).Count == 0, "hunt places: none named, none made up: " + string.Join(" | ", QuestNames.HuntPlaces(kq, kq.Steps[1])));

            // The server's kill line.
            var line = QuestRunner.KillLine("You have killed 37 Drudge Lurkers! You must kill 100 to complete your task.");
            Check(line is { Creature: "Drudge Lurkers", Kills: 37, Goal: 100 } && QuestRunner.KillLine("You have killed a Drudge Lurker.") == null && QuestRunner.KillLine(null) == null,
                "kill line parsed");
            Check(QuestRunner.KillKeyMatch("drudgelurker", "drudgelurker") && !QuestRunner.KillKeyMatch("drudgelurker", "imp")
                  && QuestRunner.KillKeyMatch("drudgelurkerelite", "drudgelurker") && !QuestRunner.KillKeyMatch("", "x"), "kill key match");

            // Auto: RynthAi is asked where the monster was seen; the answer is where the run goes, and the hunt starts there.
            var r = new KillRig();
            r.Start(kq);
            Check(r.Ai.Contains("mobarea Drudge Lurkers") && r.Nav.Count == 0 && r.Run.Note.Contains("looking up"), "auto: asks RynthAi first, no trip yet: " + string.Join(" | ", r.Ai) + " / " + r.Run.Note);
            r.Run.OnChat("[RynthAi] Quest: mob area Drudge Lurkers at 12.3N, 45.6E (7 spots)");
            Check(r.LastNav == "go 12.3N, 45.6E" && r.Run.Travelling && !r.Run.Hunting, "auto: a known area: RynthNav goes there: " + r.LastNav);
            r.Run.OnChat("[RynthNav] goto: arrived");
            Check(r.LastAi == "hunt start" && r.Run.Hunting && r.Run.LastNpc == "hunt", "auto: arrived: the outdoor hunt starts: " + r.LastAi);
            r.Run.OnChat("You have killed 37 Drudge Lurkers! You must kill 100 to complete your task.");
            Check(r.Run.Step == 1 && r.Run.Hunting && r.Run.Note.Contains("37 of 100"), "kills: the view follows: " + r.Run.Note);
            r.Run.OnChat("You have killed 12 Mosswarts! You must kill 50 to complete your task.");
            Check(r.Run.Step == 1 && r.Run.Note.Contains("37 of 100"), "kills: another monster's count is ignored");
            r.Run.OnChat("You have killed 100 Drudge Lurkers! You must kill 100 to complete your task.");
            Check(r.Run.Step == 2 && !r.Run.Hunting && r.Ai.Contains("hunt stop") && r.LastNav == "go Orla Venn",
                "kills: the goal: the hunt stops, the run goes back to the giver: step " + r.Run.Step + " / " + r.LastNav);

            // A known monster beats the guide's own place; nothing known: the guide's place, with no outdoor hunt of ours.
            r = new KillRig();
            r.Start(head);
            r.Run.OnChat("[RynthAi] Quest: mob area Rynthid Minion at 40.1S, 70.2W (3 spots)");
            Check(r.LastNav == "go 40.1S, 70.2W", "known mob beats the wiki's Head to: " + r.LastNav);
            r = new KillRig();
            r.Start(head);
            r.Run.OnChat("[RynthAi] Quest: mob area Rynthid Minions: none known");
            Check(r.LastNav == "go Rynthid Infested Plains", "none known: the guide's place: " + r.LastNav);
            r.Run.OnChat("[RynthNav] goto: arrived");
            Check(r.Run.Hunting && !r.Ai.Contains("hunt start"), "the guide's place: hunts with RynthAi's own fighting, no hunt start: " + string.Join(" | ", r.Ai));

            // No answer: after a few seconds the run goes on without it. No RynthAi: at once. Nothing known anywhere: hunt here.
            r = new KillRig();
            r.Start(kq);
            r.Now = QuestRunner.MobAskMs - 1; r.Run.Tick();
            Check(!r.Run.Hunting && r.Nav.Count == 0, "no answer yet: still waiting");
            r.Now = QuestRunner.MobAskMs + 1; r.Run.Tick();
            Check(r.Run.Hunting && r.Nav.Count == 0 && r.Said.Any(l => l.Contains("didn't say")), "no answer: hunts where it is: " + r.Run.Note);
            r.Run.OnChat("[RynthAi] Quest: mob area Drudge Lurkers at 12.3N, 45.6E (7 spots)");
            Check(r.Nav.Count == 0, "a late answer is ignored");
            r = new KillRig { AiThere = false };
            r.Start(kq);
            Check(r.Run.Hunting && r.Nav.Count == 0, "RynthAi not loaded: hunts where it is");

            // The player's spot: coords, dungeon, nav route, hunt here.
            r = new KillRig();
            r.Start(kq, new KillHuntSpot { Mode = KillHuntMode.Coords, Value = "28.5S, 90.9W" });
            Check(r.LastNav == "go 28.5S, 90.9W" && !r.Ai.Any(l => l.StartsWith("mobarea")), "coords: goes there, asks nobody: " + r.LastNav);
            r.Run.OnChat("[RynthNav] goto: arrived");
            Check(r.LastAi == "hunt start" && r.Run.Hunting, "coords: the outdoor hunt starts on arrival");
            r.Run.Stop();
            Check(r.LastAi == "hunt stop" && !r.Run.Hunting, "stop ends the hunt too: " + r.LastAi);

            r = new KillRig();
            r.Start(kq, new KillHuntSpot { Mode = KillHuntMode.HuntHere });
            Check(r.Nav.Count == 0 && r.LastAi == "hunt start" && r.Run.Hunting, "hunt here: no trip, the outdoor hunt starts");

            r = new KillRig();
            r.Start(kq, new KillHuntSpot { Mode = KillHuntMode.NavRoute, Value = "Lurker Loop" });
            Check(r.Nav.Count == 0 && r.Ai.Contains("navload Lurker Loop") && r.Run.Hunting && r.Run.Note.Contains("nav route Lurker Loop"), "nav route: loaded and fought along: " + r.Run.Note);

            r = new KillRig();
            r.Start(kq, new KillHuntSpot { Mode = KillHuntMode.Dungeon, Value = "Hidden Keep" });
            Check(r.LastNav == "go Hidden Keep", "dungeon: goes to the place: " + r.LastNav);
            r.Run.OnChat("[RynthNav] goto: arrived");
            Check(r.LastAi == "dungeon enter Hidden Keep" && !r.Run.Hunting, "dungeon: the portal first, the hunt waits: " + r.LastAi);
            r.Run.OnWhere(true, 0x018E);
            Check(r.LastAi == "dungeon patrol" && r.Run.Hunting && r.Run.DungeonWalk, "dungeon: in: patrol and hunt: " + r.LastAi);
            r.Run.OnChat("You have killed 100 Drudge Lurkers! You must kill 100 to complete your task.");
            Check(r.Run.Step == 2 && !r.Run.DungeonWalk && r.Ai.Contains("dungeon stop"), "dungeon: the goal ends the walk");

            r = new KillRig();
            r.Start(kq, new KillHuntSpot { Mode = KillHuntMode.Dungeon, Value = "Hidden Keep" });
            r.Run.OnChat("[RynthNav] goto: arrived");
            r.Run.OnChat("[RynthAi] Quest: no portal right here.");
            Check(r.Run.Hunting && r.Said.Any(l => l.Contains("portal wasn't taken")), "dungeon: no portal: hunts here instead");

            // An empty value is Auto; the return person replaces the guide's.
            r = new KillRig();
            r.Start(kq, new KillHuntSpot { Mode = KillHuntMode.Coords, Value = "  " });
            Check(r.Ai.Contains("mobarea Drudge Lurkers"), "an empty coords value is Auto");
            r = new KillRig();
            r.Start(kq, new KillHuntSpot { Mode = KillHuntMode.HuntHere, ReturnNpc = "Bram Tolliver" });
            r.Run.OnChat("You have killed 100 Drudge Lurkers! You must kill 100 to complete your task.");
            Check(r.LastNav == "go Bram Tolliver", "return person: the run goes to them: " + r.LastNav);

            // The step's stamp ends the hunt as it ends any step; Next does too.
            var stamped = KillTaskQuest();
            stamped.Steps[1].Stamps.Add("LurkerTaskDone");
            r = new KillRig();
            r.Start(stamped, new KillHuntSpot { Mode = KillHuntMode.HuntHere });
            r.Run.OnChat("You've stamped LurkerTaskDone!");
            Check(r.Run.Step == 2 && !r.Run.Hunting && r.Ai.Contains("hunt stop"), "stamp: the hunt ends and the run goes on");
            r = new KillRig();
            r.Start(kq, new KillHuntSpot { Mode = KillHuntMode.HuntHere });
            r.Run.Next();
            Check(r.Run.Step == 2 && !r.Run.Hunting && r.Ai.Contains("hunt stop"), "Next: ends the hunt");

            // Hunt spots by title: saved in the player's file layout, an Auto one isn't kept, a bad file is ignored.
            string path = Path.Combine(Path.GetTempPath(), "rq-kill-hunt-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                var spots = new KillHuntSpots(path);
                spots.Set("Drudge Lurker Kill Task", new KillHuntSpot { Mode = KillHuntMode.Coords, Value = "28.5S, 90.9W", ReturnNpc = "Orla Venn" });
                spots.Set("Other Task", new KillHuntSpot());
                string text = File.ReadAllText(path);
                Check(text.Contains("\"mode\": 1") && text.Contains("\"value\": \"28.5S, 90.9W\"") && text.Contains("\"returnNpc\": \"Orla Venn\"") && !text.Contains("Other Task"),
                    "spots: the file: " + text.Replace("\n", " "));
                var again = new KillHuntSpots(path);
                again.Load();
                KillHuntSpot got = again.Get("drudge lurker kill task");
                Check(got.Mode == KillHuntMode.Coords && got.Value == "28.5S, 90.9W" && got.ReturnNpc == "Orla Venn" && again.Get("Other Task").IsEmpty, "spots: read back, any case");
                File.WriteAllText(path, "{ nope");
                var bad = new KillHuntSpots(path);
                bad.Load();
                Check(bad.Count == 0 && bad.Get("x").IsEmpty, "spots: a file that doesn't parse is ignored");

                // /rq hunt: saved, used by the run, answers; the first word is lower case, names keep theirs.
                File.Delete(path);
                var said = new List<string>(); var failed = new List<string>(); var ai = new List<string>();
                var ctl = new QuestRunControl(_ => true, l => { ai.Add(l); return true; }, said.Add, failed.Add, new KillHuntSpots(path)) { InWorld = true };
                ctl.OnCommand("hunt auto");
                Check(failed.Count == 1 && failed[0].StartsWith("No quest run"), "/rq hunt: needs a run");
                ctl.Runner.OnWhere(false, 0);
                ctl.Runner.Start(KillTaskQuest(), _ => false, loot: false, fromStep: 0, huntSpot: ctl.Spots.Get("Drudge Lurker Kill Task"));
                ctl.OnCommand(QuestCommandLine.Argument("/rq HUNT coords 28.5S, 90.9W")!);
                Check(ctl.Runner.HuntSpot.Mode == KillHuntMode.Coords && ctl.Spots.Get("Drudge Lurker Kill Task").Value == "28.5S, 90.9W" && said[^1].Contains("Coords 28.5S, 90.9W"),
                    "/rq hunt coords: set and saved: " + said[^1]);
                ctl.OnCommand(QuestCommandLine.Argument("/rq hunt dungeon The Hidden Keep")!);
                Check(ctl.Runner.HuntSpot.Value == "The Hidden Keep", "/rq hunt dungeon: the name keeps its case");
                ctl.OnCommand("hunt return Orla Venn");
                Check(ctl.Runner.HuntSpot.ReturnNpc == "Orla Venn" && ctl.Runner.HuntSpot.Mode == KillHuntMode.Dungeon, "/rq hunt return: kept beside the mode");
                int n = failed.Count;
                ctl.OnCommand("hunt coords nowhere");
                ctl.OnCommand("hunt fly");
                Check(failed.Count == n + 2 && ctl.Runner.HuntSpot.Mode == KillHuntMode.Dungeon, "/rq hunt: bad coords and an unknown word are refused");
                ctl.OnCommand("hunt");
                Check(said[^1].Contains("Dungeon The Hidden Keep"), "/rq hunt: says the choice: " + said[^1]);
            }
            finally
            {
                try { File.Delete(path); } catch (IOException) { }
            }
        }
    }
}
