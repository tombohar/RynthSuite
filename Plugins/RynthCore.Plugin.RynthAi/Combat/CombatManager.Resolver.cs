using System;
using System.Collections.Generic;
using System.Linq;
using RynthCore.Plugin.RynthAi.CreatureData;
using RynthCore.Plugin.RynthAi.LegacyUi;
using RynthCore.PluginSdk;

namespace RynthCore.Plugin.RynthAi;

/// <summary>
/// The monster resolver: asks the functions combat decides with what they would answer for one
/// monster, and says where each answer came from. Nothing here chooses anything of its own, and
/// asking changes nothing combat does: no plan cache write, no once-a-session log line or chat.
/// Call it on the tick (or chat command) thread, like combat.
/// </summary>
public partial class CombatManager
{
    /// <summary>The pet entry (PetManager, set by the plugin); null = none to ask.</summary>
    internal Func<WorldObject?, string, uint, DecisionEntry>? PetDecision { get; set; }

    /// <summary>The decision for a live monster: rule expressions judged, the plan as combat computes
    /// it now. Null when the client doesn't know the object.</summary>
    internal MonsterDecision? ResolveMonster(int objectId)
    {
        if (objectId == 0 || _worldFilter[objectId] is not WorldObject target) return null;
        uint wcid = 0;
        if (_host.HasGetObjectWcid && !_host.TryGetObjectWcid(unchecked((uint)objectId), out wcid)) wcid = 0;
        return Resolve(target, target.Name, wcid);
    }

    /// <summary>The decision by name and wcid (0 = unknown), with no live monster: no rule expression
    /// is judged (a conditional rule is only listed under "instead"), and the weapon is chosen from
    /// what is carried now.</summary>
    internal MonsterDecision ResolveMonster(string name, uint wcid) => Resolve(null, name ?? "", wcid);

    private MonsterDecision Resolve(WorldObject? live, string name, uint wcid)
    {
        // A monster known only by name: an object with no id, which nothing in the client answers for.
        WorldObject monster = live ?? new WorldObject(0, name, AcObjectClass.Monster);
        var defaultRule = DefaultMonsterRule();
        MonsterRule? rule = OwnRuleFor(live, name) ?? defaultRule;   // GetRuleForTarget's answer

        var d = new MonsterDecision
        {
            Name = name, Wcid = wcid, ObjectId = live?.Id ?? 0,
            Rule = MonsterRuleLabels.Label(rule), RuleFrom = MonsterRuleLabels.From(rule, name),
        };
        foreach (var r in MonsterRuleMatch.Instead(_settings.MonsterRules, name, rule)) d.Instead.Add(MonsterRuleLabels.Label(r));

        AddRule(d, rule);
        AddPriority(d, rule);
        var plan = AddWeapon(d, monster, wcid, rule, out var weak);
        AddElement(d, live, wcid, rule, plan, weak);
        AddPrefer(d, rule);
        AddOffhand(d, wcid, rule, plan);
        if (PetDecision != null) d.Entries.Add(PetDecision(live, name, wcid));
        else d.Add(DecisionKey.Pet, "none", DecisionSource.None, "combat pets aren't available");
        AddPower(d, rule, defaultRule);
        AddKite(d, rule, defaultRule);
        AddDebuffs(d, rule, d.Get(DecisionKey.Element).Value);
        AddShapes(d, rule);
        return d;
    }

    private static string RuleName(MonsterRule rule) =>
        MonsterRuleLabels.IsDefault(rule) ? "the Monsters DEFAULT row" : $"Monsters rule '{MonsterRuleLabels.Label(rule)}'";

    private void AddRule(MonsterDecision d, MonsterRule? rule)
    {
        string source = DecisionSource.OfRule(rule, d.Name);
        string why;
        if (rule == null) why = "the Monsters list has no rule for it and no DEFAULT row";
        else if (source == DecisionSource.DefaultRule)
            why = d.Live ? "no other rule applies to this monster" : "no rule without a condition names this monster";
        else
        {
            why = source == DecisionSource.OwnRule ? "it has the monster's exact name"
                : string.IsNullOrWhiteSpace(rule.Name) ? "an expression rule with no name"
                : $"'{rule.Name}' is part of the monster's name";
            if (MonsterRuleMatch.IsConditional(rule)) why += $"; its condition '{rule.MatchExpression}' is true now";
        }
        if (d.Instead.Count > 0) why += $"; {string.Join(", ", d.Instead)} would apply instead while its condition is true";
        d.Add(DecisionKey.Rule, rule == null ? "none" : MonsterRuleLabels.Label(rule), source, why);
    }

    private void AddPriority(MonsterDecision d, MonsterRule? rule)
    {
        int priority = rule?.Priority ?? 1;
        MonsterRule? set = MonsterRuleFields.Origin(rule, "Priority");
        string from = set == null ? "no rule: 1" : "from " + RuleName(set);
        string why = priority <= 0 ? from + "; 0 is never attacked (unless it is the locked or selected target)" : from;
        d.Add(DecisionKey.Priority, priority.ToString(), DecisionSource.OfRule(set, d.Name), why, set);
    }

    private WeaponPlan AddWeapon(MonsterDecision d, WorldObject monster, uint wcid, MonsterRule? rule, out CreatureWeakness.Ranking? weak)
    {
        var trace = new WeaponTrace();
        var plan = ComputePlan(monster, rule, wcid, trace);
        weak = trace.Weak;
        d.Skipped.AddRange(trace.Skipped);

        string source, why;
        MonsterRule? gave = null;   // the Monsters rule that gave the weapon, when one did
        switch (plan.Basis)
        {
            case WeaponBasis.Fixed:
                (source, why) = trace.FixedSource switch
                {
                    "Damage tab" => (DecisionSource.Pick, "picked for this monster in the Damage tab"
                        + KeptOn(gave = PickHolder(d.Name, MonsterPicks.WeaponField))),
                    "Monsters rule weapon" => (DecisionSource.OfRule(gave = MonsterRuleFields.Origin(rule, "WeaponId"), d.Name),
                        "the weapon set on " + (gave == null ? "its rule" : RuleName(gave))),
                    "Damage tab default" => (DecisionSource.StoredDefault, "the Damage tab's DEFAULT weapon"
                        + KeptOn(gave = DefaultPickHolder())),
                    _ => (DecisionSource.DefaultRule, "the weapon set on the Monsters DEFAULT row"),
                };
                if (trace.StandIn.Length > 0) why += "; " + trace.StandIn;
                if (plan.Source != trace.FixedSource) why += $" ({plan.Source})";
                break;
            case WeaponBasis.Slayer:
                (source, why) = (DecisionSource.Slayer, plan.Source);
                break;
            case WeaponBasis.RuleElement:
                gave = MonsterRuleFields.Origin(rule, "DamageType");
                (source, why) = (DecisionSource.OfRule(gave, d.Name),
                    $"a listed weapon of damage type {plan.Element}, as {(gave == null ? "the rule" : RuleName(gave))} asks");
                break;
            case WeaponBasis.RuleElementUnlisted:
                (source, why) = (DecisionSource.Auto, $"no listed weapon of the rule's damage type, so this one is kept ({plan.Source})");
                break;
            case WeaponBasis.Weakness:
                (source, why) = trace.Weak is { IsLearned: true, Note.Length: > 0 } learnedWeak
                    ? (DecisionSource.Learned, $"{plan.Source}; {learnedWeak.Note}")
                    : (DecisionSource.Weakness, plan.Source);
                break;
            case WeaponBasis.Learned:
                (source, why) = (DecisionSource.Learned, $"the Damage tab's learned best ({plan.Source})");
                if (_damageStore != null && _damageStore.TryGetLearnedWeapon(wcid, _damageStore.Difficulty, out var lw) && lw.WeaponId == (uint)plan.WeaponId)
                    why += string.Format(System.Globalization.CultureInfo.InvariantCulture,
                        "; learned: {0:0.0} s/kill over {1} kills vs {2} {3:0.0} s over {4}",
                        lw.Sec, lw.Kills, ItemLabel(unchecked((int)lw.OtherId)), lw.OtherSec, lw.OtherKills);
                break;
            case WeaponBasis.InHand:
                (source, why) = (DecisionSource.Auto, $"the weapon in hand ({plan.Source})");
                break;
            case WeaponBasis.ListOrder:
                (source, why) = (DecisionSource.Auto, $"nothing better to go on: a listed weapon in list order ({plan.Source})");
                break;
            default:
                (source, why) = (DecisionSource.None, "no weapon in the Items list can be used now");
                break;
        }
        if (!d.Live) why += "; chosen from what is carried now";
        d.Add(DecisionKey.Weapon, plan.WeaponId == 0 ? "none" : ItemLabel(plan.WeaponId), source, why, gave);
        return plan;
    }

    private string ItemLabel(int id)
    {
        string name = WeaponName(id);
        return name.Length > 0 ? name : $"0x{(uint)id:X8}";
    }

    private void AddElement(MonsterDecision d, WorldObject? live, uint wcid, MonsterRule? rule, WeaponPlan plan,
        CreatureWeakness.Ranking? weak)
    {
        string weapon = d.Get(DecisionKey.Weapon).Source;
        string element, source, why;
        MonsterRule? gave = null;
        if (NamedElementOf(rule) is { Length: > 0 } named)
        {
            gave = MonsterRuleFields.Origin(rule, "DamageType")!;
            (element, source, why) = (named, DecisionSource.OfRule(gave, d.Name), $"the damage type of {RuleName(gave)}");
        }
        else if (live != null && HeldWandElement(plan, rule, quiet: true) is string held)
        {
            (element, source, why) = (held, DecisionSource.Auto, "the wand in hand casts its own element until the planned weapon is in hand");
        }
        else if (plan.Element.Length == 0)
        {
            (element, source, why) = (WeaponPlanner.FallbackOrder[0], DecisionSource.Auto, "nothing known about it");
        }
        else
        {
            element = plan.Element;
            source = plan.Basis switch
            {
                WeaponBasis.Fixed or WeaponBasis.Slayer or WeaponBasis.Weakness => weapon,
                WeaponBasis.RuleElement or WeaponBasis.RuleElementUnlisted =>
                    DecisionSource.OfRule(gave = MonsterRuleFields.Origin(rule, "DamageType"), d.Name),
                _ => DecisionSource.Auto,
            };
            why = $"goes with the weapon choice ({plan.Source})";
            // An element this character's own numbers chose: say what was compared.
            if (weak is { IsLearned: true, Note.Length: > 0 } learned && plan.Source.Contains($"({learned.Source})", StringComparison.Ordinal))
                (source, why) = (DecisionSource.Learned, $"{why}; {learned.Note}");
        }
        // A monster nothing is known about is attacked with each element in turn.
        int attacked = live != null && live.Id == activeTargetId ? live.Id : 0;
        if (ProbeElementFor(live, wcid, d.Name, rule, element, CastingWand(plan.WeaponId), attacked) is { Done: false } probe)
        {
            (element, source, gave) = (probe.Element, DecisionSource.Auto, null);
            why = $"no known weakness, so elements are tried (spell level {probe.SpellLevel}): {probe.Progress}";
        }
        if (plan.WeaponId != 0 && WeaponKind(plan.WeaponId) == CombatMode.Magic && !CanCastElement(element, rule))
            why += "; no attack spell of it can be cast, so the next element that has one is";
        d.Add(DecisionKey.Element, element, source, why, gave);
    }

    private void AddPrefer(MonsterDecision d, MonsterRule? rule)
    {
        string preferred = PreferredDamageFor(rule, out MonsterRule? from);
        DamageStyle style = DamageStyles.Parse(preferred);
        if (style == DamageStyle.Auto)
            d.Add(DecisionKey.Prefer, "Auto", DecisionSource.Auto, "neither the rule nor the DEFAULT row prefers a kind of damage");
        else
        {
            from = MonsterRuleFields.Origin(from, "PreferredDamage")!;
            d.Add(DecisionKey.Prefer, DamageStyles.Name(style), DecisionSource.OfRule(from, d.Name), "set on " + RuleName(from), from);
        }
    }

    private static string KeptOn(MonsterRule? rule) => rule == null ? "" : ", kept on " + RuleName(rule);

    private void AddOffhand(MonsterDecision d, uint wcid, MonsterRule? rule, WeaponPlan plan)
    {
        var passed = new List<PassedOffhand>();
        var level = OffhandLevels(d.Name, wcid, hasMonster: true, rule, passed);
        MonsterRule? modeRule = MonsterRuleFields.Origin(level.ModeFrom, "OffhandId");
        MonsterRule? itemRule = level.IsPick ? level.ItemFrom : MonsterRuleFields.Origin(level.ItemFrom, "OffhandId");
        string modeSource = modeRule == null ? DecisionSource.Setting : DecisionSource.OfRule(modeRule, d.Name);
        string modeFrom = modeRule == null ? "the Offhand setting" : RuleName(modeRule);
        foreach (var p in passed) d.Skipped.Add(new SkippedWeapon(p.Id, WeaponName(p.Id), p.Source, p.Why));

        if (level.Mode == OffhandMode.None)
        {
            d.Add(DecisionKey.Offhand, "None", modeSource, $"{modeFrom} says None: the off hand is left alone", modeRule);
            return;
        }
        var choice = OffhandPlanFrom(level.Mode, level.ExplicitId, level.Source, plan.WeaponId, out _);
        if (level.ExplicitId != 0 && choice.Id == level.ExplicitId)
        {
            string source = level.IsPick ? DecisionSource.Pick : DecisionSource.OfRule(itemRule, d.Name);
            string why = level.IsPick ? "picked for this monster in the Damage tab" + KeptOn(itemRule) : "the item set on " + RuleName(itemRule!);
            d.Add(DecisionKey.Offhand, ItemLabel(choice.Id), source, why, itemRule);
            return;
        }
        string mode = $"{OffhandRules.Label(level.Mode)} from {modeFrom}";
        if (level.ModeItem != 0)
        {
            // An item decided the mode, and something else goes in the off hand this fight.
            modeSource = level.IsPick ? DecisionSource.Pick : DecisionSource.OfRule(itemRule, d.Name);
            modeRule = itemRule;
            string item = ItemLabel(level.ModeItem);
            string where = level.IsPick ? "picked in the Damage tab" + KeptOn(itemRule) : "set on " + RuleName(itemRule!);
            mode = $"{OffhandRules.Label(level.Mode)}, as {item} {where} is a {(level.Mode == OffhandMode.Shield ? "shield" : "weapon")}";
        }
        d.Add(DecisionKey.Offhand, choice.Id == 0 ? "nothing" : ItemLabel(choice.Id), modeSource, $"{mode}: {choice.Source}", modeRule);
    }

    private void AddPower(MonsterDecision d, MonsterRule? rule, MonsterRule? defaultRule)
    {
        string mode = AttackPowerModes.Effective(rule, defaultRule, out MonsterRule? from);
        if (mode != AttackPowerModes.Default)
        {
            from = MonsterRuleFields.Origin(from, "AttackPower")!;
            d.Add(DecisionKey.Power, mode, DecisionSource.OfRule(from, d.Name), "Attack Power on " + RuleName(from), from);
            return;
        }
        static string Pct(int p) => p < 0 ? "Auto" : p + "%";
        d.Add(DecisionKey.Power, $"melee {Pct(_settings.MeleeAttackPower)}, missile {Pct(_settings.MissileAttackPower)}",
            DecisionSource.Setting, "the Melee and Missile Power settings; no rule asks for another");
    }

    private void AddKite(MonsterDecision d, MonsterRule? rule, MonsterRule? defaultRule)
    {
        string mode = KiteModes.Effective(rule, defaultRule, out MonsterRule? from);
        if (from == null)
            d.Add(DecisionKey.Kite, KiteModes.Name(mode), DecisionSource.None, "no rule asks to pull it away");
        else
        {
            from = MonsterRuleFields.Origin(from, "Kite")!;
            d.Add(DecisionKey.Kite, KiteModes.Name(mode), DecisionSource.OfRule(from, d.Name), "Kite on " + RuleName(from), from);
        }
    }

    private void AddDebuffs(MonsterDecision d, MonsterRule? rule, string element)
    {
        var keys = rule == null ? new List<string>() : BuildDebuffList(rule, element);
        if (keys.Count == 0)
        {
            d.Add(DecisionKey.Debuff, "none", DecisionSource.OfRule(rule, d.Name),
                rule == null ? "no rule" : "no debuff is ticked on " + RuleName(rule));
            return;
        }
        _spellManager?.RefreshKnownSpells();   // throttled, as before combat's own look
        foreach (string key in keys)
        {
            MonsterRule gave = MonsterRuleFields.Origin(rule, DebuffField(rule!, key, element))!;
            string source = DecisionSource.OfRule(gave, d.Name);
            string label = DebuffLabel(key);
            int spell = _spellManager == null ? 0 : DebuffSpellFor(key, out _);
            if (spell != 0)
            {
                string spellName = SpellTableStub.GetById(spell)?.Name ?? $"spell {spell}";
                d.Add(DecisionKey.Debuff, $"{label}: {spellName}", source, "ticked on " + RuleName(gave), gave);
                continue;
            }
            string reason = _spellManager == null ? "spells aren't ready"
                : !_spellManager.IsKnownSnapshotWarm ? "the spellbook isn't read yet"
                : DebuffUncastableReason(key, out _) ?? "no spell for it can be cast now";
            d.Add(DecisionKey.Debuff, $"{label}: not cast", source, $"ticked on {RuleName(gave)}, but {reason}", gave);
        }
    }

    /// <summary>The rule field behind one of <see cref="BuildDebuffList"/>'s keys.</summary>
    private static string DebuffField(MonsterRule rule, string key, string element) => key switch
    {
        "Imperil" or "Fester" or "Yield" or "Broadside" => key,
        "Gravity" => "GravityWell",
        "Void:Corrosion" => "Corrosion",
        "Void:Corruption" => "Corruption",
        "Void:Destructive Curse" => "DestructiveCurse",
        "Void:Weakening Curse" => "WeakeningCurse",
        "Void:Festering Curse" => "FesteringCurse",
        _ when rule.Vuln && key.Equals("Vuln:" + element, StringComparison.OrdinalIgnoreCase) => "Vuln",
        _ when key.Equals("Vuln:" + rule.ExVuln, StringComparison.OrdinalIgnoreCase) => "ExVuln",
        _ => "CustomDebuffs",
    };

    /// <summary>The rules the spell shapes came from: those of the ticked ones (Bolt's when none is),
    /// the first one first.</summary>
    private static List<MonsterRule> ShapeRules(MonsterRule? rule)
    {
        var from = new List<MonsterRule>(2);
        if (rule == null) return from;
        void Note(bool ticked, string field)
        {
            if (!ticked) return;
            MonsterRule gave = MonsterRuleFields.Origin(rule, field)!;
            if (!from.Contains(gave)) from.Add(gave);
        }
        Note(rule.UseBolt, "UseBolt");
        Note(rule.UseArc, "UseArc");
        Note(rule.UseStreak, "UseStreak");
        Note(rule.UseBlast, "UseBlast");
        Note(rule.UseRing, "UseRing");
        Note(rule.UseWall, "UseWall");
        if (from.Count == 0) Note(true, "UseBolt");
        return from;
    }

    private void AddShapes(MonsterDecision d, MonsterRule? rule)
    {
        var gave = ShapeRules(rule);
        MonsterRule? first = gave.Count > 0 ? gave[0] : null;
        string source = DecisionSource.OfRule(first, d.Name);
        string from = rule == null ? "no rule: Bolt" : "from " + string.Join(" and ", gave.Select(RuleName));
        int baseShape = PickBaseShape(rule);
        if (baseShape < 0)
        {
            d.Add(DecisionKey.Shapes, "none", source, $"no spell shape is ticked ({from}): no attack spell is cast", first);
            return;
        }
        bool blastWaits = rule != null && rule.UseBlast && _settings.BlastRange > 0;
        if (blastWaits) baseShape = PickBaseShapeWithoutBlast(rule);
        var shapes = new List<string> { ShapeName(baseShape) };
        var why = new List<string> { from };
        void Crowd(string shape, int range, int count)
        {
            if (range <= 0) { why.Add($"{shape} is ticked but its range setting is 0"); return; }
            shapes.Add(shape);
            why.Add($"{shape} when {Math.Max(1, count)} or more are within {range}");
        }
        if (blastWaits) Crowd("Blast", _settings.BlastRange, _settings.MinBlastTargets);
        if (rule != null && rule.UseRing) Crowd("Ring", _settings.RingRange, _settings.MinRingTargets);
        if (rule != null && rule.UseWall) Crowd("Wall", _settings.WallRange, _settings.MinWallTargets);
        if (baseShape == ShapeArc) why.Add("Arc gives way when its flight path is blocked");
        d.Add(DecisionKey.Shapes, string.Join(", ", shapes), source, string.Join("; ", why), first);
    }

    /// <summary>Why the character can't wield <paramref name="id"/> now ("" = it can).</summary>
    private string WieldBlockReason(int id)
    {
        if (SkillTooLowFor(id)) return "the server refused it as skill too low";
        if (ElementTracker.AwaitingAppraisal(id)) return "its wield requirements aren't known yet (it is being appraised)";
        return WieldRequirements.Unmet(_host, _charSkills, unchecked((uint)id)) ?? "";
    }

    /// <summary>Why a weapon that must come from the Items list isn't among its candidates.</summary>
    private string WhyNotCandidate(int id)
    {
        var listed = _settings.ItemRules.Find(r => r.Id == id);
        if (listed == null) return "not in the Items list";
        var trace = new WeaponTrace();
        if (CandidateFor(id, listed.Element, InHandWeaponId(), admitCasters: false, "listed weapon", out _, trace) == null)
            return trace.Skipped.Count > 0 ? trace.Skipped[0].Why : "listed, but a shield or ammunition";
        return "listed, but left out (no ammunition for it)";
    }
}
