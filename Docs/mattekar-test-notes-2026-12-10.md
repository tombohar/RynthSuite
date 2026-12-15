# RynthHost on Mattekar: test notes, 2026-12-10

Work in progress, not a pull request. Tested on Project ACX (ACE) with Mattekar 2026.12.10.4 and RynthHost ad96f11.
Branches, both off `rynthhost`:

- RynthCore `acx/items-monsters`: Items and Monsters windows in rynth-host; the Weapon Swaps Per Minute row.
- RynthSuite `acx/mattekar-fixes`: everything else below.

Tested in game: attacking, weapon swaps, a patrol, the Items window. "Not confirmed" marks what wasn't.

## Where we're headed

Our #1 priority is making RynthAi simpler for a new player. These are plans: nothing here is built, and we'd like your view
before we start, since it changes things for every Rynth user.

1. **Quiet until Run.** Nothing acts on its own until the player presses Run: no chest looting, salvage combining, mana
   tapping or auto cram with the macro off. The player turns on what they want.
2. **First-run setup** (work in progress, target 2026-12-15). The first time RynthAi starts on a character it asks a few
   questions (how you fight, buffs on or off, which loot profile) and sets common defaults from the answers. Everything
   stays adjustable in Settings afterwards.
3. **Safety.** Never loot a player's own storage.

Along the way: the patrol corners (below, 2), then the rest of "Not fixed". Later, one-click setup, so nobody has to match
a RynthHost with a RynthAi and start them in the right order.

## Fixed on these branches

| What | Why | Change |
|---|---|---|
| Items and Monsters opened placeholders | Not linked into HostUi | `ItemsFace`, `DamageFace` and `DamageDetailFace` linked; AdapterTests draws them |
| Never attacked with thrown weapons that don't stack | Counted as a launcher with no ammo | `MissileAmmo.IsThrown`; an AmmoType no ammo has is ignored (our server sends 0x200 on appraisal) |
| Nothing in the log said why it held an attack | Skip reasons were only recorded | `[CombatHold]` after 4 s with a target and no attack |
| Wrong element kept among many kinds of monster | 4 swaps a minute, fixed | Weapon Swaps Per Minute (default 4, 0 = no limit) |
| Healed forever, doing nothing else | Our kits have no use-on-target flag; used on the player, Mattekar refuses | A kit whose Usable names no target takes a plain use. Each still waits 2 s for an answer it doesn't recognise |
| Patrol ran at a wall | See "Patrol corners" | Stuck within 4 yd of a patrol waypoint, it passes it. Not confirmed |
| Open Doors said nothing when it skipped a door | | Logs what the nearest one reads as |

## Not fixed

1. **Looted the player's own storage with the macro off.** LootChestsMacroOff is on by default, and with no loot profile the
   built-in "Rare (always kept)" rule still matched. House storage is already skipped; ours isn't house storage. We'd like
   nothing automatic on by default before Run is pressed.
2. **Patrol corners.** `room-middle-cell` aims at a cell's centre. In a corner corridor cell (environment 0x0D0000EE, e.g.
   0x00C7037A and 0x00C703A8 in Crystalline) the hall cuts across one corner and the centre is in solid rock behind the
   diagonal wall. It stops 2.8 m short every time. The middle of the cell's floor polygons would be right.
3. **Reconnecting mid-dungeon can lose an object.** After a rynth-host restart (Mattekar's replay) Open Doors never saw a door
   it had opened before, and ran into it. A relog fixed it. Mattekar's replay log or the host: not known which.
4. Combine Salvage without the panel never merges over RynthLink (54 tries) and keeps retrying.
5. ManaStone keeps identifying stones: "its charge can't be read".
6. The dashboard's FPS is rynth-host's panel rate (about 25), not the game's.
7. A monster missing from the weakness table "learns" the first weapon used on it as its best and never tries another.
8. The installed RynthAi (API 100) doesn't load in the public rynth-host (API 92): "Init returned 10".
