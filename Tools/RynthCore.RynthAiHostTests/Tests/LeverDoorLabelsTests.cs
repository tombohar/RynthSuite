using System;
using System.IO;
using RynthCore.Plugin.RynthAi.LegacyUi;
using RynthCore.RynthAiTests.Harness;

namespace RynthCore.RynthAiHostTests.Tests;

internal static class LeverDoorLabelsTests
{
    public static void Register(Runner r) => r.Add("lever door labels: D1.. for a dungeon's lever doors, L1.. for their levers, the same number", Labels);

    private static void Labels()
    {
        string file = Path.Combine(Path.GetTempPath(), "lever-doors-test-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(file, """
        {"doors":{
          "7587300A":{"name":"Door","cell":"5873015E","x":200,"y":-104.75,"z":0,"levers":[{"id":"7587300B","kind":"lever","cell":"58730163","x":217.59,"y":-120,"z":-0.026}]},
          "75873001":{"name":"Door","cell":"58730105","x":20,"y":-105.25,"z":0,"levers":[{"id":"75873000","kind":"lever","cell":"58730100","x":2.41,"y":-90,"z":-0.026}]},
          "75873007":{"name":"Door","cell":"58730125","x":80,"y":-35.25,"z":0,"levers":[{"id":"75873002","kind":"plate","cell":"58730118","x":62.41,"y":-20,"z":0},{"id":"75873003","kind":"lever","cell":"58730119","x":63,"y":-20,"z":0}]},
          "75873009":{"name":"Door","cell":"5873013B","x":140,"y":-34.75,"z":0,"levers":[]},
          "70015008":{"name":"Door","cell":"00150105","x":1,"y":2,"z":0,"levers":[{"id":"70015001","kind":"lever","cell":"00150105","x":3,"y":4,"z":0}]}
        }}
        """);
        try
        {
            LeverDoorLabels.FileOverride = file;
            LeverDoorLabels.Reset();
            Check.Eq(LeverDoorLabels.DoorLabel(0x5873, 0x75873001), "D1", "the lowest door id is D1");
            Check.Eq(LeverDoorLabels.DoorLabel(0x5873, 0x75873007), "D2", "the next is D2 (a door with no lever is not numbered)");
            Check.Eq(LeverDoorLabels.DoorLabel(0x5873, 0x7587300A), "D3", "and D3");
            Check.Eq(LeverDoorLabels.DoorLabel(0x5873, 0x75873009), "", "a door with no lever has no label");
            Check.Eq(LeverDoorLabels.DoorLabel(0x5873, 0x70015008), "", "another dungeon's door isn't this one's");
            var spots = LeverDoorLabels.Spots(0x5873);
            string L(uint id) { foreach (var s in spots) if (s.Id == id) return s.Label; return "-"; }
            Check.Eq(L(0x75873000), "L1", "the lever for D1 is L1");
            Check.Eq(L(0x75873002), "P2", "a plate for D2 is P2");
            Check.Eq(L(0x75873003), "L2", "a lever for D2 is L2");
            Check.Eq(L(0x7587300B), "L3", "the lever for D3 is L3");
            Check.Eq(spots.Count, 3 + 4, "3 doors and 4 levers");
            Check.Eq(L(0x70015001), "-", "another dungeon's lever isn't listed");
        }
        finally { LeverDoorLabels.FileOverride = null; LeverDoorLabels.Reset(); try { File.Delete(file); } catch { } }
    }
}
