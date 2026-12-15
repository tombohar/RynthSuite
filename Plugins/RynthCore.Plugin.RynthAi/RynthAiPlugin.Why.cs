using System;
using System.Linq;
using RynthCore.Loot;
using RynthCore.PluginCore;

namespace RynthCore.Plugin.RynthAi;

// "/ra why" about one monster: the decision of CombatManager.Resolver.cs, as chat lines.
public sealed partial class RynthAiPlugin
{
    /// <summary>/ra why: the idle/attack diagnosis, then what combat will do to its target (or the
    /// selected monster). /ra why &lt;monster name&gt;: only that monster's decision.</summary>
    private void HandleWhyCommand(string[] parts)
    {
        string name = parts.Length > 2 ? string.Join(" ", parts.Skip(2)).Trim().Trim('"').Trim() : "";
        if (name.Length == 0) HandleWhyCommand();
        if (_combatManager == null)
        {
            if (name.Length > 0) ReplyFail("[RynthAi] Combat manager not ready.");
            return;
        }
        MonsterDecision? decision = name.Length == 0 ? DecisionForTarget() : DecisionForName(name);
        if (decision == null)
        {
            ChatLine("[RynthAi] no target or selected monster: /ra why <monster name> explains one by name");
            return;
        }
        foreach (string line in decision.ChatLines()) ChatLine(line);
    }

    /// <summary>The monster combat is fighting, else the selected one (0 = neither).</summary>
    private int WhyTargetId()
    {
        int id = _combatManager?.activeTargetId ?? 0;
        if (id != 0) return id;
        int selected = unchecked((int)_currentTargetId);
        return selected != 0 && _objectCache?[selected] is { } wo && wo.ObjectClass == AcObjectClass.Monster
            ? selected : 0;
    }

    private MonsterDecision? DecisionForTarget() => _combatManager?.ResolveMonster(WhyTargetId());

    /// <summary>The decision for a monster named by the player: the target itself when it has that
    /// name, else by name and the wcid known for it (a monster in view, the Damage tab, the creature
    /// data; 0 = none), with no rule expression judged.</summary>
    internal MonsterDecision? DecisionForName(string name)
    {
        if (_combatManager == null) return null;
        int target = WhyTargetId();
        if (target != 0 && string.Equals(_objectCache?[target]?.Name, name, StringComparison.OrdinalIgnoreCase)
            && _combatManager.ResolveMonster(target) is { } live)
            return live;
        var (found, wcid) = FindMonsterByName(name);
        return _combatManager.ResolveMonster(found, wcid);
    }

    private (string Name, uint Wcid) FindMonsterByName(string name)
    {
        if (_objectCache != null && Host.HasGetObjectWcid)
            foreach (var wo in _objectCache.GetLandscapeObjects())
                if (wo.ObjectClass == AcObjectClass.Monster
                    && string.Equals(wo.Name, name, StringComparison.OrdinalIgnoreCase)
                    && Host.TryGetObjectWcid(unchecked((uint)wo.Id), out uint seen) && seen != 0)
                    return (wo.Name, seen);
        if (_creatureStore != null && _creatureStore.TryGetByName(name, out var profile) && profile != null && profile.Wcid != 0)
            return (profile.Name, profile.Wcid);
        var stored = _damageStore?.WcidsNamed(name);
        if (stored != null && stored.Count > 0)
        {
            uint wcid = stored.Min();
            string saved = DamageNameOf(wcid);
            return (saved.Length > 0 ? saved : name, wcid);
        }
        return (name, 0);
    }
}
