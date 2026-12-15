using System;
using System.Collections.Generic;

namespace RynthCore.Plugin.RynthAi;

// The quest loot list: items to pick up by name, on top of the loot profile, for a quest being run. A quest
// run (the plugin-command broker's "questloot" action, "add <name>") puts the quest's items here and takes them
// off when the run ends; "/ra questloot add|remove|clear|list|on|off" does the same by hand. Kept for the
// session only (the loot profile is where lasting rules go; a logout empties it). Checked first in
// ClassifyLootItem (CorpseOpenController.cs), so corpses and the ground both take them, the ground even with
// Ground Loot off (GroundLootController.cs). Empty, nothing about looting changes. Pump thread.
internal static class QuestLootList
{
    public const string RuleLabel = "quest loot";
    public const int MaxItems = 64;

    private static readonly HashSet<string> Names = new(StringComparer.OrdinalIgnoreCase);
    // The names without a note in brackets at the end: a wiki's "Darling's Collar (Quest Item)" is
    // "Darling's Collar" in the game.
    private static readonly Dictionary<string, int> BareNames = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The list applies (on by default; "/ra questloot off" pauses it without forgetting it).</summary>
    public static bool Enabled = true;

    public static int Count => Names.Count;
    public static IEnumerable<string> Items => Names;

    /// <summary>The list is on and has items: a quest run's pickups are active.</summary>
    public static bool Active => Enabled && Names.Count > 0;

    /// <summary>
    /// The item is on the list and the list is on: its name as listed (any case), or without a note in
    /// brackets at the end on either side (<see cref="BareName"/>).
    /// </summary>
    public static bool Wants(string? itemName)
    {
        if (!Active || string.IsNullOrWhiteSpace(itemName)) return false;
        string name = itemName.Trim();
        return Names.Contains(name) || BareNames.ContainsKey(BareName(name));
    }

    public static void Clear()
    {
        Names.Clear();
        BareNames.Clear();
    }

    /// <summary>An item's name without a note in brackets at the end ("Darling's Collar (Quest Item)").</summary>
    internal static string BareName(string? name)
    {
        name = (name ?? "").Trim();
        int open = name.LastIndexOf(" (", StringComparison.Ordinal);
        return open > 0 && name.EndsWith(")", StringComparison.Ordinal) ? name.Substring(0, open).Trim() : name;
    }

    private static bool Add(string name)
    {
        if (!Names.Add(name)) return false;
        string bare = BareName(name);
        BareNames[bare] = BareNames.TryGetValue(bare, out int n) ? n + 1 : 1;
        return true;
    }

    private static bool Remove(string name)
    {
        // The listed spelling, whatever the case the remove gives.
        string? listed = null;
        foreach (string n in Names)
            if (n.Equals(name, StringComparison.OrdinalIgnoreCase)) { listed = n; break; }
        if (listed == null || !Names.Remove(listed)) return false;
        string bare = BareName(listed);
        if (BareNames.TryGetValue(bare, out int c))
        {
            if (c <= 1) BareNames.Remove(bare);
            else BareNames[bare] = c - 1;
        }
        return true;
    }

    /// <summary>The usage line for a line no verb takes.</summary>
    public const string Usage = "[RynthAi] /ra questloot add <name> | remove <name> | clear | list | on | off | have <item> | <item> | "
                              + "talk <name> || <name> | handin <name> || <name> | <item> | profile [off] | build <quest>|<item> | "
                              + "dungeon patrol|goto <NS> <EW>|to <cell>|stop|enter [near]";

    /// <summary>"add Shiny Red Stone", "remove X", "clear", "list", "on", "off": what to say, and whether it worked.</summary>
    public static (bool Ok, string Text) Apply(string line)
    {
        line = (line ?? "").Trim();
        int sp = line.IndexOf(' ');
        string verb = (sp < 0 ? line : line.Substring(0, sp)).ToLowerInvariant();
        string name = sp < 0 ? "" : line.Substring(sp + 1).Trim().Trim('"').Trim();
        switch (verb)
        {
            case "add":
                if (name.Length == 0) return (false, "[RynthAi] /ra questloot add <exact item name>");
                if (Names.Count >= MaxItems && !Names.Contains(name)) return (false, $"[RynthAi] The quest loot list is full ({MaxItems} items): /ra questloot clear.");
                return Add(name) ? (true, $"[RynthAi] Quest loot: picking up '{name}' ({Names.Count} on the list).") : (true, $"[RynthAi] Quest loot: '{name}' is on the list already.");
            case "remove":
            case "del":
                return Remove(name) ? (true, $"[RynthAi] Quest loot: '{name}' off the list ({Names.Count} left).") : (false, $"[RynthAi] Quest loot: '{name}' isn't on the list.");
            case "clear":
                int n = Names.Count;
                Clear();
                return (true, $"[RynthAi] Quest loot list cleared ({n} items).");
            case "on":
            case "off":
                Enabled = verb == "on";
                return (true, $"[RynthAi] Quest loot list {(Enabled ? "on" : "off")} ({Names.Count} items).");
            case "":
            case "list":
                return (true, Names.Count == 0
                    ? "[RynthAi] The quest loot list is empty. /ra questloot add <name> (a quest run fills it)."
                    : $"[RynthAi] Quest loot ({(Enabled ? "on" : "off")}): " + string.Join(", ", Names));
            default:
                return (false, Usage);
        }
    }
}
