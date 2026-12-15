using System.IO;
using RynthCore.Plugin.RynthAi;
using RynthCore.RynthAiHostTests.Fakes;
using RynthCore.RynthAiTests.Harness;

namespace RynthCore.RynthAiHostTests.Tests;

// A DreamWeave Thread's hazards are its run's (2026-11-24, landblock 0x0199): a Thread reuses a dungeon's cells with each
// run's own contents, and nine corridor cells saved from an earlier run cut 0x0199 into pieces and left 19 monsters out of
// the walk's reach. Outside a Thread the store works as before; in one, nothing is loaded from it or saved to it, and what
// the run meets is avoided for the run only (WorldObjectCache.SaveHazards).
internal static class ThreadHazardTests
{
    private const uint Player = 0x50000D01;
    private const string RealmThread = "[REALM] id=0 inst=7841 eph=1 name=Base World";
    private const string RealmWorld = "[REALM] id=0 inst=0 eph=0 name=Base World";
    private const uint Landblock = 0x0199;
    private const uint SavedCell = 0x0199011B;   // a corridor cell saved by an earlier run
    private const uint RunCell = 0x01990126;     // a cell this run takes acid damage in
    private const uint ThreadCell = 0x0199012A;  // where the run puts you

    public static void Register(Runner r)
    {
        r.Add("thread hazards: outside a Thread a dungeon's saved hazards are loaded, and a new one is saved", OutsideAThread);
        r.Add("thread hazards: in a Thread none is loaded, and one the run meets is avoided but not saved", InAThread);
    }

    private static (WorldObjectCache Cache, string Folder, string OldFolder) Rig()
    {
        FakeHost.Reset();
        ServerPolicy.Forget();
        var host = FakeHost.Create(Player);
        string folder = Path.Combine(Program.TempRoot, "hazards-" + System.Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string old = DungeonHazardStore.Folder;
        DungeonHazardStore.Folder = folder;
        File.WriteAllText(Path.Combine(folder, $"{Landblock:X4}.txt"), $"0x{SavedCell:X8}\n");
        return (new WorldObjectCache(host), folder, old);
    }

    private static void OutsideAThread()
    {
        var (cache, folder, old) = Rig();
        try
        {
            cache.SeedHazardsFromStore(Landblock);
            Check.True(cache.IsHazardCell(SavedCell), "the saved corridor cell is a hazard outside a Thread");
            Check.True(cache.RegisterDamageHazardCell(RunCell, "acid"), "damage in a cell makes it a hazard");
            Check.True(DungeonHazardStore.Load(Landblock).Contains(RunCell), "and it is saved for the next visit");
        }
        finally { DungeonHazardStore.Folder = old; ServerPolicy.Forget(); }
    }

    private static void InAThread()
    {
        var (cache, folder, old) = Rig();
        try
        {
            Check.True(ServerPolicy.NoteChat(RealmThread, ThreadCell), "the eph=1 line starts a run");
            Check.True(ServerPolicy.Run != null && !WorldObjectCache.SaveHazards, "in a Thread hazards aren't saved");
            cache.SeedHazardsFromStore(Landblock);
            Check.False(cache.IsHazardCell(SavedCell), "an earlier run's saved cell isn't loaded in a Thread");
            Check.True(cache.RegisterDamageHazardCell(RunCell, "acid"), "this run's acid cell is a hazard");
            Check.True(cache.IsHazardCell(RunCell), "and is avoided while the run lasts");
            Check.False(DungeonHazardStore.Load(Landblock).Contains(RunCell), "but it isn't saved for the next run");
            Check.True(ServerPolicy.NoteChat(RealmWorld, 0x00070154), "the eph=0 line ends the run");
            cache.ClearAllLiveHazards();   // what RynthAiPlugin.NoteServerPolicyChat does as the run starts or ends
            cache.SeedHazardsFromStore(Landblock);
            Check.True(cache.IsHazardCell(SavedCell) && !cache.IsHazardCell(RunCell),
                "out of the Thread the saved cells are back and the run's own is gone");
        }
        finally { DungeonHazardStore.Folder = old; ServerPolicy.Forget(); }
    }
}
