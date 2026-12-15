using System.Collections.Generic;
using RynthCore.Plugin.RynthQuest.Data;
using RynthCore.Plugin.Shared;

namespace RynthQuest.Tests
{
    // Who and where a guide step names (SilentKelpie's, Forgejo rynth PR #12): with no coordinates, a run goes to the
    // people and places a step names, talks to the person and hands the quest's items back. Two made-up quests shaped
    // the way the guide writes them.
    internal static partial class Program
    {
        private static GuideStep Step(string text, params string[] items) => new() { Text = text, Items = new List<string>(items) };

        private static void QuestNamesTests()
        {
            var lost = new GuideQuest { Title = "Lost Pet", StartsWith = "Orla Venn", StartsAt = "1.5N, 71.6W in Fort Brackwater" };
            lost.Steps.Add(Step("Talk to Orla Venn in Fort Brackwater."));
            lost.Steps.Add(new GuideStep { Text = "Run to Hollow Ravine at 4.6N, 89.5W.", Coords = new List<string> { "4.6N, 89.5W" } });
            lost.Steps.Add(Step("Kill Bramble and loot Bramble's Collar (Quest Item).", "Bramble's Collar (Quest Item)"));
            lost.Steps.Add(Step("Return the collar to Orla for your rewards."));
            lost.Loot.Add("Bramble's Collar (Quest Item)");

            string J(List<string> l) => string.Join(" || ", l);
            Check(J(QuestNames.Candidates(lost, lost.Steps[0], firstStep: true)) == "Orla Venn || Fort Brackwater || 1.5N, 71.6W in Fort Brackwater",
                "names: 'Talk to Orla Venn in Fort Brackwater': the person, the place, then where the quest starts (not split at its comma): " + J(QuestNames.Candidates(lost, lost.Steps[0], true)));
            Check(QuestNames.IsTalk(lost, lost.Steps[0]) && !QuestNames.IsHandIn(lost.Steps[0]), "names: 'Talk to': talk, no hand-in");
            Check(J(QuestNames.Candidates(lost, lost.Steps[2])) == "Bramble", "names: 'Kill Bramble and loot Bramble's Collar': the item's name isn't a name: " + J(QuestNames.Candidates(lost, lost.Steps[2])));
            Check(!QuestNames.IsTalk(lost, lost.Steps[2]) && !QuestNames.IsHandIn(lost.Steps[2]), "names: a kill step talks to nobody");
            Check(J(QuestNames.Candidates(lost, lost.Steps[3])) == "Orla Venn", "names: 'Return the collar to Orla': the quest's person in full: " + J(QuestNames.Candidates(lost, lost.Steps[3])));
            Check(QuestNames.IsHandIn(lost.Steps[3]) && J(QuestNames.HandInItems(lost, 3)) == "Bramble's Collar (Quest Item)",
                "names: 'Return the collar': a hand-in of the collar got before it");
            Check(QuestNames.HandInItems(lost, 1).Count == 0, "names: before the collar is looted there is nothing to hand in");

            var note = new GuideQuest { Title = "Note of Thanks", StartsWith = "Corran ibn Halev / Ilsabet", StartsAt = "North Sandmere Outpost / East Sandmere Outpost" };
            note.Steps.Add(Step("From Sandmere follow the paths either north to the North Sandmere Outpost or east to the East Sandmere Outpost."));
            note.Steps.Add(Step("In the north outpost you will find Corran ibn Halev who will give you a Congratulations (Corran ibn Halev) note to be signed by Ilsabet in the east outpost.", "Congratulations (Corran ibn Halev)"));
            note.Steps.Add(Step("Take the note to Ilsabet and she will sign it and hand you Congratulations (Corran ibn Halev & Ilsabet).", "Congratulations (Corran ibn Halev & Ilsabet)"));
            note.Steps.Add(new GuideStep { Text = "Head back to Sandmere and find Tavi al-Rumen, she is in the Bluewater tavern at 21.7S, 1.6W.", Coords = new List<string> { "21.7S, 1.6W" } });
            note.Steps.Add(Step("Hand her each note of congratulation to receive Thank You Note (Ilsabet) and Thank You Note (Corran ibn Halev)", "Thank You Note (Ilsabet)", "Thank You Note (Corran ibn Halev)"));
            note.Loot.Add("Congratulations (Corran ibn Halev)");

            Check(J(QuestNames.Candidates(note, note.Steps[0], true)) == "North Sandmere Outpost || East Sandmere Outpost",
                "names: 'From Sandmere follow the paths ... to the North Sandmere Outpost': where it goes, not where it starts from: " + J(QuestNames.Candidates(note, note.Steps[0], true)));
            Check(J(QuestNames.Candidates(note, note.Steps[1])) == "Corran ibn Halev || Ilsabet" && QuestNames.IsTalk(note, note.Steps[1]),
                "names: 'you will find Corran ibn Halev': 'ibn' joins the name; talk: " + J(QuestNames.Candidates(note, note.Steps[1])));
            Check(J(QuestNames.Candidates(note, note.Steps[2])) == "Ilsabet",
                "names: a person named only inside an item's name ('Congratulations (Corran ibn Halev & Ilsabet)') isn't the step's: " + J(QuestNames.Candidates(note, note.Steps[2])));
            Check(QuestNames.IsHandIn(note.Steps[2]) && J(QuestNames.HandInItems(note, 2)) == "Congratulations (Corran ibn Halev)",
                "names: 'Take the note to Ilsabet ... hand you X': hands over Corran's note, not the one it gets back");
            Check(J(QuestNames.Candidates(note, note.Steps[3])).Contains("Tavi al-Rumen"), "names: 'al-' joins the name (Tavi al-Rumen): " + J(QuestNames.Candidates(note, note.Steps[3])));
            Check(QuestNames.Candidates(note, note.Steps[4]).Count == 0 && J(QuestNames.TargetsAt(note, 4)).Contains("Tavi al-Rumen"),
                "names: 'Hand her each note': nobody named, so the person of the step before");
            Check(QuestNames.IsHandIn(note.Steps[4]) && !QuestNames.IsHandIn(Step("She will hand you a note.")), "names: 'hand you' is getting, not a hand-in");
        }
    }
}
