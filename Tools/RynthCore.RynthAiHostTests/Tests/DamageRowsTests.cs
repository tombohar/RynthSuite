using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using RynthCore.Plugin.RynthAi;
using RynthCore.Plugin.RynthAi.CreatureData;
using RynthCore.Plugin.RynthAi.LegacyUi;
using RynthCore.PluginCore;
using RynthCore.PluginSdk;
using RynthCore.RynthAiHostTests.Fakes;
using RynthCore.RynthAiTests.Harness;

namespace RynthCore.RynthAiHostTests.Tests;

// The Damage tab's monster rows (2026-10-11, a player's screenshot):
//  * the player's own character was a row (no HP, no "weak to", 0 kills). The object cache files
//    any creature whose type reads first as a Monster - other players, and the character itself
//    once something looked it up through the cache - and players are attackable, so the class
//    and attackable checks let them into the nearby rows and the appraisal store;
//  * two "Rampager" rows, one with the kills and one without: retail has five Rampager weenies
//    (10810, 10811, 16916, 21526, 22599), and each wcid was a row. Now one row per name.
internal static class DamageRowsTests
{
    private const uint Player = 0x50000C01, OtherPlayer = 0x50000C02, AdminPlayer = 0x50000C03;
    private const uint Pet = 0x80001003, MonsterA = 0x80001001, MonsterB = 0x80001002;
    private const uint RampagerA = 10810, RampagerB = 10811, PetWcid = 48000;
    private const uint ItemTypeCreature = 0x10, BfPlayer = 0x8, BfAttackable = 0x10;
    private const uint Wand = 0x80000401;
    private static readonly BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    public static void Register(Runner r)
    {
        r.Add("damage rows: no player (you, another player, an admin, a pet) is listed or recorded", NoPlayerRows);
        r.Add("damage rows: player rows already saved are dropped when the stores load", StoredPlayerRowsDropped);
        r.Add("damage rows: two wcids sharing a name are one row, and an edit on it applies to both", SameNameOneRow);
        r.Add("damage rows: one wcid from every source and difficulty tier is one row", OneWcidOneRow);
        r.Add("damage rows: a learned best weapon the client can't name is not sent as best", UnnameableBestNotSent);
        r.Add("damage rows: a monster with only picks and no fights is still a row", PicksOnlyStillListed);
        r.Add("damage rows: how many kills a learned weakness and a best weapon rest on", SampleCountsSent);
        r.Add("damage rows: a kind met after a pick takes it, in the panel and in combat", LaterKindTakesPicks);
        r.Add("damage rows: the weapon pickers' list says what each item is", WeaponListSaysKinds);
        r.Add("damage rows: a lookup for a name with no picks doesn't walk the store, and changes are still seen", PickLookupIndexed);
        r.Add("damage rows: weapons used only on the rows asked for, kinds added up, best first", WeaponUseOnDemand);
    }

    // ── Fixture ──────────────────────────────────────────────────────────────

    private sealed class Bot
    {
        public readonly RynthAiPlugin P = new();
        public readonly MonsterDamageStore Store = new();
        public readonly CreatureProfileStore Creatures = new();

        public Bot(RynthCoreHost host, string name)
        {
            typeof(RynthPluginBase).GetMethod("Attach", Any)!.Invoke(P, new object[] { FakeHost.LastApi });
            var cache = new WorldObjectCache(host);
            cache.SetPlayerId(Player);
            Set("_objectCache", cache);
            Set("_playerId", Player);
            string folder = Path.Combine(Program.TempRoot, "damage-rows", name);
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            Directory.CreateDirectory(folder);
            Store.SetCharacter(folder);
            Set("_damageStore", Store);
            Set("_creatureStore", Creatures);
            foreach (uint id in new[] { OtherPlayer, AdminPlayer, Pet, MonsterA, MonsterB })
                cache.OnCreateObject(id);
            cache.Tick();
            // What put the character in the table: a lookup of it through the cache files it as
            // a landscape Monster (the indexer's lazy classification doesn't skip the player).
            _ = cache[unchecked((int)Player)];
        }

        public void Set(string f, object? v) => typeof(RynthAiPlugin).GetField(f, Any)!.SetValue(P, v);
        public HashSet<uint> Seen => (HashSet<uint>)typeof(RynthAiPlugin).GetField("_seenMonstersThisSession", Any)!.GetValue(P)!;

        /// <summary>The monster rows of the Damage tab (the Default line left out).</summary>
        public List<JsonElement> Rows()
        {
            using var doc = JsonDocument.Parse(P.BuildMonsterDamageJson());
            return doc.RootElement.EnumerateArray()
                .Where(e => !(e.TryGetProperty("isDefault", out var d) && d.GetBoolean()))
                .Select(e => e.Clone()).ToList();
        }
    }

    private static void World(bool withPet = true)
    {
        FakeHost.Reset();
        var here = (Cell: 0xA9B40001u, X: 10f, Y: 10f, Z: 0f);
        FakeHost.PlayerPose = here;
        void Creature(uint id, string name, uint wcid, uint bitfield, float dx)
        {
            FakeHost.Names[id] = name;
            FakeHost.Wcids[id] = wcid;
            FakeHost.ItemTypes[id] = ItemTypeCreature;
            FakeHost.Bitfields[id] = bitfield;
            FakeHost.Positions[id] = (here.Cell, here.X + dx, here.Y, here.Z);
        }
        Creature(Player, "Drakkon", PlayerWeenies.Human, BfPlayer | BfAttackable, 0f);
        Creature(OtherPlayer, "Lucy McJuicy", PlayerWeenies.Human, BfPlayer | BfAttackable, 2f);
        Creature(AdminPlayer, "+Buffy", PlayerWeenies.Admin, BfPlayer | BfAttackable, 3f);
        Creature(MonsterA, "Rampager", RampagerA, BfAttackable, 5f);
        Creature(MonsterB, "Rampager", RampagerB, BfAttackable, 6f);
        if (withPet)
        {
            Creature(Pet, "Fire Spirit", PetWcid, BfAttackable, 1f);
            FakeHost.InstanceIds[(Pet, 44)] = Player;   // PetOwner
        }
    }

    private static uint[] Wcids(JsonElement row)
        => row.TryGetProperty("wcids", out var w) ? w.EnumerateArray().Select(x => (uint)x.GetInt64()).ToArray()
                                                    : new[] { (uint)row.GetProperty("wcid").GetInt64() };

    // ── Tests ────────────────────────────────────────────────────────────────

    private static void NoPlayerRows()
    {
        World();
        var host = FakeHost.Create(Player);
        var bot = new Bot(host, "no-player");

        // Appraise everyone: each answer carries max health, which is what records a creature.
        foreach (uint id in new[] { Player, OtherPlayer, AdminPlayer, Pet, MonsterA })
            bot.P.OnUpdateHealth(id, 1f, 400, 435);

        var rows = bot.Rows();
        string[] names = rows.Select(r => r.GetProperty("name").GetString() ?? "").ToArray();
        foreach (string who in new[] { "Drakkon", "Lucy McJuicy", "+Buffy", "Fire Spirit" })
            Check.False(names.Contains(who), $"'{who}' is not a Damage-tab row (rows: {string.Join(", ", names)})");
        Check.False(rows.SelectMany(Wcids).Any(PlayerWeenies.IsPlayerWcid), "no row under a player weenie (1, 4)");
        Check.True(names.Contains("Rampager"), "the monsters nearby are rows");

        Check.False(bot.Creatures.TryGetByWcid(PlayerWeenies.Human, out _), "no player in creatures.json (wcid 1)");
        Check.False(bot.Creatures.TryGetByWcid(PlayerWeenies.Admin, out _), "no admin in creatures.json (wcid 4)");
        Check.False(bot.Creatures.TryGetByName("Fire Spirit", out _), "no pet in creatures.json");
        Check.True(bot.Creatures.TryGetByWcid(RampagerA, out _), "the monster is recorded");
        Check.False(bot.Seen.Contains(PlayerWeenies.Human) || bot.Seen.Contains(PetWcid), "nor in this session's appraised list");

        // The learned store refuses a player weenie whatever records it.
        bot.Store.RecordHit(Wand, PlayerWeenies.Human, "Lucy McJuicy", "Fire", 7, 120, false);
        bot.Store.RecordKill(Wand, PlayerWeenies.Human, "Lucy McJuicy", "Fire", 7, 3, 400);
        bot.Store.RecordTaken(PlayerWeenies.Human, "Lucy McJuicy", "Fire", 50);
        bot.Store.SetManualHp(PlayerWeenies.Admin, 999);
        bot.Store.NoteCast(PlayerWeenies.Human, 7, "Lucy McJuicy");
        Check.False(bot.Store.Snapshot().Any(r => PlayerWeenies.IsPlayerWcid(r.Wcid)), "monster_damage.txt never records a player");
        Check.Eq(bot.Store.GetManualHp(PlayerWeenies.Admin), 0.0, "nor a setting on one");
    }

    private static void StoredPlayerRowsDropped()
    {
        World(withPet: false);
        var host = FakeHost.Create(Player);

        // monster_damage.txt with the character's own row and a monster's.
        string folder = Path.Combine(Program.TempRoot, "damage-rows", "stored");
        Directory.CreateDirectory(folder);
        string file = Path.Combine(folder, "monster_damage.txt");
        File.WriteAllLines(file, new[]
        {
            "# RynthAi per-character monster damage learning (auto-generated).",
            "M|1|Drakkon|0",
            "D|1|Drakkon|0|Fire|0|0|0|1|2|0|0|0|0",
            "T|4|+Buffy|Fire|3|20|30",
            "H|10810|Rampager|420|4",
            "D|10810|Rampager|2147487513|Fire|7|120|20|3.5|4|200|4|100|16",
        });
        var store = new MonsterDamageStore();
        store.SetCharacter(folder);
        Check.Eq(string.Join(",", store.Snapshot().Select(r => r.Wcid).Distinct()), "10810", "only the monster loads");
        store.SaveIfDirty();
        string saved = File.ReadAllText(file);
        Check.False(saved.Contains("Drakkon") || saved.Contains("+Buffy"), "the file is saved without the player rows");
        Check.True(saved.Contains("Rampager"), "and with the monster");

        // creatures.json (Program points CreatureProfileStore.Folder at the scratch folder).
        string cfile = Path.Combine(CreatureProfileStore.Folder, "creatures.json");
        Directory.CreateDirectory(CreatureProfileStore.Folder);
        File.WriteAllText(cfile,
            "{\"Lucy McJuicy|1\":{\"Name\":\"Lucy McJuicy\",\"Wcid\":1,\"CreatureType\":31,\"MaxHealth\":340,\"KnownSpellIds\":[]},"
          + "\"+Buffy|4\":{\"Name\":\"+Buffy\",\"Wcid\":4,\"CreatureType\":31,\"MaxHealth\":335,\"KnownSpellIds\":[]},"
          + "\"Rampager|10810\":{\"Name\":\"Rampager\",\"Wcid\":10810,\"CreatureType\":0,\"MaxHealth\":280,\"KnownSpellIds\":[]}}");
        var creatures = new CreatureProfileStore();
        creatures.Load();
        Check.False(creatures.TryGetByWcid(1, out _) || creatures.TryGetByWcid(4, out _), "players are not loaded as creatures");
        Check.True(creatures.TryGetByWcid(RampagerA, out _), "the monster is");
        creatures.SaveIfDirty();
        string csaved = File.ReadAllText(cfile);
        Check.False(csaved.Contains("Lucy McJuicy") || csaved.Contains("+Buffy"), "creatures.json is saved without them");
        Check.True(csaved.Contains("Rampager"), "and keeps the monster");
        File.Delete(cfile);

        // And a bot that has them in memory lists none of them.
        var bot = new Bot(host, "stored-bot");
        bot.Set("_damageStore", store);
        Check.False(bot.Rows().Any(r => Wcids(r).Any(PlayerWeenies.IsPlayerWcid)), "no player row in the Damage tab");
    }

    private static void SameNameOneRow()
    {
        World(withPet: false);
        var host = FakeHost.Create(Player);
        var bot = new Bot(host, "same-name");

        // Rampager 10810: four kills. Rampager 10811: appraised and standing next to it, never killed.
        // Both had a manual HP of 435 (the screenshot), set one row at a time.
        for (int i = 0; i < 4; i++)
        {
            bot.Store.RecordHit(Wand, RampagerA, "Rampager", "Fire", 7, 145, false);
            bot.Store.RecordKill(Wand, RampagerA, "Rampager", "Fire", 7, 3, 435);
        }
        bot.Store.SetManualHp(RampagerA, 435);
        bot.Store.SetManualHp(RampagerB, 435);
        bot.P.OnUpdateHealth(MonsterB, 1f, 435, 435);

        var rows = bot.Rows().Where(r => r.GetProperty("name").GetString() == "Rampager").ToList();
        Check.Eq(rows.Count, 1, "one Rampager row");
        var row = rows[0];
        Check.Eq(string.Join(",", Wcids(row)), "10810,10811", "listing both kinds");
        Check.Eq((uint)row.GetProperty("wcid").GetInt64(), RampagerA, "the row is the kind with the kills");
        Check.Eq(row.GetProperty("kills").GetInt32(), 4, "with its kills");
        Check.Eq(row.GetProperty("hp").GetInt32(), 435, "and the HP");
        Check.True(row.GetProperty("hpManual").GetBoolean(), "set by hand");
        Check.True(row.GetProperty("nearby").GetBoolean(), "nearby: both stand here");

        // Edits on the row reach every kind.
        bot.P.SetMonsterHp(RampagerA, 500);
        Check.Eq(bot.Store.GetManualHp(RampagerB), 500.0, "an HP set on the row applies to the other kind");
        bot.P.SetMonsterWeapon(RampagerA, Wand);
        bot.P.ApplyPickEdits();
        Check.Eq(bot.Store.GetManualWeapon(RampagerB), Wand, "so does a weapon");
        bot.P.SetMonsterOffhand(RampagerA, 77);
        bot.P.ApplyPickEdits();
        Check.Eq(bot.Store.GetManualOffhand(RampagerB), 77u, "and an offhand");
        bot.P.SetMonsterPet(RampagerA, "E:Fire");
        bot.P.ApplyPickEdits();
        Check.Eq(bot.Store.GetManualPet(RampagerB), "E:Fire", "and a pet");
        Check.Eq(bot.Store.GetManualHp(RampagerA), 500.0, "the row's own kind too");

        // Two kinds both fought: the kills add up, one drawer line per weapon/spell.
        bot.Store.RecordKill(Wand, RampagerB, "Rampager", "Fire", 7, 5, 435);
        row = bot.Rows().Single(r => r.GetProperty("name").GetString() == "Rampager");
        Check.Eq(row.GetProperty("kills").GetInt32(), 5, "kills of both kinds");
        var tiers = row.GetProperty("tiers").EnumerateArray().ToList();
        Check.Eq(tiers.Count, 1, "one drawer line for the shared weapon and spell");
        Check.Eq(tiers[0].GetProperty("kills").GetInt32(), 5, "with both kinds' kills");
        Check.Eq(tiers[0].GetProperty("casts").GetDouble(), 3.4, "casts to kill weighted by kills ((4*3+5)/5)");

        // Removing the row removes every kind.
        Check.True(bot.P.DeleteMonsterRow(RampagerA.ToString()), "the row is removed");
        bot.P.ApplyPickEdits();
        Check.False(bot.Store.Snapshot().Any(r => r.Wcid == RampagerA || r.Wcid == RampagerB), "both kinds' learned data went");
        Check.False(bot.Seen.Contains(RampagerB), "and the appraised kind with it");
    }

    private static void UnnameableBestNotSent()
    {
        World(withPet: false);
        var host = FakeHost.Create(Player);
        var bot = new Bot(host, "unnameable-best");

        // A wand the client no longer knows, faster than another: learned as the best weapon.
        for (int i = 0; i < 3; i++)
        {
            bot.Store.RecordKill(Wand, RampagerA, "Rampager", "Fire", 7, 3, 435);
            bot.Store.RecordFightTime(Wand, RampagerA, "Rampager", 4, null);
            bot.Store.RecordFightTime(Wand + 1, RampagerA, "Rampager", 9, null);
        }
        Check.Eq(bot.Store.GetBestWeapon(RampagerA), Wand, "the store's best is that wand");

        var row = bot.Rows().Single(r => r.GetProperty("name").GetString() == "Rampager");
        Check.Eq((uint)row.GetProperty("bestWid").GetInt64(), 0u, "no best weapon is sent");
        Check.Eq(row.GetProperty("bestWeapon").GetString(), "", "nor its id as a name");

        FakeHost.Names[Wand] = "Silver Wand";
        row = bot.Rows().Single(r => r.GetProperty("name").GetString() == "Rampager");
        Check.Eq((uint)row.GetProperty("bestWid").GetInt64(), Wand, "named, it is sent");
        Check.Eq(row.GetProperty("bestWeapon").GetString(), "Silver Wand", "with its name");
    }

    private static void SampleCountsSent()
    {
        World(withPet: false);
        var host = FakeHost.Create(Player);
        var bot = new Bot(host, "sample-counts");
        var combat = new CombatManager(host, new LegacyUiSettings(), FakeHost.MakeCache(host, Player, Array.Empty<uint>()));
        combat.SetDamageStores(bot.Creatures, bot.Store);
        bot.Set("_combatManager", combat);
        const uint Dummy = 717171, Other = Wand + 1;
        FakeHost.Names[Wand] = "Silver Wand";
        FakeHost.Names[Other] = "Plain Wand";

        // Nothing compared yet: no source, no counts, no best.
        for (int i = 0; i < 5; i++) bot.Store.RecordKill(Wand, Dummy, "Test Dummy", "Fire", 7, 2, 435);
        var row = bot.Rows().Single(r => r.GetProperty("name").GetString() == "Test Dummy");
        Check.Eq(row.GetProperty("weakSrc").GetString(), "", "one element alone is no weakness");
        Check.False(row.TryGetProperty("weakN", out _), "so no count");
        Check.False(row.TryGetProperty("bestKills", out _), "and no best weapon's");

        for (int i = 0; i < 3; i++)
        {
            bot.Store.RecordKill(Other, Dummy, "Test Dummy", "Cold", 7, 4, 435);
            bot.Store.RecordFightTime(Wand, Dummy, "Test Dummy", 4, null);
            bot.Store.RecordFightTime(Other, Dummy, "Test Dummy", 9, null);
        }
        row = bot.Rows().Single(r => r.GetProperty("name").GetString() == "Test Dummy");
        Check.Eq(row.GetProperty("weakSrc").GetString(), "learned", "the weakness source");
        Check.Eq(row.GetProperty("weakN").GetInt32(), 5, "the counted kills behind it");
        Check.Eq((uint)row.GetProperty("bestWid").GetInt64(), Wand, "the quicker wand");
        Check.Eq(row.GetProperty("bestKills").GetInt32(), 3, "its timed kills");

        using var detail = JsonDocument.Parse(bot.P.BuildMonsterDetailJson(Dummy));
        Check.Eq(detail.RootElement.GetProperty("weakN").GetInt32(), 5, "the monster window's too");
    }

    private static void PicksOnlyStillListed()
    {
        World(withPet: false);
        var host = FakeHost.Create(Player);
        var bot = new Bot(host, "picks-only");

        // One pick of each kind on four monsters that are not here, never appraised, never fought.
        bot.Store.SetManualWeapon(30001, Wand, "Drudge");
        bot.Store.SetManualOffhand(30002, 77, "Mosswart");
        bot.Store.SetManualPet(30003, "E:Fire", "Tusker");
        bot.Store.SetManualHp(30004, 900);   // saved without a name
        var rows = bot.Rows();
        JsonElement RowOf(uint w) => rows.Single(r => Wcids(r).Contains(w));
        Check.Eq(RowOf(30001).GetProperty("name").GetString(), "Drudge", "the weapon pick's row");
        Check.Eq((uint)RowOf(30001).GetProperty("assignedWid").GetInt64(), Wand, "shows the weapon");
        Check.Eq(RowOf(30001).GetProperty("kills").GetInt32(), 0, "with no kills");
        Check.Eq((uint)RowOf(30002).GetProperty("assignedOff").GetInt64(), 77u, "the offhand pick's row");
        Check.Eq(RowOf(30003).GetProperty("pet").GetString(), "E:Fire", "the pet pick's row");
        Check.Eq(RowOf(30004).GetProperty("hp").GetInt32(), 900, "the HP pick's row");
        Check.Eq(RowOf(30004).GetProperty("name").GetString(), "wcid 30004", "which has no name to show");

        // A pick made on a monster standing here (never fought) is saved under its name.
        bot.P.SetMonsterPet(RampagerA, "E:Cold");
        bot.P.ApplyPickEdits();
        bot.Store.SaveIfDirty();
        FakeHost.Positions.Remove(MonsterA);
        FakeHost.Positions.Remove(MonsterB);
        rows = bot.Rows();
        var rampager = rows.Single(r => r.GetProperty("name").GetString() == "Rampager");
        Check.Eq(rampager.GetProperty("pet").GetString(), "E:Cold", "gone from here, it is still a row with its name and pick");

        // Cleared, the row goes: nothing else holds it.
        bot.P.SetMonsterWeapon(30001, 0);
        bot.P.ApplyPickEdits();
        Check.False(bot.Rows().Any(r => Wcids(r).Contains(30001u)), "a monster whose only pick is cleared is no row");
    }

    private static void LaterKindTakesPicks()
    {
        World(withPet: false);
        FakeHost.Positions.Remove(MonsterB);   // only the first kind is here when the picks are made
        var host = FakeHost.Create(Player);
        var bot = new Bot(host, "later-kind");
        bot.Rows();
        bot.P.SetMonsterWeapon(RampagerA, Wand);
        bot.P.SetMonsterOffhand(RampagerA, 77);
        bot.P.SetMonsterPet(RampagerA, "E:Fire");
        bot.P.SetMonsterHp(RampagerA, 500);
        bot.P.ApplyPickEdits();

        // The second kind turns up. Nothing of it is stored; asked by name, it has the picks.
        Check.Eq(bot.Store.GetManualWeapon(RampagerB, "Rampager"), Wand, "weapon");
        Check.Eq(bot.Store.GetManualOffhand(RampagerB, "rampager"), 77u, "offhand (names compare without case)");
        Check.Eq(bot.Store.GetManualPet(RampagerB, "Rampager"), "E:Fire", "pet");
        Check.Eq(bot.Store.GetManualHp(RampagerB, "Rampager"), 500.0, "HP");
        Check.Eq(bot.Store.GetManualWeapon(RampagerB, "Drudge"), 0u, "another monster takes nothing");
        Check.Eq(bot.Store.GetManualWeapon(RampagerB), 0u, "nor a wcid whose name nobody gives");
        Check.Eq(bot.Store.GetManualHp(PlayerWeenies.Human, "Rampager"), 0.0, "nor a player of that name");

        // Combat asks the same way: the off hand and the health of the second kind.
        var settings = new LegacyUiSettings();
        settings.ItemRules.Add(new ItemRule { Id = 77, Name = "Buckler", Action = ItemRule.ShieldAction });
        FakeHost.Names[77] = "Buckler";          // combat takes only a pick it can use: a carried shield
        FakeHost.ItemTypes[77] = 0x2;
        FakeHost.Ints[(77, 9)] = 0x00200000;
        FakeHost.Ints[(77, 51)] = 4;
        var cache = FakeHost.MakeCache(host, Player, new[] { MonsterB, 77u });
        var combat = new CombatManager(host, settings, cache);
        combat.SetPlayerId(Player);
        typeof(CombatManager).GetMethod("SetDamageStores", Any)!.Invoke(combat, new object?[] { bot.Creatures, bot.Store });
        var kindB = cache[unchecked((int)MonsterB)]!;
        Check.Eq(combat.OffhandChoiceFor(kindB, null).ExplicitId, 77, "combat takes the picked off hand");
        var maxHp = typeof(CombatManager).GetMethod("ResolveMaxHpFor", Any)!;
        Check.Eq((double)maxHp.Invoke(combat, new object[] { unchecked((int)MonsterB), RampagerB, "Rampager" })!, 500.0, "and the picked HP");

        // The file is as before: the picks sit under the wcid they were made on, and still apply after a reload.
        bot.Store.SaveIfDirty();
        string folder = Path.Combine(Program.TempRoot, "damage-rows", "later-kind");
        string file = File.ReadAllText(Path.Combine(folder, "monster_damage.txt"));
        Check.True(file.Contains($"W|{RampagerA}|Rampager|{Wand}"), "the pick is saved under its wcid");
        Check.False(file.Contains($"|{RampagerB}|"), "nothing is copied to the second kind");
        var reloaded = new MonsterDamageStore();
        reloaded.SetCharacter(folder);
        Check.Eq(reloaded.GetManualWeapon(RampagerB, "Rampager"), Wand, "and applies after a reload");

        // A pick saved without a name by an earlier build is named from the creature data.
        File.WriteAllLines(Path.Combine(folder, "monster_damage.txt"), new[] { $"W|{RampagerA}||{Wand}" });
        reloaded.Load();
        reloaded.NameLookup = w => w == RampagerA ? "Rampager" : "";
        Check.Eq(reloaded.GetManualWeapon(RampagerB, "Rampager"), Wand, "a nameless pick lends itself once named");

        // Cleared on the row, it is gone for every kind.
        FakeHost.Positions[MonsterB] = FakeHost.Positions[MonsterA];
        var row = bot.Rows().Single(r => r.GetProperty("name").GetString() == "Rampager");
        Check.Eq((uint)row.GetProperty("assignedWid").GetInt64(), Wand, "the row of both kinds shows the weapon");
        bot.Store.SetManualWeapon(RampagerB, 999, "Rampager");   // a second kind with its own pick keeps it ...
        Check.Eq(bot.Store.GetManualWeapon(RampagerB, "Rampager"), 999u, "its own pick wins");
        bot.P.SetMonsterWeapon(RampagerA, 0);                    // ... until the row is cleared
        bot.P.ApplyPickEdits();
        Check.Eq(bot.Store.GetManualWeapon(RampagerA, "Rampager"), 0u, "cleared on the first kind");
        Check.Eq(bot.Store.GetManualWeapon(RampagerB, "Rampager"), 0u, "and on the second");
    }

    private static void PickLookupIndexed()
    {
        const uint First = 40000, Second = 40001;   // two kinds of "Mob 7"
        var store = new MonsterDamageStore();
        int asked = 0, revision = 0;
        var creatureNames = new Dictionary<uint, string>();
        store.NameLookup = w => { asked++; return creatureNames.GetValueOrDefault(w, ""); };
        store.NameRevision = () => revision;
        for (uint i = 0; i < 1000; i++) store.RecordKill(1, 41000 + i, $"Mob {i % 800}", "Fire", 6, 3, 100);
        store.RecordKill(1, First, "Mob 7", "Fire", 6, 3, 100);
        store.RecordKill(1, Second, "Mob 7", "Fire", 6, 3, 100);
        store.SetManualWeapon(First, 501, "Mob 7");
        store.SetManualHp(First, 700, "Mob 7");

        Check.Eq(store.GetManualWeapon(41005, "Mob 5"), 0u, "no pick under this name");   // builds the index
        long walked = store.PickProfilesWalked;
        for (uint i = 0; i < 1000; i++)
        {
            string name = $"Mob {i % 800}";
            if (name == "Mob 7") continue;
            store.GetManualWeapon(41000 + i, name);
            store.GetManualOffhand(41000 + i, name);
            store.GetManualPet(41000 + i, name);
            store.GetManualHp(41000 + i, name);
        }
        store.GetManualWeapon(99999, "Never Met");
        Check.Eq(store.PickProfilesWalked - walked, 0L, "some 4000 lookups for names with no picks walk nothing");

        Check.Eq(store.GetManualWeapon(41007, "mob 7"), 501u, "a kind with no pick takes its name's, whatever the case");
        Check.Eq(store.PickProfilesWalked - walked, 1L, "looking only at the one profile that holds a pick");
        Check.Eq(store.GetManualHp(Second, "Mob 7"), 700.0, "the HP too");

        // Several holders: the most kills, uncounted ones included and counted when asked; then the lowest wcid.
        store.SetManualWeapon(Second, 502, "Mob 7");
        Check.Eq(store.GetManualWeapon(41007, "Mob 7"), 501u, "equal kills: the lowest wcid's pick");
        store.RecordKill(1, Second, "Mob 7", "Fire", 6, 0, 0);
        Check.Eq(store.GetManualWeapon(41007, "Mob 7"), 502u, "one more kill, uncounted, and the other's wins");

        // Set, cleared, renamed and removed after the index was built.
        store.SetManualPet(41005, "E:Cold", "Mob 5");
        Check.Eq(store.GetManualPet(41805, "Mob 5"), "E:Cold", "a pick set later is seen");
        store.SetManualPet(41005, "", "Mob 5");
        Check.Eq(store.GetManualPet(41805, "Mob 5"), "", "and gone once cleared");
        store.RecordKill(1, Second, "Elder Mob", "Fire", 6, 3, 100);
        Check.Eq(store.GetManualWeapon(41007, "Mob 7"), 501u, "a holder renamed leaves its old name");
        Check.Eq(store.GetManualWeapon(41009, "Elder Mob"), 502u, "and is found under the new one");
        store.DeleteWcid(First);
        Check.Eq(store.GetManualWeapon(41007, "Mob 7"), 0u, "a removed monster lends nothing");

        // A pick with no name: the creature data is asked again only when it has learned something.
        const uint Nameless = 40500;
        store.SetManualWeapon(Nameless, 503);
        Check.Eq(store.GetManualWeapon(41011, "Late Mob"), 0u, "no name is known for it yet");
        int askedBefore = asked;
        walked = store.PickProfilesWalked;
        for (int i = 0; i < 500; i++) store.GetManualWeapon(41011, "Late Mob");
        Check.Eq(asked - askedBefore, 0, "the creature data isn't asked on every lookup");
        Check.Eq(store.PickProfilesWalked - walked, 0L, "nor is the store walked");
        creatureNames[Nameless] = "Late Mob";
        revision++;
        Check.Eq(store.GetManualWeapon(41011, "Late Mob"), 503u, "once it knows the name, the pick is lent");
        Check.Eq(store.StoredName(Nameless), "Late Mob", "and the name is kept with it");
    }

    private static void WeaponListSaysKinds()
    {
        const uint Sword = 0x80000501, Great = 0x80000502, Bow = 0x80000503, Dart = 0x80000504, Arrow = 0x80000505,
                   Orb = 0x80000506, Kite = 0x80000507, Gone = 0x80000508, GoneShield = 0x80000509;
        FakeHost.Reset();
        // (item type, slots it goes in, CombatUse, largest stack)
        void Item(uint id, string name, uint type, int slots, int combatUse = 0, int stack = 0)
        {
            FakeHost.Names[id] = name;
            FakeHost.ItemTypes[id] = type;
            FakeHost.Containers[id] = Player;
            FakeHost.Ints[(id, 9)] = slots;
            if (combatUse != 0) FakeHost.Ints[(id, 51)] = combatUse;
            if (stack != 0) FakeHost.Ints[(id, 11)] = stack;
        }
        Item(Sword, "Long Sword", 0x1, 0x00100000, combatUse: 1);
        Item(Great, "Greatsword", 0x1, 0x02000000, combatUse: 5);
        Item(Bow, "Longbow", 0x100, 0x00400000, combatUse: 2);
        Item(Dart, "Throwing Dart", 0x100, 0x00400000, stack: 100);
        Item(Arrow, "Arrow", 0x100, 0x00800000, stack: 250);
        Item(Orb, "Orb", 0x8000, 0x01000000);
        Item(Kite, "Kite Shield", 0x2, 0x00200000, combatUse: 4);
        var host = FakeHost.Create(Player);
        var cache = FakeHost.MakeCache(host, Player, new[] { Sword, Great, Bow, Dart, Arrow, Orb, Kite });

        var settings = new LegacyUiSettings();
        foreach (uint id in new[] { Sword, Great, Bow, Dart, Arrow, Orb, Kite, Gone })
            settings.ItemRules.Add(new ItemRule { Id = unchecked((int)id), Name = FakeHost.Names.GetValueOrDefault(id, "Sold Axe"), Action = ItemRule.WeaponAction, Element = "" });
        settings.ItemRules.Add(new ItemRule { Id = unchecked((int)GoneShield), Name = "Sold Shield", Action = ItemRule.ShieldAction });
        var dash = (LegacyDashboardRenderer)RuntimeHelpers.GetUninitializedObject(typeof(LegacyDashboardRenderer));
        void Set(string f, object v) => typeof(LegacyDashboardRenderer).GetField(f, Any)!.SetValue(dash, v);
        Set("_settings", settings);
        Set("_host", host);
        Set("_weaponCache", cache);

        using var doc = JsonDocument.Parse(dash.BuildCombatWeaponsJson());
        var items = doc.RootElement.EnumerateArray().ToDictionary(e => unchecked((uint)e.GetProperty("id").GetInt64()), e => e.Clone());
        string KindOf(uint id) => items[id].TryGetProperty("kind", out var k) ? k.GetString()! : "(none)";
        Check.Eq(KindOf(Sword), "weapon", "a one-handed weapon");
        Check.Eq(KindOf(Great), "weapon", "a two-handed one");
        Check.Eq(KindOf(Dart), "weapon", "a thrown one");
        Check.Eq(KindOf(Bow), "launcher", "a bow");
        Check.Eq(KindOf(Orb), "wand", "a caster");
        Check.Eq(KindOf(Kite), "shield", "a shield listed as a weapon");
        Check.Eq(KindOf(GoneShield), "shield", "a listed shield that isn't carried");
        Check.Eq(KindOf(Arrow), "(none)", "ammo has no kind");
        Check.Eq(KindOf(Gone), "(none)", "nor an item the client doesn't know");
        Check.True(items.Values.All(e => e.GetProperty("name").GetString()!.Length > 0), "id and name as before");
    }

    private static void OneWcidOneRow()
    {
        World(withPet: false);
        FakeHost.Positions.Remove(MonsterB);   // only Rampager 10810 here
        FakeHost.Names.Remove(MonsterB);
        var host = FakeHost.Create(Player);
        var bot = new Bot(host, "one-wcid");

        // The same Rampager from every source: learned at real Dereth and at a server's
        // difficulty tier (kept per (wcid, tier)), appraised this session, standing nearby,
        // and in creatures.json under a differently cased name.
        bot.Store.RecordKill(Wand, RampagerA, "Rampager", "Fire", 7, 3, 435);
        bot.Store.Difficulty = 2;
        bot.Store.RecordKill(Wand, RampagerA, "Rampager", "Fire", 7, 4, 480);
        bot.Store.Difficulty = 0;
        bot.Creatures.Upsert(new CreatureProfile { Name = "rampager", Wcid = RampagerA, MaxHealth = 280 });
        bot.P.OnUpdateHealth(MonsterA, 1f, 435, 435);

        var rows = bot.Rows();
        Check.Eq(rows.Count, 1, $"one row (rows: {string.Join(", ", rows.Select(r => r.GetProperty("name").GetString() + "/" + r.GetProperty("wcid")))})");
        Check.Eq((uint)rows[0].GetProperty("wcid").GetInt64(), RampagerA, "the Rampager");
        Check.False(rows[0].TryGetProperty("wcids", out _), "of one kind");
        Check.Eq(rows[0].GetProperty("kills").GetInt32(), 1, "real Dereth's kill (the tier's are its own)");
    }

    private const uint Sword = 0x80000402, Bow = 0x80000403, Mosswart = 7001, Grievver = 7002;

    private static void WeaponUseOnDemand()
    {
        World(withPet: false);
        var host = FakeHost.Create(Player);
        var bot = new Bot(host, "weapon-use");

        // Rampager (two kinds): the wand on both, the sword on one, the bow on the other (no timed kill).
        for (int i = 0; i < 3; i++) bot.Store.RecordHit(Wand, RampagerA, "Rampager", "Fire", 7, 100, false);
        bot.Store.RecordMiss(Wand, RampagerA, "Rampager");
        bot.Store.RecordFightTime(Wand, RampagerA, "Rampager", 10, null);
        bot.Store.RecordHit(Wand, RampagerB, "Rampager", "Fire", 7, 100, false);
        bot.Store.RecordMiss(Wand, RampagerB, "Rampager");
        bot.Store.RecordFightTime(Wand, RampagerB, "Rampager", 20, null);
        for (int i = 0; i < 2; i++) bot.Store.RecordHit(Sword, RampagerA, "Rampager", "Slash", 0, 80, false);
        bot.Store.RecordFightTime(Sword, RampagerA, "Rampager", 8, null);
        bot.Store.RecordHit(Bow, RampagerB, "Rampager", "Pierce", 0, 60, false);
        for (int i = 0; i < 3; i++) bot.Store.RecordMiss(Bow, RampagerB, "Rampager");
        // Another monster, never expanded.
        bot.Store.RecordHit(Wand, Mosswart, "Mosswart", "Fire", 7, 90, false);

        JsonElement RowOf(string name) => bot.Rows().Single(r => r.GetProperty("name").GetString() == name);

        Check.False(bot.Rows().Any(r => r.TryGetProperty("wuse", out _)), "no row carries wuse until the panel asks");

        bot.P.SetDamageWeaponUseRows("[\"rampager\"]");   // the name as the engine keys it; any case
        var rampager = RowOf("Rampager");
        Check.True(rampager.TryGetProperty("wuse", out var wuse), "the expanded row carries wuse");
        Check.False(RowOf("Mosswart").TryGetProperty("wuse", out _), "a row not asked for doesn't");
        var uses = wuse.EnumerateArray().ToList();
        Check.Eq(string.Join(",", uses.Select(u => (uint)u.GetProperty("id").GetInt64())), $"{Sword},{Wand},{Bow}",
            "best first: timed kills by sec/kill, then the rest");
        var wand = uses[1];
        Check.Eq(wand.GetProperty("hits").GetInt32(), 4, "the wand's hits on both kinds");
        Check.Eq(wand.GetProperty("misses").GetInt32(), 2, "and misses");
        Check.Eq(wand.GetProperty("sec").GetDouble(), 15.0, "sec/kill weighted by timed kills ((10+20)/2)");
        Check.Eq(wand.GetProperty("secN").GetInt32(), 2, "two timed kills");
        Check.Eq(uses[2].GetProperty("sec").GetDouble(), -1.0, "no timed kill: sec -1");
        Check.Eq(uses[2].GetProperty("misses").GetInt32(), 3, "the bow's misses");
        Check.True((uses[0].GetProperty("weapon").GetString() ?? "").Length > 0, "each weapon has a name");

        bot.P.SetDamageWeaponUseRows("[\"Mosswart\"]");
        Check.False(RowOf("Rampager").TryGetProperty("wuse", out _), "a new set replaces the old one");
        Check.Eq(RowOf("Mosswart").GetProperty("wuse").GetArrayLength(), 1, "the newly expanded row has its weapon");

        bot.P.SetDamageWeaponUseRows("[]");
        Check.False(bot.Rows().Any(r => r.TryGetProperty("wuse", out _)), "[] clears it");
        bot.P.SetDamageWeaponUseRows("[\"Rampager\"]");
        bot.P.SetDamageWeaponUseRows("{not json");
        Check.False(bot.Rows().Any(r => r.TryGetProperty("wuse", out _)), "bad JSON clears it");
        bot.P.SetDamageWeaponUseRows(null);
        Check.False(bot.Rows().Any(r => r.TryGetProperty("wuse", out _)), "null clears it");

        // A row asked for with no weapon recorded on it (a kill with no weapon known): an empty list,
        // which the drawer words as "nothing yet" (no "wuse" at all = an older plugin).
        bot.Store.RecordKill(0, Grievver, "Grievver", "Fire", 7, 3, 300);
        bot.P.SetDamageWeaponUseRows("[\"Grievver\", \"Rampager\"]");
        Check.Eq(RowOf("Grievver").GetProperty("wuse").GetArrayLength(), 0, "nothing used: an empty wuse");
        Check.Eq(RowOf("Rampager").GetProperty("wuse").GetArrayLength(), 3, "and two rows can be open at once");
    }
}
