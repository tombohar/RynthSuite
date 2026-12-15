// ============================================================================
//  RynthAi - MonsterStats/CombatTotals.cs
//  Every monster together, since the plugin started: the same counts as
//  MonsterCombatStats, with melee and missile apart, for scripts to read
//  (ramonsterstats[]) and take differences of. The DreamWeave Threads script
//  (2026-11-25, Tom: "Average melee evade/magic resist/missile evade for both
//  the player and monsters per run") reads them at a run's start and end.
//
//    You at them   melee swings = hits + their evades; missile shots the same;
//                  spells that reached them = landed + resisted + no effect.
//    Them at you   melee attacks = hits + your evades; missile attacks the
//                  same; spells that reached you = landed + resisted + no effect.
//
//  Only goes up, and never drops a monster (MonsterCombatStats keeps 400 kinds
//  and drops the oldest), so a later reading minus an earlier one is the
//  combat between them. Gen changes when the counts start over (a plugin load,
//  /ra mstats reset): a reader that sees a new Gen starts its own counting over.
//  Pure: the plugin says whether an attack was a missile one.
// ============================================================================
using System;
using System.Globalization;
using System.Text;

namespace RynthCore.Plugin.RynthAi.MonsterStats;

internal sealed class CombatTotals
{
    // You at them
    public int MeleeHits, MeleeEvaded, MissileHits, MissileEvaded, SpellsLanded, SpellsResisted, SpellsNoEffect, Kills;
    public long DamageDealt;
    // Them at you
    public int MeleeHitsTaken, MeleeYouEvaded, MissileHitsTaken, MissileYouEvaded, SpellsTaken, SpellsYouResisted, SpellsNoEffectOnYou;
    public long DamageTaken;

    /// <summary>Which counting this is: changes when the counts start over.</summary>
    public long Gen { get; private set; }

    /// <summary>Goes up on every change.</summary>
    public int Version { get; private set; }

    public CombatTotals(long gen) { Gen = gen; }

    /// <summary>A melee or missile attack, either way (CombatEvents). <paramref name="missile"/>: yours by your combat
    /// mode, theirs by the attacker (RynthAiPlugin.AttackerIsMissile).</summary>
    public void OnPhysical(PhysicalEvent kind, bool missile, int damage)
    {
        int dmg = Math.Max(0, damage);
        switch (kind)
        {
            case PhysicalEvent.YouHit:
                if (missile) MissileHits++; else MeleeHits++;
                DamageDealt += dmg;
                break;
            case PhysicalEvent.ItEvaded:
                if (missile) MissileEvaded++; else MeleeEvaded++;
                break;
            case PhysicalEvent.ItHit:
                if (missile) MissileHitsTaken++; else MeleeHitsTaken++;
                DamageTaken += dmg;
                break;
            case PhysicalEvent.YouEvaded:
                if (missile) MissileYouEvaded++; else MeleeYouEvaded++;
                break;
        }
        Version++;
    }

    /// <summary>A spell line (CombatLines), either way.</summary>
    public void OnSpell(CombatLine line)
    {
        int dmg = Math.Max(0, line.Damage);
        if (line.ByYou)
        {
            switch (line.Outcome)
            {
                case SpellOutcome.Landed: SpellsLanded++; DamageDealt += dmg; break;
                case SpellOutcome.Resisted: SpellsResisted++; break;
                case SpellOutcome.NoEffect: SpellsNoEffect++; break;
            }
        }
        else
        {
            switch (line.Outcome)
            {
                case SpellOutcome.Landed: SpellsTaken++; DamageTaken += dmg; break;
                case SpellOutcome.Resisted: SpellsYouResisted++; break;
                case SpellOutcome.NoEffect: SpellsNoEffectOnYou++; break;
            }
        }
        Version++;
    }

    /// <summary>A kill credited to a monster (MonsterCombatStats.OnKill): the killing blow sent no hit, so it counts as one
    /// (melee or missile by <paramref name="missile"/>) or as a landed spell, as MonsterCombatStats counts it.</summary>
    public void OnKill(KillBlow blow, bool missile)
    {
        Kills++;
        if (blow == KillBlow.Physical) { if (missile) MissileHits++; else MeleeHits++; }
        else if (blow == KillBlow.Spell) SpellsLanded++;
        Version++;
    }

    /// <summary>Starts over, as a new counting.</summary>
    public void Reset(long gen)
    {
        MeleeHits = MeleeEvaded = MissileHits = MissileEvaded = SpellsLanded = SpellsResisted = SpellsNoEffect = Kills = 0;
        MeleeHitsTaken = MeleeYouEvaded = MissileHitsTaken = MissileYouEvaded = SpellsTaken = SpellsYouResisted = SpellsNoEffectOnYou = 0;
        DamageDealt = DamageTaken = 0;
        Gen = gen > Gen ? gen : Gen + 1;   // always a new one
        Version++;
    }

    /// <summary>
    /// ramonsterstats[]: {"gen":..,"you":{"meleeHits","meleeEvaded","missileHits","missileEvaded","spellsLanded",
    /// "spellsResisted","spellsNoEffect","kills","damage"},"them":{"meleeHits","meleeEvaded","missileHits",
    /// "missileEvaded","spellsLanded","spellsResisted","spellsNoEffect","damage"}}. "you" is your attacks at them
    /// ("meleeEvaded": they evaded you); "them" is theirs at you ("meleeEvaded": you evaded them).
    /// </summary>
    public string ToJson()
    {
        var c = CultureInfo.InvariantCulture;
        var sb = new StringBuilder(400);
        sb.Append("{\"gen\":").Append(Gen.ToString(c));
        sb.Append(",\"you\":{\"meleeHits\":").Append(MeleeHits.ToString(c))
          .Append(",\"meleeEvaded\":").Append(MeleeEvaded.ToString(c))
          .Append(",\"missileHits\":").Append(MissileHits.ToString(c))
          .Append(",\"missileEvaded\":").Append(MissileEvaded.ToString(c))
          .Append(",\"spellsLanded\":").Append(SpellsLanded.ToString(c))
          .Append(",\"spellsResisted\":").Append(SpellsResisted.ToString(c))
          .Append(",\"spellsNoEffect\":").Append(SpellsNoEffect.ToString(c))
          .Append(",\"kills\":").Append(Kills.ToString(c))
          .Append(",\"damage\":").Append(DamageDealt.ToString(c)).Append('}');
        sb.Append(",\"them\":{\"meleeHits\":").Append(MeleeHitsTaken.ToString(c))
          .Append(",\"meleeEvaded\":").Append(MeleeYouEvaded.ToString(c))
          .Append(",\"missileHits\":").Append(MissileHitsTaken.ToString(c))
          .Append(",\"missileEvaded\":").Append(MissileYouEvaded.ToString(c))
          .Append(",\"spellsLanded\":").Append(SpellsTaken.ToString(c))
          .Append(",\"spellsResisted\":").Append(SpellsYouResisted.ToString(c))
          .Append(",\"spellsNoEffect\":").Append(SpellsNoEffectOnYou.ToString(c))
          .Append(",\"damage\":").Append(DamageTaken.ToString(c)).Append("}}");
        return sb.ToString();
    }
}
