using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using RynthCore.Plugin.RynthAi.CreatureData;
using RynthCore.Plugin.RynthAi.LegacyUi;
using RynthCore.PluginSdk;

namespace RynthCore.Plugin.RynthAi;

/// <summary>
/// Element probing for casters: a monster with no appraisal or server-table weakness, under a rule
/// whose damage type is Auto, is attacked with each element the character can cast at the level in
/// use until each has <see cref="MonsterDamageStore.ProbeHits"/> non-crit hits (or kills in one
/// cast, or <see cref="MonsterDamageStore.ProbeMaxTries"/> casts gave neither). Their damage then
/// ranks the monster (<see cref="CreatureWeakness.FromProbe"/>). Only ordinary single-target attack
/// casts probe: no debuffs, rings or walls, and no melee or missile fight. A wand with an element of
/// its own keeps casting it (so nothing is tried with it), and a rule that casts a vulnerability is
/// left alone, as the vulnerability would colour what its element does.
/// </summary>
public partial class CombatManager
{
    /// <summary>What probing does now: the element to cast ("" = every one is tried) at a spell level,
    /// over <paramref name="Elements"/>, and how far each has come.</summary>
    internal readonly record struct ProbeChoice(string Element, int SpellLevel, List<string> Elements, string Progress)
    {
        public bool Done => Element.Length == 0;
    }

    /// <summary>The wand an attack spell would go out through: the one in hand, else the planned weapon
    /// when it is one (0 = a melee or missile fight).</summary>
    private int CastingWand(int planWeaponId)
    {
        int hand = InHandWeaponId();
        if (hand != 0 && _worldFilter[hand] is { } wo && IsWandObject(wo)) return hand;
        return planWeaponId != 0 && WeaponKind(planWeaponId) == CombatMode.Magic ? planWeaponId : 0;
    }

    /// <summary>A wand that casts its own element (or isn't identified yet, so may have one).</summary>
    private bool WandDecidesElement(int wandId, MonsterRule? rule)
    {
        string own = ListedElementOf(wandId);
        if (own.Length > 0) return CanCastElement(own, rule);
        return _host.HasHasAppraisalData && !ElementTracker.IsIdentified(wandId);
    }

    /// <summary>A spell's level, 1-8 (0 = not known). Walls have none in their names: by their power.</summary>
    private static int SpellLevelOf(int spellId)
    {
        int level = SpellTableStub.GetById(spellId)?.Level ?? 0;
        if (level <= 0 && SpellDatabase.TryGetCategoryAndPower(spellId, out _, out int power))
            level = SpellDatabase.LevelFromPower(power);
        return level;
    }

    /// <summary>
    /// What probing would cast at this monster instead of <paramref name="planned"/>; null when it
    /// doesn't apply (see the class note). Changes nothing: the attack cast records what it does.
    /// The shapes, and so the spell level compared, are those of a cast at
    /// <paramref name="arcTargetId"/> (the target being attacked; 0 = none): a blocked arc gives way
    /// to a shape that may be known only at a lower level.
    /// </summary>
    internal ProbeChoice? ProbeElementFor(WorldObject? live, uint wcid, string name, MonsterRule? rule, string planned, int wandId,
        int arcTargetId = 0)
    {
        if (!_settings.TryElementsOnUnknown || _damageStore == null || wcid == 0 || wandId == 0) return null;
        if (NamedElementOf(rule) is { Length: > 0 }) return null;
        if (rule != null && (rule.Vuln || (!string.IsNullOrEmpty(rule.ExVuln) && !rule.ExVuln.Equals("None", StringComparison.OrdinalIgnoreCase))))
            return null;
        if (CreatureWeakness.HasTableRow(wcid, name)) return null;
        if (live != null && live.Id != 0 && AppraisedWeakness(live.Id) != null) return null;
        if (WandDecidesElement(wandId, rule)) return null;

        bool arcGaveWay = _lastShapeArcGaveWay;
        try
        {
            if (FindBestShapedSpell(planned, rule, out bool ring, out int shape, arcTargetId, asking: true) == 0 || ring || shape == ShapeWall)
                return null;

            var style = DamageStyles.Parse(PreferredDamageFor(rule));
            Func<string, bool> can = e => CanCastElement(e, rule);
            if (style is DamageStyle.War or DamageStyle.Void) can = DamageStyles.Restrict(can, style);

            // Best guess first (creature type, UtilityBelt seed), so the first casts are the likely ones.
            var guess = WeaknessFor(wcid, name, live?.Id ?? 0);
            var order = (guess?.Order.Select(x => x.Element) ?? Enumerable.Empty<string>())
                .Concat(WeaponPlanner.FallbackOrder).Distinct(StringComparer.OrdinalIgnoreCase);
            var found = new List<(string Element, int Level)>(8);
            foreach (string e in order)
            {
                if (!can(e)) continue;
                int id = FindBestShapedSpell(e, rule, out bool r, out int s, arcTargetId, asking: true);
                if (id == 0 || r || s != shape) continue;
                int level = SpellLevelOf(id);
                if (level > 0) found.Add((e, level));
            }
            if (found.Count < 2) return null;
            // The level in use: the highest any of them casts. Damage is only comparable within one.
            int top = found.Max(f => f.Level);
            var elements = found.Where(f => f.Level == top).Select(f => f.Element).ToList();
            if (elements.Count < 2) return null;

            string next = "";
            int fewest = int.MaxValue;
            var progress = new StringBuilder();
            foreach (string e in elements)
            {
                var stat = _damageStore.GetProbeStat(wcid, e, top);
                if (progress.Length > 0) progress.Append(", ");
                progress.Append(e).Append(' ').Append(stat.OneShot ? "kills in one" : $"{stat.Hits} hit{(stat.Hits == 1 ? "" : "s")} in {stat.Tries} tr{(stat.Tries == 1 ? "y" : "ies")}");
                if (!stat.Settled && stat.Tries < fewest) { next = e; fewest = stat.Tries; }
            }
            return new ProbeChoice(next, top, elements, progress.ToString());
        }
        finally { _lastShapeArcGaveWay = arcGaveWay; }
    }

    // ── Which cast a damage line is about ────────────────────────────────────

    private readonly (string Suffix, uint Weapon, string Element, int Tier)[] _sentCasts =
        new (string, uint, string, int)[4];
    private int _sentCastAt;

    /// <summary>Notes an attack spell sent, so its damage line is learned under it even when the next
    /// cast (of another element) has gone out before the projectile lands.</summary>
    private void NoteSentCast(string? spellName, uint weapon, string element, int tier)
    {
        if (string.IsNullOrEmpty(spellName)) return;
        _sentCastAt = (_sentCastAt + 1) % _sentCasts.Length;
        _sentCasts[_sentCastAt] = (" with " + spellName + ".", weapon, element, tier);
    }

    /// <summary>The newest sent cast a damage line names (ACE: "… points with Flame Bolt VI."), if any.</summary>
    private bool TryCastNamedIn(string line, out uint weapon, out string element, out int tier)
    {
        for (int i = 0; i < _sentCasts.Length; i++)
        {
            var c = _sentCasts[(_sentCastAt - i + _sentCasts.Length) % _sentCasts.Length];
            if (c.Suffix == null || !line.EndsWith(c.Suffix, StringComparison.OrdinalIgnoreCase)) continue;
            (weapon, element, tier) = (c.Weapon, c.Element, c.Tier);
            return true;
        }
        weapon = 0; element = ""; tier = 0;
        return false;
    }
}
