# RynthAi first-run setup: user stories

## Who

A player new to RynthAi (often new to botting) who has just logged in a character. They know how
the character fights and what is in its pack, but not RynthAi's settings. They want it to hunt and
loot safely now and to tune it later in Settings.

## Stories

1. As a new player I want RynthAi to fight the way my character does (melee, missile or thrown, magic) so it uses the right skill.
2. As a new melee/missile/magic player I want to pick which of my weapons (or wands, bows, thrown weapons) it uses for now, from what I actually carry, so it doesn't pull out the wrong one.
3. As a new player I want to say how close a monster must be before it attacks, and how far the hunt looks for the next one, so it neither ignores monsters nor runs across the map. Melee: short. Missile and magic: longer.
4. As a new bow, crossbow or atlatl player I want arrows (quarrels, darts) made from the heads and shafts in my pack when I run low, so I don't stop shooting.
5. As a new player I want the healing kits and potions I carry used when my health, stamina or mana drop, and the ones I don't want left alone.
6. As a new player with buff magic I want to choose whether it buffs me.
7. As a new player I want to pick a loot profile, or none, so it picks up what I want.
8. As a new player who loots I want stackable loot stacked and loot moved into my side packs, so my main pack doesn't fill up.
9. As a new player who loots I want salvage bags combined as I salvage, so my pack doesn't fill with half-full bags. (What gets salvaged is the loot profile's Salvage rules.)
10. As a new player who loots I want the mana from loot I don't keep drained into empty mana stones, so my worn gear stays charged. (Charged stones refill worn gear on their own already.)
11. As a new player I want to see what it set before anything changes, and to skip the whole thing.
12. As a new player I want the result saved as my character's own settings profile, so my starting profile stays as it was and I can switch back to it.

Already handled by RynthAi, not by the setup: only looted items are salvaged or drained; rares
and retained items are refused by the game.

## Questions

Asked in this order, one per page. A question is skipped when it doesn't apply. Nothing changes
until Done; Skip only marks the setup as done (on the profile in use). It opens by itself once,
after login, on a character with neither the flag nor a profile of its own name; `/ra setup`
opens it any time.

| Question | Asked when | Settings it changes | Default |
|---|---|---|---|
| How do you fight? Melee / Missile or thrown / Magic | always | Monsters Default row PreferredDamage (Melee, Missile, War Magic, or Void Magic when only Void is trained) | the trained/specialized weapon or magic skill (specialized first, then the highest) |
| Which weapons (wands, bows or thrown) will you use? | you carry one of that kind | Items list: the ticked ones go first, unticked ones of that kind come off; other kinds and shields stay | the wielded one, else the first found |
| Attack monsters within N yd | always | MonsterRange | Melee 20, Missile 40, Magic 40 (a profile already changed keeps its value) |
| Hunt for monsters out to N yd | always | OutdoorHuntRange (Hunt Range) | Melee 40, Missile 60, Magic 60 |
| Make ammo from heads and shafts when low? | Missile, and a ticked bow, crossbow or atlatl | MakeAmmoWhenLow (Yes also turns EnableMissileCrafting on) | Yes |
| Use these kits and potions | you carry healing/stamina/mana kits or potions | Items Consumables list (ticked added, unticked removed); UsePotions off if every potion is unticked | all ticked (potions follow UsePotions) |
| Buff yourself? | Creature, Life or Item magic trained | EnableBuffing | the profile's (on) |
| Loot profile | loot profiles exist | the loot profile; EnableLooting on unless None | the profile's |
| While looting: stack items that stack | looting on | EnableAutostack | on |
| While looting: move loot into side packs | looting on | EnableAutocram | on |
| While looting: combine salvage bags | looting on | EnableCombineSalvage, CombineBagsDuringSalvage | on |
| While looting: drain loot into empty mana stones | looting on | EnableManaTapping | on |
| Here's what I set | always | Done: the profile in use is saved as a profile named after the character (replacing an older one of that name), the answers are applied to it and it is made the active profile; the starting profile is left as it was | |

Everything else stays at its default, for Settings later.
