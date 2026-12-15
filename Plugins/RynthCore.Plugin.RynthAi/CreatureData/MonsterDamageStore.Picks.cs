using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace RynthCore.Plugin.RynthAi.CreatureData;

// The picks that now live in the Monsters rules (MonsterPicks). For the time being the store goes on
// writing its old pick rows (W, O, P, DEF) beside them, so that a plugin build from before the move
// still reads the picks and a rollback loses none. Once a list takes picks, the rules are what
// counts: the store answers only for a pick that couldn't be moved (a wcid nobody could name),
// marked UP, a row older builds pass over.
internal sealed partial class MonsterDamageStore
{
    private readonly HashSet<uint> _unmoved = new();

    /// <summary>The file the store loads and saves ("" = none).</summary>
    internal string FilePath { get { lock (_lock) return _filePath; } }

    /// <summary>The store is on this character folder's file.</summary>
    internal bool IsFor(string charFolder) => charFolder.Length > 0
        && FilePath.Equals(Path.Combine(charFolder, "monster_damage.txt"), StringComparison.OrdinalIgnoreCase);

    // UP|wcid
    private void LoadUnmovedRow(string[] f)
    {
        if (uint.TryParse(f[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out uint wcid) && !NotMonster(wcid))
            _unmoved.Add(wcid);
    }

    private void AppendUnmovedRows(StringBuilder sb)
    {
        if (_unmoved.Count == 0) return;
        sb.Append("# UP|wcid: its picks are not in the Monsters rules (no name was known for it), so they are read from here\n");
        foreach (uint w in _unmoved) sb.Append("UP|").Append(w).Append('\n');
    }

    /// <summary>The picks kept here for a wcid that has none in the rules ((0, 0, "") otherwise).</summary>
    internal (uint Weapon, uint Offhand, string Pet) UnmovedPicks(uint wcid)
    {
        lock (_lock)
            return _unmoved.Contains(wcid) && _byWcid.TryGetValue(wcid, out var p)
                ? (p.WeaponManual, p.OffhandManual, p.PetManual)
                : (0u, 0u, "");
    }

    /// <summary>This wcid's picks are kept only here (<paramref name="only"/>), or in the rules too.</summary>
    internal void KeepPicksHere(uint wcid, bool only)
    {
        if (NotMonster(wcid)) return;
        lock (_lock)
            if (only ? _unmoved.Add(wcid) : _unmoved.Remove(wcid)) _dirty = true;
    }

    /// <summary>The list has had the picks: those of wcids nobody can name stay to be read from here.</summary>
    internal void MarkUnmovedPicks()
    {
        lock (_lock)
        {
            foreach (var kv in _byWcid)
            {
                var p = kv.Value;
                if (p.WeaponManual == 0 && p.OffhandManual == 0 && p.PetManual.Length == 0) continue;
                if (!NotMonster(kv.Key) && NameOfLocked(kv.Key, p).Length == 0 && _unmoved.Add(kv.Key)) _dirty = true;
            }
        }
    }

    /// <summary>Anything is on record for the wcid.</summary>
    internal bool HasWcid(uint wcid)
    {
        lock (_lock)
        {
            if (_byWcid.ContainsKey(wcid) || _probes.ContainsKey(wcid)) return true;
            foreach (var k in _byTier.Keys)
                if (k.Wcid == wcid) return true;
            return false;
        }
    }

    /// <summary>Some weapon, off hand, pet or default weapon is picked here.</summary>
    internal bool HoldsPicks()
    {
        lock (_lock)
        {
            if (_defaultWeapon != 0) return true;
            foreach (var p in _byWcid.Values)
                if (p.WeaponManual != 0 || p.OffhandManual != 0 || p.PetManual.Length > 0) return true;
            return false;
        }
    }

    /// <summary>Every weapon, off hand and pet pick on a wcid with a name, in wcid order.</summary>
    internal List<MonsterPicks.Stored> PickRecords()
    {
        var list = new List<MonsterPicks.Stored>();
        lock (_lock)
        {
            foreach (var kv in _byWcid)
            {
                var p = kv.Value;
                if (NotMonster(kv.Key) || (p.WeaponManual == 0 && p.OffhandManual == 0 && p.PetManual.Length == 0)) continue;
                string name = NameOfLocked(kv.Key, p);
                if (name.Length == 0) continue;
                int kills = 0;
                foreach (var c in p.Casts.Values) kills += c.KillSamples + c.UncountedKills;
                list.Add(new MonsterPicks.Stored(kv.Key, name, p.WeaponManual, p.OffhandManual, p.PetManual, kills));
            }
        }
        list.Sort((a, b) => a.Wcid.CompareTo(b.Wcid));
        return list;
    }

    /// <summary>Writes a pick changed in the rules (a MonsterPicks field; 0 / "" = cleared) onto every
    /// wcid the store holds under the monster's name, for the older build that reads it here.</summary>
    internal void MirrorPick(string name, string field, uint item, string pet)
    {
        foreach (uint wcid in WcidsNamed(name))
        {
            if (field == MonsterPicks.WeaponField) { if (OwnPick(wcid).Weapon != item) SetManualWeapon(wcid, item); }
            else if (field == MonsterPicks.OffhandField) { if (OwnPick(wcid).Offhand != item) SetManualOffhand(wcid, item); }
            else if (!OwnPick(wcid).Pet.Equals(pet, StringComparison.OrdinalIgnoreCase)) SetManualPet(wcid, pet);
            KeepPicksHere(wcid, false);
        }
    }

    private (uint Weapon, uint Offhand, string Pet) OwnPick(uint wcid)
    {
        lock (_lock)
            return _byWcid.TryGetValue(wcid, out var p) ? (p.WeaponManual, p.OffhandManual, p.PetManual) : (0u, 0u, "");
    }
}
