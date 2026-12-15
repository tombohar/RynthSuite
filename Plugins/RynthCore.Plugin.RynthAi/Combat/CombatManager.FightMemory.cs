using System;
using System.Collections.Generic;

namespace RynthCore.Plugin.RynthAi;

/// <summary>
/// The cast count and damage of a fight broken off with the monster alive, kept by its object id.
/// Targeting the same object again (a priority switch, a wall in the way, a predicted kill that
/// didn't happen) carries on from them, so the casts-to-kill and HP learned at its death are the
/// whole fight's and the kill-shot predictor knows what has already gone into it. Any other object
/// starts at zero. A tally is dropped when the object is deleted (it died, or left range), when its
/// kill is confirmed, after <see cref="KeptFightMs"/>, on a new character, and when the object on
/// that id isn't the monster it was (name or wcid), reads dead, or has all its health back.
/// </summary>
public partial class CombatManager
{
    /// <summary>How long a broken-off fight's tally is good for: monsters regain health.</summary>
    internal const double KeptFightMs = 60_000;

    private readonly record struct KeptFight(int Casts, double Damage, uint Wcid, string Name, string? Summon, DateTime At);

    private readonly Dictionary<int, KeptFight> _keptFights = new();
    private readonly List<int> _keptFightsOld = new();

    /// <summary>How many of <see cref="_fightCastCount"/> came with a resumed fight. What asks whether
    /// the target has been attacked since it was targeted looks only at the casts above this.</summary>
    private int _fightCastsCarried;

    /// <summary>Casts (or landed attacks) at the fight target since it was last targeted.</summary>
    private int CastsSinceTargeted => _fightCastCount - _fightCastsCarried;

    /// <summary>The fight target's object was deleted while it was still the fight (its counts stay for a
    /// kill notice that follows, but aren't kept for the id).</summary>
    private bool _fightTargetDeleted;

    /// <summary>Put the current fight's tally aside, before it is cleared.</summary>
    private void KeepFight()
    {
        if (_fightTargetId == 0 || _fightTargetDeleted || (_fightCastCount <= 0 && _fightDamage <= 0)) return;
        DateTime now = TargetClock();
        _keptFightsOld.Clear();
        foreach (var kv in _keptFights)
            if ((now - kv.Value.At).TotalMilliseconds > KeptFightMs) _keptFightsOld.Add(kv.Key);
        foreach (int id in _keptFightsOld) _keptFights.Remove(id);
        _keptFights[_fightTargetId] = new KeptFight(_fightCastCount, _fightDamage, _fightTargetWcid, _fightTargetName, _fightSummon, now);
    }

    /// <summary>Take up <paramref name="targetId"/>'s earlier tally in the fight just begun, when it is still its own.</summary>
    private void ResumeFight(int targetId)
    {
        if (!_keptFights.Remove(targetId, out KeptFight kept)) return;
        if ((TargetClock() - kept.At).TotalMilliseconds > KeptFightMs) return;
        if (kept.Wcid != _fightTargetWcid) return;
        if (kept.Name.Length > 0 && _fightTargetName.Length > 0
            && !kept.Name.Equals(_fightTargetName, StringComparison.OrdinalIgnoreCase)) return;
        float health = _worldFilter.GetHealthRatio(targetId);
        if (health == 0f) return;                                                                   // dead
        if (kept.Damage > 0 && health >= 0.999f && !_worldFilter.IsHealthEstimated(targetId)) return;   // healed: a new fight
        _fightCastCount = _fightCastsCarried = kept.Casts;
        _fightDamage = kept.Damage;
        _fightSummon ??= kept.Summon;   // its damage isn't counted: the total still reads low
        if (_fightTargetName.Length == 0) _fightTargetName = kept.Name;
    }

    private void ForgetFight(int targetId) => _keptFights.Remove(targetId);

    /// <summary>Test seam: the fight target's cast count and damage tally.</summary>
    internal (int Casts, double Damage) FightTallyForTest => (_fightCastCount, _fightDamage);
}
