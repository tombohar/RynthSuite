using System;
using System.IO;
using System.Linq;
using System.Reflection;
using RynthCore.Plugin.RynthAi;
using RynthCore.Plugin.RynthAi.LegacyUi;
using RynthCore.Plugin.Shared;
using RynthCore.RynthAiHostTests.Fakes;
using RynthCore.RynthAiTests.Harness;

namespace RynthCore.RynthAiHostTests.Tests;

// 2026-11-29: after a power loss a character's settings profile marker (active_profile.txt) was lost
// or emptied and RynthAi silently loaded Default. ActiveProfileMarker writes it through a flushed temp
// file swapped in (the previous good copy kept as .bak, holding the same name) and reads it with
// fallbacks: the marker, its .bak, the profile json saved last, Default. A fallback is logged, said
// once in chat at login, and the marker is written again. Scratch folders only.
internal static class ActiveProfileMarkerTests
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    public static void Register(Runner r)
    {
        r.Add("profile marker: written through a temp file, .bak holds the same name, nothing rewritten when unchanged", WriteSafely);
        r.Add("profile marker: read falls back marker -> .bak -> newest profile json -> Default", ReadFallbacks);
        r.Add("profile marker: a lost marker at login loads the right profile, says it once, writes the marker again", LoginFallback);
    }

    private static string Dir(string name)
    {
        string dir = Path.Combine(Program.TempRoot, "profile-marker", name);
        if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void Profile(string dir, string name, DateTime writtenUtc)
    {
        string path = Path.Combine(dir, name + ".json");
        File.WriteAllText(path, "{}");
        File.SetLastWriteTimeUtc(path, writtenUtc);
    }

    private static readonly DateTime T0 = new(2026, 11, 28, 12, 0, 0, DateTimeKind.Utc);

    // ── Write ────────────────────────────────────────────────────────────────

    private static void WriteSafely()
    {
        string dir = Dir("write");
        string marker = Path.Combine(dir, ActiveProfileMarker.FileName), bak = marker + ActiveProfileMarker.BackupSuffix;

        ActiveProfileMarker.Write(dir, "Hunt");
        Check.Eq(File.ReadAllText(marker), "Hunt", "the marker");
        Check.Eq(File.ReadAllText(bak), "Hunt", ".bak is a copy of the marker in use");
        Check.Eq(Directory.GetFiles(dir, "*.tmp").Length, 0, "no temp file left");

        // A settings save writes the marker every time: when it already says so, nothing is written.
        DateTime old = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(marker, old);
        File.SetLastWriteTimeUtc(bak, old);
        ActiveProfileMarker.Write(dir, "Hunt");
        Check.Eq(File.GetLastWriteTimeUtc(marker), old, "unchanged: the marker isn't rewritten");
        Check.Eq(File.GetLastWriteTimeUtc(bak), old, "unchanged: nor its .bak");

        // A switch: both hold the new name (a lost marker then falls back to the profile in use,
        // not the one before the switch).
        ActiveProfileMarker.Write(dir, "Farm");
        Check.Eq(File.ReadAllText(marker), "Farm", "switched");
        Check.Eq(File.ReadAllText(bak), "Farm", ".bak follows the switch");

        // A marker cut by a power loss (empty, or NULs) is replaced, and never kept as the .bak.
        File.WriteAllText(marker, "");
        ActiveProfileMarker.Write(dir, "Farm");
        Check.Eq(File.ReadAllText(marker), "Farm", "an empty marker is written again");
        Check.Eq(File.ReadAllText(bak), "Farm", "and the empty one isn't the .bak");
        File.WriteAllBytes(marker, new byte[16]);
        Check.Null(ActiveProfileMarker.ReadName(marker), "a marker of NULs holds no name");
        ActiveProfileMarker.Write(dir, "Farm");
        Check.Eq(ActiveProfileMarker.ReadName(marker), "Farm", "NULs replaced");
        Check.Eq(Directory.GetFiles(dir).Length, 2, "only the marker and its .bak");

        // A read-only marker is the caller's (DataWriteGuard clears the attribute first); a bad name is refused.
        Check.Throws<ArgumentException>(() => ActiveProfileMarker.Write(dir, "  "), "a blank name is never written");
        Check.Throws<ArgumentException>(() => ActiveProfileMarker.Write(dir, "a/b"), "nor a path");
        Check.Eq(File.ReadAllText(marker), "Farm", "the marker is untouched by a refused write");
    }

    // ── Read ─────────────────────────────────────────────────────────────────

    private static void ReadFallbacks()
    {
        string dir = Dir("read");
        string marker = Path.Combine(dir, ActiveProfileMarker.FileName), bak = marker + ActiveProfileMarker.BackupSuffix;

        // A new character: no files at all. Default, nothing to say.
        var r = ActiveProfileMarker.Resolve(dir);
        Check.Eq(r.Name, "Default", "new character: Default");
        Check.Eq(r.From, ActiveProfileMarker.Source.Default, "from the default");
        Check.False(r.Announce, "new character: nothing to say");

        // A character from before the marker: only Default.json. Nothing was lost, nothing said.
        Profile(dir, "Default", T0);
        r = ActiveProfileMarker.Resolve(dir);
        Check.Eq(r.Name, "Default", "only Default.json");
        Check.False(r.Announce, "nothing to say");

        Profile(dir, "Hunt", T0.AddMinutes(-10));
        Profile(dir, "Farm", T0.AddMinutes(-20));
        File.WriteAllText(marker, "Farm");
        File.WriteAllText(bak, "Hunt");
        r = ActiveProfileMarker.Resolve(dir);
        Check.Eq(r.Name, "Farm", "the marker wins");
        Check.False(r.UsedFallback, "no fallback");
        Check.False(r.Announce, "nothing said");

        File.WriteAllText(marker, "  Farm \r\n");
        Check.Eq(ActiveProfileMarker.Resolve(dir).Name, "Farm", "spaces and a line end are trimmed");

        // The marker emptied (the power loss): its .bak, even though Default.json was written later.
        File.WriteAllText(marker, "");
        r = ActiveProfileMarker.Resolve(dir);
        Check.Eq(r.Name, "Hunt", "empty marker: the .bak");
        Check.Eq(r.From, ActiveProfileMarker.Source.Backup, "from the .bak");
        Check.Eq(r.MarkerState, "empty or unreadable", "what was wrong");
        Check.True(r.Announce, "said");

        // The marker gone.
        File.Delete(marker);
        r = ActiveProfileMarker.Resolve(dir);
        Check.Eq(r.Name, "Hunt", "missing marker: the .bak");
        Check.Eq(r.MarkerState, "missing", "missing");

        // The marker names a profile that doesn't exist: falls through.
        File.WriteAllText(marker, "Gone");
        r = ActiveProfileMarker.Resolve(dir);
        Check.Eq(r.Name, "Hunt", "a marker naming no json falls through to the .bak");
        Check.Eq(r.MarkerState, "set to 'Gone', which has no Gone.json", "what was wrong");

        // The .bak names a profile that doesn't exist either: the profile json saved most recently.
        // RynthAi's own monsters.json / metamanager.json, and .bak / .tmp copies, are never picked.
        File.WriteAllText(bak, "AlsoGone");
        Profile(dir, "Hunt", T0.AddMinutes(5));
        Profile(dir, "monsters", T0.AddMinutes(30));
        Profile(dir, "metamanager", T0.AddMinutes(31));
        File.WriteAllText(Path.Combine(dir, "Farm.json.bak"), "{}");
        File.SetLastWriteTimeUtc(Path.Combine(dir, "Farm.json.bak"), T0.AddMinutes(40));
        r = ActiveProfileMarker.Resolve(dir);
        Check.Eq(r.Name, "Hunt", "the newest profile json (not monsters, metamanager or a .bak)");
        Check.Eq(r.From, ActiveProfileMarker.Source.NewestProfile, "from the newest json");
        Check.True(r.Announce, "said");

        // A marker naming a reserved file is no profile either.
        File.WriteAllText(marker, "monsters");
        Check.Eq(ActiveProfileMarker.Resolve(dir).Name, "Hunt", "'monsters' is not a profile");

        // Neither file and no profile json: Default, said (a marker was there).
        foreach (string f in Directory.GetFiles(dir, "*.json")) File.Delete(f);
        r = ActiveProfileMarker.Resolve(dir);
        Check.Eq(r.Name, "Default", "nothing left: Default");
        Check.True(r.Announce, "said, since a marker was there");

        // A folder that doesn't exist (before login, a typo) never throws.
        Check.Eq(ActiveProfileMarker.Resolve(Path.Combine(dir, "nope")).Name, "Default", "no folder: Default");
        Check.Eq(ActiveProfileMarker.Resolve(string.Empty).Name, "Default", "no folder name: Default");
    }

    // ── Through the dashboard's login ────────────────────────────────────────

    private static LegacyDashboardRenderer Dash(string root, out LegacyUiSettings s)
    {
        FakeHost.Reset();
        DataWriteGuard.Reset();
        var dash = new LegacyDashboardRenderer(FakeHost.Create());
        foreach (var (field, sub) in new[] { ("_navFolder", "NavProfiles"), ("_metaFolder", "MetaFiles"), ("_lootFolder", "LootProfiles") })
        {
            string folder = Path.Combine(root, sub);
            Directory.CreateDirectory(folder);
            typeof(LegacyDashboardRenderer).GetField(field, Any)!.SetValue(dash, folder);
        }
        s = (LegacyUiSettings)typeof(LegacyDashboardRenderer).GetField("_settings", Any)!.GetValue(dash)!;
        FakeHost.WorldName = "TestWorld";
        return dash;
    }

    private static LegacyDashboardRenderer Login(string root, out LegacyUiSettings s)
    {
        var dash = Dash(root, out s);
        dash.LoadSettings("Tester");
        return dash;
    }

    private static string[] MarkerChat() => FakeHost.Chat.Where(c => c.Contains("profile marker", StringComparison.Ordinal)).ToArray();

    private static void LoginFallback()
    {
        string root = Dir("login");
        LegacyDashboardRenderer.ProfilesBase = Path.Combine(root, "SettingsProfiles");
        LegacyDashboardRenderer.MonstersBase = Path.Combine(root, "MonsterProfiles");
        string? buffs = BuffProfileStore.FolderOverride;
        BuffProfileStore.FolderOverride = Path.Combine(root, "BuffProfiles");
        try
        {
            var dash = Login(root, out var s);
            string dir = Path.Combine(LegacyDashboardRenderer.ProfilesBase, "TestWorld", "Tester");
            string marker = Path.Combine(dir, ActiveProfileMarker.FileName), bak = marker + ActiveProfileMarker.BackupSuffix;
            Check.True(dash.SaveProfileNow(ProfileKind.Settings).Ok, "Default.json saved");
            s.MonsterRange = 33;
            Check.True(dash.SaveProfileAs(ProfileKind.Settings, "Hunt", replace: false).Ok, "Hunt saved and in use");
            Check.Eq(File.ReadAllText(marker), "Hunt", "marker: Hunt");
            Check.Eq(File.ReadAllText(bak), "Hunt", ".bak: Hunt");
            Check.Eq(MarkerChat().Length, 0, "a normal login says nothing about the marker");

            // The power loss: the marker emptied, and Default.json written after Hunt.json.
            File.WriteAllText(marker, "");
            File.SetLastWriteTimeUtc(Path.Combine(dir, "Hunt.json"), T0);
            File.SetLastWriteTimeUtc(Path.Combine(dir, "Default.json"), T0.AddMinutes(1));
            Login(root, out s);
            Check.Eq(s.SelectedProfile, "Hunt", "Hunt is loaded, not Default");
            Check.Eq(s.MonsterRange, 33, "with Hunt's settings");
            string[] said = MarkerChat();
            Check.Eq(said.Length, 1, "said once in chat");
            Check.True(said.Length == 1 && said[0].Contains("marker was empty or unreadable") && said[0].Contains("'Hunt'"), "what and which: " + string.Join(" | ", said));
            Check.True(FakeHost.Logs.Any(l => l.Contains("profile marker") && l.Contains("writing the marker again")), "logged");
            Check.Eq(File.ReadAllText(marker), "Hunt", "the marker is written again");

            // The next login is normal again.
            Login(root, out s);
            Check.Eq(s.SelectedProfile, "Hunt", "Hunt again");
            Check.Eq(MarkerChat().Length, 0, "nothing said the next time");

            // Marker and .bak both gone: the profile saved most recently.
            File.Delete(marker);
            File.Delete(bak);
            File.SetLastWriteTimeUtc(Path.Combine(dir, "Hunt.json"), T0.AddMinutes(5));
            Login(root, out s);
            Check.Eq(s.SelectedProfile, "Hunt", "the newest profile json");
            said = MarkerChat();
            Check.True(said.Length == 1 && said[0].Contains("marker was missing") && said[0].Contains("saved most recently"), "said: " + string.Join(" | ", said));
            Check.Eq(File.ReadAllText(marker), "Hunt", "written again");
            Check.Eq(File.ReadAllText(bak), "Hunt", "with its .bak");

            // A marker naming a profile json that isn't there falls through (to the .bak).
            File.WriteAllText(marker, "Gone");
            Login(root, out s);
            Check.Eq(s.SelectedProfile, "Hunt", "Gone.json missing: the .bak's Hunt");
            said = MarkerChat();
            Check.True(said.Length == 1 && said[0].Contains("set to 'Gone'"), "said: " + string.Join(" | ", said));
            Check.False(File.Exists(Path.Combine(dir, "Gone.json")), "no Gone.json made");
        }
        finally { BuffProfileStore.FolderOverride = buffs; }
    }
}
