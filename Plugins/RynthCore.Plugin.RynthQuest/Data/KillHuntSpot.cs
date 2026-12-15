// Where a kill task's run hunts (2026-12-13): per quest title, chosen by the player (/rq hunt, the run window). The
// idea and the file's layout are Silentkelpie's Kill Tasks hunt spot (rynth/RynthSuite PR #12, his
// kill-hunt-spots.json); re-implemented here. Host-free: the tests point PathOverride at a scratch file.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

namespace RynthCore.Plugin.RynthQuest.Data;

/// <summary>How a kill task's run reaches and fights for its hunt step.</summary>
internal enum KillHuntMode
{
    /// <summary>Where the monster was seen (RynthAi's monster tracker), else the wiki's "Head to X", else hunt where the run is.</summary>
    Auto = 0,
    /// <summary>Go to typed map coordinates, then hunt outdoors.</summary>
    Coords = 1,
    /// <summary>Go to a named dungeon's portal, take it, then patrol inside.</summary>
    Dungeon = 2,
    /// <summary>Load a named NavProfiles route and fight while it walks.</summary>
    NavRoute = 3,
    /// <summary>Hunt outdoors where the character already is.</summary>
    HuntHere = 4,
}

/// <summary>One kill task's hunt spot.</summary>
internal sealed class KillHuntSpot
{
    public KillHuntMode Mode = KillHuntMode.Auto;
    /// <summary>Coordinates ("28.5S, 90.9W"), a dungeon or place name, or a nav route's name.</summary>
    public string Value = "";
    /// <summary>The person who gave the task and takes it back: replaces the guide's "Return to ..." person.</summary>
    public string ReturnNpc = "";

    /// <summary>Auto, or a mode whose value is empty: the run takes the known mob area, the wiki's place or here.</summary>
    public bool IsAuto => Mode == KillHuntMode.Auto
        || (Mode is KillHuntMode.Coords or KillHuntMode.Dungeon or KillHuntMode.NavRoute && Value.Trim().Length == 0);

    /// <summary>Nothing worth saving: Auto and no return person.</summary>
    public bool IsEmpty => IsAuto && Mode == KillHuntMode.Auto && ReturnNpc.Trim().Length == 0;

    public static string ModeLabel(KillHuntMode m) => m switch
    {
        KillHuntMode.Coords => "Coords",
        KillHuntMode.Dungeon => "Dungeon",
        KillHuntMode.NavRoute => "Nav route",
        KillHuntMode.HuntHere => "Hunt here",
        _ => "Auto (known mob area, wiki place, here)",
    };

    public string Summary()
    {
        string hunt = Mode switch
        {
            KillHuntMode.Coords when Value.Trim().Length > 0 => "Coords " + Value.Trim(),
            KillHuntMode.Dungeon when Value.Trim().Length > 0 => "Dungeon " + Value.Trim() + " (patrol)",
            KillHuntMode.NavRoute when Value.Trim().Length > 0 => "Nav route " + Value.Trim(),
            KillHuntMode.HuntHere => "Hunt here (outdoor hunt)",
            _ => "Auto (known mob area, else the wiki's place, else here)",
        };
        string npc = ReturnNpc.Trim();
        return npc.Length > 0 ? hunt + "; return to " + npc : hunt;
    }

    internal KillHuntSpot Copy() => new() { Mode = Mode, Value = Value ?? "", ReturnNpc = ReturnNpc ?? "" };
}

/// <summary>Hunt spots by quest title, in %APPDATA%\RynthCore\kill-hunt-spots.json: {"Title": {"mode":1,"value":"..","returnNpc":".."}}.</summary>
internal sealed class KillHuntSpots
{
    private readonly string? _path;
    private readonly Dictionary<string, KillHuntSpot> _byTitle = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The file to use (null: the player's own, in %APPDATA%\RynthCore).</summary>
    public KillHuntSpots(string? path = null) => _path = path;

    private string FilePath => _path ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RynthCore", "kill-hunt-spots.json");

    public int Count => _byTitle.Count;

    /// <summary>The title's spot, or an Auto one.</summary>
    public KillHuntSpot Get(string title) =>
        title.Length > 0 && _byTitle.TryGetValue(title, out KillHuntSpot? s) ? s.Copy() : new KillHuntSpot();

    /// <summary>Keeps the title's spot (an empty one removes it) and saves the file.</summary>
    public void Set(string title, KillHuntSpot spot)
    {
        if (title.Length == 0) return;
        if (spot.IsEmpty) { if (_byTitle.Remove(title)) Save(); return; }
        _byTitle[title] = spot.Copy();
        Save();
    }

    public void Load()
    {
        _byTitle.Clear();
        try
        {
            if (!File.Exists(FilePath)) return;
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(FilePath));
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return;
            foreach (JsonProperty p in doc.RootElement.EnumerateObject())
            {
                if (p.Value.ValueKind != JsonValueKind.Object) continue;
                var s = new KillHuntSpot();
                if (p.Value.TryGetProperty("mode", out JsonElement m) && m.ValueKind == JsonValueKind.Number && m.TryGetInt32(out int mi))
                    s.Mode = (KillHuntMode)Math.Clamp(mi, 0, 4);
                if (p.Value.TryGetProperty("value", out JsonElement v) && v.ValueKind == JsonValueKind.String) s.Value = v.GetString() ?? "";
                if (p.Value.TryGetProperty("returnNpc", out JsonElement rn) && rn.ValueKind == JsonValueKind.String) s.ReturnNpc = rn.GetString() ?? "";
                if (!s.IsEmpty) _byTitle[p.Name] = s;
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _byTitle.Clear();   // an unreadable file is ignored; the next Set writes a new one
        }
    }

    private void Save()
    {
        try
        {
            string dir = Path.GetDirectoryName(FilePath)!;
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
            {
                w.WriteStartObject();
                foreach (KeyValuePair<string, KillHuntSpot> kv in _byTitle)
                {
                    w.WriteStartObject(kv.Key);
                    w.WriteNumber("mode", (int)kv.Value.Mode);
                    w.WriteString("value", kv.Value.Value ?? "");
                    w.WriteString("returnNpc", kv.Value.ReturnNpc ?? "");
                    w.WriteEndObject();
                }
                w.WriteEndObject();
            }
            File.WriteAllText(FilePath, Encoding.UTF8.GetString(ms.ToArray()) + "\n");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The spot still holds for this session.
        }
    }
}
