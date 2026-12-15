using System.Collections.Generic;
using RynthCore.Plugin.RynthQuest.Data;
using RynthCore.Plugin.Shared;

namespace RynthQuest.Tests
{
    // Society quest runs use the player's CH / EW / RB alternatives (SilentKelpie's, Forgejo rynth PR #12). Made-up
    // quests shaped like the guide's society pages.
    internal static partial class Program
    {
        private static void SocietyQuestResolveTests()
        {
            var ew = new SocietyStanding("Eldrytch Web");
            Check(ew.IsMember && SocietyQuestResolve.Code(ew) == "EW" && SocietyQuestResolve.StrongholdName(ew) == "Eldrytch Web Stronghold",
                "society resolve: EW code and stronghold name");
            Check(!new SocietyStanding("").IsMember && !new SocietyStanding("None").IsMember && !default(SocietyStanding).IsMember
                  && new SocietyStanding("radiant blood").SocietyName == "Radiant Blood",
                "society: none for anything but the three names; the name in any case");

            var fort = new GuideQuest
            {
                Title = "Test Fort Duty",
                SocietyRank = "Lord",
                StartsAt = "Marsh City at: 12.1S, 30.3W (CH) 11.4S, 33.8W (EW) 13.6S, 31.8W (RB)",
                StartsWith = "Fort Commander",
                Steps =
                {
                    new GuideStep
                    {
                        Text = "Speak to the Fort Commander of your respective faction to start.",
                        Coords = { "11.4S, 33.8W", "13.6S, 31.8W", "12.1S, 30.3W" },
                    },
                },
            };
            Check(SocietyQuestResolve.NeedsFilter(fort), "society resolve: a fort quest needs a filter");
            GuideQuest ewFort = SocietyQuestResolve.ForPlayer(fort, ew);
            Check(ewFort.StartsAt.Contains("11.4S, 33.8W", System.StringComparison.OrdinalIgnoreCase)
                  && !ewFort.StartsAt.Contains("12.1S", System.StringComparison.OrdinalIgnoreCase)
                  && !ewFort.StartsAt.Contains("13.6S", System.StringComparison.OrdinalIgnoreCase),
                "society resolve: StartsAt keeps only the EW coordinates: " + ewFort.StartsAt);
            Check(ewFort.Steps[0].Coords.Count == 1
                  && ewFort.Steps[0].Coords[0].Contains("11.4S", System.StringComparison.OrdinalIgnoreCase),
                "society resolve: the step's coordinates keep only the EW fort");
            Check(ewFort.Title == fort.Title && ewFort.SocietyRank == fort.SocietyRank && fort.Steps[0].Coords.Count == 3, "society resolve: a copy; the guide's quest is untouched");

            var isle = new GuideQuest
            {
                Title = "Test Isle Delivery",
                SocietyRank = "Initiate",
                StartsAt = "Faction Stronghold (east wing)",
                StartsWith = "Maren the Swift (CH) Joss Lightstep (EW) Pell the Watcher (RB)",
                Steps =
                {
                    new GuideStep { Text = "Speak to the appropriate person in your Faction Stronghold to receive a parcel." },
                },
            };
            var ch = new SocietyStanding("Celestial Hand");
            GuideQuest chIsle = SocietyQuestResolve.ForPlayer(isle, ch);
            Check(chIsle.StartsWith.Contains("Maren", System.StringComparison.OrdinalIgnoreCase)
                  && !chIsle.StartsWith.Contains("Joss", System.StringComparison.OrdinalIgnoreCase)
                  && !chIsle.StartsWith.Contains("Pell", System.StringComparison.OrdinalIgnoreCase),
                "society resolve: StartsWith keeps only the CH person: " + chIsle.StartsWith);
            Check(chIsle.StartsAt.StartsWith("Celestial Hand Stronghold", System.StringComparison.Ordinal),
                "society resolve: Faction Stronghold -> Celestial Hand Stronghold: " + chIsle.StartsAt);
            Check(chIsle.Steps[0].Text.Contains("Celestial Hand Stronghold", System.StringComparison.Ordinal),
                "society resolve: the step's text names the stronghold");

            string hint = QuestRunner.PortalHint(chIsle.Steps[0], ch);
            Check(hint.Contains("Celestial", System.StringComparison.OrdinalIgnoreCase)
                  && hint.Contains("Hand", System.StringComparison.OrdinalIgnoreCase)
                  && hint.Contains("Stronghold", System.StringComparison.OrdinalIgnoreCase),
                "society resolve: the portal hint prefers the society's stronghold words: " + hint);

            // Not a member: the guide's quest as it is.
            GuideQuest raw = SocietyQuestResolve.ForPlayer(isle, default);
            Check(ReferenceEquals(raw, isle), "society resolve: a non-member keeps the original quest");

            // A run of it: the society says so and goes to the player's fort.
            var nav = new List<string>(); var said = new List<string>();
            var run = new QuestRunner(l => { nav.Add(l); return true; }, _ => true, said.Add);
            run.OnWhere(false, 0);
            run.Start(fort, _ => false, loot: false, society: ew);
            Check(said.Exists(l => l.Contains("Eldrytch Web (EW)")) && nav.Count == 1 && nav[0] == "go 11.4S, 33.8W" && run.SocietyName == "Eldrytch Web",
                "society run: the EW fort: " + string.Join(" | ", nav));
            run.Stop();
            said.Clear();
            run.Start(fort, _ => false, loot: false);
            Check(said.Exists(l => l.Contains("not in a society")), "society run: no society: says so");
            run.Stop();
        }
    }
}
