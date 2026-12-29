# Player Downed animation in game

Objective: show the approved Downed art (Enter, Idle, Move, Recover) while the existing Downed state is active.
Branch: `New-Testing` (no commits without explicit authorization). No HacknPlan item was named; the owning row is
"Downed pose" in `Project Grimhold/Docs/Architecture/DownedAndReviveArchitecture.md` (sections 9 and 18).
Test runner: Unity EditMode through the open Editor (`unity command test run`).

Requests (user): "ok faltaria conectar con la logica"; "no olvides configurar los normal maps".
Out of scope: gameplay rules, new networked state, the reviver's "Revive pose", weapons while Downed (already hidden).

## Specs

- S1. The approved sheets (`ArtSource/DownedStates/png`) are imported unchanged for Base and the six Sets. The default
  outfit, worn when no armor is equipped, gets the same plan (Body and Legs), or an unarmored player would undress.
- S2. Every Base and Set sheet has its `_NormalMap`; where the art turns a part, the normal vectors turn with it. The default
  outfit has no normal maps in any shipped clip and stays consistent with that.
- S3. Each clip exists for the body and both hands, six facings, with the approved frame times and loop flags.
- S4. Active -> Downed plays Enter, then Idle or Move by the replicated movement; Downed -> Active plays Recover, then
  Idle or Movement. Body and both hand layers stay on the same step.
- S5. Downed -> definitive Defeat never plays Recover. The defeated pose keeps its current look.
- S6. A peer that first observes an avatar already Downed (late join, restore, re-enable) shows Idle or Move, not Enter.
- S7. While Downed nothing else poses the character: attack, knockback, aim stance, consumption and held-weapon hand pins are
  ignored, and nothing pending fires after the recovery.
- S8. Recover is presentation only: an attack, defense, aim stance, consumption or knockback interrupts it at once. Weapons stay
  hidden until it ends.

## Tasks

- [x] T1 (S1, S2) sheets, metas, normal maps, sprite mappings (`ArtSource/DownedStates/tools/integrate.py`).
- [x] T2 (S3) clips and controller states (`Assets/Editor/Animation/DownedAnimationBuilder.cs`).
- [x] T3 (S4-S8) `PlayerAnimatorView`, `PlayerWeaponPresenter`.
- [x] T4 tests, visual check, architecture note, full suites once.

## Log

- L1 (2026-12-28): presentation only. `IPlayerPresentationState.IsDowned` already exists, so no seam change.
- L2: the view seeks the entry states (`Animator.Play`), as it does for Consume and the timed attack, so no trigger can stay
  latched; exit-time and `IsMoving` transitions do the rest.
- L3: RED observed before importing: `DownedClipsTests` 52/52, `PlayerDownedAnimationTests` 23/25, `DefaultCharacterOutfitTests` 6/13
  and `ArmorSetCatalogTests` 1/6 failing. GREEN after T1-T3: all four classes pass.
- L4: neighbouring EditMode classes (attack preview, aim stance, bow, cast, consumable, dual wield, grips, off hand, knockback,
  shield, slash, thrust, animator view, state seam, animation generator) pass. The controller diff only adds states.
- L5: rendered the real prefab in the Editor under a global and a point 2D light, six facings: default outfit, Heavy Armor with
  Zweihander, Army Ranger with Long Bow. The lit side follows the light on turned parts too.
- L6: full EditMode suite (run by a parallel session on the same tree): 14582/14583; the failure is the known
  `AudioConfigKeyValidationTests`. `PlayerDownedAnimationTests` was tightened afterwards and passes 27/27 (aim stance and
  knockback also interrupt Recover, the weapon returns on the interrupting frame, no stale attack after a revive).
- L7: the full PlayMode run of that session is not usable evidence: 871 of its 901 failures carry the Wwise log error "Voice
  Starvation". It did not reproduce when classes ran alone. Not repeated in full.
- L8: PlayMode by class: `PlayerEquipment` 74/74, including the new `DownedAnimation_FollowsTheReplicatedStateThroughRevive`
  and the defeat check in `WeaponVisuals_StayHiddenWhenDownedEndsInDefeat`; every `*Downed*` test but one; self revive,
  knockback, gem stability, timed consumable, action exclusivity, immobilization, enhancement presenter, PvP credit,
  extraction progress and raid inventory pass. Failures: `WeaponAudio_EquippedCrossbow...` (known audio) and
  `LockpickInteraction.DownedPlayer_CancelsWithoutSpending`, which fails only when it is the first test of the run; four
  siblings that do not use Downed also fail alone, and all nine pass as a class.
- L9: `RaidDefeatedReconnect` is `Explicit` and was not run. Host/Client was not exercised.
- L10: cost: the 1,728 new textures add about 410 MB in their Editor formats to the 663 MB of the existing character art, if
  every Set is loaded. They follow the shipped import settings (one uncompressed 96 px tall sheet per part and facing). Not
  measured in a build; atlasing or trimming the transparent area would be separate work for all character art.
- L11: committed locally on `New-Testing` with the owner's authorization (2026-12-29), after merging `origin/New-Testing`; not pushed.
