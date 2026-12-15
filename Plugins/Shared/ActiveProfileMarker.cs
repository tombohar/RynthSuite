using System;
using System.IO;
using System.Text;

namespace RynthCore.Plugin.Shared;

/// <summary>
/// The per-character settings profile marker, RynthAi\SettingsProfiles\&lt;server&gt;\&lt;character&gt;\active_profile.txt:
/// one line, the name of the settings profile in use (&lt;name&gt;.json beside it). RynthAi writes it
/// (every profile switch, rename, Save As and settings save); the Monster Editor reads it to list the
/// profile's weapons. Linked into both, so they read it the same way.
///
/// 2026-11-29: after a power loss a character's marker was lost or emptied, the reader returned
/// "Default" without a word, and the Default profile (no melee weapon in its Items list) fought with a
/// staff in hand until the character died. File.WriteAllText empties the file before it writes, and
/// the marker was rewritten after every autosave, so a cut at the wrong moment left nothing.
///   - <see cref="Write"/>: written beside it, flushed to the disk, then swapped in (File.Replace),
///     the previous good copy kept as active_profile.txt.bak (which is made to hold the same name, so
///     it is a copy of the marker in use, not of the profile before a switch). Nothing is written
///     when both already hold the name, so a settings save no longer touches the marker.
///   - <see cref="Resolve"/>: the marker, else its .bak, else the profile json saved most recently,
///     else Default. A name whose json doesn't exist falls through too.
/// </summary>
internal static class ActiveProfileMarker
{
    public const string FileName = "active_profile.txt";
    public const string BackupSuffix = ".bak";
    public const string DefaultProfile = "Default";
    private const int MaxNameLength = 128;

    /// <summary>Where a marker comes from (<see cref="Resolve"/>).</summary>
    internal enum Source { Marker, Backup, NewestProfile, Default }

    /// <summary>
    /// The profile to load and how it was found. <see cref="MarkerState"/> says what was wrong with
    /// the marker when it wasn't used ("missing", "empty or unreadable", "set to 'X', which has no X.json").
    /// </summary>
    internal readonly record struct Resolution(string Name, Source From, string MarkerState, bool Announce)
    {
        /// <summary>The marker itself didn't give the profile.</summary>
        public bool UsedFallback => From != Source.Marker;
    }

    public static string PathIn(string charFolder) => Path.Combine(charFolder, FileName);

    /// <summary>
    /// Files in a character's folder that aren't settings profiles: a settings profile can't take one
    /// of these names, and <see cref="Resolve"/> never picks one.
    /// </summary>
    public static bool IsReservedName(string name) =>
        name.Equals("settings", StringComparison.OrdinalIgnoreCase)
        || name.Equals("monsters", StringComparison.OrdinalIgnoreCase)
        || name.Equals("metamanager", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Writes <paramref name="profileName"/> as the marker in <paramref name="charFolder"/>. Throws on
    /// failure (the plugin wraps it in DataWriteGuard.TrySave, which reports it).
    /// </summary>
    public static void Write(string charFolder, string profileName)
    {
        if (string.IsNullOrEmpty(charFolder)) throw new ArgumentException("no character folder", nameof(charFolder));
        string name = (profileName ?? string.Empty).Trim();
        if (!IsUsableName(name)) throw new ArgumentException($"'{profileName}' isn't a profile name", nameof(profileName));
        Directory.CreateDirectory(charFolder);
        string path = PathIn(charFolder), bak = path + BackupSuffix;
        if (Same(ReadName(path), name) && Same(ReadName(bak), name)) return;
        ReplaceWith(path, bak, name);
        // The replace kept the old marker as .bak: after a switch that is the profile before. Once
        // more, so .bak is this name too (a lost marker then falls back to the profile in use).
        if (!Same(ReadName(bak), name)) ReplaceWith(path, bak, name);
    }

    /// <summary>The profile to load for the character in <paramref name="charFolder"/>; never throws.</summary>
    public static Resolution Resolve(string charFolder)
    {
        if (string.IsNullOrEmpty(charFolder)) return new Resolution(DefaultProfile, Source.Default, "missing", false);
        string path = PathIn(charFolder), bak = path + BackupSuffix;
        bool markerFile = SafeExists(path), bakFile = SafeExists(bak);

        string? marker = ReadName(path);
        if (marker != null && ProfileExists(charFolder, marker))
            return new Resolution(marker, Source.Marker, string.Empty, false);

        string state = !markerFile ? "missing"
                     : marker == null ? "empty or unreadable"
                     : $"set to '{marker}', which has no {marker}.json";

        string? fromBak = ReadName(bak);
        if (fromBak != null && ProfileExists(charFolder, fromBak))
            return new Resolution(fromBak, Source.Backup, state, true);

        // A character from before the marker (or a new one) with only Default.json: nothing was lost,
        // so nothing is said. Anything else is: the marker was there, or another profile is picked.
        string? newest = NewestProfile(charFolder);
        if (newest != null)
            return new Resolution(newest, Source.NewestProfile, state,
                markerFile || bakFile || !newest.Equals(DefaultProfile, StringComparison.OrdinalIgnoreCase));
        return new Resolution(DefaultProfile, Source.Default, state, markerFile || bakFile);
    }

    /// <summary>The settings profile json written last in <paramref name="charFolder"/> (its name), or null.</summary>
    internal static string? NewestProfile(string charFolder)
    {
        try
        {
            if (!Directory.Exists(charFolder)) return null;
            string? best = null;
            DateTime bestAt = DateTime.MinValue;
            foreach (string file in Directory.GetFiles(charFolder, "*.json"))
            {
                if (!Path.GetExtension(file).Equals(".json", StringComparison.OrdinalIgnoreCase)) continue;
                string name = Path.GetFileNameWithoutExtension(file);
                if (!IsUsableName(name) || IsReservedName(name)) continue;
                DateTime at;
                try { at = File.GetLastWriteTimeUtc(file); } catch { continue; }
                if (best == null || at > bestAt) { best = name; bestAt = at; }
            }
            return best;
        }
        catch { return null; }
    }

    /// <summary>The name a marker file holds (trimmed; NULs from a cut write dropped), or null when it is missing, empty or not a name.</summary>
    internal static string? ReadName(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            string name = File.ReadAllText(path).Trim().Trim('\0').Trim();
            return IsUsableName(name) ? name : null;
        }
        catch { return null; }
    }

    private static bool IsUsableName(string name) =>
        name.Length > 0 && name.Length <= MaxNameLength
        && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

    private static bool ProfileExists(string charFolder, string name) =>
        !IsReservedName(name) && SafeExists(Path.Combine(charFolder, name + ".json"));

    private static bool SafeExists(string path)
    {
        try { return File.Exists(path); } catch { return false; }
    }

    private static bool Same(string? a, string b) => a != null && a.Equals(b, StringComparison.Ordinal);

    /// <summary>Writes <paramref name="name"/> to a temp file, flushed to the disk, then swaps it in (old marker to <paramref name="bak"/>).</summary>
    private static void ReplaceWith(string path, string bak, string name)
    {
        string tmp = path + "." + Environment.ProcessId + ".tmp";
        try
        {
            byte[] bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(name);
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(flushToDisk: true);
            }
            if (File.Exists(path)) File.Replace(tmp, path, bak, ignoreMetadataErrors: true);
            else File.Move(tmp, path);
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }
}
