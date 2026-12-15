using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using RynthCore.Loot;
using RynthCore.Loot.VTank;
using RynthCore.Plugin.RynthAi;
using RynthCore.Plugin.RynthAi.LegacyUi;
using RynthCore.Plugin.RynthAi.Loot;
using RynthCore.Plugin.Shared;
using RynthCore.PluginCore;
using RynthCore.PluginSdk;
using RynthCore.RynthAiHostTests.Fakes;
using RynthCore.RynthAiTests.Harness;

namespace RynthCore.RynthAiHostTests.Tests;

// A quest run's RynthAi half (RynthAiPlugin.QuestRun.cs and its parts; from Silentkelpie's backlog, rynth/RynthSuite
// PR #12). The runner (another plugin) sends the "questloot" broker action with the verbs below and reads two chat
// lines back: "[RynthAi] Quest: got <item>." (also "... (already in your pack).") and
// "[RynthAi] Quest: no portal right here.". Each verb is checked through ApplyRemoteCommand, the way the broker
// delivers it:
//   add/remove/clear/on/off/list     the quest loot list (corpses and the ground take its items by name)
//   have / talk / handin             the step's items and people
//   profile / build                  the quest's loot profile from base-quest-dynamic.utl
//   dungeon enter|to|goto|patrol|stop the portal in, and the walk inside (on DunRouteTests' hand-built dungeon)
// and an empty list with no verb sent changes nothing about looting. The quest clock (QuestClock) and the loot clock
// (CorpseClock) are moved by hand.
internal static class QuestRunTests
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    private const uint Player = 0x50000F01;
    private const uint Crier = 0x80000F02, Guard = 0x80000F03, Sage = 0x80000F04, Keeper = 0x80000F05, NamedPortal = 0x80000F06;
    private const uint Collar = 0x80000F11, Collar2 = 0x80000F12, WornCollar = 0x80000F13, Stone = 0x80000F14, Dagger = 0x80000F15;
    private const uint KeepPortal = 0x80000F21, TownPortal = 0x80000F22;
    private const uint Corpse = 0x80000F31;
    private const uint TypeMelee = 0x1, TypeCreature = 0x10, TypeMisc = 0x80, TypeContainer = 0x200, TypePortal = 0x10000;
    private const string Me = "Quester";
    private static (uint Cell, float X, float Y, float Z) Me0 => (0x1048002Au, 100f, 100f, 0f);

    public static void Register(Runner r)
    {
        r.Add("quest run: the list: any case, a bracket note optional on either side; off pauses it, clear empties it, 64 at most", ListRules);
        r.Add("quest run: broker add/remove/clear are logged only (the old 'questloot add X' value too); a failure is said in chat", BrokerList);
        r.Add("quest run: /ra questloot by hand answers in chat, the list when no verb; an unknown verb gets the usage", TypedByHand);
        r.Add("quest run: a quest item on a corpse is kept by name with no loot rule, then 'Quest: got <name>.'; an empty list leaves it", CorpseQuestItem);
        r.Add("quest run: a quest item on the ground 30 m off is picked up with Ground Loot off, nothing else is; an empty or paused list: nothing", GroundQuestItem);
        r.Add("quest run: have: each carried item says 'got <item> (already in your pack).', the rest are named", Have);
        r.Add("quest run: talk: the NPC that answers best in range (not a portal of the name); not in sight: looked for quietly, then found or given up once", Talk);
        r.Add("quest run: handin: the carried quest items go to the NPC by the give queue (bracket note optional, worn ones kept); none carried: a talk", HandIn);
        r.Add("quest run: profile/build: Quests\\<quest>.utl from base-quest-dynamic, switched to and back at 'profile off'; no template: the profile stays", Profiles);
        r.Add("quest run: a quest profile's rules: a Keep per item in front, the exact name with the bracket note optional, old quest rules dropped", ProfileRules);
        r.Add("quest run: dungeon enter: the hinted portal, used again while still here (4 at most); 'near' with none says 'no portal right here.'; a scan gives up once", DungeonEnter);
        r.Add("quest run: dungeon to/patrol: the map's walk, the macro and Open Doors on; a person met stops it; stop puts them back; refusals leave nothing on", DungeonWalk);
        r.Add("quest run: the run's dungeon walk wins over RynthNav's hand-off (dunnav-to walkonly), whichever comes first", WalkHandoffYields);
        r.Add("quest run: logout: Open Doors and the loot profile back before the save; the list and the run's state emptied", LogoutPutsBack);
    }

    // ── Rigs ────────────────────────────────────────────────────────────────

    private static void With(Action body)
    {
        var corpseClock = RynthAiPlugin.CorpseClock;
        var questClock = RynthAiPlugin.QuestClock;
        string folder = RynthAiPlugin.QuestLootFolder;
        QuestLootList.Clear();
        QuestLootList.Enabled = true;
        try { body(); }
        finally
        {
            QuestLootList.Clear();
            QuestLootList.Enabled = true;
            RynthAiPlugin.CorpseClock = corpseClock;
            RynthAiPlugin.QuestClock = questClock;
            RynthAiPlugin.QuestLootFolder = folder;
        }
    }

    private static string Show(IEnumerable<string> lines) => lines.Any() ? string.Join(" | ", lines) : "(nothing)";
    private static int Uses(uint id) => FakeHost.Uses.Count(u => u == id);

    /// <summary>A town: the player, the people, carried items and portals set up before the host is made.</summary>
    private sealed class World
    {
        public readonly RynthAiPlugin P = new();
        public readonly LegacyUiSettings S = new() { GiveQueueIntervalMs = 0 };
        /// <summary>The quest clock and the give queue's.</summary>
        public long Now = 10_000_000;
        public readonly WorldObjectCache Cache;

        public World(Action? setup = null)
        {
            FakeHost.Reset();
            FakeHost.SalvageCalls = true;   // UseObject, MoveItemExternal, GetObjectWielderInfo
            FakeHost.GiveCalls = true;      // AC's give
            FakeHost.Names[Player] = Me;
            FakeHost.Positions[Player] = Me0;
            FakeHost.PlayerPose = Me0;
            setup?.Invoke();
            var host = FakeHost.Create(Player);
            typeof(RynthPluginBase).GetMethod("Attach", Any)!.Invoke(P, new object[] { FakeHost.LastApi });
            var dash = (LegacyDashboardRenderer)RuntimeHelpers.GetUninitializedObject(typeof(LegacyDashboardRenderer));
            typeof(LegacyDashboardRenderer).GetField("_profileLoaded", Any)!.SetValue(dash, true);   // a stand-in with its profile in memory
            typeof(LegacyDashboardRenderer).GetField("_settings", Any)!.SetValue(dash, S);
            Set("_dashboard", dash);
            Cache = new WorldObjectCache(host);
            Cache.SetPlayerId(Player);
            Set("_objectCache", Cache);
            Set("_playerId", Player);
            Set("_initialized", true);
            Set("_loginComplete", true);
            Set("_giveClock", (Func<long>)(() => Now));
            RynthAiPlugin.QuestClock = () => Now;
            foreach (uint id in FakeHost.Names.Keys.ToList())
                if (id != Player) Cache.OnCreateObject(id);
            Cache.Tick();
        }

        public void Set(string f, object? v) => typeof(RynthAiPlugin).GetField(f, Any)!.SetValue(P, v);
        public T Get<T>(string f) => (T)typeof(RynthAiPlugin).GetField(f, Any)!.GetValue(P)!;
        public object? Call(string m, params object?[] a) => typeof(RynthAiPlugin).GetMethod(m, Any)!.Invoke(P, a);

        /// <summary>The broker's "questloot" action with <paramref name="value"/> (then the give queue drained): the chat lines.</summary>
        public List<string> Broker(string value)
        {
            int before = FakeHost.Chat.Count;
            Call("ApplyRemoteCommand", "questloot", value);
            for (int i = 0; i < 20; i++) Call("DrainGiveQueue");
            return FakeHost.Chat.Skip(before).ToList();
        }

        /// <summary>A line typed in the chat bar: the chat lines it wrote.</summary>
        public List<string> Typed(string line)
        {
            int before = FakeHost.Chat.Count;
            int eat = 0;
            P.OnChatBarEnter(line, ref eat);
            Check.Eq(eat, 1, $"'{line}' is RynthAi's");
            return FakeHost.Chat.Skip(before).ToList();
        }

        /// <summary>The clock on by <paramref name="ms"/>, then the quest run's tick: the chat lines.</summary>
        public List<string> Tick(long ms)
        {
            int before = FakeHost.Chat.Count;
            Now += ms;
            Call("TickQuestRun");
            return FakeHost.Chat.Skip(before).ToList();
        }

        public void Appear(uint id)
        {
            Cache.OnCreateObject(id);
            Cache.Tick();
        }
    }

    private static void Person(uint id, string name, float east)
    {
        FakeHost.Names[id] = name;
        FakeHost.Positions[id] = (Me0.Cell, Me0.X + east, Me0.Y, Me0.Z);
        FakeHost.ItemTypes[id] = TypeCreature;
        FakeHost.NotAttackable.Add(id);
    }

    private static void Carried(uint id, string name)
    {
        FakeHost.Names[id] = name;
        FakeHost.Containers[id] = Player;
        FakeHost.ItemTypes[id] = TypeMisc;
    }

    private static void PortalAt(uint id, string name, float east)
    {
        FakeHost.Names[id] = name;
        FakeHost.ItemTypes[id] = TypePortal;
        FakeHost.Positions[id] = (Me0.Cell, Me0.X + east, Me0.Y, Me0.Z);
    }

    /// <summary>The looter: macro and Looting on, Ground Loot off, a loot profile that keeps bows only.</summary>
    private sealed class Looter
    {
        public readonly RynthAiPlugin P = new();
        public readonly LegacyUiSettings S = new()
        {
            IsMacroRunning = true, EnableLooting = true, EnableCombat = false, EnableGroundLoot = false, LootOwnership = 0,
            LootContentSettleMs = 0, LootEmptyCorpseMs = 0, StopLootingWhenPackFull = false,
            LootAssessWindowMs = 200, LootCorpseTimeoutMs = 12_000,
        };
        public readonly WorldObjectCache Cache;

        public Looter(string profileFile)
        {
            var host = FakeHost.Create(Player);
            typeof(RynthPluginBase).GetMethod("Attach", Any)!.Invoke(P, new object[] { FakeHost.LastApi });
            var dash = (LegacyDashboardRenderer)RuntimeHelpers.GetUninitializedObject(typeof(LegacyDashboardRenderer));
            typeof(LegacyDashboardRenderer).GetField("_profileLoaded", Any)!.SetValue(dash, true);
            typeof(LegacyDashboardRenderer).GetField("_settings", Any)!.SetValue(dash, S);
            Set("_dashboard", dash);
            Cache = new WorldObjectCache(host);
            Cache.SetPlayerId(Player);
            Set("_objectCache", Cache);
            Set("_playerId", Player);
            Set("_vitals", new PlayerVitalsCache { MaxHealth = 100, CurrentHealth = 100, MaxStamina = 100, CurrentStamina = 100, MaxMana = 100, CurrentMana = 100 });
            var p = new VTankLootProfile();
            p.Rules.Add(Rule("Keep bows", AcObjectClass.MissileWeapon));
            string path = Path.Combine(Program.TempRoot, profileFile);
            File.WriteAllText(path, VTankLootWriter.Serialize(p));
            S.CurrentLootPath = path;
            foreach (uint id in FakeHost.Names.Keys.ToList())
                if (id != Player) Cache.OnCreateObject(id);
            Cache.Tick();
        }

        public void Set(string f, object? v) => typeof(RynthAiPlugin).GetField(f, Any)!.SetValue(P, v);
        public T Get<T>(string f) => (T)typeof(RynthAiPlugin).GetField(f, Any)!.GetValue(P)!;
        public object? Call(string m, params object?[] a) => typeof(RynthAiPlugin).GetMethod(m, Any)!.Invoke(P, a);
        public bool GroundWork => (bool)Call("HasGroundLootWork", S)!;

        /// <summary>One loot tick with the arbiter's Looting turn.</summary>
        public void Tick()
        {
            Set("_activity", BotActivity.Looting);
            Call("TickCorpseOpening");
        }

        public void Run(long ms)
        {
            for (long t = 0; t < ms; t += 20) { _now += 20; Tick(); }
        }

        public bool Completed(uint corpse) => Get<Dictionary<int, long>>("_completedCorpses").ContainsKey(unchecked((int)corpse));
    }

    private static VTankLootRule Rule(string name, AcObjectClass cls)
    {
        var rule = new VTankLootRule { Name = name, Action = VTankLootAction.Keep };
        rule.Conditions.Add(new VTankLootCondition(VTankNodeTypes.ObjectClass, "0", new[] { ((int)cls).ToString() }));
        return rule;
    }

    private static long _now;

    private static void LootClock()
    {
        _now = 70_000_000;
        RynthAiPlugin.CorpseClock = () => _now;
    }

    private static void LootItem(uint id, string name, uint itemType)
    {
        FakeHost.Names[id] = name;
        FakeHost.ItemTypes[id] = itemType;
        FakeHost.Ints[(id, 1)] = unchecked((int)itemType);
        FakeHost.Ints[(id, 19)] = 100;   // value
        FakeHost.Ints[(id, 5)] = 10;     // burden
        FakeHost.Appraised.Add(id);
    }

    private static void LootWorld()
    {
        FakeHost.Reset();
        FakeHost.SalvageCalls = true;   // UseObject + MoveItemExternal
        FakeHost.WeaponCalls = true;    // RequestId, HasAppraisalData
        FakeHost.Names[Player] = Me;
        FakeHost.Positions[Player] = Me0;
        FakeHost.PlayerPose = Me0;
    }

    /// <summary>A corpse of our kill a metre off holding a red stone (misc) and a dagger, both identified.</summary>
    private static void CorpseWorld()
    {
        LootWorld();
        FakeHost.Names[Corpse] = "Corpse of Drudge Skulker";
        FakeHost.ItemTypes[Corpse] = TypeContainer;
        FakeHost.Strings[(Corpse, 16)] = $"Killed by {Me}.";
        FakeHost.NotAttackable.Add(Corpse);
        FakeHost.Positions[Corpse] = (Me0.Cell, Me0.X + 1f, Me0.Y, Me0.Z);
        LootItem(Stone, "Shiny Red Stone", TypeMisc);
        LootItem(Dagger, "Rusty Dagger", TypeMelee);
        FakeHost.Containers[Stone] = Corpse;
        FakeHost.Containers[Dagger] = Corpse;
    }

    /// <summary>Opens the corpse and loots it to the end, each item landing as soon as its move goes out.</summary>
    private static Looter LootCorpse(string profileFile, int expectMoves)
    {
        CorpseWorld();
        var bot = new Looter(profileFile);
        bot.Tick();
        Check.True(FakeHost.Uses.Contains(Corpse), "the corpse is opened");
        FakeHost.UseDone(0);
        bot.P.OnViewObjectContents(Corpse);
        var landed = new HashSet<uint>();
        for (int i = 0; i < 3000 && !(bot.Completed(Corpse) && landed.Count == expectMoves); i++)
        {
            foreach (var m in FakeHost.ExternalMoves)
                if (landed.Add(m.Id)) FakeHost.Containers[m.Id] = Player;
            _now += 20;
            bot.Tick();
        }
        Check.True(bot.Completed(Corpse), "the corpse is done");
        return bot;
    }

    /// <summary>A red stone on the ground 30 m off (three times the corpse range) and a dagger at 3 m; no corpse.</summary>
    private static Looter GroundLooter()
    {
        LootWorld();
        LootItem(Stone, "Shiny Red Stone", TypeMisc);
        LootItem(Dagger, "Rusty Dagger", TypeMelee);
        FakeHost.Containers[Stone] = 0;    // on the ground
        FakeHost.Containers[Dagger] = 0;
        FakeHost.Positions[Stone] = (Me0.Cell, Me0.X + 30f, Me0.Y, Me0.Z);
        FakeHost.Positions[Dagger] = (Me0.Cell, Me0.X + 3f, Me0.Y, Me0.Z);
        return new Looter("quest-ground.utl");
    }

    // ── The list ────────────────────────────────────────────────────────────

    private static void ListRules() => With(() =>
    {
        Check.False(QuestLootList.Active || QuestLootList.Wants("Shiny Red Stone"), "empty: wants nothing");
        var (ok, text) = QuestLootList.Apply("add Darling's Collar (Quest Item)");
        Check.True(ok && text == "[RynthAi] Quest loot: picking up 'Darling's Collar (Quest Item)' (1 on the list).", "add: " + text);
        Check.True(QuestLootList.Wants("darling's collar"), "the game's name without the note, any case");
        Check.True(QuestLootList.Wants("Darling's Collar (Quest Item)"), "the name as listed");
        Check.False(QuestLootList.Wants("Darling's Collar Two"), "not a longer name");
        QuestLootList.Apply("add Shiny Red Stone");
        Check.True(QuestLootList.Wants("Shiny Red Stone (Quest Item)"), "a note on the game's side is optional too");
        (ok, text) = QuestLootList.Apply("add shiny red stone");
        Check.True(ok && text.Contains("is on the list already"), "again in another case: on it already: " + text);
        Check.Eq(QuestLootList.Count, 2, "two on the list");

        (ok, _) = QuestLootList.Apply("off");
        Check.True(ok && !QuestLootList.Active && !QuestLootList.Wants("Shiny Red Stone"), "off: paused");
        QuestLootList.Apply("on");
        Check.True(QuestLootList.Wants("Shiny Red Stone"), "on again: kept");

        (ok, text) = QuestLootList.Apply("remove SHINY RED STONE");
        Check.True(ok && text == "[RynthAi] Quest loot: 'SHINY RED STONE' off the list (1 left).", "remove in any case: " + text);
        Check.False(QuestLootList.Wants("Shiny Red Stone"), "gone");
        (ok, text) = QuestLootList.Apply("remove Shiny Red Stone");
        Check.True(!ok && text == "[RynthAi] Quest loot: 'Shiny Red Stone' isn't on the list.", "not on it: a failure: " + text);

        // Two spellings of one item: removing one keeps the other's bare name.
        QuestLootList.Apply("add Darling's Collar");
        QuestLootList.Apply("remove Darling's Collar");
        Check.True(QuestLootList.Wants("Darling's Collar"), "the noted spelling still takes the bare name");

        (ok, text) = QuestLootList.Apply("list");
        Check.True(ok && text == "[RynthAi] Quest loot (on): Darling's Collar (Quest Item)", "list: " + text);
        (ok, text) = QuestLootList.Apply("clear");
        Check.True(ok && text == "[RynthAi] Quest loot list cleared (1 items).", "clear: " + text);
        Check.False(QuestLootList.Wants("Darling's Collar"), "cleared: nothing, the bare names too");

        for (int i = 0; i < QuestLootList.MaxItems; i++) QuestLootList.Apply($"add Item {i}");
        (ok, text) = QuestLootList.Apply("add One Too Many");
        Check.True(!ok && text.Contains("is full (64 items)"), "64 at most: " + text);
        (ok, text) = QuestLootList.Apply("fly");
        Check.True(!ok && text == QuestLootList.Usage, "an unknown verb: the usage");
    });

    private static void BrokerList() => With(() =>
    {
        var w = new World();
        var said = w.Broker("add Shiny Red Stone");
        Check.Eq(said.Count, 0, "add: nothing in chat: " + Show(said));
        Check.True(FakeHost.Logs.Any(l => l.Contains("[RynthAi] Quest loot: picking up 'Shiny Red Stone' (1 on the list).")), "it is logged");
        Check.True(QuestLootList.Wants("Shiny Red Stone"), "on the list");
        said = w.Broker("questloot add Darling's Collar");
        Check.True(said.Count == 0 && QuestLootList.Wants("Darling's Collar"), "the action's name again in the value: understood: " + Show(said));
        said = w.Broker("remove Shiny Red Stone");
        Check.True(said.Count == 0 && !QuestLootList.Wants("Shiny Red Stone"), "remove: logged only: " + Show(said));
        said = w.Broker("remove Shiny Red Stone");
        Check.True(said.Count == 1 && said[0] == "[RynthAi] Quest loot: 'Shiny Red Stone' isn't on the list.", "a failure is said: " + Show(said));
        said = w.Broker("clear");
        Check.True(said.Count == 0 && QuestLootList.Count == 0, "clear: logged only: " + Show(said));
    });

    private static void TypedByHand() => With(() =>
    {
        var w = new World();
        var said = w.Typed("/ra questloot");
        Check.True(said.Count == 1 && said[0].StartsWith("[RynthAi] The quest loot list is empty."), "no verb: the list: " + Show(said));
        said = w.Typed("/ra questloot add Shiny Red Stone");
        Check.True(said.Count == 1 && said[0] == "[RynthAi] Quest loot: picking up 'Shiny Red Stone' (1 on the list).", "add answers: " + Show(said));
        said = w.Typed("/ra questloot list");
        Check.True(said.Count == 1 && said[0] == "[RynthAi] Quest loot (on): Shiny Red Stone", "list: " + Show(said));
        said = w.Typed("/ra questloot fly");
        Check.True(said.Count == 1 && said[0] == QuestLootList.Usage, "the usage: " + Show(said));
    });

    // ── Pickups ─────────────────────────────────────────────────────────────

    private static void CorpseQuestItem() => With(() =>
    {
        LootClock();
        // The list empty: the stone matches no loot rule and is left, as before.
        LootCorpse("quest-corpse.utl", expectMoves: 0);
        Check.Eq(FakeHost.ExternalMoves.Count, 0, "empty list: nothing taken");
        Check.False(FakeHost.Chat.Any(c => c.StartsWith(RynthAiPlugin.QuestGotPrefix, StringComparison.Ordinal)), "and no 'got' line");

        // On the list (the wiki's spelling, with its note): kept by name; the dagger still goes by the profile (left).
        QuestLootList.Apply("add Shiny Red Stone (Quest Item)");
        LootCorpse("quest-corpse.utl", expectMoves: 1);
        Check.True(FakeHost.ExternalMoves.Count == 1 && FakeHost.ExternalMoves[0].Id == Stone, "the stone only: " + string.Join(", ", FakeHost.ExternalMoves.Select(m => $"{m.Id:X8}")));
        int looted = FakeHost.Chat.FindIndex(c => c.StartsWith("[RynthAi] Looted [Keep] Shiny Red Stone", StringComparison.Ordinal));
        int got = FakeHost.Chat.IndexOf("[RynthAi] Quest: got Shiny Red Stone.");
        Check.True(looted >= 0, "the Looted line: " + Show(FakeHost.Chat));
        Check.True(got > looted, "then the line the run reads: " + Show(FakeHost.Chat));
        Check.Eq(FakeHost.Chat.Count(c => c.StartsWith(RynthAiPlugin.QuestGotPrefix, StringComparison.Ordinal)), 1, "said once");
    });

    private static void GroundQuestItem() => With(() =>
    {
        LootClock();
        // Empty list, Ground Loot off: nothing, and no loot work for the arbiter.
        var bot = GroundLooter();
        bot.Run(2000);
        Check.Eq(FakeHost.ExternalMoves.Count, 0, "empty list: nothing picked up");
        Check.False(bot.GroundWork, "no loot work");

        // The stone listed but the list off: nothing either.
        QuestLootList.Apply("add Shiny Red Stone");
        QuestLootList.Apply("off");
        bot = GroundLooter();
        bot.Run(2000);
        Check.Eq(FakeHost.ExternalMoves.Count, 0, "the list off: nothing");
        Check.False(bot.GroundWork, "and no loot work");

        // On: the stone 30 m off goes into the main pack; the dagger at 3 m isn't the quest's and stays.
        QuestLootList.Apply("on");
        bot = GroundLooter();
        bot.Tick();
        Check.True(bot.GroundWork, "loot work for the arbiter");
        Check.True(FakeHost.ExternalMoves.Count == 1 && FakeHost.ExternalMoves[0].Id == Stone && FakeHost.ExternalMoves[0].Target == Player,
                   "the stone, into the pack: " + string.Join(", ", FakeHost.ExternalMoves.Select(m => $"{m.Id:X8}>{m.Target:X8}")));
        FakeHost.Containers[Stone] = Player;   // it lands
        bot.Run(1000);
        int looted = FakeHost.Chat.FindIndex(c => c.StartsWith("[RynthAi] Looted [Keep] Shiny Red Stone", StringComparison.Ordinal));
        int got = FakeHost.Chat.IndexOf("[RynthAi] Quest: got Shiny Red Stone.");
        Check.True(looted >= 0 && got > looted, "Looted, then 'got': " + Show(FakeHost.Chat));
        Check.Eq(FakeHost.ExternalMoves.Count, 1, "nothing else picked up (the dagger, Ground Loot off)");
        Check.False(bot.GroundWork, "no more loot work");
    });

    // ── People ──────────────────────────────────────────────────────────────

    private static void Have() => With(() =>
    {
        var w = new World(() =>
        {
            Carried(Stone, "Shiny Red Stone");
            Carried(Collar, "Darling's Collar");
        });
        var said = w.Broker("have Shiny Red Stone | Darling's Collar (Quest Item) | Lost Ring");
        Check.Eq(said.Count, 3, "a line per carried item and the answer: " + Show(said));
        if (said.Count == 3)
        {
            Check.Eq(said[0], "[RynthAi] Quest: got Shiny Red Stone (already in your pack).", "the stone");
            Check.Eq(said[1], "[RynthAi] Quest: got Darling's Collar (Quest Item) (already in your pack).", "the collar, as the step names it");
            Check.Eq(said[2], "[RynthAi] Quest: Lost Ring not in your pack yet: picking it up off corpses and the ground near you (within 40 m).", "the rest named");
        }
        said = w.Broker("have Shiny Red Stone");
        Check.True(said.Count == 2 && said[1] == "[RynthAi] Quest: the step's items are all in your pack.", "all carried: " + Show(said));
        said = w.Broker("have");
        Check.True(said.Count == 1 && said[0] == "[RynthAi] questloot have <item> | <item> (a quest run sends this)", "no item: the usage: " + Show(said));
    });

    private static void Talk() => With(() =>
    {
        var w = new World(() =>
        {
            Person(Guard, "Lann Guard", 3f);
            Person(Crier, "Xsao Lann", 5f);
            PortalAt(NamedPortal, "Xsao Lann", 2f);   // a portal of the name: never talked to
            Person(Sage, "Far Sage", 70f);            // past QuestNpcRange
        });
        var said = w.Broker("talk Lann || Xsao Lann");
        Check.True(said.Count == 1 && said[0] == "[RynthAi] Quest: talking to Xsao Lann.", "the whole name before a guard named after it: " + Show(said));
        Check.Eq(Uses(Crier), 1, "Xsao Lann is used");
        Check.Eq(Uses(Guard) + Uses(NamedPortal), 0, "not the guard, nor the portal");
        said = w.Broker("talk Lann");
        Check.True(said.Count == 1 && said[0] == "[RynthAi] Quest: talking to Lann Guard.", "a name that starts it: " + Show(said));

        // Not in sight (one too far, one not drawn yet): looked for, quietly, until the person is there.
        said = w.Broker("talk Far Sage || Hall Keeper");
        Check.True(said.Count == 1 && said[0] == "[RynthAi] Quest: looking for Far Sage or Hall Keeper (trying for 20 s).", "looking: " + Show(said));
        Check.Eq(w.Tick(2000).Count + w.Tick(2000).Count, 0, "still looking: quiet");
        Check.Eq(Uses(Sage), 0, "the sage 70 m off isn't used");
        Person(Keeper, "Hall Keeper", 4f);
        w.Appear(Keeper);
        said = w.Tick(2000);
        Check.True(said.Count == 1 && said[0] == "[RynthAi] Quest: talking to Hall Keeper.", "found: " + Show(said));
        Check.Eq(Uses(Keeper), 1, "and used");
        Check.Eq(w.Tick(2000).Count, 0, "the look is over");

        // Nobody: given up once, when the 20 s are out.
        w.Broker("talk Nobody Here");
        var lines = new List<string>();
        for (int i = 0; i < 15; i++) lines.AddRange(w.Tick(2000));
        Check.True(lines.Count == 1 && lines[0] == "[RynthAi] Quest: no Nobody Here near you to talk to.", "given up once: " + Show(lines));
        said = w.Broker("talk");
        Check.True(said.Count == 1 && said[0].StartsWith("[RynthAi] questloot talk <name> || <name>"), "no name: the usage: " + Show(said));
    });

    private static void HandIn() => With(() =>
    {
        var w = new World(() =>
        {
            Person(Crier, "Xsao Lann", 5f);
            Carried(Collar, "Darling's Collar");
            Carried(Collar2, "Darling's Collar");
            Carried(WornCollar, "Darling's Collar");
            FakeHost.Wielded[WornCollar] = 0x8000;   // worn: never handed over
            Carried(Stone, "Shiny Red Stone");
        });
        var said = w.Broker("handin Xsao || Xsao Lann | Darling's Collar (Quest Item)");
        Check.True(said.Count == 2 && said[0] == "[RynthAi] Quest: handing Darling's Collar, Darling's Collar to Xsao Lann."
                   && said[1].StartsWith("[RynthAi] Give queue complete: 2 item(s) given"), "it says so, then the give queue's own line: " + Show(said));
        var given = FakeHost.Gives.Where(g => g.Target == Crier).Select(g => g.Item).OrderBy(i => i).ToList();
        Check.True(given.SequenceEqual(new[] { Collar, Collar2 }), "both carried collars given: " + string.Join(", ", FakeHost.Gives.Select(g => $"{g.Item:X8}>{g.Target:X8}")));
        Check.False(FakeHost.Gives.Any(g => g.Item == WornCollar || g.Item == Stone), "not the worn one, nor the stone");
        Check.Eq(Uses(Crier), 0, "no talk over the give");

        said = w.Broker("handin Xsao Lann | Lost Ring");
        Check.True(said.Count == 1 && said[0] == "[RynthAi] Quest: none of Lost Ring is in your pack; talking to Xsao Lann.", "none carried: " + Show(said));
        Check.Eq(Uses(Crier), 1, "a talk instead");
    });

    // ── Loot profiles ───────────────────────────────────────────────────────

    private static string QuestFolder(string name)
    {
        string folder = Path.Combine(Program.TempRoot, name);
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        Directory.CreateDirectory(folder);
        RynthAiPlugin.QuestLootFolder = folder;
        return folder;
    }

    private static string ProfileFile(string folder, string file, params VTankLootRule[] rules)
    {
        var p = new VTankLootProfile();
        p.Rules.AddRange(rules);
        string path = Path.Combine(folder, file);
        File.WriteAllText(path, VTankLootWriter.Serialize(p));
        return path;
    }

    private static void Profiles() => With(() =>
    {
        string folder = QuestFolder("QuestLoot-profiles");
        string mine = ProfileFile(folder, "My Hunting.utl", Rule("Keep bows", AcObjectClass.MissileWeapon));
        var w = new World();
        w.S.CurrentLootPath = mine;
        string hk = Path.Combine(folder, "Quests", "Hidden Keep.utl");

        // No template: the loot profile in use stays (the quest loot list takes the quest's items).
        var said = w.Broker("profile Hidden Keep|Shiny Red Stone");
        Check.True(said.Count == 1 && said[0] == "[RynthAi] Loot profile for Hidden Keep: no base-quest-dynamic in the loot profile folder, so the loot profile in use stays (My Hunting.utl); the quest loot list picks up the quest's items.",
                   "no template: " + Show(said));
        Check.Eq(w.S.CurrentLootPath, mine, "the profile stays");
        Check.False(File.Exists(hk), "nothing written");
        said = w.Broker("build Hidden Keep|Shiny Red Stone");
        Check.Eq(said.Count, 0, "build: logged only: " + Show(said));
        Check.True(FakeHost.Logs.Any(l => l.Contains("[RynthAi] Quest loot profile written: Quests\\Hidden Keep.utl, 1 quest item(s) (no base-quest-dynamic.utl in the loot profile folder: the quest's items only).")),
                   "build without the template: the quest's items only");
        Check.True(File.Exists(hk) && w.S.CurrentLootPath == mine, "written, and not switched to");

        // The template: the quest's profile is written and switched to; off goes back.
        ProfileFile(folder, QuestLootProfiles.TemplateFileName, Rule("Keep bows", AcObjectClass.MissileWeapon), Rule("Quest: Old Item", AcObjectClass.Misc));
        said = w.Broker("profile Hidden Keep|Shiny Red Stone|Darling's Collar (Quest Item)");
        Check.True(said.Count == 1 && said[0] == "[RynthAi] Loot profile for Hidden Keep: Quests\\Hidden Keep.utl (2 quest item(s) and base-quest-dynamic). Back to My Hunting.utl when the run ends, or /ra questloot profile off.",
                   "switched: " + Show(said));
        Check.Eq(w.S.CurrentLootPath, hk, "the quest's profile in use");
        var names = VTankLootParser.Load(hk).Rules.Select(r => r.Name).ToList();
        Check.True(names.SequenceEqual(new[] { "Quest: Shiny Red Stone", "Quest: Darling's Collar (Quest Item)", "Keep bows" }), "its rules: " + string.Join(", ", names));

        // Another quest: "off" still goes back to the player's own.
        w.Broker("profile Second Quest|Bone");
        Check.Eq(w.S.CurrentLootPath, Path.Combine(folder, "Quests", "Second Quest.utl"), "the second quest's");
        said = w.Typed("/ra questloot profile");
        Check.True(said.Count == 1 && said[0] == "[RynthAi] Quest loot profile in use: Second Quest.utl (Second Quest); /ra questloot profile off goes back.", "status: " + Show(said));
        said = w.Broker("profile off");
        Check.True(said.Count == 1 && said[0] == "[RynthAi] Quest loot profile for Second Quest ended: back to My Hunting.utl.", "off: " + Show(said));
        Check.Eq(w.S.CurrentLootPath, mine, "the player's own again");
        said = w.Broker("profile off");
        Check.True(said.Count == 1 && said[0] == "[RynthAi] No quest loot profile is in use.", "off again: " + Show(said));

        // The player picks another profile mid-run: it stays at "off".
        w.Broker("profile Hidden Keep|Shiny Red Stone");
        string other = ProfileFile(folder, "Other.utl");
        w.S.CurrentLootPath = other;
        said = w.Broker("profile off");
        Check.True(said.Count == 1 && said[0].Contains("(Other.utl) was picked since, so it stays"), "picked since: kept: " + Show(said));
        Check.Eq(w.S.CurrentLootPath, other, "kept");

        said = w.Broker("profile |Shiny Red Stone");
        Check.True(said.Count == 1 && said[0] == "[RynthAi] questloot profile <quest>|<item>|<item>... (a quest run sends these)", "no quest: the usage: " + Show(said));
    });

    private static void ProfileRules()
    {
        static bool M(string pattern, string name) => Regex.IsMatch(name, pattern);
        string noted = QuestLootProfiles.PatternFor("Darling's Collar (Quest Item)");
        Check.True(M(noted, "Darling's Collar"), "without the note: " + noted);
        Check.True(M(noted, "Darling's Collar (Quest Item)"), "with it");
        Check.False(M(noted, "Darling's Collar Two") || M(noted, "Old Darling's Collar"), "the whole name only");
        string plain = QuestLootProfiles.PatternFor("Shiny Red Stone");
        Check.True(M(plain, "Shiny Red Stone") && !M(plain, "Shiny Red Stones"), "a plain name: exact: " + plain);

        var template = new VTankLootProfile();
        template.Rules.Add(Rule("Keep bows", AcObjectClass.MissileWeapon));
        template.Rules.Add(Rule("Quest: Old Item", AcObjectClass.Misc));   // saved from a quest profile
        var p = QuestLootProfiles.Build(template, new[] { "Shiny Red Stone", "shiny red stone", " ", "Bone" });
        var names = p.Rules.Select(r => r.Name).ToList();
        Check.True(names.SequenceEqual(new[] { "Quest: Shiny Red Stone", "Quest: Bone", "Keep bows" }), "a Keep per item in front, no duplicates or blanks, old quest rules dropped: " + string.Join(", ", names));
        Check.True(p.Rules[0].Action == VTankLootAction.Keep && p.Rules[1].Action == VTankLootAction.Keep, "Keep rules");
        Check.Eq(template.Rules.Count, 2, "the template is not changed");
        Check.Eq(QuestLootProfiles.Build(null, Enumerable.Range(0, 70).Select(i => $"Item {i}")).Rules.Count, QuestLootProfiles.MaxItems, "64 items at most");
        Check.Eq(QuestLootProfiles.FileNameFor("A: B/C?"), "A_ B_C_.utl", "a title made safe for a file");
        Check.Eq(QuestLootProfiles.FileNameFor("  "), "quest.utl", "no title");
    }

    // ── Dungeons ────────────────────────────────────────────────────────────

    private static void DungeonEnter() => With(() =>
    {
        var w = new World(() =>
        {
            PortalAt(TownPortal, "Portal to Town", 10f);
            PortalAt(KeepPortal, "Portal to the Hidden Keep", 30f);
        });
        var said = w.Broker("dungeon enter Hidden || Keep");
        Check.True(said.Count == 1 && said[0] == "[RynthAi] Quest: going in by Portal to the Hidden Keep (30 m).", "the hinted portal before a nearer one: " + Show(said));
        Check.True(Uses(KeepPortal) == 1 && Uses(TownPortal) == 0, "used");
        w.Tick(5000);
        Check.Eq(Uses(KeepPortal), 1, "not again within 7 s");
        w.Tick(2000);
        Check.Eq(Uses(KeepPortal), 2, "used again: still here 7 s on");
        FakeHost.PlayerPose = (0x01D90105u, 10f, 10f, 0f);   // through it
        w.Tick(7000);
        Check.Eq(Uses(KeepPortal), 2, "gone through: not used again");

        // Still here after the uses: said once.
        FakeHost.PlayerPose = Me0;
        w.Broker("dungeon enter Hidden || Keep");
        var lines = new List<string>();
        for (int i = 0; i < 5; i++) lines.AddRange(w.Tick(7000));
        Check.Eq(Uses(KeepPortal), 2 + 4, "4 uses in all");
        Check.True(lines.Count == 1 && lines[0] == "[RynthAi] Quest: the portal wasn't taken after 4 tries; walk into it, or Next.", "then said once: " + Show(lines));

        // No hint: the nearest; "dungeon stop" ends the uses too.
        said = w.Broker("dungeon enter");
        Check.True(said.Count == 1 && said[0] == "[RynthAi] Quest: going in by Portal to Town (10 m).", "the nearest: " + Show(said));
        said = w.Broker("dungeon stop");
        Check.True(said.Count == 1 && said[0] == "[RynthAi] Quest: no dungeon walk to stop.", "stop: " + Show(said));
        w.Tick(7000);
        Check.Eq(Uses(TownPortal), 1, "not used again after stop");

        // "near": only one right here; none within 15 m is the line the run reads, with no scan.
        FakeHost.Positions[Player] = (Me0.Cell, Me0.X - 10f, Me0.Y, Me0.Z);   // the town portal 20 m off now
        said = w.Broker("dungeon enter near Town");
        Check.True(said.Count == 1 && said[0] == RynthAiPlugin.QuestNoPortalHereLine && said[0] == "[RynthAi] Quest: no portal right here.", "none right here: " + Show(said));
        Check.True(w.Tick(1500).Count == 0 && Uses(TownPortal) == 1, "no scan, no use");
        FakeHost.Positions[Player] = Me0;
        said = w.Broker("dungeon enter near");
        Check.True(said.Count == 1 && said[0] == "[RynthAi] Quest: going in by Portal to Town (10 m).", "one right here: used: " + Show(said));
        w.Broker("dungeon stop");

        // Nothing in sight: scanned quietly; a portal drawn later is used.
        w.Cache.OnDeleteObject(TownPortal);
        w.Cache.OnDeleteObject(KeepPortal);
        w.Cache.Tick();
        said = w.Broker("dungeon enter Hidden");
        Check.True(said.Count == 1 && said[0] == "[RynthAi] Quest: looking for the portal here (scanning for 20 s).", "scanning: " + Show(said));
        Check.Eq(w.Tick(1500).Count, 0, "quiet while scanning");
        w.Appear(KeepPortal);
        said = w.Tick(1500);
        Check.True(said.Count == 1 && said[0] == "[RynthAi] Quest: going in by Portal to the Hidden Keep (30 m).", "drawn: used: " + Show(said));
        w.Broker("dungeon stop");
        w.Cache.OnDeleteObject(KeepPortal);
        w.Cache.Tick();

        // None at all: given up once when the 20 s are out.
        w.Broker("dungeon enter");
        lines.Clear();
        for (int i = 0; i < 20; i++) lines.AddRange(w.Tick(1500));
        Check.True(lines.Count == 1 && lines[0] == "[RynthAi] Quest: no portal within 60 m here to go in by.", "given up once: " + Show(lines));
    });

    // RynthNav's go to someone inside a dungeon hands "/ra dunnav-to cell <cell> walkonly <name>" over about
    // 2.5 s after arriving, while the run sends its own "questloot dungeon to" on the arrival line. The run's
    // walk (fighting, the quest's keys) must win either way.
    private static void WalkHandoffYields() => With(() =>
    {
        var rig = new DunRouteTests.Rig("NavProfiles-questrun-handoff", beforeCreate: () => FakeHost.WeaponCalls = true);
        List<string> Broker(string v)
        {
            int before = FakeHost.Chat.Count;
            rig.Call("ApplyRemoteCommand", "questloot", v);
            return FakeHost.Chat.Skip(before).ToList();
        }
        long now = 5_000_000;
        RynthAiPlugin.QuestClock = () => now;
        string cell = rig.D.West.ToString("X8");
        rig.S.IsMacroRunning = false;
        rig.S.EnableCombat = true; rig.S.EnableLooting = true;

        // 1. The run first: RynthNav's hand-off afterwards is left alone.
        Broker($"dungeon to {cell} | Gate Gem");
        NavRouteParser ours = rig.S.CurrentRoute;
        var said = rig.Typed($"/ra dunnav-to cell {cell} walkonly Hall Keeper");
        Check.True(said.Count == 1 && said[0] == "[RynthAi] A quest run is walking this dungeon; /rq stop to take over.", "hand-off answered: " + Show(said));
        Check.True(ReferenceEquals(rig.S.CurrentRoute, ours) && rig.Get("_walkTrip") == null, "the run's walk stays; no walk-only trip");
        Check.True(rig.S.EnableCombat && rig.S.EnableLooting, "fighting and looting stay on");
        Broker("dungeon stop");
        Check.False(rig.S.IsMacroRunning, "stop: the macro off again (it was off)");

        // 2. RynthNav first: the run's walk ends the walk-only trip (switches back) and takes over.
        said = rig.Typed($"/ra dunnav-to cell {cell} walkonly Hall Keeper");
        Check.True(rig.Get("_walkTrip") != null && !rig.S.EnableCombat, "a walk-only trip under way: " + Show(said));
        said = Broker($"dungeon to {cell} | Gate Gem");
        Check.True(rig.Get("_walkTrip") == null, "the walk-only trip ended");
        Check.True(rig.S.EnableCombat && rig.S.EnableLooting && rig.S.IsMacroRunning && rig.S.EnableNavigation, "the run's walk: fighting and looting back on, walking");
        Check.True((bool)rig.Get("_questDungeonActive")!, "the walk is the run's");
        Broker("dungeon stop");
        Check.False(rig.S.IsMacroRunning, "stop: the macro off again, as before the walk-only trip");
    });

    private static void DungeonWalk() => With(() =>
    {
        var rig = new DunRouteTests.Rig("NavProfiles-questrun", beforeCreate: () => FakeHost.WeaponCalls = true);
        List<string> Broker(string v)
        {
            int before = FakeHost.Chat.Count;
            rig.Call("ApplyRemoteCommand", "questloot", v);
            return FakeHost.Chat.Skip(before).ToList();
        }
        bool Active() => (bool)rig.Get("_questDungeonActive")!;
        long now = 5_000_000;
        RynthAiPlugin.QuestClock = () => now;
        string cell = rig.D.West.ToString("X8");

        // "to": the map's walk to the cell, the macro and Open Doors on for it, the keys kept.
        rig.S.IsMacroRunning = false;
        rig.S.OpenDoors = false;
        var said = Broker($"dungeon to {cell} | Gate Gem | Black Key");
        Check.True(said.Count == 1 && said[0] == $"[RynthAi] Quest: walking the dungeon's map to cell {cell}, fighting and looting on the way, opening doors; keys first on locked doors: Gate Gem, Black Key.",
                   "it answers: " + Show(said));
        Check.True(rig.S.IsMacroRunning && rig.S.EnableNavigation && rig.S.OpenDoors, "macro, navigation and Open Doors on");
        Check.True(Active() && ((List<string>)rig.Get("_questDungeonKeys")!).SequenceEqual(new[] { "Gate Gem", "Black Key" }), "the walk and its keys are the run's");
        said = Broker("dungeon stop");
        Check.True(said.Count == 1 && said[0] == "[RynthAi] Quest: the dungeon walk ended; the macro and Open Doors are as they were.", "stop: " + Show(said));
        Check.True(!rig.S.IsMacroRunning && !rig.S.OpenDoors && !rig.S.EnableNavigation && rig.S.CurrentRoute.Points.Count == 0 && !Active(),
                   "the macro and Open Doors off again, the walk taken off");
        said = Broker("dungeon stop");
        Check.True(said.Count == 1 && said[0] == "[RynthAi] Quest: no dungeon walk to stop.", "again: nothing to stop: " + Show(said));

        // A person met on the walk: the walk stops for the talk (looked for for minutes meanwhile, quietly).
        Broker($"dungeon to {cell}");
        said = Broker("talk Hall Keeper");
        Check.True(said.Count == 1 && said[0] == "[RynthAi] Quest: looking for Hall Keeper on the way through the dungeon (for up to 4 min).", "looking on the way: " + Show(said));
        now += 2000;
        rig.Call("TickQuestRun");
        FakeHost.Names[Keeper] = "Hall Keeper";
        FakeHost.ItemTypes[Keeper] = TypeCreature;
        FakeHost.NotAttackable.Add(Keeper);
        FakeHost.Positions[Keeper] = (rig.D.Start, 16f, 15f, 0f);
        rig.Cache.OnCreateObject(Keeper);
        rig.Cache.Tick();
        int before = FakeHost.Chat.Count;
        now += 2000;
        rig.Call("TickQuestRun");
        said = FakeHost.Chat.Skip(before).ToList();
        Check.True(said.Count == 1 && said[0] == "[RynthAi] Quest: talking to Hall Keeper.", "met: " + Show(said));
        Check.Eq(Uses(Keeper), 1, "talked to");
        Check.True(!rig.S.EnableNavigation && !rig.S.IsMacroRunning && !rig.S.OpenDoors && !Active(), "the walk stopped, everything back");

        // A route loaded since stays at stop; a macro that was on stays on.
        rig.S.IsMacroRunning = true;
        Broker($"dungeon to {cell}");
        var loaded = new NavRouteParser { RouteType = NavRouteType.Circular };
        rig.S.CurrentRoute = loaded;
        Broker("dungeon stop");
        Check.True(ReferenceEquals(rig.S.CurrentRoute, loaded) && rig.S.IsMacroRunning && !rig.S.OpenDoors, "the loaded route and the macro stay, Open Doors back");

        // "patrol": the Dungeon Patrol.
        rig.S.IsMacroRunning = false;
        rig.S.CurrentRoute = new NavRouteParser();
        said = Broker("dungeon patrol | Gate Gem");
        Check.True(said.Count == 1 && said[0].StartsWith("[RynthAi] Quest: patrolling dungeon 0x7E7E with its map") && said[0].Contains("keys first on locked doors: Gate Gem"),
                   "patrol: " + Show(said));
        Check.True(rig.S.CurrentRoute.RouteType == NavRouteType.Circular && rig.S.IsMacroRunning && rig.S.EnableNavigation && rig.S.OpenDoors, "a circular patrol, everything on");
        Broker("dungeon stop");
        Check.True(!rig.S.IsMacroRunning && !rig.S.EnableNavigation && !rig.S.OpenDoors && !(bool)rig.Get("_dunPatrolActive")!, "patrol stopped, everything back");

        // Already in the cell: only the doors.
        string start = rig.D.Start.ToString("X8");
        said = Broker($"dungeon to {start}");
        Check.True(said.Count == 1 && said[0] == $"[RynthAi] Quest: already in cell {start}; opening doors.", "already there: " + Show(said));
        Check.True(rig.S.OpenDoors && !rig.S.EnableNavigation, "Open Doors on, no walk");
        Broker("dungeon stop");
        Check.False(rig.S.OpenDoors, "back off");

        // Refusals leave nothing on.
        said = Broker("dungeon to 01D90105");
        Check.True(said.Count == 1 && said[0] == "[RynthAi] Quest: cell 01D90105 isn't in this dungeon (0x7E7E).", "another dungeon's cell: " + Show(said));
        said = Broker("dungeon to 7E7E");
        Check.True(said.Count == 1 && said[0] == "[RynthAi] questloot dungeon to <cell, 8 hex digits>", "a bad cell: " + Show(said));
        said = Broker("dungeon goto 12.5 -34.2");   // the map's walk to a point needs the client's dats (none here)
        Check.True(said.Count >= 1 && said[^1].StartsWith("[RynthAi] Quest: the dungeon walk (goto) didn't start"), "goto with no dats: " + Show(said));
        said = Broker("dungeon fly");
        Check.True(said.Count == 1 && said[0].StartsWith("[RynthAi] questloot dungeon patrol | goto"), "an unknown verb: the usage: " + Show(said));
        rig.At(10, 10, 0xA9B40020);
        said = Broker("dungeon patrol");
        Check.True(said.Count == 1 && said[0] == "[RynthAi] Quest: not inside a dungeon.", "outdoors: " + Show(said));
        Check.True(!rig.S.OpenDoors && !rig.S.IsMacroRunning && !rig.S.EnableNavigation && !Active(), "nothing left on");
    });

    private static void LogoutPutsBack() => With(() =>
    {
        string folder = QuestFolder("QuestLoot-logout");
        string mine = ProfileFile(folder, "My Hunting.utl");
        ProfileFile(folder, QuestLootProfiles.TemplateFileName, Rule("Keep bows", AcObjectClass.MissileWeapon));
        var w = new World();
        w.S.CurrentLootPath = mine;
        w.Broker("profile Hidden Keep|Shiny Red Stone");
        w.Broker("add Shiny Red Stone");
        Check.True(QuestLootProfiles.IsQuestProfile(w.S.CurrentLootPath, folder), "the quest's profile in use");
        // A dungeon walk's state as "dungeon to" leaves it (Open Doors was off).
        w.Set("_questDungeonActive", true);
        w.Set("_questDungeonDoorsWas", (bool?)false);
        w.S.OpenDoors = true;

        w.Call("PutBackQuestRunSettings");
        Check.Eq(w.S.CurrentLootPath, mine, "the player's loot profile is what gets saved");
        Check.False(w.S.OpenDoors, "and Open Doors as it was");
        w.Call("ResetQuestRun");
        Check.Eq(QuestLootList.Count, 0, "the list emptied (another character must not pick up its items)");
        Check.False(w.Get<bool>("_questDungeonActive"), "the walk forgotten");
        var said = w.Broker("profile off");
        Check.True(said.Count == 1 && said[0] == "[RynthAi] No quest loot profile is in use.", "no quest profile remembered: " + Show(said));
    });
}
