using System;

namespace RynthCore.Plugin.RynthAi;

/// <summary>
/// Combat with no weapon to wield while a caster is in hand (2026-11-29). Pure: the caller passes the
/// times (ms) and says when a stance request went out.
///
/// When the Items list gives no weapon for a monster (and no wand either, or the character can't fight
/// with magic), combat fights unarmed: from peace it asks for Melee mode. With a caster wielded the
/// server refuses that every time ("cannot enter melee mode with a wand out"). After a power loss a
/// character's settings fell back to a Default profile with no melee weapon listed: it stood in peace
/// with its staff, asked for Melee every ~2 s (the stance backoff restarts with every new target) and
/// was killed. The request can't work while the caster stays in hand, so now:
///   - it is said once in chat (<see cref="ShouldTell"/>: once per episode, and not again within
///     <see cref="TellAgainMs"/> if the state comes back), naming the monster and that the profile's
///     Items list has no weapon for it;
///   - Melee is asked for again only after <see cref="FirstRetryMs"/>, doubling up to
///     <see cref="MaxRetryMs"/> (a stale read of the hand, or a caster put away by hand, still gets
///     its chance), across targets.
/// An episode ends (<see cref="Clear"/>) when a weapon is chosen, the caster is out of the hand, the
/// character is in a combat mode, or the Items list changes (another profile).
/// Nothing else changes: no switch to magic is made here (combat already uses a listed wand when the
/// character can fight with magic, CombatManager.FindWandInItems), and no setting turns it off.
/// </summary>
internal sealed class CasterBlocksUnarmed
{
    public const long FirstRetryMs = 15_000;
    public const long MaxRetryMs = 60_000;
    public const long TellAgainMs = 10 * 60_000;

    private bool _active;
    private int _sends;
    private long _nextSendAt;
    private bool _toldThisEpisode;
    private long _lastToldAt = long.MinValue;
    private object? _list, _toldList;
    private int _listCount, _toldCount;

    /// <summary>In the state now (a stance request is being held back).</summary>
    public bool Active => _active;

    /// <summary>Stance requests sent in this episode.</summary>
    public int Sends => _sends;

    /// <summary>When the next stance request may go out (ms), while <see cref="Active"/>.</summary>
    public long NextSendAt => _nextSendAt;

    /// <summary>
    /// The state holds at <paramref name="nowMs"/> for the Items list <paramref name="list"/> (its
    /// reference and count: another profile, or an item added, starts over). Begins an episode if
    /// none is running.
    /// </summary>
    public void Note(long nowMs, object? list, int listCount)
    {
        if (_active && (!ReferenceEquals(list, _list) || listCount != _listCount)) Clear();
        if (_active) return;
        _active = true;
        _sends = 0;
        _nextSendAt = nowMs;   // the first request goes at once, as before
        _toldThisEpisode = false;
        _list = list;
        _listCount = listCount;
    }

    /// <summary>A stance request may go out now.</summary>
    public bool Due(long nowMs) => _active && nowMs >= _nextSendAt;

    /// <summary>The delay after the <paramref name="sends"/>th request: the first goes at once, then 15 s, 30 s, 60 s, 60 s...</summary>
    public static long DelayAfter(int sends) =>
        sends <= 0 ? 0 : Math.Min(MaxRetryMs, FirstRetryMs << Math.Min(sends - 1, 8));

    /// <summary>A stance request went out at <paramref name="nowMs"/>; returns the ms until the next one.</summary>
    public long Sent(long nowMs)
    {
        _sends++;
        long delay = DelayAfter(_sends);
        _nextSendAt = nowMs + delay;
        return delay;
    }

    /// <summary>
    /// True once per episode: say it in chat now. Not again within <see cref="TellAgainMs"/> of the
    /// last time for the same Items list (a hand read that flickers can't repeat it); another list
    /// (another profile, an item added) is said at once.
    /// </summary>
    public bool ShouldTell(long nowMs)
    {
        if (!_active || _toldThisEpisode) return false;
        _toldThisEpisode = true;
        bool sameList = ReferenceEquals(_list, _toldList) && _listCount == _toldCount;
        if (_lastToldAt != long.MinValue && sameList && nowMs - _lastToldAt < TellAgainMs) return false;
        _lastToldAt = nowMs;
        _toldList = _list;
        _toldCount = _listCount;
        return true;
    }

    /// <summary>The episode is over (a weapon, no caster in hand, a combat mode, another list).</summary>
    public void Clear()
    {
        _active = false;
        _sends = 0;
        _nextSendAt = 0;
        _toldThisEpisode = false;
        _list = null;
        _listCount = 0;
    }
}
