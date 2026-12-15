// ============================================================================
//  Kill task hunt area lookup (2026-12-13): the monster a kill task names, found by name in the monster
//  location tracker's file (MobLocationStore), and the middle of its biggest outdoor area. A quest run
//  with the Auto hunt spot asks for it ("questloot mobarea <name>", RynthAiPlugin.QuestHunt.cs), walks
//  there with RynthNav and starts the outdoor hunt on arrival.
//  The idea is from Silentkelpie's Kill Tasks Auto route (rynth/RynthSuite PR #12); his lookup read his own
//  mob_locations.json, this one reads ours.
//
//  A name matches by score: 3 the same name, 2 the same key (case, spaces and a plural "s" left out:
//  "Drudge Lurker" finds "Drudge Lurkers"), 1 one key inside the other (keys of five letters or more).
//  The best score wins, then the monster with the most sightings; a monster seen only in dungeons has no
//  outdoor area, so the next one is tried.
// ============================================================================

using System;
using System.Text;

namespace RynthCore.Plugin.RynthAi.CreatureData;

internal static class MobHuntLookup
{
    /// <summary>A monster's name as a key: letters and digits, lower case, a plural "s" dropped.</summary>
    internal static string Key(string? name)
    {
        var sb = new StringBuilder();
        foreach (char c in name ?? string.Empty)
            if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
        string k = sb.ToString();
        return k.Length > 4 && k.EndsWith('s') ? k.Substring(0, k.Length - 1) : k;
    }

    /// <summary>How well <paramref name="have"/> is the monster <paramref name="want"/> names: 3, 2, 1, or 0 for no match.</summary>
    internal static int Score(string? want, string? have)
    {
        string w = (want ?? string.Empty).Trim(), h = (have ?? string.Empty).Trim();
        if (w.Length == 0 || h.Length == 0) return 0;
        if (w.Equals(h, StringComparison.OrdinalIgnoreCase)) return 3;
        string kw = Key(w), kh = Key(h);
        if (kw.Length == 0 || kh.Length == 0) return 0;
        if (kw == kh) return 2;
        if (kw.Length >= 5 && kh.Length >= 5 && (kh.Contains(kw, StringComparison.Ordinal) || kw.Contains(kh, StringComparison.Ordinal))) return 1;
        return 0;
    }
}
