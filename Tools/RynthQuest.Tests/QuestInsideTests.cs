using System.Collections.Generic;
using RynthCore.Plugin.RynthQuest.Data;
using RynthCore.Plugin.Shared;

namespace RynthQuest.Tests
{
    // A quest's person inside a dungeon (SilentKelpie's runs, Forgejo rynth PR #12): RynthNav's arrival names the cell,
    // RynthAi walks the dungeon's map there. Already inside, RynthNav's "inside" answers which cell (our RynthNav's
    // words: RynthNavPlugin.Inside.cs). And the hand-in every run can go to.
    internal static partial class Program
    {
        private static void QuestInsideTests()
        {
            Check(QuestRunner.InsideCell("[RynthNav] goto: arrived at Gharrok (Gharrok is in cell 01A20270)") == 0x01A20270u, "inside: the arrival's cell is read");
            Check(QuestRunner.InsideCell("[RynthNav] goto: arrived at Gharrok") == 0, "inside: no cell, none");
            Check(QuestRunner.InsideCell("[RynthNav] inside: Thessil is here (Thessil is in cell 01A2012D)") == 0x01A2012Du, "inside: RynthNav's inside answer's cell is read");

            var q = new GuideQuest { Title = "Warren Run" };
            q.Steps.Add(new GuideStep { Text = "Talk to Gharrok.", Stamps = new List<string> { "TalkedGharrok" } });
            q.Steps.Add(new GuideStep { Text = "Talk to Thessil.", Stamps = new List<string> { "TalkedThessil" } });
            var nav = new List<string>(); var ai = new List<string>(); var said = new List<string>();
            var run = new QuestRunner(l => { nav.Add(l); return true; }, l => { ai.Add(l); return true; }, said.Add);
            run.OnWhere(false, 0);
            run.Start(q, _ => false, loot: false);
            Check(nav.Count == 1 && nav[0].StartsWith("go Gharrok"), "inside: RynthNav is asked for the person: " + string.Join(" | ", nav));
            run.OnWhere(true, 0x01A2);   // a recall into the dungeon, mid-goto
            run.OnChat("[RynthNav] goto: arrived at Gharrok (Gharrok is in cell 01A20270)");
            int to = ai.FindIndex(l => l == "dungeon to 01A20270");
            int talk = ai.FindIndex(l => l.StartsWith("talk Gharrok"));
            Check(to >= 0 && talk > to && run.DungeonWalk, "inside: RynthAi walks the map to the cell, then the talk waits on the way: " + string.Join(" | ", ai));

            // Already inside: the next step's person is asked for in this dungeon first.
            nav.Clear(); ai.Clear();
            run.Next();
            Check(nav.Count == 1 && nav[0].StartsWith("inside Thessil") && run.Travelling, "inside: in the dungeon, RynthNav says which cell: " + string.Join(" | ", nav));
            run.OnChat("[RynthNav] inside: Thessil is here (Thessil is in cell 01A2012D)");
            Check(!run.Travelling && ai.Exists(l => l == "dungeon to 01A2012D") && ai.Exists(l => l.StartsWith("talk Thessil")), "inside: walked there: " + string.Join(" | ", ai));

            // Not in this dungeon by the Atlas: patrolled as before.
            run.Back(); nav.Clear(); ai.Clear();
            run.Next();
            run.OnChat("[RynthNav] inside: none of these is someone inside a dungeon: Thessil");
            Check(!run.Travelling && ai.Exists(l => l.StartsWith("dungeon patrol")) && ai.Exists(l => l.StartsWith("talk Thessil")), "inside: not here: the dungeon is patrolled: " + string.Join(" | ", ai));
            run.Stop();

            // Already in the person's dungeon when the go starts: RynthNav names the cell at once ("you're in ...").
            nav.Clear(); ai.Clear();
            run.OnWhere(false, 0);
            run.Start(q, _ => false, loot: false);
            run.OnChat("[RynthNav] goto: you're in the Warren: Gharrok is inside (Gharrok is in cell 01A20270)");
            Check(!run.Travelling && run.Note.Contains("Gharrok"), "inside: \"you're in ...: X is inside (cell)\" is an arrival: " + run.Note);
            run.Stop();

            // Hand-in: the quest's own hand-in step, else a step of its own from the rewards and the person it starts with.
            var hq = new GuideQuest { Title = "Collar", StartsWith = "Orla Venn" };
            hq.Steps.Add(new GuideStep { Text = "Kill the wolf and loot Bramble's Collar.", Items = new List<string> { "Bramble's Collar" } });
            hq.Steps.Add(new GuideStep { Text = "Return the collar to Orla Venn.", Stamps = new List<string> { "CollarReturned" } });
            var h = QuestHandIn.HandInOf(hq);
            Check(h is { } a1 && a1.Step == 1 && ReferenceEquals(a1.Quest, hq), "hand-in: the quest's own hand-in step");
            Check(QuestHandIn.HereLine(hq, 1) == "handin Orla Venn | Bramble's Collar", "hand-in here: RynthAi's line: " + QuestHandIn.HereLine(hq, 1));
            var kq = new GuideQuest { Title = "Tusks", StartsWith = "Hask" };
            kq.Steps.Add(new GuideStep { Text = "Kill Matriarch Boars for their tusks." });
            kq.Rewards.Add("For Hand in Matriarch Boar Tusk:");
            var k = QuestHandIn.HandInOf(kq);
            Check(k is { } a2 && a2.Quest.Steps.Count == 1 && QuestNames.IsHandIn(a2.Quest.Steps[0]) && QuestNames.HandInItems(a2.Quest, 0).Contains("Matriarch Boar Tusk")
                  && QuestNames.TargetsAt(a2.Quest, 0).Contains("Hask"),
                "hand-in: rewards for handing in, to the person it starts with: " + (k?.Quest.Steps[0].Text ?? "none"));
            Check(QuestHandIn.HandInOf(new GuideQuest { Title = "Walk" }) == null, "hand-in: nothing to hand in, none");
        }
    }
}
