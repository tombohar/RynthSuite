using System;
using System.Collections.Generic;
using RynthCore.Plugin.RynthAi.LegacyUi;

namespace RynthCore.Plugin.RynthAi;

/// <summary>
/// Debuffs from a melee or missile weapon (2026-11-03, a missile character's report, combat mode 4:
/// Imperil and Vuln on the Monsters tab, "it just shoots"). Owner's rule: "If someone wants debuffs,
/// switching to a wand for them should happen", and "we switch from bow to wand all the time, but
/// combat needs to stop" - VTank's behaviour. Combat used to skip the debuffs whenever a weapon or a
/// shield was in hand: its quick swap (a use of the wand and Magic in one go) can't work there, and
/// the weapon choice switched straight back to the bow anyway.
///
/// Now the target's debuffs make the listed wand the fight's weapon for a while, so the swap is the
/// one combat already does for a caster (no second swap system):
///   1. Stop attacking: the server's attack is released, and no swing or shot goes out until the
///      weapon is back (the physical attack below is held while the wand is wanted).
///   2. The wand: with Fast Weapon Swap on, the hands swap buffing uses (HandSwapSequence: peace,
///      the weapon and the shield into a pack, the wand into the Held slot, the swap gate held the
///      whole time); off, combat's own wand branch (dequip first). Then Magic mode.
///   3. The debuffs (AttackWithMagic; no attack spell while the wand is out for them).
///   4. The weapon and the off hand held before go back on (FightWants / the weapons-back swap),
///      in their stance, and the fight goes on.
/// One swap out per target. It ends when the debuffs are on (or given up: three fizzles or resists
/// each, DebuffTimers), when the target dies or changes, when the macro stops, or after
/// DebuffSwapGiveUpMs of combat ticks without getting there (a refused wand, no pack room); a
/// give-up is logged once for that target and the next target tries again. A renewal due later on
/// the same target doesn't swap again (no back and forth in one fight).
/// </summary>
public partial class CombatManager
{
    // The target the wand is out for (0 = none): while set, the wand is the fight's weapon.
    private int _debuffWandFor;
    private int _debuffWandId;
    private string _debuffWhat = "";
    // Combat-tick time spent on this swap (buffing taking the tick doesn't count).
    private double _debuffSwapSpentMs;
    private DateTime _debuffSwapTickAt = DateTime.MinValue;
    // The fight's weapons before the swap, wielded again after it. Owed until they are in hand.
    private int _debuffSavedMainId, _debuffSavedOffId;
    private bool _debuffRestoreOwed;
    private double _debuffRestoreSpentMs;
    // When the swap ended: the weapons-back swap (RearmAfterVitalsStep) takes it from there with no target.
    private DateTime _debuffRearmAt = DateTime.MinValue;
    // One swap out per target. A target with nothing to swap for is looked at again only every
    // DebuffRecheckMs (the spell list can still be loading at login; a wand can be listed).
    private int _debuffSwappedFor, _debuffNothingFor;
    private DateTime _debuffNothingUntil = DateTime.MinValue;
    private const double DebuffRecheckMs = 5000;
    private int _debuffGaveUpFor;
    private bool _debuffHandsSwapFailed;
    private bool _debuffNoWandWarned, _debuffOffhandNoneNoted, _debuffMacroStopNoted;

    /// <summary>A debuff swap that hasn't got the debuffs on in this much combat time gives up on the target.</summary>
    internal double DebuffSwapGiveUpMs { get; set; } = 25_000;
    /// <summary>The weapon not back in this much combat time: the normal weapon choice takes over (bounded, never stuck).</summary>
    internal double DebuffRestoreGiveUpMs { get; set; } = 20_000;

    /// <summary>The wand is out (or on its way) for <paramref name="targetId"/>'s debuffs.</summary>
    internal bool DebuffWandWanted(int targetId) => _debuffWandFor != 0 && _debuffWandFor == targetId;

    /// <summary>
    /// The spell for one of a rule's debuff keys (BuildDebuffList), the best tier the character
    /// knows; 0 = none known.
    /// </summary>
    private int DebuffSpellFor(string debuffKey, out int tier)
    {
        if (debuffKey.StartsWith("Vuln:")) return FindBestVulnSpellWithTier(debuffKey.Substring(5), out tier);
        if (debuffKey.StartsWith("Custom:")) return FindBestCustomDebuffWithTier(debuffKey.Substring(7), out tier);
        if (debuffKey.StartsWith("Void:")) return FindBestVoidDebuffWithTier(debuffKey.Substring(5), out tier);
        return FindBestDebuffSpellWithTier(debuffKey, out tier);
    }

    /// <summary>
    /// The debuffs still due on the fight target that the character can cast (a known spell). Only
    /// these are worth a swap: HasPendingDebuffs counts the rest too, and a character without the
    /// spells would swap for them forever. Null when there are none.
    /// </summary>
    private List<string>? CastablePendingDebuffs(MonsterRule? rule, string element)
    {
        if (rule == null || _spellManager == null) return null;
        var keys = BuildDebuffList(rule, element);
        if (keys.Count == 0) return null;
        _spellManager.RefreshKnownSpells();   // throttled; a melee character doesn't cast enough to keep it warm
        DateTime now = RynthClock.Now;
        List<string>? due = null;
        foreach (string key in keys)
        {
            if (_debuffs.IsOn(activeTargetId, key, now)) continue;
            if (DebuffSpellFor(key, out _) == 0) { NoteDebuffUncastable(rule, key); continue; }
            (due ??= new()).Add(key);
        }
        return due;
    }

    /// <summary>
    /// Each combat tick with a target, before the weapon is seen to: start, carry on or end the
    /// wand swap for the target's debuffs. Sends nothing but the release of the server's attack;
    /// the swap itself is the weapon choice (DebuffWeaponFor) and combat's own equip.
    /// </summary>
    private void DebuffSwapStep(WorldObject target)
    {
        DateTime now = RynthClock.Now;
        int id = target.Id;

        // The weapon going back is bounded too: a weapon the server won't take (resting after
        // refusals) leaves it to the normal choice instead of holding attacks for good.
        if (_debuffWandFor == 0 && _debuffRestoreOwed)
        {
            double back = (now - _debuffSwapTickAt).TotalMilliseconds;
            if (back > 0 && back < 1000) _debuffRestoreSpentMs += back;
            _debuffSwapTickAt = now;
            if (_debuffRestoreSpentMs > DebuffRestoreGiveUpMs)
            {
                _host.Log($"[EquipDiag] debuff swap: 0x{(uint)_debuffSavedMainId:X8} '{WeaponName(_debuffSavedMainId)}' not back in hand after {DebuffRestoreGiveUpMs / 1000:0} s - the normal weapon choice takes it from here");
                ClearDebuffRestore();
            }
        }

        if (_debuffWandFor != 0)
        {
            var rule = GetRuleForTarget(target);
            string elem = GetPreferredElement(target, rule);
            if (_debuffWandFor != id)
            {
                // The target died or changed mid-swap: carry on with the wand for the next one when it
                // wants debuffs too (it hasn't had its swap), else back to the weapon.
                if (_debuffSwappedFor != id && _debuffGaveUpFor != id && CastablePendingDebuffs(rule, elem) is { } next)
                {
                    _host.Log($"[CombatCast] debuff swap: the target changed to 0x{(uint)id:X8} '{target.Name}', which wants {string.Join(", ", next)} too - the wand stays out");
                    _debuffWandFor = id;
                    _debuffSwappedFor = id;
                    _debuffWhat = string.Join(", ", next);
                    _debuffSwapSpentMs = 0;
                    _debuffSwapTickAt = now;
                    return;
                }
                EndDebuffSwap("the target changed");
                return;
            }
            if (CastablePendingDebuffs(rule, elem) == null)
            {
                EndDebuffSwap("no debuff left to cast: on, or given up after failures");
                return;
            }
            // Combat-tick time only: a gap (buffing or healing had the tick) isn't counted.
            double dt = (now - _debuffSwapTickAt).TotalMilliseconds;
            if (dt > 0 && dt < 1000) _debuffSwapSpentMs += dt;
            _debuffSwapTickAt = now;
            string? fail = _debuffHandsSwapFailed ? "the switch to the wand failed"
                         : _wandWieldFailCount >= WandWieldFailMax ? "the wand wouldn't wield"
                         : _debuffSwapSpentMs > DebuffSwapGiveUpMs ? $"no debuffs on after {DebuffSwapGiveUpMs / 1000:0} s"
                         : null;
            if (fail != null)
            {
                _debuffGaveUpFor = id;
                _host.Log($"[CombatCast] debuff swap for 0x{(uint)id:X8} '{target.Name}' gave up: {fail} - back to the weapon, fighting this one without them (the next target tries again)");
                EndDebuffSwap("gave up");
            }
            return;
        }

        if (_debuffSwappedFor == id || _debuffGaveUpFor == id || (_debuffNothingFor == id && now < _debuffNothingUntil)) return;
        if (_debuffRestoreOwed) return;   // the weapon goes back on first
        var r = GetRuleForTarget(target);
        if (r == null || _spellManager == null) return;
        var due = CastablePendingDebuffs(r, GetPreferredElement(target, r));
        if (due == null) { NothingToSwapFor(id, now); return; }

        // Only a melee or missile fight swaps: a caster casts its debuffs with the wand it fights
        // with, and empty hands take the old quick swap (the physical branch in Think).
        string desired = "Auto";
        int fightId = ChooseWeapon(target, r, ref desired, out _);
        int kind = fightId == 0 ? 0 : WeaponKind(fightId);
        if (kind != CombatMode.Melee && kind != CombatMode.Missile) { NothingToSwapFor(id, now); return; }

        int wandId = FindDebuffWand();
        if (wandId == 0)
        {
            NothingToSwapFor(id, now);
            if (!_debuffNoWandWarned)
            {
                _debuffNoWandWarned = true;
                _host.Log($"[CombatCast] debuffs for '{r.Name}' ({string.Join(", ", due)}) skipped in {CombatModeName(CurrentCombatMode)} mode: no wand on the Items list to switch to");
                _host.WriteToChat("[RynthAi] Debuffs aren't cast from a melee or missile weapon: no wand on the Items list to switch to. Fighting without them.", 2);
            }
            return;
        }
        // Offhand None with a shield on: the server won't wield the wand beside it, and it may not come off.
        _curOffhandMode = OffhandChoiceFor(target, r).Mode;
        if (OffhandBlocksMain(wandId, _curOffhandMode))
        {
            NothingToSwapFor(id, now);
            if (!_debuffOffhandNoneNoted)
            {
                _debuffOffhandNoneNoted = true;
                _host.Log($"[CombatCast] debuffs for '{r.Name}' skipped: the off hand can't come off (Offhand None), and the server won't wield the wand beside it");
            }
            return;
        }

        // What is in the hands now is what goes back on; with no weapon on yet (the fight just
        // started), the fight's own choice.
        int inHand = InHandWeaponId(fresh: true);
        _debuffSavedMainId = inHand != 0 && WeaponKind(inHand) is CombatMode.Melee or CombatMode.Missile ? inHand : fightId;
        _debuffSavedOffId = OffhandInSlot(fresh: true);
        if (_debuffSavedOffId == _debuffSavedMainId) _debuffSavedOffId = 0;
        // The weapons-back swap (no target) and the fight's off-hand plan put these back.
        _fightMainId = _debuffSavedMainId;
        _fightOffId = _debuffSavedOffId;
        if (_debuffSavedOffId != 0) _stowedOffhandId = _debuffSavedOffId;

        _debuffWandFor = id;
        _debuffSwappedFor = id;
        _debuffWandId = wandId;
        _debuffWhat = string.Join(", ", due);
        _debuffSwapSpentMs = 0;
        _debuffSwapTickAt = now;
        _debuffHandsSwapFailed = false;
        _debuffRestoreOwed = false;
        _debuffRearmAt = DateTime.MinValue;
        _debuffMacroStopNoted = false;
        _wandWieldFailCount = 0;
        _wandWieldWedgeWarned = false;
        ResetWandSwapState();

        // Combat stops first: the server's swing or shot loop ends here, and nothing physical goes
        // out again until the weapon is back.
        bool physical = CurrentCombatMode == CombatMode.Melee || CurrentCombatMode == CombatMode.Missile;
        if (physical || _serverAttackTargetId != 0) ReleaseServerAttack("debuff wand swap", log: false);
        _host.Log($"[CombatCast] debuffs for 0x{(uint)id:X8} '{target.Name}' ({_debuffWhat}, rule '{r.Name}'): attack stopped, " +
                  $"0x{(uint)_debuffSavedMainId:X8} '{WeaponName(_debuffSavedMainId)}'" +
                  (_debuffSavedOffId != 0 ? $" + off hand 0x{(uint)_debuffSavedOffId:X8} '{WeaponName(_debuffSavedOffId)}'" : "") +
                  $" away, wand 0x{(uint)wandId:X8} '{WeaponName(wandId)}' out, Magic mode (mode was {CombatModeName(CurrentCombatMode)})");
    }

    private void NothingToSwapFor(int id, DateTime now)
    {
        _debuffNothingFor = id;
        _debuffNothingUntil = now.AddMilliseconds(DebuffRecheckMs);
    }

    /// <summary>The wand is no longer wanted: the weapons held before go back on (owed until they are in hand).</summary>
    private void EndDebuffSwap(string why)
    {
        if (_debuffWandFor == 0) return;
        int was = _debuffWandFor;
        _debuffWandFor = 0;
        _debuffWandId = 0;
        _debuffHandsSwapFailed = false;
        ResetWandSwapState();
        // A hands swap still on its way to the wand stops here; with a step on its way, once it is
        // answered (TickRearmSwap), like FightJoinsHandsSwap. Then the weapons go back.
        if (DebuffWandSwapUnwanted() && !_rearmSwap.InFlight)
            FinishRearmSwap(RynthClock.Now, done: false, why: $"the debuffs no longer want the wand ({why})");
        _debuffRestoreOwed = _debuffSavedMainId != 0;
        _debuffRestoreSpentMs = 0;
        _debuffSwapTickAt = RynthClock.Now;
        _debuffRearmAt = RynthClock.Now;
        _host.Log($"[CombatCast] debuff swap for 0x{(uint)was:X8} done ({why}): " +
                  (_debuffRestoreOwed
                      ? $"0x{(uint)_debuffSavedMainId:X8} '{WeaponName(_debuffSavedMainId)}'" +
                        (_debuffSavedOffId != 0 ? $" + off hand 0x{(uint)_debuffSavedOffId:X8} '{WeaponName(_debuffSavedOffId)}'" : "") + " back on"
                      : "the fight's own weapon back on"));
    }

    /// <summary>
    /// The weapon choice while a debuff swap is on: the wand for the target it is out for, then the
    /// weapon held before it (any target: once it is back, the fight's own choice swaps as usual).
    /// The saved weapon gone (sold, dropped, skill too low): the normal choice.
    /// </summary>
    private int DebuffWeaponFor(WorldObject target, int chosenId, ref string source)
    {
        if (_debuffWandFor != 0 && _debuffWandFor == target.Id && _debuffWandId != 0 && _worldFilter[_debuffWandId] != null)
        {
            source = $"debuff wand ({_debuffWhat})";
            return _debuffWandId;
        }
        if (_debuffWandFor == 0 && _debuffRestoreOwed && _debuffSavedMainId != 0)
        {
            int saved = _debuffSavedMainId;
            if (_worldFilter[saved] != null && _worldFilter.PlayerHas(saved) != false && !SkillTooLowFor(saved))
            {
                source = "debuff swap: the weapon held before";
                return saved;
            }
            _host.Log($"[EquipDiag] debuff swap: 0x{(uint)saved:X8} '{WeaponName(saved)}' (held before the wand) is gone - the normal weapon choice instead");
            ClearDebuffRestore();
        }
        return chosenId;
    }

    /// <summary>
    /// The wand this swap takes out (2026-11-30, the port of the public build's Items "Use for" and "Buff with
    /// the best melee-defense wand"): a caster in hand first (as FindWandInItems), then the listed, carried
    /// casters, a row set to Debuffs in the Items window first, the Any rows next, one set to Buffs only when
    /// neither can come out (WandRanking). With Buff with the best melee-defense wand on, the highest melee
    /// defense bonus first among them (it is the defense kept while debuffing too). A caster the character
    /// can't wield (a requirement it doesn't meet, a skill refusal, resting after failed wields) is passed
    /// over. Every row on Any and the setting off: FindWandInItems' order (list order). 0 = none.
    /// </summary>
    internal int FindDebuffWand()
    {
        int inHand = InHandWeaponId();
        DateTime now = RynthClock.Now;
        int id = WeaponList.FindWand(_settings.ItemRules, i => _worldFilter[i], wo => wo.Id == inHand,
            _worldFilter.GetInventory(), _settings.WieldUnlistedWandWhenNoneListed, out bool unlisted,
            skip: wo => SkillTooLowFor(wo.Id) || SwapTracker.Resting(wo.Id, now)
                        || WieldRequirements.Unmet(_host, _charSkills, unchecked((uint)wo.Id)) != null,
            meleeDefense: _settings.BuffWandPrefersDefense ? WandRanking.WeaponDefenseOf : null,
            use: WandRanking.Use.Debuff);
        if (unlisted && _unlistedNoted.Add(id))
            _host.Log($"[EquipDiag] no wand in the Items list - using 0x{(uint)id:X8} '{_worldFilter[id]?.Name}' from the pack (WieldUnlistedWandWhenNoneListed)");
        return id;
    }

    /// <summary>True when <paramref name="weaponId"/> is the debuff swap's own choice (the wand, or the weapon going back).</summary>
    private bool IsDebuffSwapChoice(int weaponId) =>
        weaponId != 0 && ((_debuffWandFor != 0 && weaponId == _debuffWandId)
                          || (_debuffWandFor == 0 && _debuffRestoreOwed && weaponId == _debuffSavedMainId));

    /// <summary>
    /// Combat's equip said ready: once a melee or missile weapon is in hand in its stance after a
    /// debuff swap, the swap is over (logged once).
    /// </summary>
    private void NoteDebuffWeaponsBack()
    {
        if (!_debuffRestoreOwed || _debuffWandFor != 0) return;
        int mode = CurrentCombatMode;
        if (mode != CombatMode.Melee && mode != CombatMode.Missile) return;
        int hand = InHandWeaponId();
        if (hand == 0 || WeaponKind(hand) == CombatMode.Magic) return;
        int off = OffhandInSlot();
        _host.Log($"[EquipDiag] debuff swap: 0x{(uint)hand:X8} '{WeaponName(hand)}'" +
                  (off != 0 ? $" + off hand 0x{(uint)off:X8} '{WeaponName(off)}'" : "") +
                  $" back in hand, {CombatModeName(mode)} mode - fighting on");
        ClearDebuffRestore();
    }

    private void ClearDebuffRestore()
    {
        _debuffRestoreOwed = false;
        _debuffSavedMainId = 0;
        _debuffSavedOffId = 0;
        _debuffRearmAt = DateTime.MinValue;
    }

    /// <summary>
    /// No target: a debuff swap ends (the target died, or none are left), and the weapons-back swap
    /// (RearmAfterVitalsStep) puts the saved weapons back on. True while a step of the wand's own
    /// hands swap is still on its way (the idle branch waits for its answer).
    /// </summary>
    private bool DebuffSwapIdle()
    {
        if (_debuffWandFor != 0) EndDebuffSwap("no target");
        if (!DebuffWandSwapUnwanted()) return false;
        if (_rearmSwap.InFlight) return true;
        FinishRearmSwap(RynthClock.Now, done: false, why: "no target: the debuffs no longer want the wand");
        return false;
    }

    /// <summary>
    /// The macro stopped mid-swap: no more debuffs. Nothing is sent while it is stopped (the macro
    /// stopping ends every swap, see TickRearmSwap); the weapons go back on the moment it runs again,
    /// before anything is fought. Said once in chat so the wand in hand isn't a surprise.
    /// </summary>
    private void DebuffSwapMacroStopped()
    {
        bool wandOut = _debuffWandFor != 0;
        if (wandOut) EndDebuffSwap("the macro stopped");
        if ((wandOut || _debuffRestoreOwed) && !_debuffMacroStopNoted && _debuffSavedMainId != 0)
        {
            _debuffMacroStopNoted = true;
            _host.WriteToChat($"[RynthAi] Macro stopped during the debuff wand swap: '{WeaponName(_debuffSavedMainId)}' goes back on when the macro runs again.", 2);
        }
    }

    /// <summary>The hands swap under way is the debuff wand's, and the wand is no longer wanted.</summary>
    private bool DebuffWandSwapUnwanted() =>
        _debuffWandFor == 0 && _rearmSwap.Active && _handsSwapForFight && _rearmSwap.Wants.Count == 1
        && _worldFilter[_rearmSwap.Wants[0].Id] is WorldObject w && IsWandObject(w);

    /// <summary>A fight hands swap stopped short: when it was the debuff wand's, the swap gives up on this target.</summary>
    private void NoteDebuffHandsSwapFailed(int mainId)
    {
        if (_debuffWandFor != 0 && mainId == _debuffWandId) _debuffHandsSwapFailed = true;
    }

    /// <summary>
    /// Fast Weapon Swap: the wand for the debuffs with a weapon or a shield in hand, the hands swap
    /// buffing uses (peace, the hands into a pack, the wand into the Held slot; the gate held the
    /// whole swap). True = started or waiting for the gate; false = combat's own wand branch.
    /// </summary>
    private bool TryStartDebuffWandSwap(WorldObject target, int wandId)
    {
        DateTime now = RynthClock.Now;
        if (_fightSwapFallbackFor == wandId && now < _fightSwapFallbackUntil) return false;
        if (!_host.HasMoveItemInternal) return false;
        if (_weaponSwapGate != null && !_weaponSwapGate.TryBeginSwap("combat-hands-swap")) return true;
        StartHandsSwapForFight(now, new List<(int Id, int Slot)> { (wandId, HandSwapSequence.HeldSlot) }, CombatMode.Magic, target);
        RearmSwapAdvance(now);
        return true;
    }
}
