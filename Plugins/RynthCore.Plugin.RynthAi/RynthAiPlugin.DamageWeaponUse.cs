// RynthAiPlugin.DamageWeaponUse.cs — "weapons used" under an expanded row of the Damage panel's
// monster list (2026-12-11): per weapon, hits and misses (hit %) and seconds per kill against that
// monster, the same numbers as Monster Detail's Accuracy table (MonsterDamageStore.GetDetail).
//
// On demand only. The Damage list JSON is rebuilt every 500 ms while the panel is open, so the
// rows don't all carry it: the engine says which rows are expanded (RynthPluginSetDamageWeaponUseRows,
// a JSON array of row names, the key the list groups rows by) and BuildMonsterDamageJson writes
// "wuse" on those rows only. A row of several kinds (one name, several wcids) adds its kinds up per
// weapon. An engine without the drawer never calls the export, so no row carries "wuse".
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace RynthCore.Plugin.RynthAi;

public sealed partial class RynthAiPlugin
{
    /// <summary>The most rows the engine may ask for at once (a bad caller can't make every row carry it).</summary>
    internal const int DamageWeaponUseMaxRows = 64;

    /// <summary>Row names (case-insensitive, as BuildMonsterDamageJson groups them) whose "wuse" the
    /// engine wants. Swapped whole, never changed.</summary>
    private volatile HashSet<string> _damageWeaponUseRows = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The Damage panel's expanded rows: a JSON array of row names ("[]" or null = none). Replaces
    /// the previous set. Anything that isn't an array of strings clears it.
    /// </summary>
    public void SetDamageWeaponUseRows(string? json)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(json))
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                    foreach (JsonElement e in doc.RootElement.EnumerateArray())
                    {
                        if (set.Count >= DamageWeaponUseMaxRows) break;
                        if (e.ValueKind != JsonValueKind.String) continue;
                        string? n = e.GetString();
                        if (!string.IsNullOrEmpty(n)) set.Add(n);
                    }
            }
            catch (JsonException) { set.Clear(); }
        }
        _damageWeaponUseRows = set;
    }

    /// <summary>Whether the row named <paramref name="name"/> carries "wuse" in the next damage JSON.</summary>
    internal bool WantsDamageWeaponUse(string name) => _damageWeaponUseRows.Contains(name);

    /// <summary>One weapon's record against a row's monsters, its kinds added up.</summary>
    internal readonly record struct DamageWeaponUse(uint WeaponId, int Hits, int Misses, double Sec, int SecN)
    {
        public int Attempts => Hits + Misses;
        public double HitRate => Attempts > 0 ? (double)Hits / Attempts : -1;
    }

    /// <summary>
    /// Every weapon used against <paramref name="wcids"/> at difficulty tier <paramref name="tier"/>:
    /// hits and misses summed, seconds per kill weighted by timed kills. Best first: the weapons with a
    /// timed kill by seconds per kill (fastest first), then the rest; ties by hit rate, then by attacks.
    /// </summary>
    internal static List<DamageWeaponUse> MergeWeaponUses(CreatureData.MonsterDamageStore store, IEnumerable<uint> wcids, int tier)
    {
        var by = new Dictionary<uint, (int Hits, int Misses, double SecW, int SecN)>();
        foreach (uint w in wcids.Distinct())
        {
            var (weapons, _, _) = store.GetDetail(w, tier);
            foreach (var u in weapons)
            {
                if (u.WeaponId == 0) continue;
                by.TryGetValue(u.WeaponId, out var a);
                a.Hits += u.Hits;
                a.Misses += u.Misses;
                if (u.SecSamples > 0) { a.SecW += u.SecAvg * u.SecSamples; a.SecN += u.SecSamples; }
                by[u.WeaponId] = a;
            }
        }
        return by.Select(kv => new DamageWeaponUse(kv.Key, kv.Value.Hits, kv.Value.Misses,
                                                   kv.Value.SecN > 0 ? kv.Value.SecW / kv.Value.SecN : -1, kv.Value.SecN))
                 .Where(u => u.Attempts > 0 || u.SecN > 0)
                 .OrderBy(u => u.SecN > 0 ? 0 : 1)
                 .ThenBy(u => u.SecN > 0 ? u.Sec : 0)
                 .ThenByDescending(u => u.HitRate)
                 .ThenByDescending(u => u.Attempts)
                 .ThenBy(u => u.WeaponId)
                 .ToList();
    }

    /// <summary>A row's "wuse" field and a trailing comma: [{"id","weapon","hits","misses","sec","secN"}...].
    /// "sec" is -1 with no timed kill.</summary>
    private string DamageWeaponUseJson(CreatureData.MonsterDamageStore store, uint[] wcids, int tier)
    {
        var sb = new StringBuilder("\"wuse\":[");
        bool first = true;
        foreach (var u in MergeWeaponUses(store, wcids, tier))
        {
            if (!first) sb.Append(',');
            first = false;
            sb.Append("{\"id\":").Append(u.WeaponId)
              .Append(",\"weapon\":").Append(JsonStr(WeaponLabel(u.WeaponId, "Weapon")))
              .Append(",\"hits\":").Append(u.Hits)
              .Append(",\"misses\":").Append(u.Misses)
              .Append(",\"sec\":").Append(JsonNum(u.Sec))
              .Append(",\"secN\":").Append(u.SecN).Append('}');
        }
        return sb.Append("],").ToString();
    }
}
