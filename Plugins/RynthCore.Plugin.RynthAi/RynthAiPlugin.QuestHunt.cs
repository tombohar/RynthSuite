// A quest run's kill task hunt verbs (2026-12-13), sent with the "questloot" broker action (RynthAiPlugin.QuestRun.cs):
//   hunt [start|stop]        the outdoor hunt on or off (the same as /ra hunt start|stop)
//   navload <name>           a NavProfiles route loaded and started (the same as /ra nav load, then navigation on)
//   mobarea <monster name>   where the monster tracker saw it: the middle of its biggest outdoor area. Answered in chat
//                            ("[RynthAi] Quest: mob area X at 12.3N, 45.6E (7 spots)" or "...: none known"), which the
//                            run reads; it walks there with RynthNav and starts the hunt on arrival.
// So a kill task with no wiki place can still reach its monsters. The idea is from Silentkelpie's Kill Tasks Auto route
// (rynth/RynthSuite PR #12); re-implemented on our monster location tracker (CreatureData\MobLocationStore).
using System;

namespace RynthCore.Plugin.RynthAi;

public sealed partial class RynthAiPlugin
{
    /// <summary>What a run reads back for a mob area: the start of RynthAi's chat line.</summary>
    internal const string QuestMobAreaPrefix = "[RynthAi] Quest: mob area ";

    /// <summary>A hunt, navload or mobarea verb's answer, or null when <paramref name="line"/> isn't one.</summary>
    private (bool Ok, string Text)? TryQuestHunt(string line)
    {
        line = (line ?? "").Trim();
        int sp = line.IndexOf(' ');
        string verb = (sp < 0 ? line : line.Substring(0, sp)).ToLowerInvariant();
        string rest = sp < 0 ? "" : line.Substring(sp + 1).Trim();
        switch (verb)
        {
            case "hunt":
                return QuestHuntVerb(rest.ToLowerInvariant());
            case "navload":
                return QuestNavLoad(rest);
            case "mobarea":
                return QuestMobArea(rest);
            default:
                return null;
        }
    }

    private (bool Ok, string Text) QuestHuntVerb(string rest)
    {
        if (rest is "" or "start" or "on")
        {
            if (HuntActive) return (true, "[RynthAi] Quest: outdoor hunt already on.");
            StartHunt();
            return HuntActive
                ? (true, "[RynthAi] Quest: outdoor hunt on (kill task hunt spot).")
                : (false, "[RynthAi] Quest: outdoor hunt did not start (indoors, no map, or settings not ready).");
        }
        if (rest is "stop" or "off")
        {
            if (!HuntActive) return (true, "[RynthAi] Quest: outdoor hunt was already off.");
            if (_dunHunt.Active) StopDunHunt("quest run", say: false); else StopHunt("quest run", say: false);
            return (true, "[RynthAi] Quest: outdoor hunt stopped.");
        }
        return (false, "[RynthAi] questloot hunt start | stop");
    }

    private (bool Ok, string Text) QuestNavLoad(string name)
    {
        if (name.Length == 0) return (false, "[RynthAi] questloot navload <NavProfiles name>");
        if (_dashboard == null) return (false, "[RynthAi] Quest: RynthAi's settings aren't loaded yet.");
        string result = _dashboard.LoadNavByName(name);
        bool bad = result.Contains("Can't use", StringComparison.OrdinalIgnoreCase)
                   || result.Contains("Couldn't create", StringComparison.OrdinalIgnoreCase)
                   || result.Contains("No nav named", StringComparison.OrdinalIgnoreCase)
                   || result.Contains("navs are named", StringComparison.OrdinalIgnoreCase);
        if (!bad)
        {
            var s = _dashboard.Settings;
            s.RearmFinishedNavRoute();
            s.EnableNavigation = true;
            if (!s.IsMacroRunning) s.SetMacroRunning(true, "kill task nav route");
            if (s.BotAction != "Navigating") s.BotAction = "Default";
            _dashboard.SaveSettings();
        }
        return (!bad, result.StartsWith("[RynthAi]", StringComparison.Ordinal) ? result : "[RynthAi] Quest: " + result);
    }

    /// <summary>The monster tracker's answer for a kill task's creature, said in chat for the run to read.</summary>
    private (bool Ok, string Text) QuestMobArea(string name)
    {
        if (name.Length == 0) return (false, "[RynthAi] questloot mobarea <monster name>");
        SyncMobLocationServer();   // the store follows the server even with tracking off: what was learned is still read
        if (_mobLocations.ServerKey.Length > 0 && _mobLocations.TryOutdoorArea(name, out string matched, out string coords, out int spots))
            return (true, $"{QuestMobAreaPrefix}{matched} at {coords} ({spots} spot{(spots == 1 ? "" : "s")})");
        return (true, $"{QuestMobAreaPrefix}{name}: none known");
    }
}
