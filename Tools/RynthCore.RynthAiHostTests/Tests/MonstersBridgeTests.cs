using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using RynthCore.Plugin.RynthAi;
using RynthCore.Plugin.RynthAi.LegacyUi;
using RynthCore.RynthAiTests.Harness;

namespace RynthCore.RynthAiHostTests.Tests;

// The Monsters panel's rules, out (BuildMonstersJson) and back (ApplyMonstersJson), for a rule's
// preferred ammo: sent as "PreferredAmmoItemId", taken when the panel sends the key, and kept
// when the panel (an engine without the field) doesn't.
internal static class MonstersBridgeTests
{
    public static void Register(Runner r)
    {
        r.Add("monsters bridge: a rule's preferred ammo is sent, and taken back from a panel that has the field", AmmoRoundTrip);
        r.Add("monsters bridge: a panel without the preferred ammo field can't drop it", AmmoKeptWithoutField);
    }

    private static LegacyDashboardRenderer Dash(LegacyUiSettings s)
    {
        var dash = (LegacyDashboardRenderer)RuntimeHelpers.GetUninitializedObject(typeof(LegacyDashboardRenderer));
        void Set(string field, object value) =>
            typeof(LegacyDashboardRenderer).GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(dash, value);
        Set("_profileLoaded", true);   // a stand-in with its profile in memory, and no file to save to
        Set("_settings", s);
        return dash;
    }

    private static LegacyUiSettings Rules() => new()
    {
        MonsterRules = new List<MonsterRule>
        {
            new() { Name = "Default" },
            new() { Name = "Drudge", PreferredAmmoItemId = 1234 },
            new() { Name = "Drudge", MatchExpression = "x", PreferredAmmoItemId = 5678 },
        },
    };

    private static void AmmoRoundTrip()
    {
        var s = Rules();
        var dash = Dash(s);
        string sent = dash.BuildMonstersJson();
        using (var doc = JsonDocument.Parse(sent))
        {
            var rules = doc.RootElement.GetProperty("Rules");
            Check.Eq(rules.GetArrayLength(), 3, "the three rules are sent");
            Check.Eq(rules[0].GetProperty("PreferredAmmoItemId").GetInt32(), 0, "the key is sent when there is no ammo too");
            Check.Eq(rules[1].GetProperty("PreferredAmmoItemId").GetInt32(), 1234, "the name rule's ammo");
            Check.Eq(rules[2].GetProperty("PreferredAmmoItemId").GetInt32(), 5678, "the expression rule's ammo");
        }

        s.MonsterRules = new List<MonsterRule> { new() { Name = "Default" } };
        dash.ApplyMonstersJson(sent);
        Check.Eq(s.MonsterRules.Count, 3, "the rules came back");
        Check.Eq(s.MonsterRules[1].PreferredAmmoItemId, 1234, "with the ammo");
        Check.Eq(s.MonsterRules[2].PreferredAmmoItemId, 5678, "each rule its own");

        // A panel that sends the key is believed, a 0 included.
        dash.ApplyMonstersJson("{\"rules\":[{\"Name\":\"Default\",\"PreferredAmmoItemId\":0},{\"Name\":\"Drudge\",\"PreferredAmmoItemId\":0},"
                               + "{\"Name\":\"Drudge\",\"MatchExpression\":\"x\",\"PreferredAmmoItemId\":42}]}");
        Check.Eq(s.MonsterRules[1].PreferredAmmoItemId, 0, "cleared by a panel that has the field");
        Check.Eq(s.MonsterRules[2].PreferredAmmoItemId, 42, "changed by it");
    }

    private static void AmmoKeptWithoutField()
    {
        var s = Rules();
        var dash = Dash(s);
        dash.ApplyMonstersJson("{\"rules\":[{\"Name\":\"Default\"},{\"Name\":\"drudge\",\"Priority\":4},"
                               + "{\"Name\":\"Drudge\",\"MatchExpression\":\"x\",\"Priority\":5},{\"Name\":\"Mosswart\"}]}");
        Check.Eq(s.MonsterRules.Count, 4, "the rules were taken");
        Check.Eq(s.MonsterRules[1].Priority, 4, "with the panel's own edit");
        Check.Eq(s.MonsterRules[1].PreferredAmmoItemId, 1234, "the name rule keeps its ammo (name matched whatever the case)");
        Check.Eq(s.MonsterRules[2].PreferredAmmoItemId, 5678, "the expression rule of that name keeps its own");
        Check.Eq(s.MonsterRules[3].PreferredAmmoItemId, 0, "a new rule has none");
    }
}
