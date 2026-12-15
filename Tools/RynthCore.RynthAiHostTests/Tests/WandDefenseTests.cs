using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using RynthCore.Plugin.RynthAi;
using RynthCore.Plugin.RynthAi.LegacyUi;
using RynthCore.Loot;
using RynthCore.RynthAiHostTests.Fakes;
using RynthCore.RynthAiTests.Harness;

namespace RynthCore.RynthAiHostTests.Tests;

// PC build, 2026-11-30: the port of the public "Buff with the best melee-defense wand" (BuffWandPrefersDefense,
// off by default; WandRanking orders the casters, melee defense first with the setting). The public build's
// "Swap to a wand for debuffs" detour (DebuffWandTests there) isn't on the PC: its own debuff wand swap
// (DebuffSwapTests) takes its wand from CombatManager.FindDebuffWand. Items "Use for" is ItemsUseForTests.
internal static class WandDefenseTests
{
    public static void Register(Runner r)
    {
        r.Add("wand ranking: melee defense first with the setting, then the rank, then list order; off = the old order", Ranking);
        r.Add("wand ranking: FindWand keeps the caster in hand, skips what can't be wielded, ranks the pack fallback too", FindWandByDefense);
        r.Add("buff wand defense: off by default, saved, copied, sent and set like the others (the detour's settings absent)", Settings);
    }
    // ── WandRanking / FindWand ────────────────────────────────────────────────

    private static void Ranking()
    {
        Check.True(WandRanking.DefenseBonus(1.15) == 0.15, "1.15 is +15%");
        Check.Eq(WandRanking.DefenseBonus(1.0), 0.0, "1.0 is none");
        Check.Eq(WandRanking.DefenseBonus(0.9), 0.0, "under 1 (or unknown) counts as none");
        Check.Eq(WandRanking.DefenseBonus(double.NaN), 0.0, "NaN counts as none");

        var c = new List<WandRanking.Candidate>
        {
            WandRanking.Make(1, 0, rank: 1, weaponDefense: 1.10, rolePreference: 0),
            WandRanking.Make(2, 1, rank: 0, weaponDefense: 1.05, rolePreference: 0),
            WandRanking.Make(3, 2, rank: 0, weaponDefense: 1.18, rolePreference: 0),
            WandRanking.Make(4, 3, rank: 0, weaponDefense: 1.18, rolePreference: 0),
        };
        Check.Eq(WandRanking.Best(c, preferDefense: true), 3, "best defense first; a tie goes to the earlier one");
        Check.Eq(WandRanking.Best(c, preferDefense: false), 2, "off: the old order (lowest rank, then list order)");
        c[3] = WandRanking.Make(4, 3, rank: 0, weaponDefense: 1.18, rolePreference: -1);
        Check.Eq(WandRanking.Best(c, true), 4, "a role preference (Use for) ranks ahead of defense");
        c[3] = WandRanking.Make(4, 3, rank: 1, weaponDefense: 1.18, rolePreference: 0);
        c[2] = WandRanking.Make(3, 2, rank: 1, weaponDefense: 1.18, rolePreference: 0);
        c.Add(WandRanking.Make(5, 4, rank: 0, weaponDefense: 1.1801, rolePreference: 0));
        Check.Eq(WandRanking.Best(c, true), 5, "1.1801 rounds to the same +18%: equal defense, then the rank (no requirement first)");
        Check.Eq(WandRanking.Best(new List<WandRanking.Candidate>(), true), 0, "no candidates: 0");
        Check.Eq(WandRanking.RolePreference(new ItemRule { Id = 1 }, WandRanking.Use.Buff), 0, "a row on Any (no Use for) is 0 for buffing, as every row was before");
    }

    private static WorldObject Caster(int id, string name) => new(id, name, AcObjectClass.WandStaffOrb);

    /// <summary>The old FindWand order (before WandRanking), for the "nothing changes" check.</summary>
    private static int OldFindWand(List<ItemRule> rules, Func<int, WorldObject?> lookup, Func<WorldObject, bool> isWielded,
        List<WorldObject> pack, bool allowUnlisted, Func<WorldObject, bool>? skip, Func<WorldObject, int>? rank)
    {
        var carried = new HashSet<int>(pack.Select(p => p.Id));
        foreach (var wo in pack) if (WeaponList.IsWand(wo) && isWielded(wo)) return wo.Id;
        bool any = false; int best = 0, bestRank = int.MaxValue;
        foreach (var r in rules)
        {
            var wo = lookup(r.Id);
            if (wo == null || !WeaponList.IsWand(wo)) continue;
            if (isWielded(wo)) return r.Id;
            if (!carried.Contains(wo.Id)) continue;
            any = true;
            if (skip != null && skip(wo)) continue;
            int k = rank?.Invoke(wo) ?? 0;
            if (k < bestRank) { best = r.Id; bestRank = k; }
        }
        if (best != 0 || any || !allowUnlisted) return best;
        foreach (var wo in pack)
        {
            if (wo.ObjectClass != AcObjectClass.WandStaffOrb || (skip != null && skip(wo))) continue;
            int k = rank?.Invoke(wo) ?? 0;
            if (k < bestRank) { best = wo.Id; bestRank = k; }
        }
        return best;
    }

    private static void FindWandByDefense()
    {
        var war = Caster(0x6001, "Fire Wand");        // +5%
        var voidC = Caster(0x6002, "Nether Staff");   // +18%
        var plain = Caster(0x6003, "Wand");            // none known
        var req = Caster(0x6004, "Ruby Sceptre");      // +18%, a wield requirement (rank 1)
        var sword = new WorldObject(0x6010, "Sword", AcObjectClass.MeleeWeapon);
        var all = new List<WorldObject> { war, voidC, plain, req, sword };
        var def = new Dictionary<int, double> { [war.Id] = 1.05, [voidC.Id] = 1.18, [plain.Id] = 1.0, [req.Id] = 1.18 };
        WorldObject? Look(int id) => all.FirstOrDefault(o => o.Id == id);
        double Def(WorldObject wo) => def.TryGetValue(wo.Id, out double v) ? v : 1.0;
        int Rank(WorldObject wo) => wo.Id == req.Id ? 1 : 0;
        var rules = new List<ItemRule>
        {
            new() { Id = sword.Id, Name = "Sword" }, new() { Id = war.Id, Name = "Fire Wand" }, new() { Id = req.Id, Name = "Ruby Sceptre" },
            new() { Id = plain.Id, Name = "Wand" }, new() { Id = voidC.Id, Name = "Nether Staff" },
        };

        int got = WeaponList.FindWand(rules, Look, _ => false, all, false, out _, rank: Rank, meleeDefense: Def);
        Check.Eq(got, voidC.Id, "the setting on: +18% without a requirement beats +18% with one and the +5% listed first");
        got = WeaponList.FindWand(rules, Look, _ => false, all, false, out _, rank: Rank);
        Check.Eq(got, war.Id, "off: the first listed caster without a requirement, as before");
        got = WeaponList.FindWand(rules, Look, wo => wo.Id == plain.Id, all, false, out _, rank: Rank, meleeDefense: Def);
        Check.Eq(got, plain.Id, "a caster in hand is used as it is (no wand-for-wand swap), the setting on or off");
        got = WeaponList.FindWand(rules, Look, _ => false, all, false, out _, skip: wo => wo.Id == voidC.Id, rank: Rank, meleeDefense: Def);
        Check.Eq(got, req.Id, "the best can't be wielded: the next best defense");
        got = WeaponList.FindWand(rules, Look, _ => false, new List<WorldObject> { war, plain, sword }, false, out _, rank: Rank, meleeDefense: Def);
        Check.Eq(got, war.Id, "only carried casters count: +5% over none");

        // Nothing listed is carried, the unlisted fallback on: the pack's casters by defense too.
        var noCasters = new List<ItemRule> { new() { Id = sword.Id, Name = "Sword" } };
        got = WeaponList.FindWand(noCasters, Look, _ => false, all, true, out bool unlisted, rank: Rank, meleeDefense: Def);
        Check.True(got == voidC.Id && unlisted, "from the pack: the best defense");
        got = WeaponList.FindWand(noCasters, Look, _ => false, all, true, out unlisted, rank: Rank);
        Check.True(got == war.Id && unlisted, "off: the first in the pack, as before");

        // Off: the same answers as the old code on a spread of lists, hands and skips.
        var rng = new Random(1129);
        int same = 0, cases = 0;
        for (int i = 0; i < 300; i++)
        {
            var pack = all.Where(_ => rng.Next(4) != 0).ToList();
            var list = rules.OrderBy(_ => rng.Next()).Where(_ => rng.Next(5) != 0).ToList();
            int handId = rng.Next(3) == 0 ? all[rng.Next(all.Count)].Id : 0;
            int skipId = rng.Next(3) == 0 ? all[rng.Next(all.Count)].Id : 0;
            bool unl = rng.Next(2) == 0;
            Func<WorldObject, bool>? skip = skipId == 0 ? null : wo => wo.Id == skipId;
            Func<WorldObject, int>? rank = rng.Next(2) == 0 ? Rank : null;
            int now = WeaponList.FindWand(list, Look, wo => wo.Id == handId, pack, unl, out _, skip, rank);
            int old = OldFindWand(list, Look, wo => wo.Id == handId, pack, unl, skip, rank);
            cases++;
            if (now == old) same++;
        }
        Check.Eq(same, cases, $"setting off: {same}/{cases} random cases answer as the old FindWand did");
    }

    private static void Settings()
    {
        var fresh = new LegacyUiSettings();
        Check.False(fresh.BuffWandPrefersDefense, "Buff with the best melee-defense wand: off by default");
        var old = System.Text.Json.JsonSerializer.Deserialize("{\"MonsterRange\":7}", RynthAiJsonContext.Default.LegacyUiSettings);
        Check.True(old != null && !old.BuffWandPrefersDefense, "a profile saved before it loads it as off");
        var saved = System.Text.Json.JsonSerializer.Serialize(new LegacyUiSettings { BuffWandPrefersDefense = true }, RynthAiJsonContext.Default.LegacyUiSettings);
        var back = System.Text.Json.JsonSerializer.Deserialize(saved, RynthAiJsonContext.Default.LegacyUiSettings);
        Check.True(back != null && back.BuffWandPrefersDefense, "saved and loaded with the profile");
        Check.False(saved.Contains("DebuffWithWandInMelee"), "PC build: the public detour's setting isn't here (this PC has its own debuff wand swap)");

        var copy = typeof(LegacyDashboardRenderer).GetMethod("CopySettings", BindingFlags.NonPublic | BindingFlags.Static)!;
        var dst = new LegacyUiSettings();
        copy.Invoke(null, new object[] { new LegacyUiSettings { BuffWandPrefersDefense = true }, dst });
        Check.True(dst.BuffWandPrefersDefense, "a profile's value is copied");

        var s = new LegacyUiSettings { BuffWandPrefersDefense = true };
        var dash = (LegacyDashboardRenderer)RuntimeHelpers.GetUninitializedObject(typeof(LegacyDashboardRenderer));
        typeof(LegacyDashboardRenderer).GetField("_profileLoaded", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(dash, true);
        typeof(LegacyDashboardRenderer).GetField("_settings", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(dash, s);
        typeof(LegacyDashboardRenderer).GetField("_advancedSettingsUi", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(dash, new LegacyAdvancedSettingsUi(s));
        string json = dash.BuildSettingsJson();
        var sent = System.Text.Json.JsonSerializer.Deserialize(json, RynthAiJsonContext.Default.SettingsBridgePayload);
        Check.True(sent != null && sent.BuffWandPrefersDefense == true, "sent to the engine's Settings window");
        Check.False(json.Contains("DebuffWithWandInMelee"), "the detour's rows get no value, so the engine keeps them hidden");
        dash.ApplySettingsJson("{\"PatrolOnLogin\":false}");
        Check.True(s.BuffWandPrefersDefense, "an engine without the row leaves it alone");
        dash.ApplySettingsJson("{\"BuffWandPrefersDefense\":false}");
        Check.False(s.BuffWandPrefersDefense, "the row's tick sets it");
    }
}
