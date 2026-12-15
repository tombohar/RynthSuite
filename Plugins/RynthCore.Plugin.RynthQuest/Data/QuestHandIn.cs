// Going to hand a quest in (SilentKelpie's "Go and hand in", Forgejo rynth PR #12; re-implemented for RynthQuest).
// A run from the quest's last hand-in step: RynthNav to the person, then RynthAi's "questloot handin" of the quest's
// items there. A quest whose guide has no hand-in step but whose rewards are for handing something in ("For Hand in
// Matriarch Boar Tusk:") hands it to the person it starts with. Host-free: the tests drive it.
using System;
using System.Collections.Generic;
using RynthCore.Plugin.Shared;

namespace RynthCore.Plugin.RynthQuest.Data;

internal static class QuestHandIn
{
    /// <summary>
    /// What hands the quest in: the quest itself and its last hand-in step, or a one-step quest made from its
    /// rewards' items and the person it starts with. Null when neither is known.
    /// </summary>
    public static (GuideQuest Quest, int Step)? HandInOf(GuideQuest q)
    {
        for (int i = q.Steps.Count - 1; i >= 0; i--)
            if (QuestNames.IsHandIn(q.Steps[i])) return (q, i);
        List<string> items = QuestNames.RewardItems(q);
        foreach (string it in q.Loot)
            if (!items.Exists(x => x.Equals(it, StringComparison.OrdinalIgnoreCase))) items.Add(it);
        string who = q.StartsWith.Trim();
        if (items.Count == 0 || who.Length == 0) return null;
        var hand = new GuideQuest { Title = q.Title, Url = q.Url, StartsWith = q.StartsWith, StartsAt = q.StartsAt };
        hand.Loot.AddRange(items);
        hand.Steps.Add(new GuideStep { Text = $"Return to {who} and hand in the {string.Join(", ", items)}." });
        return (hand, 0);
    }

    /// <summary>
    /// RynthAi's "questloot" line that hands the step's items to its people near the player ("handin A || B | item |
    /// item"), or null when the step names nobody.
    /// </summary>
    public static string? HereLine(GuideQuest q, int step)
    {
        List<string> who = QuestNames.TargetsAt(q, step);
        if (who.Count == 0) return null;
        List<string> items = QuestNames.HandInItems(q, step);
        return "handin " + string.Join(" || ", who)
            + (items.Count > 0 ? " | " + string.Join(" | ", items.ConvertAll(i => i.Replace('|', '/'))) : "");
    }
}
