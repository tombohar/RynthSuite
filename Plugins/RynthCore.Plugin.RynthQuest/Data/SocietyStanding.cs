// The player's society, as RynthOracle reads it off the character (its ints 287-289) and sends it with "run".
// RynthQuest only needs the name: society quests list all three factions' people, forts and strongholds, and a
// run walks the player's own (SocietyQuestResolve).
namespace RynthCore.Plugin.RynthQuest.Data;

internal readonly struct SocietyStanding
{
    public const string CelestialHand = "Celestial Hand";
    public const string EldrytchWeb = "Eldrytch Web";
    public const string RadiantBlood = "Radiant Blood";

    private readonly string? _name;

    /// <summary>The society by name; anything but the three societies' names is none.</summary>
    public SocietyStanding(string? name)
    {
        string n = (name ?? "").Trim();
        _name = n.Equals(CelestialHand, System.StringComparison.OrdinalIgnoreCase) ? CelestialHand
            : n.Equals(EldrytchWeb, System.StringComparison.OrdinalIgnoreCase) ? EldrytchWeb
            : n.Equals(RadiantBlood, System.StringComparison.OrdinalIgnoreCase) ? RadiantBlood
            : null;
    }

    /// <summary>"Celestial Hand", "Eldrytch Web", "Radiant Blood", or "None".</summary>
    public string SocietyName => _name ?? "None";

    public bool IsMember => _name != null;
}
