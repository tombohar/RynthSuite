// ============================================================================
//  RynthSuite - Combat/FellowVitalsBook.cs
//  The fellowship members' vitals, from the server's fellowship game events:
//    0x02BE  the whole fellowship (every member, with max and current vitals)
//    0x02C0  one member changed (ACE sends one whenever a member's vitals change)
//    0x00A3 / 0x00A4  a member quit / was dismissed
//    0x02BF  the fellowship was disbanded
//  Read by Heal Others (BuffManager.HealOthers.cs). Pure: no host, so tests drive it.
//
//  Held after a cast: once RynthAi casts at a member, that member's numbers are old
//  until the server sends the member again. Until then the member is not picked, so a
//  heal that landed (or a server that stopped sending) can't make RynthAi cast again
//  and again at a stale low number. Pump thread only.
// ============================================================================
using System;
using System.Collections.Generic;

namespace RynthCore.Plugin.RynthAi;

internal enum FellowVital { Health, Stamina, Mana }

internal sealed class FellowVitalsBook
{
    internal sealed class Member
    {
        public uint Id;
        public string Name = "";
        public uint MaxHealth, MaxStamina, MaxMana;
        public uint Health, Stamina, Mana;
        public DateTime UpdatedAt;
        public DateTime CastAt = DateTime.MinValue;   // RynthAi's last cast at this member

        public int Pct(FellowVital v) => v switch
        {
            FellowVital.Health => Percent(Health, MaxHealth),
            FellowVital.Stamina => Percent(Stamina, MaxStamina),
            _ => Percent(Mana, MaxMana),
        };

        private static int Percent(uint cur, uint max) => max == 0 ? 100 : (int)Math.Min(100, cur * 100L / max);

        /// <summary>Cast at since the server last sent this member: its numbers are from before that cast.</summary>
        public bool AwaitingUpdate => CastAt != DateTime.MinValue && UpdatedAt <= CastAt;
    }

    private readonly Dictionary<uint, Member> _members = new();

    public int Count => _members.Count;
    public IEnumerable<Member> Members => _members.Values;

    public bool TryGet(uint id, out Member m) => _members.TryGetValue(id, out m!);

    /// <summary>0x02BE: the members are exactly these (those gone are dropped; casts already held stay held).</summary>
    public void SetAll(IEnumerable<(uint Id, string Name, uint MaxH, uint MaxS, uint MaxM, uint H, uint S, uint M)> fellows, DateTime now)
    {
        var seen = new HashSet<uint>();
        foreach (var f in fellows)
        {
            seen.Add(f.Id);
            Update(f.Id, f.Name, f.MaxH, f.MaxS, f.MaxM, f.H, f.S, f.M, now);
        }
        var gone = new List<uint>();
        foreach (uint id in _members.Keys) if (!seen.Contains(id)) gone.Add(id);
        foreach (uint id in gone) _members.Remove(id);
    }

    /// <summary>0x02C0 (or one entry of 0x02BE): a member's current numbers.</summary>
    public void Update(uint id, string name, uint maxH, uint maxS, uint maxM, uint h, uint s, uint m, DateTime now)
    {
        if (id == 0) return;
        if (!_members.TryGetValue(id, out Member? mem)) _members[id] = mem = new Member { Id = id };
        if (!string.IsNullOrEmpty(name)) mem.Name = name;
        mem.MaxHealth = maxH; mem.MaxStamina = maxS; mem.MaxMana = maxM;
        mem.Health = h; mem.Stamina = s; mem.Mana = m;
        mem.UpdatedAt = now;
    }

    public void Remove(uint id) => _members.Remove(id);

    public void Clear() => _members.Clear();

    /// <summary>RynthAi cast at <paramref name="id"/>: hold it until the server sends it again.</summary>
    public void NoteCast(uint id, DateTime now)
    {
        if (_members.TryGetValue(id, out Member? m)) m.CastAt = now;
    }

    /// <summary>
    /// The member to help now and which vital: health first (any member under its line, the lowest
    /// first), then stamina, then mana. Skips <paramref name="selfId"/>, members with no vitals read,
    /// dead ones (health 0), members held after a cast, and those <paramref name="usable"/> refuses
    /// (out of range or out of sight). A line of 0 is off.
    /// </summary>
    public Member? Pick(uint selfId, int healLine, int stamLine, int manaLine, Func<Member, bool> usable, out FellowVital vital)
    {
        foreach (var (v, line) in new[] { (FellowVital.Health, healLine), (FellowVital.Stamina, stamLine), (FellowVital.Mana, manaLine) })
        {
            if (line <= 0) continue;
            Member? best = null;
            int bestPct = int.MaxValue;
            foreach (Member m in _members.Values)
            {
                if (m.Id == selfId || m.MaxHealth == 0 || m.Health == 0 || m.AwaitingUpdate) continue;
                if (v == FellowVital.Stamina && m.MaxStamina == 0) continue;
                if (v == FellowVital.Mana && m.MaxMana == 0) continue;
                int pct = m.Pct(v);
                if (pct >= line || pct >= bestPct) continue;
                if (!usable(m)) continue;
                best = m;
                bestPct = pct;
            }
            if (best != null) { vital = v; return best; }
        }
        vital = FellowVital.Health;
        return null;
    }
}
