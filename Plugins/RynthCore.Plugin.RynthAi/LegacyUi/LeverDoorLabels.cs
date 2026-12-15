using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace RynthCore.Plugin.RynthAi.LegacyUi;

/// <summary>
/// Names a dungeon's lever doors D1, D2 ... and the levers that open them L1, L2 ... (the same number: L1 opens D1), so
/// the dungeon map shows which lever is for which door (2026-12-13, Seed of Anger 0x5873). The pairs are ACE's world
/// data, in the lever-doors.json that RynthLua's Threads script keeps in its data folder (PC only; no file, no labels).
/// Numbered by door id within the landblock, so the Threads script's chat lines number them the same way.
/// </summary>
internal static class LeverDoorLabels
{
    internal sealed record Spot(uint Id, string Label, uint Cell, float X, float Y, float Z, bool IsLever);

    private static readonly string[] Files =
    {
        Path.Combine("RynthLua", "Data", "threads", "lever-doors.json"),
        Path.Combine("RynthLua", "Data", "dungeon-explore", "lever-doors.json"),
    };

    /// <summary>Tests: read this file instead of the Threads script's.</summary>
    internal static string? FileOverride;
    internal static void Reset() { _landblock = 0; }

    private static uint _landblock;
    private static IReadOnlyList<Spot> _spots = Array.Empty<Spot>();
    private static Dictionary<uint, string> _doorLabels = new();

    /// <summary>The label of a lever door of this dungeon ("" when it isn't one the data knows).</summary>
    internal static string DoorLabel(uint landblock, uint doorId)
    {
        Load(landblock);
        return _doorLabels.TryGetValue(doorId, out var l) ? l : string.Empty;
    }

    /// <summary>Every lever door and lever of this dungeon the data knows, whether or not the client has them in view.</summary>
    internal static IReadOnlyList<Spot> Spots(uint landblock)
    {
        Load(landblock);
        return _spots;
    }

    private static void Load(uint landblock)
    {
        if (landblock == _landblock) return;
        _landblock = landblock;
        _spots = Array.Empty<Spot>();
        _doorLabels = new Dictionary<uint, string>();
        try
        {
            string? path = FileOverride;
            if (path == null)
            foreach (string rel in Files)
            {
                string p = Path.Combine(RynthCore.Install.RynthInstallPaths.SuiteDir, rel);
                if (File.Exists(p)) { path = p; break; }
            }
            if (path == null) return;
            using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
            if (!doc.RootElement.TryGetProperty("doors", out var doors) || doors.ValueKind != JsonValueKind.Object) return;
            var found = new List<(uint id, JsonElement el)>();
            foreach (var d in doors.EnumerateObject())
                if (uint.TryParse(d.Name, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint id)
                    && ((id >> 12) & 0xFFFF) == landblock && d.Value.TryGetProperty("levers", out var lv)
                    && lv.ValueKind == JsonValueKind.Array && lv.GetArrayLength() > 0)
                    found.Add((id, d.Value));
            found.Sort((a, b) => a.id.CompareTo(b.id));

            var spots = new List<Spot>();
            var leverLabels = new Dictionary<uint, string>();
            var leverSpot = new Dictionary<uint, Spot>();
            for (int i = 0; i < found.Count; i++)
            {
                int n = i + 1;
                var (id, el) = found[i];
                _doorLabels[id] = "D" + n.ToString(CultureInfo.InvariantCulture);
                if (TryPlace(el, out uint cell, out float x, out float y, out float z))
                    spots.Add(new Spot(id, _doorLabels[id], cell, x, y, z, false));
                foreach (var lever in el.GetProperty("levers").EnumerateArray())
                {
                    if (!lever.TryGetProperty("id", out var idEl) || idEl.ValueKind != JsonValueKind.String
                        || !uint.TryParse(idEl.GetString(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint lid)) continue;
                    bool plate = lever.TryGetProperty("kind", out var k) && k.GetString() == "plate";
                    string num = (plate ? "P" : "L") + n.ToString(CultureInfo.InvariantCulture);
                    // One lever for two doors: "L1/3".
                    leverLabels[lid] = leverLabels.TryGetValue(lid, out string? had) && had != num ? had + "/" + n.ToString(CultureInfo.InvariantCulture) : num;
                    if (TryPlace(lever, out uint lc, out float lx, out float ly, out float lz))
                        leverSpot[lid] = new Spot(lid, leverLabels[lid], lc, lx, ly, lz, true);
                }
            }
            foreach (var (lid, s) in leverSpot) spots.Add(s with { Label = leverLabels[lid] });
            _spots = spots;
        }
        catch { /* a bad file: no labels */ }
    }

    private static bool TryPlace(JsonElement el, out uint cell, out float x, out float y, out float z)
    {
        cell = 0; x = y = z = 0;
        if (!el.TryGetProperty("cell", out var c) || c.ValueKind != JsonValueKind.String
            || !uint.TryParse(c.GetString(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out cell)) return false;
        if (!el.TryGetProperty("x", out var xe) || !el.TryGetProperty("y", out var ye)) return false;
        x = xe.GetSingle(); y = ye.GetSingle();
        z = el.TryGetProperty("z", out var ze) ? ze.GetSingle() : 0f;
        return true;
    }
}
