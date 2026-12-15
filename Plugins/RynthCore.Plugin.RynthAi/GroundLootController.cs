// GroundLootController.cs — picks up loose ground items that match the active loot profile
// (UB-IT AutoGroundLoot, driven by RynthAi's own loot rules and corpse range).
//
//   * Scan: every GroundScanIntervalMs, objects lying in the world (readable ownership with
//     no container / wielder, finite distance) within the corpse max range, minus scenery /
//     creatures / doors / corpses, are classified with the same ClassifyItemAgainstProfile
//     the corpse looter uses. Stat-gated rules get a server appraisal first (a few per scan),
//     then a best-effort classify once GroundAppraiseWaitMs passes.
//   * Pickup: only once the activity arbiter has handed the tick to Looting (HasLootWork sees
//     the matches, so navigation is already stopped). A move into the main pack, or into a side pack
//     when the main pack is full (LootPickup.Send, as for corpse items, 2026-12-02); ACE
//     walks the character to the item and picks it up. Confirmed when the item leaves the
//     ground, retried up to GroundMaxPickupAttempts, then put on a long cooldown.
//   * Corpses always win: ground loot only runs when no corpse is claimed or open.
//   * A quest run's items (the quest loot list, RynthAiPlugin.QuestRun.cs): while the list has items they are
//     picked up off the ground by name, with Ground Loot off too (only they, then), within QuestGroundRange or
//     the corpse range if that is wider. Each says "[RynthAi] Quest: got <name>." when it is in the pack.
//     An empty list changes nothing here.
using System;
using System.Collections.Generic;
using RynthCore.Plugin.RynthAi.LegacyUi;
using RynthCore.Plugin.RynthAi.Loot;

namespace RynthCore.Plugin.RynthAi;

public sealed partial class RynthAiPlugin
{
    private const long GroundScanIntervalMs = 300;
    /// <summary>Classify best-effort after waiting this long for an item's appraisal.</summary>
    private const long GroundAppraiseWaitMs = 3_000;
    /// <summary>Server move-to plus pickup animation must finish inside this window before a retry.</summary>
    private const long GroundPickupVerifyMs = 5_000;
    /// <summary>A claimed item whose pickup could never be sent (client stayed busy) is dropped after this.</summary>
    private const long GroundClaimStallMs = 10_000;
    /// <summary>Items that matched no rule are re-checked after this (profile edits, late appraisal).</summary>
    private const long GroundLeaveCooldownMs = 60_000;
    private const long GroundFailCooldownMs = 300_000;
    private const int GroundMaxPickupAttempts = 3;
    private const int GroundAppraisalsPerScan = 2;

    private long _groundLastScanAt;
    private int _groundMatchesInRange;
    private int _groundTargetId;
    private long _groundTargetSince;
    private long _groundPickupRequestedAt;
    private int _groundPickupAttempts;
    private int _groundErrSeqAtSend;   // the refusal counter at the last send (a quest refusal since then)
    private string _groundTargetName = string.Empty;
    private string _groundTargetAction = string.Empty;
    private string _groundTargetRule = string.Empty;
    private bool _groundTargetIsSalvage;
    /// <summary>id → ms before which the item is not re-evaluated (left, failed or gone).</summary>
    private readonly Dictionary<int, long> _groundSkipUntil = new();
    /// <summary>id → ms of the first appraisal request (bounds the wait for stat data).</summary>
    private readonly Dictionary<int, long> _groundAppraiseAt = new();

    /// <summary>How far a quest item on the ground is gone for (metres; the corpse range when that is wider).</summary>
    internal const double QuestGroundRange = 40.0;

    /// <summary>The claimed item is a quest item (its range is the quest's).</summary>
    private bool _groundTargetQuest;

    /// <summary>Ground loot runs: the setting, or a quest run's items on the quest loot list.</summary>
    private static bool GroundLootOn(LegacyUiSettings settings) => settings.EnableGroundLoot || QuestLootList.Active;

    /// <summary>A pickup request is out and not yet confirmed — corpse claims wait for it.</summary>
    private bool GroundPickupInFlight => _groundTargetId != 0 && _groundPickupRequestedAt != 0;

    /// <summary>Arbiter input: a claimed ground item, or matching ground items seen by the last scan.</summary>
    private bool HasGroundLootWork(LegacyUiSettings settings)
        => GroundLootOn(settings) && (_groundTargetId != 0 || _groundMatchesInRange > 0);

    /// <summary>
    /// One ground-loot step (pump thread, called from TickCorpseOpening when no corpse is
    /// claimed or open). Gating for macro / looting / buffing / combat is done by the caller.
    /// </summary>
    // PublicWeenieDesc._bitfield BF_STUCK (ObjectDescriptionFlag.Stuck): the server won't let it be picked up.
    internal const uint BfStuck = 0x4;

    /// <summary>The object is fixed where it stands (its Stuck flag); false when the engine can't say.</summary>
    private bool IsFixedInPlace(uint uid)
        => Host.HasGetObjectBitfield && Host.TryGetObjectBitfield(uid, out uint bf) && (bf & BfStuck) != 0;

    private void TickGroundLoot(LegacyUiSettings settings, double maxMeters)
    {
        if (!GroundLootOn(settings) || _objectCache == null || _playerId == 0)
        {
            ResetGroundLoot(clearCaches: false);
            return;
        }

        long now = CorpseNowMs;
        if (_groundTargetId != 0)
        {
            TickGroundTarget(_groundTargetQuest ? Math.Max(maxMeters, QuestGroundRange) : maxMeters, now);
            return;
        }

        if (now - _groundLastScanAt < GroundScanIntervalMs)
            return;
        _groundLastScanAt = now;
        PruneGroundCollections(now);

        WorldObject? best = ScanGroundLoot(settings, maxMeters, now, out double bestDist,
                                           out string action, out string rule, out bool salvage);
        if (best == null)
            return;

        // HasLootWork reports the match; wait until the arbiter actually gives Looting the tick.
        if (_activity != BotActivity.Looting)
            return;

        _groundTargetId = best.Id;
        _groundTargetSince = now;
        _groundPickupRequestedAt = 0;
        _groundPickupAttempts = 0;
        _groundTargetName = best.Name ?? string.Empty;
        _groundTargetAction = action;
        _groundTargetRule = rule;
        _groundTargetIsSalvage = salvage;
        _groundTargetQuest = rule == QuestLootList.RuleLabel;
        if (!(_navStopIssued && _navStoppedFor == BotActivity.Looting))
            StopNavFor(BotActivity.Looting);
        LootDiag($"[RynthAi] Ground loot: claimed 0x{(uint)best.Id:X8} '{_groundTargetName}' dist={bestDist:F1}m [{action}] rule='{rule}'.");
        TryRequestGroundPickup(now);
    }

    /// <summary>
    /// Finds the nearest ground item that matches the loot profile and counts all matches
    /// in range (for <see cref="HasGroundLootWork"/>). Requests appraisal for stat-gated items.
    /// </summary>
    private WorldObject? ScanGroundLoot(LegacyUiSettings settings, double maxMeters, long now,
                                        out double bestDist, out string bestAction, out string bestRule, out bool bestSalvage)
    {
        bestDist = double.MaxValue;
        bestAction = bestRule = string.Empty;
        bestSalvage = false;
        _groundMatchesInRange = 0;
        if (_objectCache == null || maxMeters <= 0.25)
            return null;
        // The profile loaders chat on every failed load; a 300 ms scan must not trigger that.
        // Rares mode loads no profile (rares and needed mana stones only).
        string profilePath = (settings.CurrentLootPath ?? string.Empty).Trim().Trim('"');
        bool profileUsable = Loot.LootModes.IsRares(settings.LootMode) || (profilePath.Length > 0 && System.IO.File.Exists(profilePath));
        // Ground Loot off (or no loot profile) with a quest run on: its items only, by name (no profile needed).
        bool questOnly = !settings.EnableGroundLoot || !profileUsable;
        if (questOnly && !QuestLootList.Active)
            return null;
        double questMeters = Math.Max(maxMeters, QuestGroundRange);

        int playerId = unchecked((int)_playerId);
        int appraisalsSent = 0;
        WorldObject? best = null;

        foreach (WorldObject wo in _objectCache.AllKnownObjects())
        {
            if (wo.Id == playerId || IsGroundLootExcludedClass(wo.ObjectClass))
                continue;
            if (_groundSkipUntil.TryGetValue(wo.Id, out long until))
            {
                if (until > now) continue;
                _groundSkipUntil.Remove(wo.Id);
            }
            if (string.IsNullOrWhiteSpace(wo.Name))
                continue;

            bool quest = QuestLootList.Wants(wo.Name);
            if (questOnly && !quest)
                continue;
            // Carried / contained items have no world position, so Distance is MaxValue for them.
            double dist = _objectCache.Distance(playerId, wo.Id);
            if (dist > (quest ? questMeters : maxMeters))
                continue;
            if (!CampAllowsLootAt(wo.Id))   // Camp holding a spot: within its loot reach of the spot
                continue;
            if (!_objectCache.IsOnGround(wo.Id))
                continue;
            // Fixed where it stands (a shrine, a statue): used, never carried. A DreamWeave Thread's Wayfarer's
            // Shrine (2026-11-25) matched a profile's Keep rule and was "picked up" three times, refused each time.
            if (IsFixedInPlace(unchecked((uint)wo.Id)))
                continue;
            if (quest)
            {
                // The quest loot list takes it by name (ClassifyLootItem's first rule): no appraisal needed.
                LootDiag($"[LootEval] ground '{wo.Name}' cls={wo.ObjectClass} dist={dist:F1}m -> KEEP [Keep] rule='{QuestLootList.RuleLabel}'");
                _groundMatchesInRange++;
                if (dist < bestDist)
                {
                    best = wo; bestDist = dist; bestAction = "Keep"; bestRule = QuestLootList.RuleLabel; bestSalvage = false;
                }
                continue;
            }

            uint uid = unchecked((uint)wo.Id);
            bool appraised = Host.HasHasAppraisalData && Host.HasAppraisalData(uid);
            if (!appraised && ItemNeedsAppraisalForLoot(wo))
            {
                if (!_groundAppraiseAt.TryGetValue(wo.Id, out long firstAsk))
                {
                    if (appraisalsSent < GroundAppraisalsPerScan && _busyCount == 0 && Host.RequestId(uid))
                    {
                        _groundAppraiseAt[wo.Id] = now;
                        appraisalsSent++;
                    }
                    continue;
                }
                if (now - firstAsk < GroundAppraiseWaitMs)
                    continue;
                // The appraisal never arrived. A rule that decides the item needs it, so judged now
                // its stats read 0 and a later rule (Salvage on its material) could take a keeper:
                // leave it for now and ask again later (until 2026-10-31 it was judged best-effort).
                // An engine that can't say whether the ID is in still judges it best-effort.
                if (Host.HasHasAppraisalData)
                {
                    _groundAppraiseAt.Remove(wo.Id);
                    _groundSkipUntil[wo.Id] = now + GroundLeaveCooldownMs;
                    LootDiag($"[LootEval] ground '{wo.Name}' cls={wo.ObjectClass} dist={dist:F1}m appraised=False -> left for now: no ID came, and a rule that decides it needs one");
                    continue;
                }
            }

            bool keep = ClassifyItemAgainstProfile(wo, settings, out string action, out bool salvage, out string rule);
            LootDiag($"[LootEval] ground '{wo.Name}' cls={wo.ObjectClass} dist={dist:F1}m appraised={appraised} -> " +
                     (keep ? $"KEEP [{action}] rule='{rule}'" : "leave"));
            if (!keep)
            {
                _groundSkipUntil[wo.Id] = now + GroundLeaveCooldownMs;
                continue;
            }

            _groundMatchesInRange++;
            if (dist < bestDist)
            {
                best = wo;
                bestDist = dist;
                bestAction = action;
                bestRule = rule;
                bestSalvage = salvage;
            }
        }

        return best;
    }

    /// <summary>Follows a claimed item: confirm pickup, retry, or give up.</summary>
    private void TickGroundTarget(double maxMeters, long now)
    {
        if (_objectCache == null)
            return;

        int id = _groundTargetId;
        WorldObject? item = _objectCache[id];
        if (item == null)
        {
            // Deleted from the world: decayed or another player took it.
            LootDiag($"[RynthAi] Ground loot: 0x{(uint)id:X8} '{_groundTargetName}' is gone.");
            FinishGroundTarget(now, GroundFailCooldownMs);
            return;
        }

        if (!_objectCache.IsOnGround(id) && _objectCache.GetContainerId(id) != 0)
        {
            LootDiag($"[RynthAi] Ground loot: pickup confirmed for 0x{(uint)id:X8} '{_groundTargetName}'.");
            NotePerDayPickedUp(id);   // Keep # per day: it counts now
            if (DescribeLootPickup(id, _groundTargetAction, _groundTargetName, _groundTargetRule,
                    _groundTargetIsSalvage, IsStackAtSend(id), where: "ground") is { } described)
                LootPickupLine(described.Line, described.ChatType);
            else
                LootPickupLine($"[RynthAi] Looted [{_groundTargetAction}] {_groundTargetName} (ground)", null);
            NoteQuestItemGot(_groundTargetName);   // a quest run's item step ends on it (RynthAiPlugin.QuestNpc.cs)
            if (_groundTargetIsSalvage)
                _salvageManager?.EnqueueItem(unchecked((uint)id));
            FinishGroundTarget(now, GroundFailCooldownMs);
            return;
        }

        int playerId = unchecked((int)_playerId);
        double dist = _objectCache.Distance(playerId, id);
        if (dist > Math.Max(maxMeters * 1.5, maxMeters + 2.0))
        {
            LootDiag($"[RynthAi] Ground loot: 0x{(uint)id:X8} '{_groundTargetName}' drifted out of range ({dist:F1}m); releasing.");
            FinishGroundTarget(now, GroundLeaveCooldownMs);
            return;
        }

        if (_groundPickupRequestedAt == 0)
        {
            if (now - _groundTargetSince > GroundClaimStallMs)
            {
                LootDiag($"[RynthAi] Ground loot: could not send pickup for 0x{(uint)id:X8} (client busy); releasing.");
                FinishGroundTarget(now, GroundLeaveCooldownMs);
                return;
            }
            TryRequestGroundPickup(now);
            return;
        }

        // The server won't hand it over yet (a pickup timer, a quest flag: 2026-11-01, #rynth-issues
        // "Stopped looting"): no retry will do better for minutes, and an answer naming no object
        // leaves the client's request slot full (see LeaveQuestRefusedLootItem).
        if (QuestPickupRefusedSince(_groundErrSeqAtSend, id, out uint questErr, out uint questObj))
        {
            LootDiag($"[RynthAi] Ground loot: the server won't hand over 0x{(uint)id:X8} '{_groundTargetName}': {QuestPickupRefusalText(questErr)} (error 0x{questErr:X}, object 0x{questObj:X8}); leaving it.");
            EmptyClientRequestAfterAnonymousRefusal(questObj);
            FinishGroundTarget(now, GroundFailCooldownMs);
            return;
        }

        if (now - _groundPickupRequestedAt < GroundPickupVerifyMs)
            return;

        if (_groundPickupAttempts >= GroundMaxPickupAttempts)
        {
            LootDiag($"[RynthAi] Ground loot: pickup failed for 0x{(uint)id:X8} '{_groundTargetName}' after {_groundPickupAttempts} attempt(s).");
            FinishGroundTarget(now, GroundFailCooldownMs);
            return;
        }

        TryRequestGroundPickup(now);
    }

    /// <summary>Sends the pickup when the client isn't busy: into the main pack while it has a free slot, else
    /// into a side pack with room, the way a corpse item goes (<see cref="LootPickup.Send"/>). The client's own move
    /// drops a pickup aimed at a full main pack without a word or a packet: 2026-12-02 on the local test server a
    /// quest item lay 2 m away through three tries with the main pack at 102/102 and side packs free.</summary>
    private void TryRequestGroundPickup(long now)
    {
        if (_busyCount > 0 || _groundTargetId == 0)
            return;

        uint uid = unchecked((uint)_groundTargetId);
        Host.SelectItem(uid);
        _groundErrSeqAtSend = LastWeenieErrorSeq();
        bool sent;
        string into = "";
        if (Host.HasMoveItemExternal)
        {
            var r = LootPickup.Send(Host, _objectCache, uid, _playerId, out uint dest);
            if (r is LootPickupResult.NoRoom or LootPickupResult.MainPackFull)
            {
                string why = r == LootPickupResult.NoRoom ? "every pack is full" : "the main pack is full and this engine can't put it in a side pack";
                LootDiag($"[RynthAi] Ground loot: no room for 0x{uid:X8} '{_groundTargetName}' ({why}); leaving it.");
                if (_groundTargetQuest)
                    ChatLine($"[RynthAi] Quest: no room for {_groundTargetName} ({why}).");
                FinishGroundTarget(now, GroundFailCooldownMs);
                return;
            }
            sent = r == LootPickupResult.Moved;
            if (dest != 0 && dest != _playerId) into = $" into side pack 0x{dest:X8}";
        }
        else
            sent = Host.UseObject(uid);
        _groundPickupAttempts++;
        _groundPickupRequestedAt = now;
        if (sent) NotePerDaySent(unchecked((int)uid));   // Keep # per day: on its way
        LootDiag($"[RynthAi] Ground loot: pickup {(sent ? "sent" : "rejected")} for 0x{uid:X8}{into} attempt {_groundPickupAttempts}.");
    }

    /// <summary>Releases the claimed item and parks it for <paramref name="cooldownMs"/>.</summary>
    private void FinishGroundTarget(long now, long cooldownMs)
    {
        if (_groundTargetId != 0)
        {
            _groundSkipUntil[_groundTargetId] = now + cooldownMs;
            _groundAppraiseAt.Remove(_groundTargetId);
        }
        _groundTargetId = 0;
        _groundTargetSince = 0;
        _groundPickupRequestedAt = 0;
        _groundPickupAttempts = 0;
        _groundTargetName = _groundTargetAction = _groundTargetRule = string.Empty;
        _groundTargetIsSalvage = false;
        _groundTargetQuest = false;
        _groundLastScanAt = 0; // rescan straight away for the next item
    }

    /// <summary>Drops the claim (and optionally the per-item caches, e.g. on logout or /ra groundloot scan).</summary>
    private void ResetGroundLoot(bool clearCaches)
    {
        _groundTargetId = 0;
        _groundTargetSince = 0;
        _groundPickupRequestedAt = 0;
        _groundPickupAttempts = 0;
        _groundTargetName = _groundTargetAction = _groundTargetRule = string.Empty;
        _groundTargetIsSalvage = false;
        _groundTargetQuest = false;
        _groundMatchesInRange = 0;
        if (!clearCaches)
            return;
        _groundSkipUntil.Clear();
        _groundAppraiseAt.Clear();
        _groundLastScanAt = 0;
    }

    /// <summary>Keeps the per-item maps bounded.</summary>
    private void PruneGroundCollections(long now)
    {
        if (_groundSkipUntil.Count > 512)
        {
            var expired = new List<int>();
            foreach (var kv in _groundSkipUntil)
                if (kv.Value <= now) expired.Add(kv.Key);
            foreach (int k in expired) _groundSkipUntil.Remove(k);
        }
        if (_groundAppraiseAt.Count > 256)
        {
            var stale = new List<int>();
            foreach (var kv in _groundAppraiseAt)
                if (now - kv.Value > GroundLeaveCooldownMs) stale.Add(kv.Key);
            foreach (int k in stale) _groundAppraiseAt.Remove(k);
        }
    }

    /// <summary>Scenery, creatures, fixtures and containers are never picked up from the ground.</summary>
    private static bool IsGroundLootExcludedClass(AcObjectClass cls) => cls is
        AcObjectClass.Unknown or AcObjectClass.Monster or AcObjectClass.Player or AcObjectClass.Npc
        or AcObjectClass.Vendor or AcObjectClass.Portal or AcObjectClass.Door or AcObjectClass.Corpse
        or AcObjectClass.Lifestone or AcObjectClass.Sign or AcObjectClass.Housing or AcObjectClass.Container
        or AcObjectClass.CombatPet or AcObjectClass.Services;

    /// <summary>/ra groundloot [on|off|status|scan]</summary>
    private void HandleGroundLootCommand(string[] parts)
    {
        var settings = _dashboard?.Settings;
        if (settings == null) { ReplyFail("[RynthAi] Not logged in."); return; }

        string verb = parts.Length >= 3 ? parts[2].Trim().ToLowerInvariant() : "status";
        switch (verb)
        {
            case "on":
                settings.EnableGroundLoot = true;
                _dashboard?.SaveSettings();
                ReplyOk("[RynthAi] Ground loot ON (uses the loot profile and the corpse max range).");
                break;
            case "off":
                settings.EnableGroundLoot = false;
                ResetGroundLoot(clearCaches: true);
                _dashboard?.SaveSettings();
                ReplyOk("[RynthAi] Ground loot OFF.");
                break;
            case "scan":
                ResetGroundLoot(clearCaches: true);
                ReplyOk("[RynthAi] Ground loot: cleared skip list; rescanning.");
                break;
            default:
                double yards = settings.CorpseApproachRangeMax;
                string target = _groundTargetId != 0 ? $" | target '{_groundTargetName}' attempts={_groundPickupAttempts}" : string.Empty;
                ChatLine($"[RynthAi] Ground loot {(settings.EnableGroundLoot ? "ON" : "OFF")} | range {yards:0.#} yd | " +
                         $"looting {(settings.EnableLooting ? "on" : "off")} | matches in range {_groundMatchesInRange} | " +
                         $"skipped {_groundSkipUntil.Count}{target}");
                break;
        }
    }
}
