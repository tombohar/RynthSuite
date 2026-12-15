using System;
using System.Collections.Generic;
using System.IO;
using RynthCore.Plugin.RynthAi.CreatureData;
using RynthCore.Plugin.RynthAi.LegacyUi;

namespace RynthCore.Plugin.RynthAi;

// The Damage tab's picks, under the exports the engine has always called: written into the Monsters
// rules (MonsterPicks) once monster_damage.txt's have been moved there, and for the time being into
// monster_damage.txt as well, where a build from before the move reads them. The exports are called
// on the panel's thread; the edit itself is made, and saved, at the next tick.
public sealed partial class RynthAiPlugin
{
    private DateTime _pickMoveNext;
    private DateTime _weaponNamesNext;
    private string _pickMoveFailedFor = string.Empty;

    // The rules' picks as last written to the damage store's old rows.
    private (Dictionary<string, MonsterPicks.Own> ByName, uint Default)? _mirrored;
    private string _mirroredFor = string.Empty;
    private int _mirroredStamp;

    /// <summary>The rules picks are written into; null while they are still kept in the damage
    /// store (no profile yet, or the list hasn't had the store's picks moved into it).</summary>
    private List<MonsterRule>? PickRules =>
        _dashboard is { ProfileLoaded: true } d && MonsterPicks.TakesPicks(d.Settings.MonsterRules) ? d.Settings.MonsterRules : null;

    /// <summary>A rule can be named after this monster ("wcid N" stands for a name nobody knows).</summary>
    private static bool HasRuleName(string name) => name.Length > 0 && !name.StartsWith("wcid ", StringComparison.Ordinal);

    /// <summary>The panel's thread: <paramref name="edit"/> is made at the next tick, in the order
    /// asked.</summary>
    private void PostPickEdit(Action edit) => _decisionBox.Post(edit);

    /// <summary>The tick: the edits the panel asked for.</summary>
    internal void ApplyPickEdits()
    {
        bool any = false;
        while (_decisionBox.NextEdit() is { } edit)
        {
            any = true;
            try { edit(); }
            catch (Exception ex) { Log($"[RynthAi] Monsters: a Damage tab edit failed: {ex.Message}"); }
        }
        if (any) _decisionBox.Expire(Environment.TickCount64);
    }

    /// <summary>Writes one monster's pick: into its rules when the list takes picks and a rule can be
    /// named after the monster, and into the damage store on every kind of that name.</summary>
    private void WritePick(uint wcid, Func<List<MonsterRule>, string, List<MonsterRule>> intoRules, Action<uint, string> intoStore)
    {
        if (_damageStore == null || wcid == 0 || PlayerWeenies.IsPlayerWcid(wcid)) return;
        string name = DamageNameOf(wcid);
        bool inRules = false;
        if (PickRules is { } rules && HasRuleName(name))
        {
            _dashboard!.UseMonsterRules(intoRules(rules, name));
            inRules = true;
        }
        foreach (uint w in PickGroup(wcid, name))
        {
            intoStore(w, name);
            _damageStore.KeepPicksHere(w, !inRules && PickRules != null);
        }
        _damageStore.SaveIfDirty();
    }

    /// <summary>Set (or clear, wid==0) the per-monster weapon override from the Damage panel, then persist.</summary>
    public void SetMonsterWeapon(uint wcid, uint weaponId) =>
        PostPickEdit(() => WritePick(wcid, (rules, name) => MonsterPicks.SetWeapon(rules, name, weaponId),
            (w, name) => _damageStore!.SetManualWeapon(w, weaponId, name)));

    /// <summary>Set (or clear, wid==0) the per-character DEFAULT weapon — the sweeping fallback every
    /// monster without its own weapon override uses. From the Damage panel's Default line. Persists.</summary>
    public void SetDefaultWeapon(uint weaponId) =>
        PostPickEdit(() =>
        {
            if (_damageStore == null) return;
            if (PickRules is { } rules)
            {
                MonsterPicks.SetDefaultWeapon(rules, weaponId);
                _dashboard!.UseMonsterRules(rules);
            }
            _damageStore.SetDefaultWeapon(weaponId);
            _damageStore.SaveIfDirty();
        });

    /// <summary>Set (or clear, off==0) the per-monster offhand override from the Damage panel, then persist.</summary>
    public void SetMonsterOffhand(uint wcid, uint offhandId) =>
        PostPickEdit(() => WritePick(wcid, (rules, name) => MonsterPicks.SetOffhand(rules, name, offhandId),
            (w, name) => _damageStore!.SetManualOffhand(w, offhandId, name)));

    /// <summary>Set the per-monster pet choice from the Damage panel ("" = Auto, "E:Fire", "I:&lt;id&gt;"), then persist.</summary>
    public void SetMonsterPet(uint wcid, string choice)
    {
        string pet = (choice ?? "").Replace('|', ' ').Trim();
        PostPickEdit(() => WritePick(wcid, (rules, name) => MonsterPicks.SetPet(rules, name, pet),
            (w, name) => _damageStore!.SetManualPet(w, pet, name)));
    }

    /// <summary>A monster's row was removed: its picks go.</summary>
    private void ForgetRulePicks(string name)
    {
        if (PickRules is { } rules && HasRuleName(name) && MonsterPicks.ByName(rules).ContainsKey(name))
            _dashboard!.UseMonsterRules(MonsterPicks.Forget(rules, name));
    }

    /// <summary>Plugin tick, after the list has been slimmed: the damage store's picks are moved into
    /// it, once, after both files are copied to &lt;file&gt;.bak-&lt;date-time&gt;; from then on picks changed
    /// in the list are written back to the store.</summary>
    internal void TickPickMove()
    {
        if (_dashboard is not { ProfileLoaded: true } dash || _damageStore == null || RynthClock.Now < _pickMoveNext) return;
        _pickMoveNext = RynthClock.Now.AddSeconds(1);
        if (!_damageStore.IsFor(dash.CharFolder)) return;
        if (MonsterPicks.NeedsMove(dash.Settings.MonsterRules)) MovePicksIntoRules(dash, _damageStore);
        MirrorPicks(dash, _damageStore);
    }

    /// <summary>Picks changed in the rules other than by the exports above (the Monsters list sent
    /// in, its file, an import) go into the store's old rows too. What a list held when it was loaded
    /// is left as the store has it.</summary>
    private void MirrorPicks(LegacyDashboardRenderer dash, MonsterDamageStore store)
    {
        var rules = dash.Settings.MonsterRules;
        if (!MonsterPicks.TakesPicks(rules)) { _mirrored = null; return; }
        string file = dash.MonsterRulesFile;
        int stamp = MonsterPicks.Stamp(rules);
        if (_mirrored != null && stamp == _mirroredStamp && file == _mirroredFor) return;
        var now = MonsterPicks.ByName(rules);
        uint nowDefault = unchecked((uint)(rules.Find(MonsterRuleLabels.IsDefault)?.WeaponPick ?? 0));
        if (_mirrored is { } was && file == _mirroredFor)
        {
            var names = new HashSet<string>(was.ByName.Keys, StringComparer.OrdinalIgnoreCase);
            names.UnionWith(now.Keys);
            foreach (string name in names)
            {
                was.ByName.TryGetValue(name, out var before);
                now.TryGetValue(name, out var after);
                if (before.Weapon != after.Weapon) store.MirrorPick(name, MonsterPicks.WeaponField, after.Weapon, "");
                if (before.Offhand != after.Offhand) store.MirrorPick(name, MonsterPicks.OffhandField, after.Offhand, "");
                if (!string.Equals(before.Pet ?? "", after.Pet ?? "", StringComparison.Ordinal))
                    store.MirrorPick(name, MonsterPicks.PetField, 0, after.Pet ?? "");
            }
            if (was.Default != nowDefault) store.SetDefaultWeapon(nowDefault);
            store.SaveIfDirty();
        }
        (_mirrored, _mirroredFor, _mirroredStamp) = ((now, nowDefault), file, stamp);
    }

    /// <summary>Plugin tick, every few seconds: the name and element of each rule's carried weapon
    /// are saved beside its id, once the list is up to date.</summary>
    internal void TickRuleWeaponNames()
    {
        if (_dashboard is not { ProfileLoaded: true } dash || _combatManager == null || RynthClock.Now < _weaponNamesNext) return;
        _weaponNamesNext = RynthClock.Now.AddSeconds(5);
        var rules = dash.Settings.MonsterRules;
        if (MonsterPicks.TakesPicks(rules) && _combatManager.FillRuleWeaponNames(rules)) dash.UseMonsterRules(rules);
    }

    private void MovePicksIntoRules(LegacyDashboardRenderer dash, MonsterDamageStore store)
    {
        if (_pickMoveFailedFor == dash.CharFolder) return;
        var picks = store.PickRecords();
        uint defaultWeapon = store.GetDefaultWeapon();
        bool any = picks.Count > 0 || defaultWeapon != 0;
        var copies = new List<string>(2);
        if (any)
        {
            store.SaveIfDirty();
            var files = new List<string>(2);
            if (store.HoldsPicks()) files.Add(store.FilePath);
            files.Add(dash.MonsterRulesFile);
            foreach (string file in files)
            {
                if (file.Length == 0 || !File.Exists(file)) continue;
                if (LegacyDashboardRenderer.BackUpFile(file) is not { } copy)
                {
                    _pickMoveFailedFor = dash.CharFolder;
                    Log($"[RynthAi] Monsters: no backup of {file} could be made, so the Damage tab's picks stay where they are.");
                    return;
                }
                copies.Add(copy);
            }
        }
        dash.UseMonsterRules(MonsterPicks.Move(dash.Settings.MonsterRules, picks, defaultWeapon, Log));
        store.MarkUnmovedPicks();
        store.SaveIfDirty();
        _mirrored = null;
        if (any)
            Log($"[RynthAi] Monsters: the Damage tab's picks are now set in the Monsters rules ({picks.Count} monster kinds{(defaultWeapon != 0 ? " and the default weapon" : "")})"
                + (copies.Count == 0 ? "." : "; the files before are " + string.Join(" and ", copies) + "."));
    }
}
