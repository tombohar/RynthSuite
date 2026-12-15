using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace RynthCore.Plugin.RynthAi.CreatureData;

/// <summary>The weapon that kills a monster fastest, and the one it was compared with.</summary>
internal readonly record struct LearnedWeapon(uint WeaponId, double Sec, int Kills, uint OtherId, double OtherSec, int OtherKills);

/// <summary>The element that works best on a monster, and the one it was compared with: by casts to
/// kill (<see cref="ByCasts"/>), else by non-crit damage at one spell tier.</summary>
internal readonly record struct LearnedElement(string Element, bool ByCasts, double Value, int Samples,
    string Other, double OtherValue, int OtherSamples, int SpellTier)
{
    /// <summary>"learned: Fire 2.3 casts/kill over 6 kills vs Cold 3.1 over 4".</summary>
    public string Describe()
    {
        var inv = CultureInfo.InvariantCulture;
        if (ByCasts)
            return string.Format(inv, "learned: {0} {1:0.0} casts/kill over {2} kills vs {3} {4:0.0} over {5}",
                Element, Value, Samples, Other, OtherValue, OtherSamples);
        string at = SpellTier > 0 ? $"spell level {SpellTier}" : SpellTier < 0 ? $"ring level {-SpellTier}" : "weapon hits";
        return string.Format(inv, "learned: {0} {1:0} damage over {2} hits vs {3} {4:0} over {5} ({6})",
            Element, Value, Samples, Other, OtherValue, OtherSamples, at);
    }
}

/// <summary>What element probing knows about one (monster, element, spell level).</summary>
internal readonly record struct ProbeElementStat(int Hits, double Avg, int Tries, bool OneShot)
{
    /// <summary>Enough to rank it, or tried often enough to give up on it.</summary>
    public bool Settled => OneShot || Hits >= MonsterDamageStore.ProbeHits || Tries >= MonsterDamageStore.ProbeMaxTries;
}

/// <summary>The outcome of probing one monster: elements best first, as a share of the best one's
/// damage, and the damage samples behind them.</summary>
internal readonly record struct ProbeResult(List<(string Element, double Mult)> Order, int Samples, int SpellTier);

// ============================================================================
//  How a "best" is read out of the stored numbers (a best needs a comparison),
//  and what element probing keeps.
// ============================================================================
internal sealed partial class MonsterDamageStore
{
    /// <summary>Timed kills a weapon needs to be compared.</summary>
    internal const int MinTimedKills = 3;
    /// <summary>Counted kills an element needs to be compared by casts to kill.</summary>
    internal const int MinCountedKills = 3;
    /// <summary>Non-crit hits at one spell tier an element needs to be compared by damage.</summary>
    internal const int MinDamageHits = 3;
    /// <summary>Probing: non-crit hits that rank an element.</summary>
    internal const int ProbeHits = 2;
    /// <summary>Probing: casts after which an element that never gave those hits is given up on.</summary>
    internal const int ProbeMaxTries = 5;
    /// <summary>Probing: kills, at no more than <see cref="OneShotCasts"/> casts each, that show an
    /// element kills in one cast (a killing blow sends no damage line).</summary>
    private const int OneShotKills = 2;
    private const double OneShotCasts = 1.05;

    private const int SpellTiers = 8;                 // tiers -8..8 (negative = ring, 0 = weapon hits)
    private const int TierSlots = SpellTiers * 2 + 1;
    private const int ElementCount = 8;               // CreatureWeakness.Elements

    /// <summary>A cast key "weaponId|element|tier" taken apart without allocating; false when the
    /// element isn't one of <see cref="CreatureWeakness.Elements"/>.</summary>
    private static bool TryReadCastKey(string key, out int element, out int tier)
    {
        element = -1;
        tier = 0;
        int a = key.IndexOf('|');
        int b = a < 0 ? -1 : key.IndexOf('|', a + 1);
        if (b < 0) return false;
        var name = key.AsSpan(a + 1, b - a - 1);
        for (int i = 0; i < CreatureWeakness.Elements.Length; i++)
            if (name.Equals(CreatureWeakness.Elements[i], StringComparison.OrdinalIgnoreCase)) { element = i; break; }
        return element >= 0 && int.TryParse(key.AsSpan(b + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out tier);
    }

    /// <summary>Casts to kill of one cast row at a difficulty tier. Caller holds _lock.</summary>
    private (double Casts, int Kills) KillsAtLocked(uint wcid, string key, CastStat tierZero, int difficulty)
    {
        if (difficulty <= 0) return (tierZero.AvgCastsToKill, tierZero.KillSamples);
        return _byTier.TryGetValue((wcid, difficulty), out var tp) && tp.Kills.TryGetValue(key, out var k)
            ? (k.AvgCastsToKill, k.KillSamples) : (0, 0);
    }

    /// <summary>
    /// The weapon that kills this monster fastest at a difficulty tier: of the weapons with at least
    /// <see cref="MinTimedKills"/> timed kills, the one with the fewest seconds per kill, provided
    /// another of them is slower. One weapon alone, however often used, is not a best.
    /// </summary>
    public bool TryGetLearnedWeapon(uint wcid, int difficulty, out LearnedWeapon best)
    {
        best = default;
        if (wcid == 0) return false;
        lock (_lock)
        {
            var weapons = WeaponsAt(wcid, difficulty);
            if (weapons == null) return false;
            uint id = 0; WeaponUse? top = null;
            foreach (var kv in weapons)
            {
                var u = kv.Value;
                if (kv.Key == 0 || u.SecSamples < MinTimedKills || u.SecAvg <= 0) continue;
                if (top == null || u.SecAvg < top.SecAvg
                    || (u.SecAvg == top.SecAvg && (u.SecSamples > top.SecSamples || (u.SecSamples == top.SecSamples && kv.Key < id))))
                { id = kv.Key; top = u; }
            }
            if (top == null) return false;
            uint other = 0; WeaponUse? next = null;
            foreach (var kv in weapons)
            {
                var u = kv.Value;
                if (kv.Key == 0 || u.SecSamples < MinTimedKills || u.SecAvg <= top.SecAvg) continue;
                if (next == null || u.SecAvg < next.SecAvg || (u.SecAvg == next.SecAvg && kv.Key < other)) { other = kv.Key; next = u; }
            }
            if (next == null) return false;
            best = new LearnedWeapon(id, top.SecAvg, top.SecSamples, other, next.SecAvg, next.SecSamples);
            return true;
        }
    }

    /// <summary>The learned best weapon at the current difficulty tier; 0 = no comparison made yet.</summary>
    public uint GetBestWeapon(uint wcid) => GetBestWeapon(wcid, Difficulty);

    public uint GetBestWeapon(uint wcid, int difficulty) => TryGetLearnedWeapon(wcid, difficulty, out var b) ? b.WeaponId : 0;

    /// <summary>The best of the elements that have enough numbers (<paramref name="samples"/> at least
    /// <paramref name="min"/>), when another of them is strictly behind it.</summary>
    private static bool Compare(ReadOnlySpan<double> sum, ReadOnlySpan<int> samples, int min, bool fewerIsBetter,
        out int best, out int next)
    {
        best = next = -1;
        double top = 0, second = 0;
        for (int e = 0; e < ElementCount; e++)
        {
            if (samples[e] < min) continue;
            double v = sum[e] / samples[e];
            if (v <= 0) continue;
            if (best < 0 || (fewerIsBetter ? v < top : v > top)) { best = e; top = v; }
        }
        if (best < 0) return false;
        for (int e = 0; e < ElementCount; e++)
        {
            if (e == best || samples[e] < min) continue;
            double v = sum[e] / samples[e];
            if (v <= 0 || v == top) continue;
            if (next < 0 || (fewerIsBetter ? v < second : v > second)) { next = e; second = v; }
        }
        return next >= 0;
    }

    /// <summary>
    /// The element that works best on this monster at a difficulty tier, from a comparison: by casts
    /// to kill (elements with at least <see cref="MinCountedKills"/> counted kills each), else by
    /// non-crit damage at one spell tier (at least <see cref="MinDamageHits"/> hits each; of several
    /// such tiers, the one with the most hits). False when only one element has the numbers, or they
    /// are level.
    /// </summary>
    public bool TryGetLearnedElement(uint wcid, int difficulty, out LearnedElement best)
    {
        best = default;
        if (wcid == 0) return false;
        Span<double> casts = stackalloc double[ElementCount];
        Span<int> kills = stackalloc int[ElementCount];
        Span<double> damage = stackalloc double[TierSlots * ElementCount];
        Span<int> hits = stackalloc int[TierSlots * ElementCount];
        casts.Clear(); kills.Clear(); damage.Clear(); hits.Clear();
        lock (_lock)
        {
            if (!_byWcid.TryGetValue(wcid, out var p) || p.Casts.Count == 0) return false;
            foreach (var c in p.Casts)
            {
                if (!TryReadCastKey(c.Key, out int e, out int tier)) continue;
                var (avg, n) = KillsAtLocked(wcid, c.Key, c.Value, difficulty);
                if (n > 0) { casts[e] += avg * n; kills[e] += n; }
                if (tier < -SpellTiers || tier > SpellTiers || c.Value.NonCritSamples <= 0) continue;
                int at = (tier + SpellTiers) * ElementCount + e;
                damage[at] += c.Value.NonCritAvg * c.Value.NonCritSamples;
                hits[at] += c.Value.NonCritSamples;
            }
        }

        var names = CreatureWeakness.Elements;
        if (Compare(casts, kills, MinCountedKills, fewerIsBetter: true, out int b, out int o))
        {
            best = new LearnedElement(names[b], true, casts[b] / kills[b], kills[b], names[o], casts[o] / kills[o], kills[o], 0);
            return true;
        }
        int bestTotal = 0;
        for (int slot = 0; slot < TierSlots; slot++)
        {
            var d = damage.Slice(slot * ElementCount, ElementCount);
            var h = hits.Slice(slot * ElementCount, ElementCount);
            if (!Compare(d, h, MinDamageHits, fewerIsBetter: false, out int bb, out int oo)) continue;
            int total = 0;
            for (int e = 0; e < ElementCount; e++) if (h[e] >= MinDamageHits) total += h[e];
            if (total <= bestTotal) continue;
            bestTotal = total;
            best = new LearnedElement(names[bb], false, d[bb] / h[bb], h[bb], names[oo], d[oo] / h[oo], h[oo], slot - SpellTiers);
        }
        return bestTotal > 0;
    }

    /// <summary>The learned best element at the current difficulty tier; "" = no comparison made yet.</summary>
    public string GetBestElement(uint wcid) => TryGetLearnedElement(wcid, Difficulty, out var b) ? b.Element : "";

    // ── Element probing ──────────────────────────────────────────────────────

    /// <summary>Casts spent trying each element, per (element, spell tier), and the tier and elements
    /// of a finished probe.</summary>
    private sealed class ProbeState
    {
        public readonly Dictionary<(int Element, int Tier), int> Tries = new();
        public int DoneTier;
        public int DoneMask;   // bit i = CreatureWeakness.Elements[i]; 0 = not finished
    }

    private readonly Dictionary<uint, ProbeState> _probes = new();

    private static int ElementIndex(string element)
    {
        string e = CreatureWeakness.Normalize(element);
        return e.Length == 0 ? -1 : Array.IndexOf(CreatureWeakness.Elements, e);
    }

    /// <summary>One probing cast of an element went out.</summary>
    public void NoteProbeTry(uint wcid, string name, string element, int spellTier)
    {
        int e = ElementIndex(element);
        if (NotMonster(wcid) || e < 0 || spellTier <= 0 || spellTier > SpellTiers) return;
        lock (_lock)
        {
            SetNameLocked(wcid, name);
            if (!_probes.TryGetValue(wcid, out var s)) _probes[wcid] = s = new ProbeState();
            s.Tries.TryGetValue((e, spellTier), out int n);
            s.Tries[(e, spellTier)] = n + 1;
            _dirty = true;
        }
    }

    public ProbeElementStat GetProbeStat(uint wcid, string element, int spellTier)
    {
        int e = ElementIndex(element);
        if (e < 0) return default;
        lock (_lock) return ProbeStatLocked(wcid, e, spellTier);
    }

    private ProbeElementStat ProbeStatLocked(uint wcid, int e, int spellTier)
    {
        double sum = 0, castSum = 0;
        int hits = 0, kills = 0, tries = 0;
        if (_byWcid.TryGetValue(wcid, out var p))
            foreach (var c in p.Casts)
            {
                if (!TryReadCastKey(c.Key, out int ce, out int tier) || ce != e || tier != spellTier) continue;
                sum += c.Value.NonCritAvg * c.Value.NonCritSamples;
                hits += c.Value.NonCritSamples;
                var (avg, n) = KillsAtLocked(wcid, c.Key, c.Value, Difficulty);
                castSum += avg * n;
                kills += n;
            }
        if (_probes.TryGetValue(wcid, out var s)) s.Tries.TryGetValue((e, spellTier), out tries);
        bool oneShot = kills >= OneShotKills && castSum / kills <= OneShotCasts;
        return new ProbeElementStat(hits, hits > 0 ? sum / hits : 0, tries, oneShot);
    }

    /// <summary>Probing is finished for these elements at this spell tier: they rank the monster from
    /// now on (<see cref="TryGetProbeResult"/>).</summary>
    public void MarkProbed(uint wcid, string name, int spellTier, IEnumerable<string> elements)
    {
        if (NotMonster(wcid) || spellTier <= 0 || spellTier > SpellTiers) return;
        int mask = 0;
        foreach (string element in elements) { int e = ElementIndex(element); if (e >= 0) mask |= 1 << e; }
        if (mask == 0) return;
        lock (_lock)
        {
            if (!_probes.TryGetValue(wcid, out var s)) _probes[wcid] = s = new ProbeState();
            if (s.DoneTier == spellTier && s.DoneMask == mask) return;
            SetNameLocked(wcid, name);
            s.DoneTier = spellTier;
            s.DoneMask = mask;
            _dirty = true;
        }
    }

    /// <summary>
    /// A finished probe's ranking: elements that kill in one cast first (1.0), the others by non-crit
    /// damage as a share of the best (of the monster's learned health when that is larger and an
    /// element one-shots it). Elements that never gave a number are left out. False when the probe
    /// isn't finished or fewer than two elements have numbers.
    /// </summary>
    public bool TryGetProbeResult(uint wcid, out ProbeResult result)
    {
        result = default;
        if (wcid == 0) return false;
        lock (_lock)
        {
            if (!_probes.TryGetValue(wcid, out var s) || s.DoneMask == 0) return false;
            Span<ProbeElementStat> stats = stackalloc ProbeElementStat[ElementCount];
            double reference = 0;
            bool anyOneShot = false;
            int known = 0, samples = 0;
            for (int e = 0; e < ElementCount; e++)
            {
                if ((s.DoneMask & (1 << e)) == 0) continue;
                var st = ProbeStatLocked(wcid, e, s.DoneTier);
                if (!st.OneShot && st.Hits < ProbeHits) continue;
                stats[e] = st;
                known++;
                samples += st.Hits;
                anyOneShot |= st.OneShot;
                if (st.Hits >= ProbeHits && st.Avg > reference) reference = st.Avg;
            }
            if (known < 2) return false;
            if (anyOneShot && _byWcid.TryGetValue(wcid, out var p) && p.HpPool > reference) reference = p.HpPool;
            var order = new List<(string Element, double Mult)>(known);
            for (int e = 0; e < ElementCount; e++)
            {
                var st = stats[e];
                if (!st.OneShot && st.Hits < ProbeHits) continue;
                double mult = st.OneShot ? 1.0 : reference > 0 ? st.Avg / reference : 0;
                if (!st.OneShot && anyOneShot) mult = Math.Min(mult, 0.99);
                order.Add((CreatureWeakness.Elements[e], mult));
            }
            order.Sort((a, b) => b.Mult.CompareTo(a.Mult));
            result = new ProbeResult(order, samples, s.DoneTier);
            return true;
        }
    }

    //   PT|wcid|name|element|spellTier|casts       (casts spent trying an element)
    //   PD|wcid|name|spellTier|element,element,…   (a finished probe)
    // An older loader skips both.
    private void LoadProbeRow(string[] f)
    {
        var inv = CultureInfo.InvariantCulture;
        if (f.Length < 5 || !uint.TryParse(f[1], NumberStyles.Integer, inv, out uint wcid) || wcid == 0) return;
        if (f[2].Length > 0) Get(wcid).Name = f[2];
        if (!_probes.TryGetValue(wcid, out var s)) _probes[wcid] = s = new ProbeState();
        if (f[0] == "PT")
        {
            int e = ElementIndex(f[3]);
            if (e >= 0 && f.Length >= 6 && int.TryParse(f[4], NumberStyles.Integer, inv, out int tier)
                && int.TryParse(f[5], NumberStyles.Integer, inv, out int tries) && tries > 0)
                s.Tries[(e, tier)] = tries;
        }
        else if (int.TryParse(f[3], NumberStyles.Integer, inv, out int done))
        {
            s.DoneTier = done;
            foreach (string element in f[4].Split(','))
            {
                int e = ElementIndex(element);
                if (e >= 0) s.DoneMask |= 1 << e;
            }
        }
    }

    private void AppendProbeRows(StringBuilder sb)
    {
        if (_probes.Count == 0) return;
        sb.Append("# PT|wcid|name|element|spellLevel|casts   (casts spent trying an element on a monster with no known weakness)\n");
        sb.Append("# PD|wcid|name|spellLevel|elements        (those elements are all tried: their damage ranks the monster)\n");
        foreach (var kv in _probes)
        {
            string head = kv.Key.ToString(CultureInfo.InvariantCulture) + "|" + (_byWcid.TryGetValue(kv.Key, out var p) ? p.Name : "");
            foreach (var t in kv.Value.Tries)
                sb.Append("PT|").Append(head).Append('|').Append(CreatureWeakness.Elements[t.Key.Element]).Append('|')
                  .Append(t.Key.Tier).Append('|').Append(t.Value).Append('\n');
            if (kv.Value.DoneMask == 0) continue;
            sb.Append("PD|").Append(head).Append('|').Append(kv.Value.DoneTier).Append('|');
            bool first = true;
            for (int e = 0; e < ElementCount; e++)
                if ((kv.Value.DoneMask & (1 << e)) != 0)
                {
                    if (!first) sb.Append(',');
                    sb.Append(CreatureWeakness.Elements[e]);
                    first = false;
                }
            sb.Append('\n');
        }
    }
}
