# Downed and Revive Architecture

## 1. Context and decision

A player whose Health reaches zero is **Downed**, not defeated. Downed is a recoverable state on
the same avatar. Definitive Defeat (corpse, Loot, spectator, terminal Results) happens only when
the Downed reserve is exhausted, or when a forced-Defeat rule applies (section 14).

```text
Active --(fatal hit)--> Downed --(reserve = 0)--> definitive Defeat
                          |
                          +--(valid recovery completes)--> Active
```

Decisions:

* One authoritative owner per fact. The Downed controller owns the Active/Downed fact and the
  Downed reserve. `PlayerCharacter` owns Health and the Defeat resolution. A separate recovery
  component owns a recovery in progress. `NetworkRaidParticipant` owns the terminal result.
* Normal Health and Downed Health are two different networked values with different owners and
  are never converted into each other.
* Downed and every recovery form share one base state. Assisted revive, Self-revive and future
  forms differ only in who starts the recovery session; the Health controller never owns revive.
* Extraction, Loot and Results keep their own architectures. Downed adds no logic to them beyond
  the predicates listed here.

Status labels used below: **Implemented** (TASK 451, in the code today), **Planned** (specified
here, not implemented) with the owning task or `no task`. Gameplay rules are cited as
`GD 13 §n` (Game Design, "Sistema de Abatido y Reanimacion"), plus GD 02, 05, 06, 07, 10.

Related documents: `PlayerCombatArchitecture.md` (damage pipeline, corpse),
`RaidDefeatAndSpectatorArchitecture.md` (departure, spectator),
`HostMigrationRecoveryArchitecture.md`, `PlayerMovementArchitecture.md` (section 20.6.1),
`PlayerInteractionArchitecture.md`, `ExtractionArchitecture.md`, `RaidParticipantArchitecture.md`.

## 2. Components and responsibilities

| Component | Owns | Does not own |
|---|---|---|
| `PlayerPvpCombatCreditNetworkController` (Implemented, TASK-246) | Provisional Last Hit/Assist per Downed cycle; confirmation, cancellation and ledger retries | Health, reserve, participant lifecycle |
| `PlayerDownedStateNetworkController` (Implemented) | `[Networked] IsDowned`, `DownedHealth`, `DownedCycle`; drain; entry/exit/depletion of Downed; Downed attribution data (section 11) | Health, corpse, Loot, participant state, recovery sessions |
| `DownedHealthRules` (Implemented) | Pure reserve math (create, drain, damage, depletion) | Any state |
| `PlayerCharacter` (Implemented, extended) | Health; the fatal-damage redirection; Defeat resolution (`HandleDeath`); Health restoration on exit | The reserve, the recovery session |
| `CharacterBase` (Implemented) | Damage pipeline and its hooks (`TryApplyAlternateDamage`, `TryInterceptFatalDamage`, `CanReceiveHealing`) | Anything player-specific |
| `PlayerDownedGate` (Implemented) | Shared "is Downed" predicate for action choke points | State |
| `PlayerDownedRecoveryNetworkController` (Implemented, TASK 452; Self-revive and handoff TASK-236) | The recovery session: kind, reviver, progress, cycle; interruption rules; Self-reviver consumption, handoff transfer and the per-expedition Self-revive quota | Reserve value, Health, interaction targeting |
| `PlayerInteractionNetworkController` + `IInteractable` (Implemented) | Instant, press-edge interaction targeting | Held progress, recovery rules |
| `DownedTeamResolutionCoordinator` (Implemented, TASK-321) | Host-side Accelerated Resolution evaluation | The reserve (it only requests a rate) |
| `PlayerStaminaNetworkController` (Implemented, extended) | Stamina value | Any Downed rule |
| `NetworkRaidParticipant` (Implemented) | `Raiding -> Defeated` participant result | Downed state |
| `PlayerCorpseGenerationController` (Implemented) | Corpse and Loot conversion, once | When it runs |
| `NetworkSpawnManager` (Implemented) | Disconnect retention of a Downed raider | Reserve, Defeat |

## 3. Authoritative owner of Active/Downed

`PlayerDownedStateNetworkController.IsDowned` is the only source of truth. It is `[Networked]`
and written only by State Authority. Everything else reads a projection:

* `PlayerCharacter.IsDowned` reads it (guarded by a valid `Object`).
* `PlayerCharacter.IsAlive` is `Health > 0 || IsDowned`; a Downed player is alive for every
  system that gates on `ICharacter.IsAlive` (extraction, damage, registry).
* There is no "Active" flag. Active means `Health > 0 && !IsDowned`. Defeated means
  `Health == 0 && !IsDowned` after the Downed state was cleared by depletion.
* `RaidParticipantState` is not extended with Downed or Active. The participant stays
  `Raiding` throughout (section 12).

## 4. Downed Health vs normal Health

| Aspect | Health | Downed Health |
|---|---|---|
| Owner | `CharacterBase` (`Health`, private setter) | `PlayerDownedStateNetworkController` (`DownedHealth`) |
| Value while Downed | `0`, never negative | Reserve, `0 < value <= initial` |
| Maximum | `ResolveMaximumHealth()` (Vitality, equipment) | `_initialDownedHealth`, 75 baseline, independent of VIT (GD 13) |
| Regeneration / healing | Conventional healing | None. `CanReceiveHealing` is false while Downed |
| Drain | None | `_downedDrainPerSecond` (2.5/s baseline, provisional) |
| Damage input | After defense mitigation | After the same mitigation, then `x _downedDamageMultiplier` (1.0) |
| Reset | Fresh spawn / restore | Full reserve on every `TryEnterDowned`; discarded on exit |

Rule: no code may read `DownedHealth` as Health or write `Health` as part of a Downed
transition except the dedicated restore path in section 6. Pure math stays in `DownedHealthRules`.
Status: **Implemented**.

Friendly Fire (TASK-245): resolver-authorized ally damage is clamped after mitigation to leave
at least 1 normal HP, so it cannot cause Downed. On an already Downed target, ally hits do not
reduce the reserve or call `NotifyDownedDamaged`, and therefore do not interrupt assisted revive
through damage. Zero effective damage to the reviver causes no Health loss for interruption polling;
allowed knockback remains subject to the movement/range rules in section 7.

## 5. Transitions and owners

| # | Transition | Trigger | Owning component | Authority | Side effects | Status |
|---|---|---|---|---|---|---|
| T1 | Active -> Downed | Mitigated damage takes `Health` to 0 | `PlayerCharacter.TryInterceptFatalDamage` -> `PlayerDownedStateNetworkController.TryEnterDowned` | State Authority | `IsDowned`, full reserve, `DownedCycle++`; excess of the entry hit discarded; result is non-fatal (`IsFatal = false`); records Downed causer (section 11); Mana-drain execution stopped through the ability runtime (see section 9) | Implemented (causer: TASK 453; PvP credit: TASK-246) |
| T2 | Downed -> Downed (damage) | Damage while Downed | `PlayerCharacter.TryApplyAlternateDamage` -> `TryApplyDownedDamage` | State Authority | Reserve reduced; `Health` untouched; notifies the recovery session (section 7) | Implemented (notify: `5ff5208b`, TASK 452) |
| T3 | Downed -> definitive Defeat (drain) | Reserve reaches 0 in `FixedUpdateNetwork` | `PlayerDownedStateNetworkController` clears `IsDowned`, then `PlayerCharacter.ResolveDefinitiveDefeatFromDowned` | State Authority | `HandleDeath` runs exactly once (section 12) | Implemented |
| T4 | Downed -> definitive Defeat (damage) | Damage depletes the reserve | `TryApplyDownedDamage` clears `IsDowned`; `PlayerCharacter.TryApplyAlternateDamage` calls `HandleDeath` | State Authority | Result is fatal (`IsFatal = true`); records Defeat causer | Implemented (causer: TASK 453; PvP credit: TASK-246) |
| T5 | Downed -> Active | A recovery session completes | `PlayerDownedRecoveryNetworkController` -> `PlayerCharacter.TryRestoreFromDowned` -> `TryExitDownedToActive` | State Authority | Section 6 | Implemented (Assisted: `93ac7eeb`, `5ff5208b`, `d88d5c01`, TASK 452; Self-revive: TASK-236, section 7.1) |
| T6 | Downed -> definitive Defeat (forced) | Dungeon absolute close or equivalent rule | `PlayerCharacter.ForceDefinitiveDefeat` | State Authority | Section 14 | Planned (no task) |
| T7 | Downed -> Aborted participant | Raid closure with the avatar Downed | `NetworkSpawnManager.AbortRaidingParticipantsForClosure` -> `TryAbortForClosure` | Host | No Defeat, no corpse (existing behavior; see section 14) | Implemented |

Pipeline integration (Implemented). `CharacterBase.ApplyDamage` order is: validity guards ->
`CalculateMitigatedDamage` -> `TryApplyAlternateDamage` (Downed reserve absorbs; returns early)
-> subtract `Health` -> if fatal, `TryInterceptFatalDamage` (enter Downed, return non-fatal) ->
otherwise `HandleDeath`. Fatal damage therefore never reaches `HandleDeath` while a Downed entry
is available, so no terminal resolution runs early. `TestDisableEntry` is the only seam that
turns entry off.

Excess damage: the entry hit sets `Health` to 0 and its excess is discarded. A hit that
depletes the reserve also discards its excess. There is no carry-over between the two values.

## 6. Downed -> Active exit contract (Implemented, TASK 452: `93ac7eeb`)

Only a recovery owner calls the exit. Conventional healing stays rejected.

```text
PlayerDownedStateNetworkController
    internal bool TryExitDownedToActive()
PlayerCharacter
    internal bool TryRestoreFromDowned(float restoredHealth)
CharacterBase
    protected void RestoreHealthAuthoritatively(float health)   // Health has a private setter
PlayerStaminaNetworkController
    internal bool ForceDepleteForRecovery()                     // sets CurrentStamina to 0
```

`PlayerCharacter.TryRestoreFromDowned(restoredHealth)` runs in this order, on State Authority
only, and returns false without side effects if any precondition fails:

1. Preconditions: `IsDowned`, `restoredHealth` finite and `> 0`, clamped to `ResolveMaximumHealth()`.
2. `_downedStateController.TryExitDownedToActive()`: sets `IsDowned = false`, `DownedHealth = 0`,
   clears any accelerated rate. `DownedCycle` keeps its value, so any attribution or recovery
   that references the old cycle becomes invalid by comparison (sections 7 and 11).
3. `RestoreHealthAuthoritatively(restoredHealth)`: Assisted revive passes exactly `1` (GD 13).
   Self-revive passes the item-variant value, serialized `_selfReviveRestoredHealth` (25, provisional; section 17 Q3).
4. `PlayerStaminaNetworkController.ForceDepleteForRecovery()`: Stamina to 0 with the existing
   exhaustion and regeneration-delay rules (today the controller only offers `TrySpend` and
   `TrySpendContinuous`, which cannot force a value). Mana is not touched: `PlayerManaNetworkController` preserves the current balance through recovery.
5. No invulnerability and no resumption of interrupted actions: nothing is queued or granted.
   Control returns immediately because the Downed predicates read the networked flag.

The order guarantees `IsAlive` never flickers false between steps 2 and 3, because the whole
method runs inside one simulation tick on State Authority.

## 7. Recovery ownership (Implemented, TASK 452: `5ff5208b`, `d88d5c01`)

`PlayerDownedRecoveryNetworkController` lives on the Downed avatar and owns at most one session.
One session per Downed avatar enforces the 1 reviver : 1 Downed rule structurally.

```text
[Networked] RecoveryKind Kind              // None | Assisted | Self | Handoff (section 7.1)
[Networked] NetworkId     ReviverId        // reviver avatar NetworkId, resolved on the Host with Runner.TryFindObject
[Networked] int           SessionCycle     // DownedCycle at start
[Networked] TickTimer     Completion       // started at begin; duration from config (default 4 s)
[Networked] NetworkId     RevivingTargetId // reviver side: the Downed avatar this avatar is reviving
```

* Pure rules live in `DownedRecoveryRules` (`CanStartAssisted`, `EvaluateInterruption`,
  `IsSessionValid`); the component only gathers the snapshot and applies the verdict.
* **One session per reviver** is answered by `RevivingTargetId`, which is trusted only while the
  target's session is valid and still names the reviver (`IsRevivingAnotherAvatar`), so a stale
  value can never block anyone.
* A session is **valid** only if `Kind != None`, `SessionCycle == DownedCycle` and `IsDowned`.
  A stale session from an old cycle is ignored and cleared.
* **Drain pause is derived, never stored.** The Downed controller reads a small read-only
  interface, `IDownedDrainGate.IsDrainPaused`, implemented by the recovery component as
  "has a valid session". The reserve drain rate is `0` while paused. Damage still reduces the
  reserve during a session (GD 13). The Downed controller depends on the interface only, so there
  is no circular dependency and no duplicated flag.
* Damage to the Downed reaches the component through `IDownedDamageObserver.NotifyDownedDamaged()`,
  called by `TryApplyDownedDamage` when the applied damage is greater than 0.
* Defaults (serialized, GD 13 leaves them to balance): duration 4 s, range 1.5 units, restored
  Health fixed at 1.

* **Interruption** (Assisted), all evaluated on State Authority in the recovery component's
  `FixedUpdateNetwork`; partial progress is discarded by clearing the session:

| Interrupt | Detection |
|---|---|
| Damage to the Downed | `TryApplyDownedDamage` returns `applied > 0` and calls `NotifyDownedDamaged()` (direct call in the same authority) |
| Damage to the reviver | Reviver `Health` lower than at the last tick (polling), or reviver Downed. Detectability decision: damage means `Health` loss; a fully mitigated hit does not interrupt (Q8) |
| Movement | `PlayerMovementNetworkController.IsMoving` (already `[Networked]`) on either avatar. Knockback interrupts only when it breaks the range (Q7) |
| Range loss | Distance between the two avatars above the configured range |
| Reviver disconnect | Reviver avatar invalid, or reviver participant no longer `Raiding` |
| Downed definitive Defeat | `IsDowned` false without a completed exit, or `DownedCycle` changed |
| Release of Interact | Reviver `[Networked] IsInteractHeld` is false (section 8) |
| Incompatible reviver action | `PlayerReviveGate.InterruptIfReviving(character)` at the authoritative choke points (section 8) |

* **Not an interruption:** the Downed player disconnecting (GD 13 §11); the session continues.
* **Completion:** when `Completion` expires with the session still valid, the recovery component
  calls `PlayerCharacter.TryRestoreFromDowned(1)` and clears the session. Success and cleanup
  happen in the same tick, so a double completion is impossible.
* **Self-revive and handoff:** implemented by TASK-236 in the same component; see section 7.1.

* **Outcome record (Implemented, TASK-215).** Clearing a session erases `Kind`, `ReviverId` and
  `Completion`, so clients could not tell an interruption from a completion nor its cause. The
  recovery component therefore also keeps a presentation-only record, written by State Authority
  immediately before the session is cleared and never read by gameplay rules:

```text
[Networked] RecoveryOutcomeKind          LastOutcomeKind       // None | Interrupted | Completed
[Networked] DownedRecoveryInterruptReason LastOutcomeReason    // cause when Interrupted
[Networked] NetworkId                    LastOutcomeReviverId  // lets the reviver recognise its own outcome
[Networked] int                          LastOutcomeSequence   // monotonic; presenters edge-detect on it
```

  It is reset in `Spawned` except on a Host Migration restore, so a restored avatar keeps its
  sequence and presenters baseline on it instead of replaying. `DownedDefeated` is recorded but
  has no interruption message (definitive Defeat owns its overlay). `TryGetProgress` derives
  revive progress from the replicated `Completion` timer and the configured duration, so progress
  adds no further state. Durations, ranges and interruption rules are unchanged.

Future recovery forms add a `RecoveryKind` value and a starter. They reuse sessions, drain
pause and the exit contract unchanged.

## 7.1 Self-revive and Self-reviver handoff (Implemented, TASK-236)

GD 13 sections 7, 7.1, 8, 10, 11 and 18; GD 14 section 11.4 (`CON_SELF_REVIVE`: special Consumable,
StackMax 1, MaxTransportable 1, no Quick Slot, contextual only while Downed); GD 07 section 15
(handoff is the explicit exception to Drop -> Pickup between players).

```text
[Networked] NetworkBool  SelfReviveUsed          // one successful Self-revive per avatar (expedition)
[Networked] RecoveryKind LastOutcomeSessionKind  // presentation: which form the last outcome belongs to
```

Both are reset in `Spawned` except on a Host Migration restore. Pure rules live in
`DownedRecoveryRules` (`CanStartSelf`, `CanStartHandoff`, `ShouldConvertToHandoff`,
`EvaluateSelfInterruption`, `EvaluateHandoffInterruption`, `PausesDrain`).

* **Start (Self):** the Downed player presses Interact. `PlayerInteractionNetworkController`
  calls `TryBeginSelf()` before its Downed rejection, so Interact stays the only contextual input
  and the general interaction gate is unchanged. Requires Downed, no valid session, a carried
  `CON_SELF_REVIVE` and `!SelfReviveUsed`. No hold is required; it can start at any reserve.
* **Running (Self):** `Kind = Self`, `ReviverId = default`, duration `_selfReviveDurationSeconds`
  (5 s provisional). Drain is paused (`PausesDrain`). Voluntary movement is locked: the movement
  controller reads `IsSelfReviveChanneling` (a derived, networked read) into `canMove`; it does not
  use `TrySetControlEnabled`.
* **Interruption (Self):** Downed damage (`NotifyDownedDamaged`, reserve still reduced), a
  displacement that still moves the avatar (`IsMoving`, e.g. knockback authorized before Downed;
  GD 13 section 18 "Movimiento interrumpe"), or definitive Defeat / new cycle. Disconnect never
  interrupts. Progress is lost; the item stays with the Downed player (and goes to the corpse on Defeat).
* **Completion (Self):** in one tick, validate extraction of 1 `CON_SELF_REVIVE` and resolve its Raid
  origin (`PlayerFirst`, Town units first, GD 14 section 11.1) before the irreversible
  `TryRestoreFromDowned(_selfReviveRestoredHealth)`, then commit the extraction and set
  `SelfReviveUsed`. Stamina 0 and Mana preservation follow section 6.
* **Handoff, tap versus hold:** the teammate's Interact press on the Downed avatar still opens an
  Assisted session (unchanged prompt target and start rules). If the teammate releases Interact
  within `_handoffTapWindowSeconds` (0.3 s) and `CanStartHandoff` holds (giver carries the item,
  definition `CanBeTransferred`, target `ValidateReceive` passes, so MaxTransportable 1 and space
  apply, target has not used its quota), the session converts to `Kind = Handoff` with the same
  giver and cycle and a new `_handoffDurationSeconds` (1 s) timer. Otherwise release interrupts
  as before. A hold past the window remains an Assisted revive (1 HP), even when the giver carries
  an item.
* **Running (Handoff):** drain is **not** paused (GD 13 section 4 pauses it only for revives). Giver
  damage, movement, range loss, incompatible action (`PlayerReviveGate`, via `RevivingTargetId`),
  giver Downed or disconnect, and Downed damage interrupt (GD 13 section 7.1). Releasing Interact
  and the Downed's own movement do not; range still applies.
* **Completion (Handoff):** re-check `CanStartHandoff`, then `LootTransferTransaction.Execute`
  (giver -> Downed, 1 unit, origin preserved, atomic). Success records `Completed` with
  `LastOutcomeSessionKind = Handoff`, clears the session (the giver is free) and calls
  `TryBeginSelf()`; later attempts after an interruption are started by the Downed player.
  Failure records `Interrupted` / `HandoffRejected` and the item stays with the giver.
* **Feedback (GD 13 section 14):** `DownedRecoveryFeedbackRules` words the Downed status line
  (Self-reviver available / already used / running form), progress label per form and role, the
  ally hint (`toca [F]: entregar Auto-reanimador · mantén [F]: reanimar` when a handoff is possible,
  `CanOfferHandoff`), and outcome messages per form. The interaction prompt over the Downed ally
  uses `DownedReviveInteractable.ResolvePromptText`.
* **Quick Slot:** `CON_SELF_REVIVE` has `_quickSlotCompatible = 0`; stored bindings to it are
  dropped on load by the existing codec rule.
* **Accelerated Resolution input:** the coordinator (section 10) reads `CanBeginSelf()` and
  `ActiveSessionKind` from this controller (TASK-321).

## 8. Relation with the interaction system

Facts verified in code: interactions are **instant and press-edge** (`WasPressed` in
`PlayerInteractionNetworkController`); targets come from `IInteractionTargetQuery`
(`Physics2DInteractionTargetQuery`) filtered by layer and `MaximumDistance`;
`InteractionResolver` selects the first valid `IInteractable` and calls `Interact` once.
A Downed player is rejected at the controller by `PlayerDownedGate`. There is no held-interaction
concept.

Implemented extension (TASK 452, `d88d5c01`):

1. `DownedReviveInteractable` on the player avatar is the revive target. The avatar's **primary**
   interactable slot in `EntityRegistry` is already owned by its corpse loot container
   (`NetworkLootContainerInteractable`, which presenters resolve with `TryGetInteractable`), and a
   registry slot holds one interactable per entity id. The revive interactable therefore registers
   through `EntityRegistry.TryRegisterSupplementalInteractable`, leaving the primary slot and
   every collider mapping untouched. `EntityRegistry.TryGetInteractionHandler` is what the
   interaction pipeline (`PlayerInteractionNetworkController`, `LocalInteractionCandidateSource`)
   now uses: with no supplemental it returns the primary interactable unchanged; otherwise one
   handler that tries the primary first and then each supplemental one. The avatar's existing
   interaction-layer trigger collider is already mapped to the avatar id, so no collider was added.
   `CanInteract` is false for every non-Downed avatar, so it never shadows another interactable,
   and false for the avatar's own interactor. It delegates the rules to
   `PlayerDownedRecoveryNetworkController.CanBeginAssisted`: interactor resolves to a
   `PlayerCharacter` that is alive, not Downed, a frozen initial teammate, in range, and the target
   has no valid session while the reviver is not already reviving.
2. `Interact` does **not** complete anything. It calls `TryBeginAssisted(reviver)`, which opens the
   session and starts `Completion`. The press edge stays the start gesture.
3. "Held" is a continuation condition, not a new interaction type. The reviver's
   `PlayerInteractionNetworkController` publishes `[Networked] IsInteractHeld`
   (`NetworkButtons.IsSet(PlayerInputButton.Interact)`) so the recovery component, which runs on
   the Downed avatar and cannot read the reviver's input, can cancel on release.
   `PlayerInputReader` transports Interact as a latched press plus, from that transported press
   until physical release, the held state (TASK-236 fix; previously only the one-tick press reached
   simulation, so a real hold was read as a release). A key already held across suppression or
   re-enable still needs a new press.
4. Downed players stay blocked from general interactions: `PlayerDownedGate` rejects the
   interactor, so a Downed player can be a target but never an interactor. Self-revive does not use
   targeting; a Downed player's Interact press starts it before that rejection (section 7.1).
5. **Incompatible reviver action:** `PlayerReviveGate.InterruptIfReviving(ICharacter)` (State
   Authority) interrupts the session the character is running, with `IncompatibleReviverAction`,
   and the action then proceeds under its normal rules. It is called at the authoritative choke
   points next to the Downed gates: primary attack, shield defense, equipment and Weapon Set
   changes, consumables, Loot transfer, Loot drop and new interactions. Sprint and movement already
   interrupt through `IsMoving`.
6. Self-reviver handoff (GD 13 §8) is a brief timed interaction by an Active teammate on the
   Downed avatar, selected by a tap of Interact; a hold is an assisted revive (section 7.1, TASK-236).

`ExtractionSanctuary.CanInteract` checks `IsAlive`, which is true while Downed; the Downed
interaction gate, not `IsAlive`, is what prevents a Downed player from starting the Sanctuary
ritual (see section 13).

## 9. Functional restrictions while Downed

| Rule | Mechanism | Status |
|---|---|---|
| Limited movement, no Sprint | `PlayerMovementNetworkController` multiplies voluntary speed by `DownedMovementSpeedMultiplier` (0.35 provisional) and disables Sprint without Stamina cost | Implemented |
| Knockback eligibility (Doc 18 §6.4 / Doc 13 §5) | No new or replacement knockback while already Downed; eligibility is captured before damage. Previously authorized travel continues through Downed; definitive Defeat cancels it on the next movement tick | Implemented |
| No attack, shield, abilities | `PlayerCombatNetworkController`, `PlayerShieldDefenseNetworkController` check `PlayerDownedGate` | Implemented |
| No equipment / Weapon Set changes | `PlayerWeaponEquipmentNetworkController` gate | Implemented |
| No normal consumables | `PlayerConsumableNetworkController` gate | Implemented |
| No inventory / Loot | `PlayerLootTransferNetworkController`, `PlayerLootDropNetworkController` gates | Implemented |
| No general interactions | `PlayerInteractionNetworkController` gate | Implemented |
| No new CC/status | `PlayerCharacter.CanReceiveStatusEffects` is `IsAlive && !IsDowned`; predicate only, no CC system exists | Implemented (predicate) |
| Healing does not restore or revive | `PlayerCharacter.CanReceiveHealing` is `!IsDowned && base` | Implemented |
| Weapon visuals hidden | `PlayerWeaponPresenter` | Implemented |
| Mana-drain skills deactivate, Mana preserved | `PlayerManaNetworkController` does not reset Mana on Downed/recovery. The existing ability runtime stops active execution on Downed; that includes the periodic drain of a continuous ability (TASK-400), whatever crowd control it tolerates. No MVP ability uses it yet. | Implemented (TASK 199, TASK-400) |
| Downed HUD (reserve, revive progress, interruption/completion notices, ally Downed) | `RaidDownedHudPresenter` reads replicated state only (see `RaidMainHudArchitecture.md`) | Implemented (TASK-215); not yet validated Host/Client |
| Downed black-and-white post-process (local camera only) | `LocalPlayerDownedPostProcessPresenter`, bound by `LocalPlayerHudBinder` to the Input Authority avatar; reads `IsDowned`, the reserve and `TryGetProgress` only (section 9.1) | Implemented (TASK-254); visual and Host/Client validation pending |
| Downed pose | `PlayerAnimatorView` presents Enter, Idle, Move and Recover from `IsDowned`, `IsAlive` and `IsMoving` (section 9.2) | Implemented; Host/Client validation pending |

Unlisted abilities are blocked by the same rule: any new action choke point must call
`PlayerDownedGate.IsDowned`. Extraction is intentionally not gated.

### 9.1 Local Downed post-process (TASK-254)

Presentation only; it never writes networked state and adds no replicated fields.

* **Isolation.** Only the local HUD binder binds it, so proxies and other peers keep their normal
  camera and see the Downed avatar with its usual sprites.
* **Rendering.** A runtime global `Volume` (priority from `DownedPostProcessConfig`, above the
  scene ambient Volume) with its own `VolumeProfile`: `ColorAdjustments` (saturation -100,
  balanced contrast, exposure) and a soft `Vignette`. The Volume GameObject is a child of the
  presenter (never `DontSave`), so it cannot outlive the HUD or survive a scene load. It exists only while the
  effect is visible and is destroyed on fade-out completion, unbind, disable or avatar loss. No
  renderer feature, shader or shared Volume asset is modified. The HUD canvas is Screen Space
  Overlay, so post-processing never alters it.
* **Blending.** `DownedPostProcessBlend` (pure) evaluates each frame: fade-in on
  Active -> Downed (0.3-0.5 s), fade-out (0.4 s) on Downed -> Active or definitive Defeat;
  Volume weight blends every override against the scene.
* **Reactivity.** The vignette deepens and the image dims progressively as the reserve approaches
  zero (eased so damage chunks never pop); a revive session (assisted or self) gradually recovers
  part of the colour. Reserve and revive values are latched when Downed ends so the fade-out keeps
  the last look instead of darkening on the cleared reserve.
* **Architecture Decision (Polling vs Events, FIX-85).** `LocalPlayerDownedPostProcessPresenter` performs read-only polling in `Update` (`Tick`) of the avatar's replicated state (`IsDowned`, `ReserveFraction`, `TryGetReviveProgress`). This deliberate decision preserves the pure frame-based interpolation of `DownedPostProcessBlend` (easing reserve depletion, responsive revive color, and volume weight curves) without coupling the authoritative simulation to client UI event buses or introducing event subscription lifecycle overhead. Re-entering Downed mid-fade-out tracks cycle changes (`isDowned && !_wasDowned`) to reset reserve and revive values cleanly to the new cycle.
* **Out of scope.** The Defeat overlay owns definitive Defeat presentation; this effect only fades out.

### 9.2 Downed pose

Presentation only: `PlayerAnimatorView` reads the replicated state on every peer and adds no fields.

* **Steps.** Active to Downed plays Enter, then Idle or Move by `IsMoving`. A revive plays Recover, then normal
  locomotion. Definitive Defeat never plays Recover; it keeps the shared defeated state.
* **Late observers.** The first readable observation is the baseline: a peer that first sees the avatar already Downed
  shows Idle or Move, not Enter.
* **Ownership.** While Downed the clips own the body and both hand layers. Attacks, knockback reactions, the aim stance,
  consumption and held-weapon hand poses are ignored and leave nothing pending for the revive.
* **Recover does not gate gameplay.** Control returns with the revive; an attack, defense, aim stance, consumption or
  knockback ends Recover at once. Held items stay hidden until it ends.
* **Assets.** `ArtSource/DownedStates/tools/integrate.py` writes the sheets, normal maps and Set mappings;
  `DownedAnimationBuilder` (`Tools/Animations/Build Downed Clips And States`) writes the clips and controller states.

## 10. Accelerated Resolution (Implemented, TASK-321)

GD 13 §9: when the team has no valid recovery route, every Downed member's drain accelerates so
definitive Defeat arrives after a configurable time (about 5 s). The bar is not cut instantly.

* **Owner:** `DownedTeamResolutionCoordinator`, a Host-only evaluator. It lives outside
  `NetworkSpawnManager` (already very large) and reads team membership from the frozen launch
  `RaidTeamRoster` (`NetworkSpawnManager.TryGetRaidTeamRoster`, `TryGetTeamMembers`).
* **Inputs per member:** `DownedTeamMemberRouteSnapshot`, built each tick from the participant
  `State`, the resolvable current avatar, `IsDowned`/`IsAlive`, `RaidParticipantConnectivity.IsDisconnected`
  (missing component = connected), `PlayerDownedRecoveryNetworkController.CanBeginSelf()` and
  `ActiveSessionKind`. Component lookups are cached per avatar; the tick allocates nothing.
* **Rule (pure, testable, `DownedTeamRecoveryRouteRules`):** only a `Raiding` member with a resolvable
  avatar counts. A route is an Active connected member (an assisted reviver), a connected Downed
  member that `CanBeginSelf()`, or a Downed member with any valid recovery session in progress
  (assisted, Self or handoff; a running session can still complete, and Self survives a disconnect).
  Solo without Self-reviver and Duo with both Downed and no Self-reviver have no route. With no
  route and at least one Downed `Raiding` member, every Downed `Raiding` member is accelerated.
  Extracted, Defeated or Aborted members are neither a route nor accelerated.
* **Evaluation:** on State Authority, every forward simulation tick, recompute the rule for each
  team from cached per-member lookups (at most two members per team). No C# event drives
  authoritative state.
* **Effect:** on "no route" the coordinator calls `RequestAcceleratedResolution()` on each Downed
  member's controller, which stores `[Networked] float AcceleratedDrainPerSecond =
  max(base, currentReserve / _acceleratedResolutionSeconds)`. The drain rate used each tick is that
  value while it is non-zero, so the remaining reserve empties in the configured time with the
  normal bar, and damage during the window still shortens it.
* **Restore-safe and deterministic:** the rate is a networked value, not a derived timer, so a
  restored avatar resumes with the same rate. A valid recovery session still pauses drain.
* **Fail-safe (acceleration latches):** a member whose state is unknown blocks acceleration for
  its team that tick: a participant not resolvable yet (neither the spawn manager nor a throttled
  runner scan finds it) or a `Raiding` member without a resolvable avatar. Evaluation pauses while
  `NetworkSpawnManager.IsHostMigrationRecoveryInProgress`. A participant seen before and now
  despawned counts as finished. Accepted limit: after Host Migration, a teammate the new Host never
  saw and that is already gone stays unknown, so the survivor keeps the normal drain (safe
  direction; possible follow-up: query terminal profiles from the spawn manager).
* **Feedback (GD 13 section 14):** `RaidDownedHudPresenter` reads the replicated
  `IsResolutionAccelerated`: the status line reads "ABATIDO · Resolución Acelerada" when no session
  runs, and a one-time notice (`DownedRecoveryFeedbackRules.AcceleratedResolutionNotice`) appears on
  entry. Presentation only; it never feeds simulation.
* **Configuration:** `_acceleratedResolutionSeconds` on `PlayerDownedStateNetworkController`, 5 s
  (GD 13 sections 9 and 15). `DownedHealthRules.AcceleratedDrainRate` holds the pure rate.
* **Placement:** the coordinator is a component of `Prefabs/NetworkMatchController.prefab`
  (`[DefaultExecutionOrder(116)]`); it keeps no networked state and recomputes from restored
  avatar and participant state after Host Migration.
* **Open question (GD silent): route reappears.** Default chosen: the acceleration **latches**
  for the current Downed cycle and clears only on exit or Defeat. Rationale: the player already
  saw a short timer, and a route can only reappear through reconnect or a handoff, both deferred.
  Needs a Game Design decision (section 17).

## 11. Attribution of Downed and Defeat causers (Implemented, TASK-246)

GD 13 §13 and GD 05 require recording separately who caused Downed and who caused definitive
Defeat. The damage path now threads `DamageRequest.AttackerId` through the fatal-hit and Downed
reserve hooks. `EntityId` value `0` means environment or no identified attacker.

Data lives on the Downed controller, next to the cycle it belongs to:

```text
[Networked] int DownedCauserEntityId   // attacker of the entry hit; 0 = environment / none
[Networked] int DefeatCauserEntityId   // attacker of the depleting hit; 0 = drain, environment, forced
[Networked] int DefeatedCycle          // DownedCycle at definitive Defeat; 0 = never defeated
```

Implemented hooks: `TryInterceptFatalDamage(in DamageRequest)` and
`TryEnterDowned(EntityId attackerId, EntityId creditCauserId)` (the one-argument overload uses the
attacker as credit causer); `TryApplyDownedDamage(..., EntityId attackerId, ...)`.
`DownedCauserEntityId` always stores the direct source; `IDownedCycleObserver.NotifyDownedEntered`
receives the credit causer, which differs only for environmental hazard damage (section 11.1).

Rules:

* The Downed causer is written once per cycle at entry and is provisional (GD 05).
* Hits on a Downed target never write `DownedCauserEntityId` and never create a new credit.
* The Defeat causer is written only by a hit that depletes the reserve; pure drain writes `0`.
* **Consolidation:** the optional `IDownedCycleObserver` is called synchronously on State
  Authority after entry, after definitive clearing (`DefeatedCycle == X`), and on recovery.
  `PlayerPvpCombatCreditNetworkController` freezes Last Hit and the selected eligible Assists at entry,
  confirms once on definitive Defeat of that same cycle, and cancels all provisional credit on revive.
  Drain, reserve damage, absence and collapse use the same definitive-clear notification.
* Resolving `EntityId` to a participant uses the existing `RaidAvatarParticipantLink` /
  `NetworkRaidParticipant` path, as `DamageResolver` already does for contributions.
* **Authority:** GD 19 §§4–6, 14 owns PvP attribution; other Game Design documents complement it.
  Last Hit requires a resolvable original player source and target participant plus resolved initial
  enemy affiliation (fail closed). Downed/Defeated source state does not erase attribution.
  Creature/environment/unknown sources create no Last Hit or Assist.
* `CombatContributionTracker` records effective Active-target damage, Empower support and accepted
  crowd control (GD 19 §6.1, TASK-323) with the latest kind and resolution tick per participant.
  The target is implicit in the owning avatar; recording implies effectiveness. Neither the downing
  hit nor any hit on a Downed target is recorded, including a hit that clears Downed. Existing PvE
  source/current-avatar behavior is preserved.
* **Crowd control (TASK-323):** a player Stun (Embestida, `ChargeAbilityBehaviour.ApplyPlayerStun`) or
  a trap player Immobilization (`NetworkTrap`) that the target's effect accepts records
  `CrowdControl` for the caster's participant on the target's tracker, through
  `PlayerPvpCombatCreditNetworkController.RecordCrowdControlContribution`. A refused application
  (Purification protection, Downed/defeated owner, invalid duration) records nothing; an accepted
  reapplication records again with its own tick. The trap's later periodic damage is recorded as
  `Damage` by `DamageResolver` as before. `Debuff` is a reserved kind: no MVP player debuff emits it.
* Effective Restoration on another ally records `Healing` kind and tick on that ally's credit
  controller. Full-health and self heals grant no support. A Purification that removed at least one
  purifiable state from another ally (`PurificationAbilityBehaviour.ApplyPurification`, TASK-323)
  records `Purification` support the same way; a protection-only grant and self-purification grant
  no support. At entry, candidates include recent damage/Empower/crowd-control contributors and recent
  supporters (Healing, Purification) of the Last Hitter or a contributor. The kind never changes
  eligibility: the same assist window applies to every kind. Every candidate must be an initial
  teammate of Last Hit, excluding Last Hit and the victim.
* **Kind packing:** contribution and support-received kinds are 3 bits per participant slot in a
  `[Networked] long` (16 × 3 = 48 bits); `CombatContributionKind` holds at most eight values.
* **Assist limit:** serialized `_maxAssistsPerTarget`, default `0` (unlimited assists per GD 19 §6.2: every eligible teammate receives assist credit; FIX-80). When a positive limit applies, the most recent in-window contribution or support before
  Downed wins; a same-tick tie goes to the lowest `RaidParticipantId`. An Empower applied during the fatal downing blow is forwarded to `AssistMask`.

### 11.1 Knockback into environmental hazards (Implemented, TASK-247)

GD 18 §6.5 and GD 19 §8 separate the direct source of hazard damage (the environment) from the player
whose knockback caused the exposure. GD 19 §10 leaves the causal register as a technical contract; it is:

* `PlayerHazardExposureCausalityNetworkController` (on `NetworkPlayer`) holds one replicated
  `HazardExposureCausalityState`, mutated only on State Authority through the pure
  `HazardExposureCausalityRules`.
* **Pending push:** after `ReceiveKnockback` returns `Started` or `Replaced`, `DamageResolver` records the
  attacker when it is a `PlayerCharacter` (ally or enemy). A non-player displacement records `default`,
  discarding the pending cause it replaced; `KeptActive`, absorbed and ineligible impacts change nothing.
  The pending push lasts while the knockback is active, plus one tick of ordering grace.
* **Presence:** an authoritative hazard calls `ReportHazardPresence(hazardId)` every tick the target's
  damage collider is inside its exposure area, before its same-tick damage. Hazard ids are the hazard's
  `NetworkObject` raw id.
* **Link:** presence while a push is pending links `{hazard, pusher, KnockbackSequence}`. A hazard the
  target already occupied when the push was accepted is not a push toward it. Voluntary entry links nothing.
* **Continuity and rupture:** the link persists after the knockback ends while that hazard keeps reporting
  presence (one tick of grace). It breaks with `ExitedHazard` when reports stop, with
  `IndependentIntervention` when a later push moves the target into a different hazard (which relinks to
  the new push), and with `TargetLeftActiveState` while Downed or defeated (credit is frozen at entry, so a
  revived target starts a new register). A later push that leaves the target in the same hazard keeps the
  original link. Re-entering after an exit never reuses the previous attribution.
* **Audit (GD 19 §14):** the state keeps the linked hazard, pusher and knockback action, and for the last
  rupture its hazard, pusher, knockback action, reason and tick.
* **Credit:** hazard damage carries `DamageRequest.EnvironmentalHazardId` with `AttackerId` = environment.
  On Downed entry `PlayerCharacter` resolves the still-valid pusher of that hazard as credit causer; the
  existing PvP credit rules then grant Last Hit only to an eligible enemy. A teammate's push stays recorded
  but yields no Last Hit, and recent enemy damage does not inherit credit (GD 19 §8.3, T06-04/T06-05).
  Hazard damage is not direct ally damage, so it can cause Downed or Defeat.
* **Limits:** one link per target; with overlapping hazards the first one entered during the push wins.
  Only Downed-entry Last Hit uses the link; Defeat causer, PvE kill credit and Assists are unchanged.
  `SpikesTrap` is the integrated hazard; projectile hazards (`DartTrap`) and future rifts or lava must
  report presence and tag their damage to participate.
  CC/debuff and Protective Orb interception are not MVP producers.
* Each cycle resets **credits**, not contribution history. An effective Active contribution still
  within the configurable window can qualify again after revive in a new cycle (GD 19 §6.1).
  A contributor becoming Downed does not cancel Assist. A terminal participant may retain the
  relationship but receives no new XP.
* Definitive confirmation grants `PvpKill` (serialized base, default 25) and each `PvpAssist`
  (integer-floor base / 2, default 12) through the participant's existing Experience ledger.
  Replicated pending bits are consumed only after ledger acceptance, or dropped for terminal
  recipients/non-positive amounts. Missing participants or rejected ledgers retry every second.
* Credit cycle, Last Hit participant value, Assist/pending masks, confirmation, retry timer,
  contribution/support ticks and kinds are `[Networked]`. `CopyStateFrom` preserves them and
  `Spawned()` skips fresh initialization on Host Migration restore; stable participant values need
  no reference remap. State-copy tests do not prove real migration.
* The player avatar now composes `CombatContributionTracker`. Its registry unregistration is
  isolated (it owns no colliders), so it never clears the avatar's collider mappings when it is the
  last capability to unregister; projectiles keep recognising their despawning owner's collider.
* **Known limits:** a despawned original avatar or participant can no longer be resolved from
  `DamageRequest.AttackerId` (an avatar `EntityId`, not durable source identity). Still-spawned
  defeated support recipients are resolved through a runner-scoped fallback when their current-avatar
  binding has been cleared; no lifecycle state alone invalidates their contribution.
  Despawning the victim avatar during pending retries loses that producer; an absent participant
  can leave a pending bit until the producer despawns. No durable reward journal is added.

## 12. NetworkRaidParticipant, corpse, Loot, spectator and Results

Everything terminal is gated on definitive Defeat. Downed produces none of it.

| Concern | While Downed | At definitive Defeat | Owner |
|---|---|---|---|
| `RaidParticipantState` | Stays `Raiding` (in `HasRaidingParticipants`) | `Defeated` via `TryMarkDefeated(avatar)` | `NetworkRaidParticipant`, called from `RaidAvatarParticipantLink.NotifyCorpseConversionCompleted` |
| `CurrentAvatarId` | Unchanged | Cleared by `TryMarkDefeated` | `NetworkRaidParticipant` |
| Corpse and Loot | None. Inventory and Equipment stay with the player | One-time conversion by `PlayerCorpseGenerationController.TryConvertInventoryToCorpseLoot` | `PlayerCharacter.HandleDeath` |
| Spectator | A Downed player is not a spectator; others may still observe it as a valid `Raiding` target | Local spectator mode on `Defeated` | `RaidMenuPresenter`, `LocalRaidSpectatorController` |
| Results / Return | None | Terminal Results and Return authorization on `Defeated` | Existing Results flow |
| Input authority | Retained (connected) | Removed by the existing link code | `RaidAvatarParticipantLink` |

Defeat sequence (Implemented): reserve depletion clears `IsDowned` in the same tick, then
`HandleDeath` runs exactly once -> corpse conversion -> `NotifyCorpseConversionCompleted` ->
`TryMarkDefeated`. Existing limitation: `TryMarkDefeated` is reached only if corpse conversion
succeeded (`corpseReady`); a failed conversion leaves the participant `Raiding` with
`IsDowned = false` and `Health = 0`. That failure mode is shared with the pre-Downed pipeline and
is not changed here.

The Downed controller never calls `NetworkRaidParticipant`, `NetworkMatchController`, extraction
or Results code. It only reaches `PlayerCharacter`, which reaches the corpse controller and
participant link exactly as before. No extraction, Loot or Results responsibility is duplicated.

## 13. Extraction while Downed

GD 13 / GD 06: a connected Downed player inside the area can extract; drain continues during the
countdown; Defeat first interrupts that player's extraction; the countdown first is a successful
extraction while Downed.

Verified in code:

* Extraction gates are **not** Downed-gated, and `IsAlive` is true while Downed.
  Becoming Downed does not by itself cancel the team countdown. A connected Downed member
  still counts as required and must remain inside the extraction area.
* On definitive Defeat `IsAlive` becomes false, so the next tick cancels with
  `CancellationReason.CharacterNotAlive`. `ExtractionSanctuary` also cancels its ritual when
  `owner.IsAlive` is false. No new extraction code is needed for the per-player interruption.
* `TryBeginExtraction` requires `IsAlive` only; a Downed player may begin a countdown if the
  start call reaches the controller. The **Sanctuary ritual start** is an interaction, which the
  Downed interaction gate rejects. A Downed player can therefore continue an extraction already
  started, but cannot start the ritual. GD 13 says a Downed player "can extract"; whether that
  includes starting the ritual while Downed is an open question (section 17).
* Extraction today is **per player**. There is no code that re-evaluates a required team when a
  member is defeated. Re-evaluating the required team on Defeat is a **TASK 453 / GD 06
  requirement**: it must read the participant `Defeated` state (the only terminal signal Downed
  produces), not `IsDowned`. This document adds no extraction logic.

## 14. Forced definitive Defeat and raid closure

Contract (Planned, no task):

```text
PlayerCharacter
    internal void ForceDefinitiveDefeat()
        // State Authority only. If IsDowned: ClearDownedState() (reserve ignored),
        // set DefeatedCycle = DownedCycle, DefeatCauserEntityId = 0, then HandleDeath().
        // If Active: set Health to 0 through the dedicated restore/clamp path, then HandleDeath().
        // Idempotent: a second call after Defeat is a no-op.
```

It is not implemented because **no current system defeats players on collapse**. Verified:
`Dungeon Pressure` code references no player damage or Defeat, and
`NetworkSpawnManager.AbortRaidingParticipantsForClosure` moves `Raiding` participants (including
retained Downed ones) to `Aborted`, not `Defeated`, with no corpse. If GD 10 ("absolute close forces
definitive Defeat") is meant to mean Defeat rather than Abort for Downed players, that is a
Game Design conflict with the current closure behavior and needs a decision before implementation.
`ClearDownedState()` already exists as the internal primitive ("used by forced definitive defeat").

## 15. Disconnect

Implemented (`NetworkSpawnManager.OnPlayerLeft`, `RaidParticipantConnectivity`, `RaidConnectivityContinuityArchitecture.md`):

* A `Raiding` participant (Active or Downed) is retained on disconnect, as long as they have a valid decider teammate and configuration. The Host removes the avatar's input authority and tracks the participant's connectivity state and budget.
* For a Downed avatar, the reserve keeps draining and the avatar can still take damage. Depletion runs the normal
  `HandleDeath` path; `TryMarkDefeated` is keyed by `CurrentAvatarId`, not `PlayerRef`.
* While retained and still `Raiding`, the participant counts in `HasRaidingParticipants` and is
  aborted by `AbortRaidingParticipantsForClosure`.

Recovery behavior (TASK 452, US-52; the Self-revive row remains planned):

| Case | Behavior |
|---|---|
| Downed player disconnects, no session | Retained (if eligible); budget consumes. Continues draining; can still be revived or defeated (GD 13 §11). Can reconnect to resume. |
| Downed player disconnects during a session | Session continues and may complete. Reconnection restores input authority to the Active avatar. |
| Reviver disconnects | Session is interrupted (section 7) |
| Downed disconnected player is revived | Returns Active with Health 1 and no input authority until reconnect; reconnects directly to Active state. |
| Self-revive started, then disconnect | Not interrupted; may complete, consume the item and return Active without control (GD 13 §11; TASK-236) |

The Accelerated Resolution evaluator treats a disconnected-but-retained Downed member as Downed
(it still counts and is accelerated) and a disconnected Active member as not a route (confirmed by
the project owner for TASK-321). A disconnected Downed member without a running session is not a
route either, even when it carries a Self-reviver, because nobody can act; a session already in
progress still counts.

## 16. Host Migration

Host Migration is an MVP requirement (decision of 2026-11-01, FIX-US-08: the Raid and other players' equipment/loot cannot depend on a single person); the live Game Design documents are pending their update. Contract for everything this document adds:

* All Downed, recovery, accelerated and attribution state is `[Networked]` on the avatar
  (`IsDowned`, `DownedHealth`, `DownedCycle`, recovery session fields, `SelfReviveUsed`, `AcceleratedDrainPerSecond`,
  `DownedCauserEntityId`, `DefeatCauserEntityId`, `DefeatedCycle`). Fusion copies them with the
  avatar through `HostMigrationSnapshotRestorer` (`NetworkObject.CopyStateFrom`).
* Every new `Spawned()` must follow the existing guard
  `HasStateAuthority && !HostMigrationRestoreUtility.IsRestoreSpawn(this)` before any fresh
  initialization, as `PlayerDownedStateNetworkController` does today.
* `TickTimer Completion` is a Fusion value that survives migration; the recovery component
  revalidates the session on every authoritative tick (reviver resolves, cycle, range) and clears
  it when any check fails, which is what interrupts an open session after a migration.
* The coordinator keeps no state of its own: it recomputes from restored avatar and participant
  state on its first tick after the recovery window.
* **Known limitation (TASK 452):** an open recovery session is **interrupted, not resumed**, by
  Host Migration. `ReviverId` and `RevivingTargetId` are `NetworkId`s that migration does not
  remap, so the restored session fails to resolve its reviver on the first authoritative tick and
  is cleared safely (the Downed player keeps the reserve and a reviver can start again). Not
  validated with a real migration.
* **Disconnected retention (FIX-51, Implemented, unvalidated for Downed):** the Host's disconnected
  registry is runtime-only and is not in the snapshot, but the replacement Host re-registers a
  `Raiding` participant (Active or Downed) that is `IsDisconnected` with budget left from the replicated
  `RaidParticipantConnectivity` state (`HostMigrationRetentionPolicy.Classify`), pausing its budget
  during the recovery window (see `HostMigrationRecoveryArchitecture.md`). That a disconnected
  Downed avatar keeps draining and reaches Defeat exactly once after a real migration has not been
  exercised with a Downed participant.

## 17. Open questions

| # | Question | Owner | Default used in this document |
|---|---|---|---|
| Q1 | Final Downed drain rate, damage multiplier, movement multiplier | Game Design / balance | 2.5/s, 1.0, 0.35 (provisional, serialized) |
| Q2 | Does Accelerated Resolution revert if a route reappears? | Game Design | Latches until exit or Defeat |
| Q3 | Self-revive restored Health per item variant; Self-revive and handoff durations | Game Design | Resolved (FIX-78 / TASK-236): 25 HP definitive, automatic self-revive initiation upon completed handoff, 5 s Self-revive, 1 s handoff, 0.3 s tap window, serialized on `PlayerDownedRecoveryNetworkController` |
| Q4 | Revive range, hold duration, Accelerated Resolution seconds | Game Design / balance | Revive resolved: 4 s and 1.5 u, serialized on `PlayerDownedRecoveryNetworkController`. Acceleration resolved by GD 13 sections 9 and 15: ~5 s, configurable, serialized on `PlayerDownedStateNetworkController` (TASK-321) |
| Q5 | Can a Downed player start the Sanctuary ritual, or only continue one in progress? | Game Design (GD 06 / 13) | Resolved by GD 06 §11 (only an Active member starts the ritual; becoming Downed does not cancel it) and GD 06 §13/§16 (the countdown starts by presence, so a connected Downed player in the area counts and can complete). The interaction gate already matches the start rule. Presence-based countdown acceptance of a Downed player is not yet verified by tests |
| Q6 | Does Dungeon absolute close force Defeat or Abort for Downed players? | Game Design (GD 10) | Resolved by GD 10 §5.1 and GD 13 §13: absolute close gives definitive Defeat to everyone still inside, ignoring reserve and recovery. **Implementation gap:** closure currently aborts `Raiding` participants, Active ones included (pre-existing). Owner: TASK 453 or a Dungeon Session task; section 14 describes `ForceDefinitiveDefeat` |
| Q7 | Do "both immobile" and "interrupted by movement" mean any movement, including the Downed's limited movement and knockback? | Game Design | Resolved: voluntary movement (`IsMoving`) of either avatar interrupts; knockback interrupts only when it breaks the range (checked by `PlayerDownedRecoveryNetworkController`, not a knockback signal). Doc 18 §6.4 / Doc 13 §5 reject new/replacement knockback on an already Downed avatar; previously authorized travel completes unless definitive Defeat cancels it on the next movement tick |
| Q8 | Reviver damage detection: any `Health` loss, or any hit including fully mitigated ones? | Combat Design | Resolved as a detectability decision: `Health` loss (polling); fully mitigated hits do not interrupt |
| Q9 | PvP Last Hit attribution rules and amounts | GD 19 §§4–6, 14; balance decision | Resolved for TASK-246 / FIX-80: section 11, base 25, floor-half Assist (12), default Assist limit 0 (unlimited: every eligible teammate; GD 19 §6.2), lethal Empower assist forwarding |

## 18. Implementation status

| Item | Status | Reference |
|---|---|---|
| Downed reserve rules, controller, damage pipeline hooks | Implemented (TASK 451) | `562b077f`, `5765d017`, tests `2af5a355` |
| Action gates (attack, shield, consumables, Loot, interaction, equipment) | Implemented (TASK 451) | `066356fc` |
| Limited movement, no Sprint | Implemented (TASK 451) | `5d21e50d` |
| Weapon visuals hidden | Implemented (TASK 451) | `5ff7c40e` |
| Disconnect retention | Implemented (TASK 451) | `dc4745d5` |
| Downed docs (combat, movement, defeat, migration) | Implemented (TASK 451) | `ff95a44b`, `ea9be1d4` |
| Exit contract, `ForceDepleteForRecovery`, `RestoreHealthAuthoritatively`, pure rules | Implemented (TASK 452) | `84063f59`, `93ac7eeb` |
| Recovery session owner, `IsInteractHeld`, drain gate, damage observer | Implemented (TASK 452) | `5ff5208b` |
| Revive interactable (supplemental registry slot), incompatible-action gate | Implemented (TASK 452) | `d88d5c01` |
| End-to-end and interruption PlayMode coverage | Implemented (TASK 452) | `4bdf7d7f` |
| Revive progress UI and feedback (GD 13 §14) | Implemented (TASK-215), pending Host/Client validation | `RaidDownedHudPresenter`, outcome record in section 7 |
| Revive pose | Planned | no task |
| Downed black-and-white post-process | Implemented (TASK-254), pending visual and Host/Client validation | section 9.1 |
| Attribution fields and damage hook signatures | Implemented (initial TASK 453 slice; section 11) | This change |
| PvP credit consolidation/freeze at Downed | Implemented; single-runner PlayMode verified, Host/Client pending | TASK-246, section 11 |
| Extraction re-evaluation on Defeat | Pending | TASK 453 |
| Forced definitive Defeat on absolute close (Q6 gap) | Planned | TASK 453 or a Dungeon Session task |
| Self-revive item, consumption, handoff, Self session | Implemented; single-runner PlayMode verified, Host/Client pending | TASK-236, section 7.1 |
| Accelerated Resolution coordinator | Implemented; single-runner PlayMode verified, Host/Client pending | TASK-321, section 10 |
| Mana runtime interaction | Planned | no task (no Mana runtime exists) |
| Downed pose (Enter, Idle, Move, Recover) | Implemented, pending Host/Client validation | section 9.2 |

## 19. TASK 450 coverage

| TASK 450 scope item | Section |
|---|---|
| Authoritative owner of Active/Downed | 3 |
| Downed Health representation | 4 |
| Separation normal Health vs Downed Health | 4 |
| Transitions Active->Downed, Downed->Active, Downed->Defeat | 5, 6 |
| Damage pipeline integration | 5 |
| Excess damage of the entry hit | 5 |
| Drain | 4, 5 (T3), 7 (pause) |
| Accelerated Resolution | 10 |
| Functional restrictions while Downed | 9 |
| Ownership of a recovery in progress | 7 |
| Relation with the interaction system | 8 |
| Disconnect | 15 |
| Extraction while Downed | 13 |
| Integration with `NetworkRaidParticipant` | 12 |
| Corpse and Loot | 12 |
| Spectator and Results | 12 |
| Separate record of Downed causer and Defeat causer | 11 |
| Host Migration requirements | 16 |

| Acceptance criterion | Where |
|---|---|
| Downed is recoverable, not Defeat | 1, 3, 12 |
| Different sources of truth for Health and Downed Health | 4 |
| Fatal damage redirects to Downed without early terminal resolution | 5 |
| Table of which component owns each transition | 5 |
| Corpse, Loot, spectator, terminal results belong to Defeat | 12 |
| Disconnect and Host Migration interaction defined | 15, 16 |
| No duplicated extraction / Loot / Results responsibilities | 12, 13 |
| Assisted revive and future recovery forms share the base state, outside the Health controller | 6, 7 |

## 20. TASK 452 coverage

| GD 13 interruption row | Covered at |
|---|---|
| Release of Interact | PlayMode (`PlayerDownedRecoveryPlayModeTests`) |
| Voluntary movement of the reviver | PlayMode with real input (`PlayerDownedReviveFlowPlayModeTests`) |
| Voluntary movement of the Downed | PlayMode with real input (`PlayerDownedReviveFlowPlayModeTests`) |
| Range loss | PlayMode (teleport); a knockback that breaks range: rule level only |
| Damage to the reviver / to the Downed | PlayMode |
| Incompatible reviver action | PlayMode: attack, consumable, equipment, Loot transfer and drop. Shield defense and a new interaction by the reviver: rule level and code review only |
| Reviver Downed | PlayMode |
| Reviver disconnect | PlayMode (avatar despawn); participant leaving `Raiding`: rule level only |
| Downed definitive Defeat | PlayMode |
| Downed disconnect does not interrupt | PlayMode (input authority removed); the real retention path is covered by TASK 451 tests |
| Retry from zero, no replay of a held input, full flow to Active with 1 HP and Stamina 0 | PlayMode |

Not validated (manual): Host and Client with two instances in both directions, a real disconnect
of either player during a session, and Host Migration in the middle of a session (section 16).

## 21. TASK 453 technical debt (2026-10-04)

**TASK 453 remains partial.** The initial attribution fields and damage hooks are implemented;
the remaining integration and validation gaps below are recorded as debt, not waived acceptance
criteria. HacknPlan remains the work-tracking source of truth; this section records technical
evidence and closure checks without creating another tracker or changing approved contracts.

| Debt | Current evidence and impact | Closure check |
|---|---|---|
| Frozen PvP Last Hit / Assist | Implemented by TASK-246 (section 11): entry freezes credit, definitive Defeat confirms it once, revive cancels it. Contribution history remains window-based across cycles. | `PvpCombatCreditPlayModeTests` (31 tests, passing) covers ordered hits, finishers, revive/new cycles, support, terminal recipients, retry and state copy. Real Host/Client sessions and Host Migration remain unverified. |
| Required-team extraction composition | Section 13: extraction is currently per player; no owning composition path has been identified for required-team re-evaluation. A member's definitive Defeat must update eligibility without treating Downed as terminal. | Identify the existing extraction owner before changing it; verify connected Downed presence/countdown, Defeat interruption and required-team re-evaluation. Do not invent a second coordinator. |
| Disconnected Downed retention after migration | Section 16: FIX-51 re-retains a disconnected `Raiding` participant (Active or Downed) with budget left on the replacement Host from replicated connectivity state. Drain, damage and exactly-once Defeat of a disconnected Downed avatar after a real migration are unverified. | Verify retention, drain, damage and exactly-once terminal resolution of a disconnected Downed participant across a real Host Migration. |
| Absolute close: Abort versus definitive Defeat | Sections 14 and 17/Q6: closure currently aborts `Raiding` participants; the documented GD rule requires definitive Defeat for everyone still inside. Ownership between TASK 453 and a Dungeon Session task remains unresolved. | Confirm the owning task/system, then verify authoritative, idempotent forced Defeat for Active and Downed avatars, ignoring reserve/recovery and using existing corpse/Loot/Results owners. |
| Multiplayer and migration proof | The focused tests reported for the initial slice do not establish Host/Client or migration behavior. Sections 12-16 still require runtime evidence. | Run Host/Client in both roles, damage/drain Defeat, revive and a second Downed cycle, extraction races, real disconnect and Host Migration; check exactly-once corpse, Loot and terminal Results. |

### Operational blockers (separate from gameplay debt)

The implementation attempt reported a commit blocked by `.git/index.lock`, a test-associated
`ProjectSettings/EditorSettings.asset` change from `0` to `1`, and extraction-configuration errors
in the Unity Console. Their root causes are not established here. Preserve the current source
slice, font and serialized settings; do not remove the lock or revert assets speculatively.
Native review and the work-unit commit remain pending. These observations are not new gameplay
requirements and do not prove the extraction integration debt caused the Console errors.
