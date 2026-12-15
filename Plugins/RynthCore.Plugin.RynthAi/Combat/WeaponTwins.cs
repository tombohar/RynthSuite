using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace RynthCore.Plugin.RynthAi;

/// <summary>
/// Tells listed weapons with the same name apart in the pickers ("Olthoi Voidclaw" twice): each
/// twin gets " - " and the first item-info fields it doesn't share with the others ("Tinks 4,
/// 152-236"); a twin left with nothing of its own (not carried, not appraised, or a true copy)
/// gets the low four hex digits of its object id ("#1A2B") instead. Names that are unique are
/// left alone. Pure: the facts are read by the caller (the Mag-style item info fields).
/// </summary>
internal static class WeaponTwins
{
    /// <summary>Most differing fields shown per twin.</summary>
    public const int MaxFacts = 2;
    /// <summary>A longer tag is cut to this many characters.</summary>
    public const int MaxTagLength = 40;

    public readonly record struct Entry(int Id, string Name, IReadOnlyList<string> Facts);

    /// <summary>The picker name for every entry, by id: the name, with a tag for a twin.</summary>
    public static Dictionary<int, string> Names(IReadOnlyList<Entry> entries)
    {
        var names = new Dictionary<int, string>(entries.Count);
        var groups = new Dictionary<string, List<Entry>>(StringComparer.OrdinalIgnoreCase);
        var order = new List<string>();
        foreach (Entry e in entries)
        {
            names[e.Id] = e.Name;
            if (!groups.TryGetValue(e.Name, out var g)) { g = new List<Entry>(); groups[e.Name] = g; order.Add(e.Name); }
            if (!g.Exists(x => x.Id == e.Id)) g.Add(e);
        }
        foreach (string key in order)
        {
            List<Entry> g = groups[key];
            if (g.Count < 2) continue;
            foreach (var (id, tag) in Tags(g)) names[id] = g.Find(x => x.Id == id).Name + " - " + tag;
        }
        return names;
    }

    /// <summary>One tag per twin: the fields not every twin has, else (or when two tags would
    /// still read the same) the id's low digits.</summary>
    private static List<(int Id, string Tag)> Tags(List<Entry> twins)
    {
        var shared = new HashSet<string>(twins[0].Facts, StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < twins.Count; i++) shared.IntersectWith(twins[i].Facts);

        var tags = new List<(int Id, string Tag)>(twins.Count);
        foreach (Entry t in twins)
        {
            var sb = new StringBuilder();
            int n = 0;
            foreach (string f in t.Facts)
            {
                if (string.IsNullOrWhiteSpace(f) || shared.Contains(f)) continue;
                if (n++ > 0) sb.Append(", ");
                sb.Append(f.Trim());
                if (n == MaxFacts) break;
            }
            string tag = sb.ToString();
            if (tag.Length > MaxTagLength) tag = tag.Substring(0, MaxTagLength - 1).TrimEnd(' ', ',') + "…";
            tags.Add((t.Id, tag));
        }

        var count = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var (_, tag) in tags) count[tag] = count.TryGetValue(tag, out int c) ? c + 1 : 1;
        for (int i = 0; i < tags.Count; i++)
        {
            var (id, tag) = tags[i];
            if (tag.Length > 0 && count[tag] == 1) continue;
            string hex = "#" + (unchecked((uint)id) & 0xFFFF).ToString("X4", CultureInfo.InvariantCulture);
            tags[i] = (id, tag.Length > 0 ? tag + " " + hex : hex);
        }
        return tags;
    }
}
