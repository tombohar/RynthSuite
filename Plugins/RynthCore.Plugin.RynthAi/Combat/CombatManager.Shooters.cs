// ============================================================================
//  RynthSuite - Combat/CombatManager.Shooters.cs
//  Shooters first (the owner, 2026-12-05: "Can we tell if a monster has a
//  thrown weapon equipped or is using missile weapons? It would be really good
//  if we can target them first").
//
//  A monster shoots only while it holds a missile weapon (a bow, crossbow,
//  atlatl or thrown weapons; ACE Monster_Missile.IsRanged), and the server
//  sends a creature's wielded weapons to the client with their wielder and
//  slot, so the client knows who holds one (WorldObjectCache.HoldsMissileWeapon).
//
//  With the ShootersFirst setting on, they are a tier inside the monster-rule
//  Priority: among the monsters of the top Priority (inside Monster Range when
//  any is), only the ones holding a missile weapon are candidates while any
//  is, ranked by the Targeting setting as usual. A higher Priority still comes
//  first. The incumbent follows the Priority rule: with Target Lock on the lock
//  holds until the target dies or leaves Monster Range (a shooter is picked
//  next); off, a shooter takes over at once. Off by default.
// ============================================================================

using System.Collections.Generic;

namespace RynthCore.Plugin.RynthAi;

public partial class CombatManager
{
    /// <summary>This tick's scanned monsters that hold a missile weapon (filled with ShootersFirst on).</summary>
    private readonly HashSet<int> _shootersThisTick = new();

    /// <summary>
    /// Fills <see cref="_shootersThisTick"/> from the scan and says whether a shooter is in the tier that may be
    /// picked (<paramref name="topPriority"/>, inside Monster Range when <paramref name="anyInRange"/>).
    /// False with ShootersFirst off.
    /// </summary>
    private bool NoteShooters(int topPriority, bool anyInRange, double acquireRange)
    {
        _shootersThisTick.Clear();
        if (!_settings.ShootersFirst) return false;
        bool inTier = false;
        foreach (var c in _scannedTargets)
        {
            if (!_worldFilter.HoldsMissileWeapon(c.Id)) continue;
            _shootersThisTick.Add(c.Id);
            if (PriorityOf(c.Id) >= topPriority && (!anyInRange || c.Distance <= acquireRange)) inTier = true;
        }
        return inTier;
    }

    /// <summary>The monster holds a missile weapon: this tick's scan, else the client's state (an incumbent
    /// briefly out of the scan).</summary>
    private bool IsShooter(int id) => id != 0 && (_shootersThisTick.Contains(id) || _worldFilter.HoldsMissileWeapon(id));
}
