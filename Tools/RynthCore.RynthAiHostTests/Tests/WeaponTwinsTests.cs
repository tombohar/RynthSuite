using System.Collections.Generic;
using RynthCore.Plugin.RynthAi;
using RynthCore.RynthAiTests.Harness;

namespace RynthCore.RynthAiHostTests.Tests;

// Two listed weapons with one name ("Olthoi Voidclaw" twice) read apart in the weapon pickers.
internal static class WeaponTwinsTests
{
    public static void Register(Runner r)
    {
        r.Add("weapon twins: unique names untouched, twins tagged by what differs", Differing);
        r.Add("weapon twins: nothing of its own falls back to id digits", Fallback);
    }

    private static WeaponTwins.Entry E(int id, string name, params string[] facts) => new(id, name, facts);

    private static void Differing()
    {
        var n = WeaponTwins.Names(new List<WeaponTwins.Entry>
        {
            E(1, "Olthoi Voidclaw", "in hand", "CS", "Tinks 4", "152-236", "0.35v"),
            E(2, "Olthoi Voidclaw", "CS", "Tinks 2", "140-210", "0.35v"),
            E(3, "Silver Wand (Fire)", "Tinks 1"),
        });
        Check.Eq(n[1], "Olthoi Voidclaw - in hand, Tinks 4", "wielded twin: in hand, then its first own field");
        Check.Eq(n[2], "Olthoi Voidclaw - Tinks 2, 140-210", "the other: its own fields, shared ones left out");
        Check.Eq(n[3], "Silver Wand (Fire)", "a unique name stays as it is");
    }

    private static void Fallback()
    {
        var copies = WeaponTwins.Names(new List<WeaponTwins.Entry>
        {
            E(0x50001A2B, "Bow", "Tinks 3"),
            E(0x50003C4D, "Bow", "Tinks 3"),
        });
        Check.Eq(copies[0x50001A2B], "Bow - #1A2B", "true copies: id digits");
        Check.Eq(copies[0x50003C4D], "Bow - #3C4D", "true copies: id digits");

        var n = WeaponTwins.Names(new List<WeaponTwins.Entry>
        {
            E(0x50001A2B, "Bow", "Tinks 3"),
            E(0x50003C4D, "Bow", "Tinks 3"),
            E(0x50005E6F, "bow"),
        });
        Check.Eq(n[0x50001A2B], "Bow - Tinks 3 #1A2B", "a field one twin lacks stays, digits added where two still match");
        Check.Eq(n[0x50005E6F], "bow - #5E6F", "nothing read (not carried): id digits; names match case-blind");
    }
}
