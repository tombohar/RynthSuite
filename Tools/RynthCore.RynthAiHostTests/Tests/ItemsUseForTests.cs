using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using RynthCore.Plugin.RynthAi;
using RynthCore.Plugin.RynthAi.LegacyUi;
using RynthCore.Loot;
using RynthCore.RynthAiTests.Harness;

namespace RynthCore.RynthAiHostTests.Tests;

// 2026-11-29: "Use for" on the Items window's caster rows (ItemRule.UseFor: Any, the default, Buffs or
// Debuffs; /ra itemuse). Buffing and spell heals take a Buffs caster out first, the debuff detour of "Swap
// to a wand for debuffs" a Debuffs one; Any casters are the fallback for both in the old order (with "Buff
// with the best melee-defense wand", by defense). A caster set for one use serves the other only when no
// caster for that use and no Any caster can come out. Attacks (use Any) never read it. Every row on Any:
// exactly the old choice.
internal static class ItemsUseForTests
{
    public static void Register(Runner r)
    {
        r.Add("use for: the role key (set for this use first, Any, the other use last) ahead of defense, rank and list order", RoleRanking);
        r.Add("use for: FindWand takes the caster for the use, falls back to Any, the other use only as a last resort", FindWandRoles);
        r.Add("use for: a caster in hand set for the other use is swapped only when one for this use or Any can come out", InHandOtherUse);
        r.Add("use for: every row on Any (or no field, or a value it doesn't know) answers as before, for every use", AllAnyIsToday);
        r.Add("use for: saved with the profile (Any as no field), an old profile reads Any, copied with the profile", SaveRoundTrip);
        r.Add("use for: the Items bridge sends it for caster rows only and applies the face's pick (absent = unchanged)", Bridge);
        r.Add("use for: /ra itemuse finds the row by id or name (whole, then a part; casters break a tie)", FindRow);
    }

    private static WorldObject Caster(int id, string name) => new(id, name, AcObjectClass.WandStaffOrb);

    private static ItemRule Row(int id, string name, string? useFor = null) => new() { Id = id, Name = name, Action = "Weapon", UseFor = useFor };

    // ── The role key ─────────────────────────────────────────────────────────

    private static void RoleRanking()
    {
        var any = Row(1, "a");
        var buffs = Row(2, "b", "Buffs");
        var debuffs = Row(3, "c", "Debuffs");
        Check.Eq(WandRanking.RolePreference(any, WandRanking.Use.Buff), 0, "Any for buffs: 0 (as every row was before)");
        Check.Eq(WandRanking.RolePreference(buffs, WandRanking.Use.Buff), -1, "Buffs for buffs: first");
        Check.Eq(WandRanking.RolePreference(debuffs, WandRanking.Use.Buff), 1, "Debuffs for buffs: last");
        Check.Eq(WandRanking.RolePreference(debuffs, WandRanking.Use.Debuff), -1, "Debuffs for debuffs: first");
        Check.Eq(WandRanking.RolePreference(buffs, WandRanking.Use.Debuff), 1, "Buffs for debuffs: last");
        Check.Eq(WandRanking.RolePreference(buffs, WandRanking.Use.Any) + WandRanking.RolePreference(debuffs, WandRanking.Use.Any), 0,
            "asked for no particular use (attacks): every row 0");
        Check.Eq(WandRanking.RolePreference(null, WandRanking.Use.Buff), 0, "an unlisted caster: Any");
        Check.True(WandRanking.IsOtherUse(debuffs, WandRanking.Use.Buff) && !WandRanking.IsOtherUse(any, WandRanking.Use.Buff)
                   && !WandRanking.IsOtherUse(debuffs, WandRanking.Use.Any), "IsOtherUse: only a row set for the other use");

        Check.Eq(WandRanking.ParseUse("BUFFS"), WandRanking.Use.Buff, "parse any case");
        Check.Eq(WandRanking.ParseUse("debuff"), WandRanking.Use.Debuff, "parse the singular");
        Check.Eq(WandRanking.ParseUse(null), WandRanking.Use.Any, "no value: Any");
        Check.Eq(WandRanking.ParseUse("heals"), (WandRanking.Use?)null, "a value it doesn't know: null");
        Check.Eq(WandRanking.UseOf(Row(4, "d", "heals")), WandRanking.Use.Any, "a row with a value it doesn't know reads as Any");
        Check.Null(WandRanking.SavedValue(WandRanking.Use.Any), "Any is saved as no field");
        Check.Eq(WandRanking.SavedValue(WandRanking.Use.Debuff), "Debuffs", "Debuffs is saved as Debuffs");

        // The key comes first: a Buffs caster with no defense and a requirement beats an Any one with +18%.
        var c = new List<WandRanking.Candidate>
        {
            WandRanking.Make(1, 0, rank: 0, weaponDefense: 1.18, rolePreference: 0),
            WandRanking.Make(2, 1, rank: 1, weaponDefense: 1.00, rolePreference: -1),
            WandRanking.Make(3, 2, rank: 0, weaponDefense: 1.25, rolePreference: 1),
        };
        Check.Eq(WandRanking.Best(c, preferDefense: true), 2, "the use's own caster first, whatever the defense");
        c[1] = WandRanking.Make(2, 1, rank: 1, weaponDefense: 1.00, rolePreference: 0);
        Check.Eq(WandRanking.Best(c, true), 1, "among Any rows, B's defense order (+18% over none), the other use's +25% last");
        Check.Eq(WandRanking.Best(c, false), 1, "setting off: rank, then list order, among Any rows");
        c.RemoveRange(0, 2);
        Check.Eq(WandRanking.Best(c, true), 3, "only the other use's caster: it is taken (the last resort)");
    }

    // ── FindWand ─────────────────────────────────────────────────────────────

    private static readonly WorldObject WAny = Caster(0x6101, "Wand"), WBuff = Caster(0x6102, "Silver Wand"),
        WDebuff = Caster(0x6103, "Ebony Staff"), WAny2 = Caster(0x6104, "Orb"), Sword = new(0x6110, "Sword", AcObjectClass.MeleeWeapon);

    private static void FindWandRoles()
    {
        var all = new List<WorldObject> { WAny, WBuff, WDebuff, WAny2, Sword };
        WorldObject? Look(int id) => all.FirstOrDefault(o => o.Id == id);
        var rules = new List<ItemRule>
        {
            Row(Sword.Id, "Sword"), Row(WAny.Id, "Wand"), Row(WDebuff.Id, "Ebony Staff", "Debuffs"), Row(WBuff.Id, "Silver Wand", "Buffs"), Row(WAny2.Id, "Orb"),
        };
        int F(WandRanking.Use use, List<WorldObject>? pack = null, Func<WorldObject, bool>? skip = null, Func<WorldObject, bool>? wielded = null,
            Func<WorldObject, double>? def = null, List<ItemRule>? list = null)
            => WeaponList.FindWand(list ?? rules, Look, wielded ?? (_ => false), pack ?? all, false, out _, skip, meleeDefense: def, use: use);

        Check.Eq(F(WandRanking.Use.Buff), WBuff.Id, "buffing: the Buffs caster, listed after an Any one");
        Check.Eq(F(WandRanking.Use.Debuff), WDebuff.Id, "the detour: the Debuffs caster");
        Check.Eq(F(WandRanking.Use.Any), WAny.Id, "use Any (attacks, recalls): the first listed caster, Use for ignored");

        var noBuffs = all.Where(o => o.Id != WBuff.Id).ToList();
        Check.Eq(F(WandRanking.Use.Buff, noBuffs), WAny.Id, "the Buffs caster not carried: the first Any one, never the Debuffs one");
        Check.Eq(F(WandRanking.Use.Buff, skip: o => o.Id == WBuff.Id), WAny.Id, "the Buffs caster can't be wielded: the first Any one");
        var onlyDebuff = new List<WorldObject> { WDebuff, Sword };
        Check.Eq(F(WandRanking.Use.Buff, onlyDebuff), WDebuff.Id, "no Buffs and no Any caster carried: the Debuffs one (better than none)");
        Check.Eq(F(WandRanking.Use.Buff, all, skip: o => o.Id != WDebuff.Id), WDebuff.Id,
            "the Buffs and Any casters carried but none wieldable: the Debuffs one");
        Check.Eq(F(WandRanking.Use.Debuff, new List<WorldObject> { WBuff, WAny2, Sword }), WAny2.Id, "the detour without its caster: the Any one before the Buffs one");
        Check.Eq(F(WandRanking.Use.Debuff, new List<WorldObject> { WBuff, Sword }), WBuff.Id, "the detour with only the Buffs caster: that one");

        // Two casters set for the same use: B's defense among them, then list order.
        var two = new List<ItemRule> { Row(WAny.Id, "Wand", "Buffs"), Row(WBuff.Id, "Silver Wand", "Buffs"), Row(WAny2.Id, "Orb") };
        double Def(WorldObject wo) => wo.Id == WBuff.Id ? 1.15 : wo.Id == WAny2.Id ? 1.30 : 1.0;
        Check.Eq(F(WandRanking.Use.Buff, list: two), WAny.Id, "two Buffs casters, setting off: list order");
        Check.Eq(F(WandRanking.Use.Buff, list: two, def: Def), WBuff.Id, "setting on: the better defense of the two; the +30% Any one doesn't jump ahead");

        // The unlisted fallback is unchanged: nothing listed carried, the pack's caster.
        int got = WeaponList.FindWand(new List<ItemRule> { Row(Sword.Id, "Sword") }, Look, _ => false, all, true, out bool unlisted, use: WandRanking.Use.Buff);
        Check.True(got == WAny.Id && unlisted, "no caster listed: the pack's first caster, as before");
    }

    private static void InHandOtherUse()
    {
        var all = new List<WorldObject> { WAny, WBuff, WDebuff, Sword };
        WorldObject? Look(int id) => all.FirstOrDefault(o => o.Id == id);
        var rules = new List<ItemRule> { Row(WAny.Id, "Wand"), Row(WBuff.Id, "Silver Wand", "Buffs"), Row(WDebuff.Id, "Ebony Staff", "Debuffs") };
        int F(WandRanking.Use use, int inHand, List<WorldObject>? pack = null, Func<WorldObject, bool>? skip = null)
            => WeaponList.FindWand(rules, Look, wo => wo.Id == inHand, pack ?? all, false, out _, skip, use: use);

        Check.Eq(F(WandRanking.Use.Buff, WAny.Id), WAny.Id, "an Any caster in hand: buffing uses it (no wand-for-wand swap)");
        Check.Eq(F(WandRanking.Use.Buff, WBuff.Id), WBuff.Id, "the Buffs caster in hand: used");
        Check.Eq(F(WandRanking.Use.Buff, WDebuff.Id), WBuff.Id, "the Debuffs caster in hand: buffing takes the Buffs one out");
        Check.Eq(F(WandRanking.Use.Buff, WDebuff.Id, new List<WorldObject> { WAny, WDebuff }), WAny.Id, "... or an Any one");
        Check.Eq(F(WandRanking.Use.Buff, WDebuff.Id, new List<WorldObject> { WDebuff, Sword }), WDebuff.Id, "nothing else carried: kept in hand");
        Check.Eq(F(WandRanking.Use.Buff, WDebuff.Id, skip: o => o.Id != WDebuff.Id), WDebuff.Id, "nothing else wieldable: kept in hand");
        Check.Eq(F(WandRanking.Use.Debuff, WBuff.Id), WDebuff.Id, "the Buffs caster in hand: the detour takes the Debuffs one");
        Check.Eq(F(WandRanking.Use.Any, WDebuff.Id), WDebuff.Id, "use Any: the caster in hand, whatever its Use for (the attack wand never changes)");

        // In hand but not in the pack list (the client files a wielded item outside the pack): the same.
        var pack = new List<WorldObject> { WAny, WBuff };
        Check.Eq(F(WandRanking.Use.Buff, WDebuff.Id, pack), WBuff.Id, "a listed Debuffs caster wielded outside the pack: the Buffs one comes out");
    }

    /// <summary>The FindWand order before Use for (WandRanking with every role key 0).</summary>
    private static int OldFindWand(List<ItemRule> rules, Func<int, WorldObject?> lookup, Func<WorldObject, bool> isWielded,
        List<WorldObject> pack, bool allowUnlisted, Func<WorldObject, bool>? skip, Func<WorldObject, int>? rank, Func<WorldObject, double>? def)
    {
        var carried = new HashSet<int>(pack.Select(p => p.Id));
        foreach (var wo in pack) if (WeaponList.IsWand(wo) && isWielded(wo)) return wo.Id;
        bool any = false;
        var cands = new List<WandRanking.Candidate>();
        int at = 0;
        foreach (var r in rules)
        {
            int i = at++;
            var wo = lookup(r.Id);
            if (wo == null || !WeaponList.IsWand(wo)) continue;
            if (isWielded(wo)) return r.Id;
            if (!carried.Contains(wo.Id)) continue;
            any = true;
            if (skip != null && skip(wo)) continue;
            cands.Add(WandRanking.Make(r.Id, i, rank?.Invoke(wo) ?? 0, def?.Invoke(wo) ?? 1.0, 0));
        }
        int best = WandRanking.Best(cands, def != null);
        if (best != 0 || any || !allowUnlisted) return best;
        cands.Clear();
        at = 0;
        foreach (var wo in pack)
        {
            int i = at++;
            if (wo.ObjectClass != AcObjectClass.WandStaffOrb || (skip != null && skip(wo))) continue;
            cands.Add(WandRanking.Make(wo.Id, i, rank?.Invoke(wo) ?? 0, def?.Invoke(wo) ?? 1.0, 0));
        }
        return WandRanking.Best(cands, def != null);
    }

    private static void AllAnyIsToday()
    {
        var casters = new List<WorldObject>();
        for (int i = 0; i < 6; i++) casters.Add(Caster(0x6200 + i, i % 2 == 0 ? "Wand" : "Staff"));
        var all = new List<WorldObject>(casters) { Sword, new(0x6211, "Bow", AcObjectClass.MissileWeapon) };
        WorldObject? Look(int id) => all.FirstOrDefault(o => o.Id == id);
        string?[] anyValues = { null, "Any", "any", "", "Heals" };   // all read as Any
        var uses = new[] { WandRanking.Use.Any, WandRanking.Use.Buff, WandRanking.Use.Debuff };
        var rng = new Random(11291);
        int same = 0, cases = 0;
        for (int n = 0; n < 600; n++)
        {
            var pack = all.Where(_ => rng.Next(4) != 0).ToList();
            var list = all.OrderBy(_ => rng.Next()).Where(_ => rng.Next(5) != 0)
                .Select(o => Row(o.Id, o.Name, anyValues[rng.Next(anyValues.Length)])).ToList();
            int handId = rng.Next(3) == 0 ? all[rng.Next(all.Count)].Id : 0;
            int skipId = rng.Next(3) == 0 ? all[rng.Next(all.Count)].Id : 0;
            bool unl = rng.Next(2) == 0;
            Func<WorldObject, bool>? skip = skipId == 0 ? null : wo => wo.Id == skipId;
            Func<WorldObject, int>? rank = rng.Next(2) == 0 ? wo => wo.Id % 3 == 0 ? 1 : 0 : null;
            Func<WorldObject, double>? def = rng.Next(2) == 0 ? wo => 1.0 + (wo.Id % 5) * 0.05 : null;
            int old = OldFindWand(list, Look, wo => wo.Id == handId, pack, unl, skip, rank, def);
            foreach (var use in uses)
            {
                int now = WeaponList.FindWand(list, Look, wo => wo.Id == handId, pack, unl, out _, skip, rank, def, use);
                cases++;
                if (now == old) same++;
            }
        }
        Check.Eq(same, cases, $"every row Any: {same}/{cases} random cases (buffing, the detour, attacks) answer as before");
        Check.False(WandRanking.AnyRoles(new List<ItemRule> { Row(1, "a"), Row(2, "b", "Any"), Row(3, "c", "x") }), "AnyRoles: none set");
        Check.True(WandRanking.AnyRoles(new List<ItemRule> { Row(1, "a"), Row(2, "b", "Debuffs") }), "AnyRoles: one set");
    }

    // ── Saving ───────────────────────────────────────────────────────────────

    private static void SaveRoundTrip()
    {
        var oldFile = JsonSerializer.Deserialize("{\"ItemRules\":[{\"Id\":101,\"Name\":\"Wand\",\"Action\":\"Weapon\",\"Element\":\"Fire\",\"KeepBuffed\":true}]}",
            RynthAiJsonContext.Default.LegacyUiSettings)!;
        Check.Null(oldFile.ItemRules[0].UseFor, "a profile from before Use for: no value");
        Check.Eq(WandRanking.UseOf(oldFile.ItemRules[0]), WandRanking.Use.Any, "... which reads as Any");

        var s = new LegacyUiSettings();
        s.ItemRules.Add(Row(101, "Wand"));
        s.ItemRules.Add(Row(102, "Silver Wand", WandRanking.SavedValue(WandRanking.Use.Buff)));
        s.ItemRules.Add(Row(103, "Ebony Staff", WandRanking.SavedValue(WandRanking.Use.Debuff)));
        string json = JsonSerializer.Serialize(s, RynthAiJsonContext.Default.LegacyUiSettings);
        Check.Eq(System.Text.RegularExpressions.Regex.Matches(json, "\"UseFor\"").Count, 2, "only the two rows set to a use write the field (Any writes none)");
        var back = JsonSerializer.Deserialize(json, RynthAiJsonContext.Default.LegacyUiSettings)!;
        Check.True(WandRanking.UseOf(back.ItemRules[0]) == WandRanking.Use.Any && WandRanking.UseOf(back.ItemRules[1]) == WandRanking.Use.Buff
                   && WandRanking.UseOf(back.ItemRules[2]) == WandRanking.Use.Debuff, "loaded back: Any, Buffs, Debuffs");

        // An older build: its ItemRule has no UseFor. The reader skips unknown fields (no strict member
        // handling), shown here with a field this build doesn't know either.
        var future = JsonSerializer.Deserialize("{\"ItemRules\":[{\"Id\":7,\"Name\":\"Wand\",\"UseFor\":\"Buffs\",\"SomeLaterField\":3}]}",
            RynthAiJsonContext.Default.LegacyUiSettings);
        Check.True(future != null && future.ItemRules.Count == 1 && future.ItemRules[0].UseFor == "Buffs",
            "an unknown field on a row is skipped, the rest loads (how an older build reads a profile with Use for)");

        var copy = typeof(LegacyDashboardRenderer).GetMethod("CopySettings", BindingFlags.NonPublic | BindingFlags.Static)!;
        var dst = new LegacyUiSettings();
        copy.Invoke(null, new object[] { back, dst });
        Check.True(dst.ItemRules.Count == 3 && dst.ItemRules[1].UseFor == "Buffs" && dst.ItemRules[2].UseFor == "Debuffs" && dst.ItemRules[0].UseFor == null,
            "copied with the profile");
    }

    // ── The Items bridge ─────────────────────────────────────────────────────

    private static void Bridge()
    {
        var saved = new List<ItemRule>
        {
            Row(201, "Sword"), Row(202, "Wand"), Row(203, "Staff", "Debuffs"), Row(204, "Lost Orb", "Buffs"),
            new() { Id = 205, Name = "Kite Shield", Action = "Shield" },
        };
        string Kind(ItemRule r) => r.Id switch { 201 => "Melee", 202 => "War Magic", 203 => "Void Magic", 205 => "Shield", _ => "" };   // 204 isn't carried
        var shown = WeaponList.ForDisplay(saved, r => r.Name, Kind);
        Check.Null(shown[0].UseFor, "a melee row: no Use for (no picker)");
        Check.Eq(shown[1].UseFor, "Any", "a caster on Any: sent as Any (the picker shows)");
        Check.Eq(shown[2].UseFor, "Debuffs", "a caster set to Debuffs: sent");
        Check.Eq(shown[3].UseFor, "Buffs", "a row set to Buffs whose item isn't known now: still sent (it can be put back)");
        Check.Null(shown[4].UseFor, "a shield: none");

        string wire = JsonSerializer.Serialize(new ItemsBridgePayload { Weapons = shown }, RynthAiJsonContext.Default.ItemsBridgePayload);
        Check.Eq(System.Text.RegularExpressions.Regex.Matches(wire, "\"UseFor\"").Count, 3, "on the wire for the three only");

        // The engine writes camelCase ids and useFor (ItemsPanel.WeaponEntry): Wand -> Buffs, Staff -> Any, the rest as shown.
        const string fromFace = "{\"weapons\":[" +
            "{\"id\":201,\"name\":\"Sword\",\"element\":\"Slash\",\"action\":\"Weapon\",\"kind\":\"Melee\",\"noBuff\":false}," +
            "{\"id\":202,\"name\":\"Wand\",\"element\":\"Fire\",\"action\":\"Weapon\",\"kind\":\"War Magic\",\"noBuff\":false,\"useFor\":\"Buffs\"}," +
            "{\"id\":203,\"name\":\"Staff\",\"element\":\"Nether\",\"action\":\"Weapon\",\"kind\":\"Void Magic\",\"noBuff\":false,\"useFor\":\"Any\"}," +
            "{\"id\":204,\"name\":\"Lost Orb\",\"element\":\"Unknown\",\"action\":\"Weapon\",\"kind\":\"\",\"noBuff\":false,\"useFor\":\"Buffs\"}," +
            "{\"id\":205,\"name\":\"Kite Shield\",\"element\":\"Shield\",\"action\":\"Shield\",\"kind\":\"Shield\",\"noBuff\":false}]}";
        var p = JsonSerializer.Deserialize(fromFace, RynthAiJsonContext.Default.ItemsBridgePayload)!;
        var merged = WeaponList.MergeEdited(saved, p.Weapons);
        Check.Eq(merged[1].UseFor, "Buffs", "the face's pick is saved (Wand -> Buffs)");
        Check.Null(merged[2].UseFor, "Any is saved as no field (Staff -> Any)");
        Check.Eq(merged[3].UseFor, "Buffs", "an untouched row keeps its value");
        Check.Null(merged[0].UseFor, "a melee row stays Any");

        // An engine from before the picker sends no useFor: every saved value stays.
        const string oldFace = "{\"weapons\":[{\"id\":203,\"name\":\"Staff\",\"element\":\"Nether\",\"action\":\"Weapon\"},{\"id\":204,\"name\":\"Lost Orb\",\"element\":\"Unknown\",\"action\":\"Weapon\"}]}";
        var po = JsonSerializer.Deserialize(oldFace, RynthAiJsonContext.Default.ItemsBridgePayload)!;
        var mergedOld = WeaponList.MergeEdited(saved, po.Weapons);
        Check.True(mergedOld[0].UseFor == "Debuffs" && mergedOld[1].UseFor == "Buffs", "an older engine's save leaves Use for as saved");

        // A value this build doesn't know (a later engine): the saved one stays.
        var pf = JsonSerializer.Deserialize("{\"weapons\":[{\"id\":203,\"name\":\"Staff\",\"element\":\"Nether\",\"action\":\"Weapon\",\"useFor\":\"Heals\"}]}",
            RynthAiJsonContext.Default.ItemsBridgePayload)!;
        Check.Eq(WeaponList.MergeEdited(saved, pf.Weapons)[0].UseFor, "Debuffs", "an unknown value keeps the saved one");
    }

    // ── /ra itemuse's lookup ─────────────────────────────────────────────────

    private static void FindRow()
    {
        var rules = new List<ItemRule>
        {
            Row(unchecked((int)0x8000EF07), "Wand"), Row(unchecked((int)0x8000EF08), "Staff"),
            Row(unchecked((int)0x8000EF09), "Wand Polish"), Row(unchecked((int)0x8000EF0A), "Wand"),
        };
        string Full(ItemRule r) => r.Id == unchecked((int)0x8000EF07) ? "Silver Wand" : r.Id == unchecked((int)0x8000EF0A) ? "Ebony Wand" : r.Name;
        bool IsCaster(ItemRule r) => r.Name != "Wand Polish";
        ItemRule? F(string q, out string? problem) => WandRanking.FindRow(rules, q, Full, IsCaster, out problem);

        Check.Eq(F("0x8000EF08", out _)?.Name, "Staff", "by hex id");
        Check.Eq(F("8000ef08", out _)?.Name, "Staff", "by 8 hex digits");
        Check.Eq(F(unchecked((uint)0x8000EF08).ToString(), out _)?.Name, "Staff", "by decimal id");
        Check.Null(F("0x8000AAAA", out string? p1), "an id not listed: none");
        Check.True(p1 != null && p1.Contains("0x8000AAAA"), "... and it says so");
        Check.Eq(F("silver wand", out _)?.Id, unchecked((int)0x8000EF07), "by the full name, any case");
        Check.Eq(F("Ebony", out _)?.Id, unchecked((int)0x8000EF0A), "by a part of the full name");
        Check.Null(F("Wand", out string? p2), "two casters saved as 'Wand': none");
        Check.True(p2 != null && p2.Contains("give its id") && p2.Contains("0x8000EF07") && p2.Contains("0x8000EF0A"), "... and it lists them by id");
        Check.Eq(F("Pol", out _)?.Name, "Wand Polish", "a single part match, caster or not (the command then says it isn't one)");
        Check.Null(F("Bow", out string? p3), "no such row");
        Check.True(p3 != null && p3.Contains("Bow"), "... and it says so");
        Check.Null(F("  ", out _), "nothing named");
    }
}
