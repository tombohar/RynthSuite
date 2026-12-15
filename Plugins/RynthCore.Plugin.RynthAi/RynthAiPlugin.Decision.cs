using System;
using System.Collections.Generic;

namespace RynthCore.Plugin.RynthAi;

// The panel's side of the monster resolver (RynthPluginGetMonsterDecisionJson): the panel asks from
// its own thread, the tick works the decision out, as combat's state is only read there. The panel's
// pick edits (RynthAiPlugin.Picks.cs) go through the same mailbox, as the rules are only changed there.
public sealed partial class RynthAiPlugin
{
    private readonly MonsterRuleNameCache _rowRules = new();
    private readonly MonsterDecisionMailbox _decisionBox = new();

    /// <summary>The export's answer: the latest decision for this monster, or {"pending":true} until
    /// the tick has made one. Any thread.</summary>
    public string AskMonsterDecision(uint wcid, string name) => _decisionBox.Ask(wcid, name ?? "", Environment.TickCount64);

    /// <summary>The tick: answer what the panel is asking about.</summary>
    internal void AnswerMonsterDecision()
    {
        long now = Environment.TickCount64;
        if (!_decisionBox.Due(now, out var wanted)) return;
        _decisionBox.Answer(wanted, DecisionForRow(wanted.Wcid, wanted.Name)?.ToJson() ?? "{}", now);
    }

    /// <summary>The decision for a damage row: the live one when combat's current target is of that
    /// kind or name, else by name and wcid.</summary>
    internal MonsterDecision? DecisionForRow(uint wcid, string name)
    {
        if (_combatManager == null) return null;
        int target = _combatManager.activeTargetId;
        if (target != 0 && _combatManager.ResolveMonster(target) is { } live
            && ((wcid != 0 && live.Wcid == wcid) || (name.Length > 0 && live.Name.Equals(name, StringComparison.OrdinalIgnoreCase))))
            return live;
        if (name.Length == 0) name = DamageNameOf(wcid);
        if (wcid == 0) (name, wcid) = FindMonsterByName(name);
        return name.Length == 0 && wcid == 0 ? null : _combatManager.ResolveMonster(name, wcid);
    }
}

/// <summary>
/// What passes between the panel's thread and the tick: one question and its latest answer, and the
/// edits waiting to be made. A question is worked on while the panel keeps asking
/// (<see cref="WantedMs"/>), at most every <see cref="FreshMs"/>.
/// </summary>
internal sealed class MonsterDecisionMailbox
{
    internal const long FreshMs = 1000, WantedMs = 3000, ShownMs = 5000;

    private readonly object _gate = new();
    private readonly Queue<Action> _edits = new();
    private (uint Wcid, string Name) _wanted, _answered;
    private long _askedAt, _answeredAt;
    private bool _asked;
    private string _json = "";

    public string Ask(uint wcid, string name, long now)
    {
        lock (_gate)
        {
            _wanted = (wcid, name);
            _askedAt = now;
            _asked = true;
            return _json.Length > 0 && _answered == _wanted && now - _answeredAt <= ShownMs
                ? _json
                : $"{{\"wcid\":{wcid},\"pending\":true}}";
        }
    }

    public bool Due(long now, out (uint Wcid, string Name) wanted)
    {
        lock (_gate)
        {
            wanted = _wanted;
            return _asked && now - _askedAt <= WantedMs
                && (_json.Length == 0 || _answered != _wanted || now - _answeredAt >= FreshMs);
        }
    }

    public void Post(Action edit)
    {
        lock (_gate) _edits.Enqueue(edit);
    }

    /// <summary>The oldest edit waiting, taken off the queue; null = none.</summary>
    public Action? NextEdit()
    {
        lock (_gate) return _edits.Count > 0 ? _edits.Dequeue() : null;
    }

    public void DropEdits()
    {
        lock (_gate) _edits.Clear();
    }

    /// <summary>What was answered may be out of date: work it out again at the next tick (the old
    /// answer is shown until then).</summary>
    public void Expire(long now)
    {
        lock (_gate) _answeredAt = Math.Min(_answeredAt, now - FreshMs);
    }

    public void Answer((uint Wcid, string Name) wanted, string json, long now)
    {
        lock (_gate)
        {
            _answered = wanted;
            _json = json;
            _answeredAt = now;
        }
    }
}
