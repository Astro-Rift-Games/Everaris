# Player Combat Architecture

> **Elevation & Verticality Contract (US-94 / Doc 24):** Same-cota melee filtering, 3D-lite projectile
> height intersection, contextual height aiming (`ContextualHeightAimRules`), cota-scoped AoE and action
> blocking during `Climbing`/`Falling`/`Landing` are governed by
> [ElevationArchitecture.md](ElevationArchitecture.md).

## Shared aim direction

`PlayerMovementNetworkController` resolves locomotion-facing after the player's kinematic
displacement, then lets a valid cursor direction override it only for a same-tick
`PrimaryAttack` or `Interact` intent, an accepted shield defense or an accepted aim stance.
It writes the synchronized `FacingDirection` and, independently of it, the synchronized
continuous `AimDirection`, and runs before `PlayerCombatNetworkController` in every Fusion
simulation tick. Combat never reads the cursor or `_attackOrigin` to aim; it consumes only
those two finite, normalized networked directions:

* **Melee** commits `FacingDirection`, the contextual facing.
* **Ranged** commits `AimDirection`, the continuous cursor aim, so the shot leaves along the
  cursor whatever the body faces (`PlayerAimMath.TryResolveAttackDirection`). A missing or
  near-zero aim, such as an unrestored legacy value, falls back to `FacingDirection`.

`_attackOrigin` remains the physical `AttackRequest.Origin`. `LastAttackDirection` is
not continuous aim state: it commits at an accepted melee swing or ranged wind-up,
together with the original weapon identity, origin, type, acceptance tick and sequence for presentation.
Its direction is the one the attack committed: `FacingDirection` for melee, `AimDirection` for ranged.

This document describes the design, components, network authority, data contracts, and simulation mechanics of the Player Combat System in Project Grimhold.

## Equipped-hand attacks (TASK-222)

Equipment resolves each active set hand independently: `PrimaryAttack` uses Main Hand and
`SecondaryAction` uses Off Hand. Weapons attack; shields defend from their own hand's input.
Two-handed weapons still attack on Primary and retain Secondary aim stance. A set must contain
at least one eligible weapon, in either hand; a shield alone does not make a set offensive.

`PlayerCombatNetworkController.HandAttacks` snapshots four `WeaponHandAttackState` values,
one per hand slot in Set A/B. Each holds an independent `WeaponAttackTiming` interval,
accepted release payload and confirmed presentation identity/timeline. Inactive sets continue
absolute tick deadlines. `WeaponExecutionEndTick` is a separate offensive exclusion deadline:
set switching and new offensive starts are rejected during it, not throughout cooldown.
A single tick accepts at most one attack, with Main-first arbitration. Defense retains priority
and suppresses new attacks. Rejected Press input is consumed, never queued for later execution.

`WeaponDefinition.ExecutionWindowSeconds` is finite, nonnegative and configurable, with a
provisional 0.20-second Balance default. It is independent of Attack Interval and release delay.
The other hand may start after the window even while the first hand has a pending release;
a hand with its own pending release cannot replace it. Both weapon inputs retain Press/Hold
semantics and consume their own full Stamina cost once at valid acceptance. The previous basic
attack path did not debit Stamina; TASK-222 adds this missing rule. Failed preflights never spend
Stamina or publish intervals, windows, sequences or releases.

State Authority accepts and releases only on forward ticks. Melee snapshots its accepted
statistics and direction; the source slot/weapon must still be active when damage resolves.
Using the other hand does not invalidate that source. Ranged snapshots remain independent of
later selection. All pending flags are consumed before external damage or projectile spawning.
Death, Downed, consumption, disabled combat and phase exit cancel pending work, without resetting intervals.
Consumption blocks both equipped-hand starts and their presentation. `HasPendingAttackRelease` includes
all four hand snapshots as well as legacy releases, so timed consumables cannot interrupt accepted work.

`TryGetAttackStatus(EquipmentSlot, ...)` presents a hand's interval; the existing primary query
is a Main-hand wrapper. The single-strategy API/timer remains only as the compatibility route
for avatars and fixtures without an active Equipment set, not a shared equipped-hand cooldown.
`AttackPerformedEvent.SourceSlot` identifies the originating hand. Presentation observes each
slot sequence independently, dispatches coalesced snapshots in acceptance-sequence order, resumes
pending timelines without start audio, and does not let
Off-hand events replace Main-hand Animator/VFX timelines.

## Combat action cycle (TASK-248)

Game Design 17 §4-§7 and §9 own the cross-action rules; this section maps them onto the
equipped-hand path.

- **Attack during Sprint.** `IsOffensiveStartRequested(buttons)` reports a weapon start the active
  set can accept this tick (Press/Hold input mode, hand availability, defense priority). Movement
  ends Sprint on that same tick, before combat accepts the attack; locomotion continues at normal
  speed. Sprint stays suppressed during the Execution Window and any pending release, and resumes
  automatically if still held. See `PlayerMovementArchitecture.md` §20.1.
- **Weapon Set switching.** It is rejected during `WeaponExecutionEndTick` and ability execution and
  allowed right after, even while Attack Intervals continue.
- **Load state (Crossbow).** `WeaponDefinition.UsesReload` and `ReloadSeconds` (Reload Time) are
  separate from `AttackIntervalSeconds` (Shot Interval). Each hand's `WeaponHandAttackState.Reload`
  (`WeaponReloadState`) becomes Unloaded on a committed shot. The authority advances it on forward
  ticks once the hand's release has resolved, while its set is active, the avatar is not sprinting,
  alive and not Downed, and combat is enabled. Any tick that does not meet those conditions
  discards partial progress, so Sprint, a set switch or Downed interrupt the reload, and it restarts
  from zero. Movement, damage and consumption do not interrupt it. An Unloaded hand is unavailable.
  A stowed Loaded weapon stays Loaded. Reload costs no Stamina. Light Crossbow uses a provisional
  1.3-second reload: 0.3 s release plus 1.3 s reload keeps the uninterrupted 1.6-second baseline cycle.
- **Mutual exclusion.** Weapon attacks, abilities and consumable activations reject each other while
  executing. A rejected request never cancels or queues the running one and spends no resource.
- **Stamina.** A hand start checks the weapon's full cost before acceptance and debits it once at
  valid acceptance (TASK-222).

Off-hand weapons reuse the existing grip/renderer, but never the right-hand sprite or its absolute
pose. `OffHandAnimationGenerator` derives six left-hand clips from the weapon's assigned Main Hand
set and the real directional idle hand/grip anchors. The source set explicitly authors `OffHandStroke`:
- `Reanchored` (default): in VisualRoot space the grip follows
  `offNeutral + (sampledMainGrip - mainNeutral)`, preserving rotation/scale deltas.
- `Mirrored`: reflect across the canonical facing axis `f` in VisualRoot space:
  `M(v) = 2 dot(v,f) f - v` (preserving Z). This is not screen-X reflection on diagonals.
  Rotation deltas reverse their planar angle; scale deltas remain unchanged.
  Sword1H and MagicSword use the canonical slash contract below. Rapier/Dagger thrust sets and
  Wand casts remain Reanchored. Mirrored + FreeAim is rejected by weapon validation.

### Canonical one-handed slash presentation

ArmingSword (Sword1H) and MagicSword share a body-centered 180-degree grip arc in all six facings.
The pivot is the VisualRoot origin; each facing's radius is the average distance of its two independently
sampled neutral grips from that origin. In `(forward,right)` coordinates, where `right` is `f` rotated
clockwise 90 degrees, Main traverses +135 to -45 degrees and Off traverses -135 to +45 degrees.
The blade points radially outward. Named tunable angle constants live on `DirectionalAttackAnimationSet`.
Generated Main clips replace south-source XY geometry, while preserving anatomical sprites, scale,
sorting, duration, release and gameplay timing. Thrusts, casts and two-handed weapons are unchanged.

The source angular curve's two turning keys define anticipation/stroke/recovery boundaries. Normalized
source angular progress drives the canonical stroke; anticipation blends from neutral to its back-side
start and recovery blends back to neutral. ArmingSword's stroke is .15–.45 s and recovery ends at .60 s;
MagicSword's stroke is .30–.55 s and recovery ends at .80 s, before its .85 s clip end. Generated sets
store both the stroke window and authored recovery endpoint. Off mirrors the absolute Main path about
the body during the stroke; a phase-weighted anatomical-neutral correction outside the stroke ensures
it returns to its own left-hand idle grip at the same authored recovery endpoint.

Both modes retain the drawn left sprite, clip duration and release timing.
The generated pose compensates for the left sprite's own grip. Derived sets copy the source mode and
store neutral Main grip positions and a neutral grip rotation basis. The presenter uses that basis to
reflect the complete blade path, including facing and angular correction, not only the animated hand.
Weapons sharing a Main Hand set also share its derived set; no hand-authored duplicate is required.

`PresentationConfig.OffHandAttackAnimationSet` and `GetOffHandAttackClip` are additive. The original
Main Hand selector is unchanged. Missing left clips never fall back to right clips: the held item keeps
its base pose and the presenter reports missing generated configuration once per equipped definition.
Legacy definitions may omit the field; two-handed definitions must not reference an Off Hand set.
The production six-weapon one-handed catalog must pass
`Tools/Animations/Validate Off Hand Attacks`; regenerate with `Tools/Animations/Generate Off Hand Attacks`.
The generator updates existing assets in place, preserving GUIDs, and only saves its owned assets.
Main directional generation refreshes affected left sets through clip references, not weapon names.
Derived assets use `_OffHand` beside their source assets. Do not edit them manually: change the Main
source or the directional neutral art, regenerate, then validate. A source/dependency signature detects
stale derivatives, including unsaved stroke-mode changes; bump the generator format version when changing
the retargeting algorithm. Format `off-hand-retarget/5-facing-axis-slash-recovery` includes facing-axis reflection, canonical slash phase metadata and the authored recovery endpoint. Reflected planar Euler keys and tangents preserve the Main clip's interpolation. Dense canonical slash curve groups are replaced atomically to avoid Unity transform-axis key-index assertions; other generators retain their existing serialized ordering.

`OneHandPoseSampler` samples the generated LeftHand/OffHandGrip hierarchy on an owned inert rig,
reset before every sample. It never seeks the live Animator. Its transient overlay captures only
hand/grip transforms and hand sprite/sorting, not renderer visibility. `PlayerWeaponPresenter.Update`
releases the previous overlay before normal animation; LateUpdate applies the new one after the
Animator and Main/shield base consumers. Finish, cancellation, set changes, disable and disposal
restore the evaluated base rather than leaving unkeyed attack values in idle/walk. Final item sorting
observes the sampled hand. `PlayerArmorPresenter` runs after the weapon presenter so gloves use the
same frame's left sprite and sorting. Main shields cannot borrow an already-overwritten offensive pose.

Generated per-direction origin offsets translate Reanchored melee VFX without changing their stroke.
For canonical Mirrored slashes, Main and Off VFX arc centers are the body origin. The Main poses are
calibrated from the shared sprite sequence's first/last opaque centroids; their reach offsets equal the
measured grip radius, so size follows grip radius plus blade reach. Off reflects both position and axis
across `f` (`rotation' = R(2 facingAngle) inverse(rotation)`) and negates local Y scale, so placement and
sprite sweep reflect together. Non-canonical Mirrored poses retain neutral-grip anchoring but use the
same facing-axis reflection. Sorting, size, playback time and release remain unchanged.
FreeAim VFX use the actual animated holding grip and continuous aim through the shared free-aim pose
contract. Independent Off Hand timelines do not replace Main Hand state. `SecondHandPresentation`
continues owning generated two-handed support-hand motion; it is not repurposed for Dual Wield.

Host Migration copies hand snapshots, interval/window deadlines and release flags with the avatar.
Fresh-spawn initialization is skipped on restore. Equipment reconstructs local executors without
resetting those deadlines or overwriting accepted payloads. Real Host/Client visuals and multi-process
migration remain separate validation requirements; value-copy tests alone do not prove them.

## Architectural Overview

The combat system is built on a modular, strategy-based architecture designed to support deterministic and authoritative multiplayer combat using **Photon Fusion 2.1** in Host/Client mode. It separates:
1. Input capture and transport.
2. Network boundaries and state tracking.
3. Attack execution strategies (Melee and Ranged).
4. Projectile spawning and physical simulation.
5. Entity registration and collision resolution.

```text
PlayerInputReader (Local Input)
   │
   ▼
FusionInputProvider (Transport)
   │
   ▼
PlayerCombatNetworkController (Network Boundary)
   │
   ├── [AttackSequence, Cooldown Timer, HasActiveAttack]
   ├── PlayerShieldDefenseNetworkController
   │      └── [IsDefending, active Off Hand shield, frontal coverage]
   ▼
Optional Active Strategy (IAttack: MeleeAttack / RangedAttack)
   │
   ▼ [Ranged Strategy]
FusionProjectileSpawner (Network Spawner)
   │
   ▼
NetworkProjectile (Authoritative Simulation) ──► EntityRegistry & IDamageResolver
```

---

## Key Components

### 1. Data Contracts and Interface Definitions (`IAttack`)
The current basic weapon attack strategies implement this contract:
* **`IAttack`**: Interface defining the execution strategy for the active basic weapon attack.
  * `AttackType Type { get; }` (Melee, Ranged, etc.)
  * `float CooldownSeconds { get; }`
  * `AttackInputMode InputMode { get; }` (Press or Hold)
  * `AttackResult Execute(in AttackRequest request)`
* **`AttackRequest`**: Encapsulates attacker context:
  * `EntityId AttackerId` (resolved from `CharacterBase`)
  * `Vector2 Origin`: The world-space attack origin provided by the character combat controller. For ranged attacks, the final projectile origin may include the configured spawn offset.
  * `Vector2 Direction` (normalized shoot direction)
  * `int SimulationTick` (the exact Fusion tick of execution)
* **`AttackResult`**: Captures execution success or detailed failure reasons (Cooldown, MissingConfiguration, InvalidDirection).

### 2. Network Controller (`PlayerCombatNetworkController`)
Serves as the network boundary for the current basic weapon attack flow:
* Owns the current basic weapon attack flow; it is not the runtime contract or owner for character abilities.
* Extends `NetworkBehaviour` and processes combat input during Fusion simulation ticks.
* Only State Authority validates and executes attacks. Irreversible player execution/spawning runs on forward ticks, not resimulation.
* Owns per-slot `RangedAttackRelease` and `MeleeAttackRelease` snapshots (plus legacy snapshots for the neutral Equipment compatibility route). Both advance before reading input, independently of the active strategy.
* Listens to player input commands (e.g., `PrimaryAttack` button and `AimWorldPosition`).
* Synchronizes `AttackSequence` using a `[Networked]` state variable to ensure clients replicate visual presentation smoothly.
* Handles combat cooldowns authoritatively via network tick timers (`TickTimer`).
* Represents strategy presence through the authoritative `[Networked]` `HasActiveAttack` state, independently from `IsAttackEnabled`.
* Delegates execution to the local `IAttack` only when both authoritative presence and a valid local implementation exist.
* Stores the duration associated with the attack that started the current cooldown so proxies can present it without resolving the concrete strategy.
* Rejects primary/hand attacks while `PlayerAbilityRuntimeNetworkController.HasActiveExecution` is true. This gate covers `TryGetAttackStatus` availability, authoritative acceptance and the legacy path. `AttackFailureReason.AbilityInProgress` is appended to the enum; rejection neither cancels the ability nor queues the attack. `CombatFeedbackPresenter` does not present this reason or pulse the cooldown.

An absent strategy is a valid neutral gameplay state. Primary-attack input still advances
the replicated button history but produces no execution, cooldown, sequence, rejection, or
feedback. `TrySetActiveAttack` and `TryClearActiveAttack` are State-Authority-only operations.
Neither operation changes a pending cooldown or its recorded duration, preventing strategy
changes from bypassing recovery time. Runtime dependency caching never discovers a replacement
strategy implicitly after an explicit clear.

On a fresh State Authority spawn, strategy presence is initialized from the serialized source
only after it resolves as `IAttack`; cooldown, cooldown duration, and attack enablement receive
their explicit fresh baselines. A spawn restored by `HostMigrationRestoreUtility.IsRestoreSpawn`
does not overwrite those networked snapshots.

`PlayerWeaponEquipmentNetworkController` is the single authoritative source of the Raid avatar's
Equipment. It owns two Weapon Sets (`Main Hand + Off Hand`) plus `Helmet`, `Armor`, `Gloves`
and `Boots`, and one active Set selection that requires an eligible weapon in at least one hand. Each
slot replicates the deterministic `LootDefinitionCatalog` index plus one (`0` means empty), with
weapon modifiers alongside it, never backend instance IDs
([Item Instances §6.3](ItemInstanceArchitecture.md#63-raid-transport)).
Every Equip intention names its exact `EquipmentSlot`. One-handed weapons may occupy either hand;
two-handed weapons may occupy only Main Hand and derive the blocked state of the matching Off Hand.
Equipping a two-handed weapon displaces both hands in that Set, while the other Set is untouched.
Unequip intentions identify one slot and return exactly one unit to `PlayerLootReceiver`.
Input Authority expresses those discrete intentions and State Authority validates and commits them
during `FixedUpdateNetwork`. Before writing, State Authority simulates extraction of the incoming
unit and return of every displaced unit, validates capacity, ownership, provenance, catalog and
attribute requirements, then commits the exchange. A rejected operation mutates neither Inventory,
Equipment, provenance, revision, active Set nor attack strategy.

Slot compatibility lives in `EquipmentSlotRules`, not in Loot. `LootCategory` only classifies the
unit (`Weapon`, `Shield`, `Helmet`, `Armor`, `Gloves`, `Boots`); deciding which slot may receive it is an
Equipment rule. `PlayerLootReceiver` is never the source of truth for what is equipped.

Each offensive hand of the active Weapon Set resolves `LootDefinition -> WeaponDefinition -> AttackConfig` together
with the participant's effective `CharacterAttributeState`. Equipment resolves the weapon's
`WeaponInstanceModifiers` to runtime contributions, calculates effective damage through the
single canonical `WeaponDamageCalculator`, and builds a
local, non-replicated `AttackExecutionParameters` value from the active weapon's damage, type,
interval, effective range and knockback (original PE, not world units/s), configures the shared `MeleeAttack` or `RangedAttack`
executor, and assigns it
through `TrySetActiveAttack`. Inserting an inactive weapon never reconfigures either executor.
Armor changes do not rebuild the weapon strategy or disturb the authoritative cooldown; their
`EquipmentRevision` change invalidates the separate local armor-statistics projection. Slot-selection input travels in the normal
`PlayerNetworkInput` buttons; it uses no RPC and preserves the authoritative cooldown. Any mutation
of any of the eight slots advances `EquipmentRevision`, which is what presentation observes.

Equipment also observes the participant's effective-attribute revision. A testing override therefore
revalidates the active weapon requirement and rebuilds its local attack parameters under State Authority;
the same effective snapshot supplies both the requirement and the scaling calculation. If a decrease
makes the active weapon invalid, the existing authoritative invalid-active-weapon path clears the active
selection without removing the equipped unit.

On Host Migration restore, State Authority resolves the replicated slot identities and the active
slot again, rebuilding the strategy and recalculating effective damage from the restored effective
attributes without replaying equipment requests. Effective damage, armor-statistics projections and
final player runtime statistics are derived local state and are not generally replicated or persisted.
Weapon instance modifiers are persisted and transported under
[Item Instances §§4, 6](ItemInstanceArchitecture.md#6-unity-runtime).
An already accepted ranged shot is the narrow exception: the combat snapshot copies its resolved
projectile payload, so rebuilding Equipment cannot recalculate that shot. The armor
slots need no dedicated restore logic — they are ordinary `[Networked]` properties. Restored slots,
`EquipmentRevision`, effective attributes and active Weapon Set reconstruct the same projections.
ScriptableObjects and presentation state are never replicated.

`TryGetPrimaryAttackStatus` returns no presentable state while `HasActiveAttack` is false.
When presence is authoritative, the query does not require a local `IAttack`; it derives
availability from `IsAttackEnabled`, `ICharacter.IsAlive`, the ability-execution gate and the replicated cooldown, and
reports the replicated duration snapshot from the attack that started that timer. This allows
proxies to present the same cooldown without knowing strategy identity. `RaidHudPresenter`
clears its attack presentation whenever the query returns `false`, so a neutral player cannot
retain a stale weapon cooldown in the HUD.

### 3. Sustained shield defense (`PlayerShieldDefenseNetworkController`)

`SecondaryAction` is a continuous local intention bound to the right mouse button and transported
inside the normal `PlayerNetworkInput.Buttons` snapshot. State Authority derives the replicated
`IsDefending` value every simulation tick; clients never request or author defensive state through
an RPC. Missing input clears the state.

Equipment remains the only source of truth for shield availability. `Shield` is an equippable Loot
category compatible with either hand slot, never with a two-handed weapon in the same set. A valid shield in either hand is not a weapon, has no
`WeaponDefinition`, never resolves an `IAttack`, and has no attribute-requirement check. Only the active Weapon Set can sustain defense; its shield uses the input of its actual hand. The state also requires a living character and an
active gameplay phase, so releasing input, changing Set, removing or displacing the shield, defeat,
phase exit, or loss of input cancels defense on the next authoritative tick. Host Migration keeps a
restored state only when those reconstructed conditions remain compatible.

Defense has priority over attack when both intentions are present in the same tick. Movement
continues while defending, and an accepted defense aims like an attack: while `CanDefend` accepts
the held `SecondaryAction`, `PlayerMovementNetworkController` turns the replicated `FacingDirection`
toward the cursor, so the defensive cone and the six-direction presentation follow the aim.
`SecondaryAction` without a defendable shield keeps the locomotion facing. `PlayerCombatNetworkController`
does not execute either Press or Hold attacks while the current conditions accept the
secondary-action intention.

`ShieldDefenseMath` owns the deterministic coverage calculation. It safely normalizes the player's
logical `IMovementState.FacingDirection` and the direction from the player toward the impact origin,
which is the inverse of `DamageRequest.Direction`. The impact is covered when their dot product is
at least the cosine of half the configured cone. The Training Shield configures a `120` degree total
cone, therefore `+60` and `-60` degrees are included. A zero, non-finite, or otherwise unsafe input
direction fails open and receives no shield mitigation.

`PlayerCharacter` applies mitigation in this order:

```text
DamageRequest.Amount
   -> passive Equipment armor mitigation
   -> gem protection (Protección Física/Mágica, Item Instances §6.5)
   -> active directional shield reduction
   -> final Health subtraction
```

Physical and Magical damage covered by the Training Shield are reduced by `50%` after armor and gem protection. True
Damage returns before both passive armor and shield evaluation. Shield defense does not modify the
`DamageRequest`, knockback, damage feedback, or presentation contracts. `IsDefending` is the stable
replicated read model consumed by the six-direction shield presentation.

### 4. Melee Attack Strategy (`MeleeAttack` & `MeleeAttackConfig`)
Executes instant damage detection in a localized area:
* Reads radius, maximum targets and target mask from `MeleeAttackConfig`, querying candidates through `Physics2DAttackTargetQuery` (`int.MaxValue` candidate pass with dynamic overlap growth via `Physics2DOverlapUtility`) and counting only valid resolved impacts (`DamageImpactRules.IsValidImpactForSecondaryEffects`) toward `MaximumTargets` (US-98 / TASK-374), so blocked allies or invalid entities never consume target slots.
* Receives damage, type, interval, effective range and knockback (original PE) through `AttackExecutionParameters`.
* Converts effective weapon range into the query's circle-center offset as `Range - Radius` and rejects `Range < Radius`.
* Passes damage requests directly to the centralized `IDamageResolver`, which applies secondary effects (Knockback) for valid zero-effective-damage or armor-mitigated-to-zero impacts while blocking integral rejections and negative/non-finite damage amounts (`DamageImpactRules`).

### 5. Ranged Attack Strategy (`RangedAttack` & `RangedAttackConfig`)
Generates physical projectiles that traverse the world:
* Reads projectile prefab, speed, lifetime, spawn offset and impact mask from `RangedAttackConfig`.
* Receives damage, type, interval, maximum range and knockback (original PE) through `AttackExecutionParameters`.
* Integrates a configurable **`ProjectileSpawnOffset`**, configured according to the combined collision bounds of the shooter and projectile, which offsets the initial projectile spawn coordinate in the direction of the aim vector to clear the shooter's own collider bounds.
* A weapon may own its spawn point: `WeaponDefinition` carries an explicit override (`HasProjectileSpawnDistance` plus `ProjectileSpawnDistance`, finite and non-negative, ranged weapons only) that replaces the shared offset so the shot can start at the weapon tip. `PlayerWeaponEquipmentNetworkController.CreateExecutionParameters` passes it through the optional `AttackExecutionParameters` value; without it, and for enemies and traps, the shared `ProjectileSpawnOffset` applies.
* Delegates spawning requests to an `IProjectileSpawner` instance.

### 6. Projectile Simulation (`NetworkProjectile`)
Represents a networked projectile whose gameplay simulation is executed exclusively by State Authority.
* **Authority-only simulation**: Movement, collision queries, damage resolution, range validation, lifetime expiration, and despawn decisions occur only on State Authority. Proxy instances receive replicated state for presentation.
* **Kinematic movement**: Uses a kinematic `Rigidbody2D` and advances using `Runner.DeltaTime`, avoiding non-authoritative collision responses or forces.
* **Continuous collision detection**: Casts the projectile's collider across the requested tick displacement so targets cannot be skipped between ticks.
* **Physical initialization**: Aligns the Rigidbody2D, Transform, and networked spawn position before the first authoritative simulation step.
* **Physics synchronization**: When required by manually updated transforms, synchronizes the Unity 2D physics state before performing the collider cast.
* **Impact selection and owner filtering**: Registered owner colliders and registered non-damage colliders are ignored; an unregistered collider in the impact mask is treated as blocking world geometry. Each accepted cast hit becomes a classified `ProjectileContact` (`Interceptor` orb slot, `Target`, `Blocker`).
* **Contact resolution (TASK-249, Doc 18 §5)**: the pure `ProjectileContactResolver` sorts contacts by authoritative distance with a deterministic tie-break (distance, Interceptor → Target → Blocker, EntityId, slot, buffer index), keeps one contact per target/orb slot per tick event and resolves them in order. A consumed orb or a blocker terminates; a target is impacted through the projectile's re-impact policy and terminates when the impact count is reached. Contacts after termination are discarded. An orb that is no longer active is passed through and never hides a contact behind it. Damage mitigated to zero does not terminate the projectile.
* **Impact contract**: serialized per prefab on `NetworkProjectile`: `ProjectileReimpactPolicy` (`OncePerTarget`, `OncePerContact` — new impact after leaving and re-entering — or `PeriodicPulse`), maximum impact count (1..255; default 1) and pulse interval. `ProjectileImpactSettings` validates it in `Spawned`; an invalid contract logs an error and the projectile despawns without impacts. The defaults (`OncePerTarget`, 1 impact) reproduce the previous first-contact behavior for every existing prefab. Continuous-contact policies also query overlaps the projectile is already inside.
* **Re-impact state**: `AppliedImpactCount`, `NextPulseTick` and an 8-entry `[Networked]` ledger (target EntityId, last contact tick) are flight state copied with the snapshot. A full ledger fails closed (no new impact). Ledger EntityIds are not remapped by the Host Migration restorer; this only matters for multi-impact prefabs, none of which exist yet.
* **Termination guarantee**: `ImpactConsumed` is committed on the terminating contact before despawn, so no later tick or cast result can reapply it. Functional disappearance is immediate; impact VFX observe `Despawned` independently.
* **Range and lifetime**: Tracks the exact traveled distance and a network `TickTimer`. The final movement step is clamped so the projectile never exceeds its configured maximum range.
* **Obstacle behavior**: A collider without a registered damageable entity still blocks and despawns the projectile but does not produce a damage request. A wall blocks/despawns the projectile without damage.
* **Collision volume**: The projectile prefab defines a gameplay collider whose effective world-space size is independent from unintended visual scaling. The current implementation validates or adjusts the CircleCollider2D radius during initialization to prevent prefab scale from producing an oversized world-space collision volume.

### 7. Entity Identity (`EntityRegistry`)
A fast-lookup database mapping physical colliders (`Collider2D`) to gameplay entity identities (`EntityId`) and damageable contracts (`IDamageable`):
* Allows the projectile simulation to instantly identify targets without expensive `GetComponent` searches.
* Enables precise owner filtering by checking `BelongsToOwner(Collider2D)`, ensuring a projectile never collides with its shooter or any of its child-objects, while allowing impacts against other players/enemies.
* Keeps explicit damage-collider registration separate from general collider identity. Damage queries use the explicit set when present and retain all-collider fallback behavior for legacy or non-character damageables.

### 8. Fatal PvE Kill Experience

An authoritative `DamageResult` with both `IsApplied` and `IsFatal` identifies the unique Last
Hit used by the PvE Kill Experience producer. `DamageResolver` resolves the target's independent
`IKillExperienceSource` and the attacker's current stable Raid participation, then invokes the
source synchronously. The source requests ledger application before setting its replicated
one-shot flag, so rejected rewards remain available and accepted deaths cannot reward twice.
This direct relationship introduces no gameplay event, RPC, transaction service or coordinator.
Damage policy now uses authoritative initial Raid team affiliation (see Friendly Fire below).
PvP reward attribution remains outside this PvE Kill Experience contract.

---

## Implementation Status

| Component | Status | Responsibility | Notes |
| :--- | :--- | :--- | :--- |
| **`PlayerInputReader`** | Fully Implemented | Captures local buttons/aim and packs into `PlayerNetworkInput`. | Relies on local Unity input wrappers. |
| **`PlayerCombatNetworkController`** | Fully Implemented | Handles network input, authoritative optional strategy presence, TickTimer cooldowns, and local strategies. | Structural dependencies remain required; an attack strategy is optional. |
| **`PlayerShieldDefenseNetworkController`** | Implemented | Derives replicated sustained defense and evaluates the active shield's frontal coverage. | Six-direction shield presentation is driven by `IsDefending`. |
| **`MeleeAttack`** | Fully Implemented | Melee execution strategy, queries targets, resolves damage. | Behavior comes from `MeleeAttackConfig`; resolved statistics come from `AttackExecutionParameters`. |
| **`Physics2DAttackTargetQuery`** | Fully Implemented | Circular target query with `Physics2D.OverlapCircle`. | Uses `_colliderBuffer` to avoid heap allocations. |
| **`RangedAttack`** | Fully Implemented | Ranged execution strategy, spawns projectile via `IProjectileSpawner`. | Translates input to `ProjectileSpawnRequest`. |
| **`FusionProjectileSpawner`** | Fully Implemented | Replicated network spawning via `Runner.TrySpawn`. | State Authority validated. |
| **`NetworkProjectile`** | Fully Implemented | Replicated kinematic projectile movement and casting queries. | Uses `ImpactConsumed` state to guarantee single damage. |
| **`DamageResolver`** | Fully Implemented | Route `DamageRequest` to target and returns `DamageResult`. | Resolves target from `EntityRegistry`. |
| **`EntityRegistry`** | Fully Implemented | Shared registry mapping `Collider2D` to `EntityId` and `IDamageable`. | Must be present on the same GameObject as the NetworkRunner. |
| **`CharacterBase`** | Fully Implemented | Base abstract character class handling health and damage resolution. | Inherited by players and enemies. |

---

## Combat Configuration

Gameplay properties are separated into stable configurations and dynamic network state:

### 1. `AttackConfig` and `MeleeAttackConfig` (ScriptableObjects)
`AttackConfig` owns only `_inputMode`. `MeleeAttackConfig` adds reusable execution behavior:
* **`_radius`** (float, Min: 0.1): Detection circle radius.
* **`_maximumTargets`** (int, Min: 1): Maximum number of targets hit in one execute.
* **`_targetLayerMask`** (LayerMask): Layer mask defining which objects are queried.

`PlayerMeleeAttackConfig` (radius 0.5, one target) is shared by the single-target melee weapons and is not edited
for another weapon. The Spellbook's "area / proximity" identity (GD 09) is its own `SpellbookMeleeAttackConfig`: the
same target mask with radius 1.0 and up to 4 targets, so with the weapon's 2.5 range the circle is centered 1.5 ahead
of the attacker and every target inside it is hit by one execution. Radius and target count are provisional balance
values, because the Game Design gives no numbers for them.

### 2. `RangedAttackConfig` (ScriptableObject)
Inherits the input mode and owns only reusable projectile behavior:
* **`_projectileSpeed`** (float, Min: 0.1): Travel speed of the spawned projectile.
* **`_lifetimeSeconds`** (float, Min: 0.1): Duration before projectile expires.
* **`_projectileSpawnOffset`** (float, Min: 0.0): Distance in front of the attacker origin where the projectile spawns.
* **`_projectilePrefab`** (NetworkPrefabRef): Fusion registered prefab reference.
* **`_impactLayerMask`** (LayerMask): Collision mask including both target characters and blocking obstacle walls.

### 3. Equipment template configuration, runtime parameters and scaling

`LootDefinition` is the static template and catalog identity of an item. A weapon template
references `WeaponDefinition`; an armor template references `ArmorDefinition`. These referenced
objects are functional configurations, not competing template identities. Presentation remains a
separate `EquipmentVisualDefinition` concern.

`WeaponDefinition` owns player weapon `BaseDamage`, `AttackIntervalSeconds`, `AttackReleaseSeconds` (the wind-up from
acceptance to the projectile spawn or the melee hit; it replaces the former ranged-only `RangedReleaseSeconds`, and the
serialized field keeps loading old assets through `FormerlySerializedAs`), effective `Range`,
`StaminaCost`, `DamageType`, `KnockbackForce` (original PE, not velocity), handedness, requirements and natural scaling
attribute. Per “18 - Resolución de Impactos, Proyectiles y Knockback” §6, the receiver subtracts RE
before the movement motor converts effective PE to travel (see `PlayerMovementArchitecture.md` §20.6).
`ArmorDefinition` owns integer Physical Defense, Magical Defense, flat Knockback Resistance (RE) and
one flat maximum Health, Stamina or Mana modifier; RE-only armor is also valid. Equipment RE is summed
in `EquipmentStatisticsModifiers.KnockbackResistance`, without primary-attribute scaling. `EquipmentStatisticsCalculator` rebuilds a complete immutable
`EquipmentStatisticsModifiers` snapshot from the four equipped armor definitions whenever
`EquipmentRevision` changes; it never accumulates deltas. `StaminaCost` is validated weapon
configuration but is not consumed yet. Bow, wand and staff templates reuse the shared ranged
behavior. Long Bow, Compound Bow, Magic Wand and Magic Staff own gameplay release delays of
0.45, 0.40, 0.35 and 0.90 seconds respectively. Every player melee weapon, including the Spellbook area melee,
resolves damage at its own measured visual contact, not at a shared animation percentage or VFX ignition:
for slashes, the blade/grip crosses the facing (Arming Sword 0.265, Magic Sword 0.48, Long Sword 0.35,
Zweihander 0.50 seconds); for thrusts, the blade reaches full extension (Rapier 0.35, Magic Cinquedea and
Rondel Dagger 0.30 seconds); Great Hammer's head reaches the facing at 0.55 seconds; Spellbook arrives at
its strike hold at 0.65 seconds. The VFX keeps its authored clip start because
`ReleaseLeadSeconds = AttackReleaseSeconds - StartSeconds`.
Weapon-specific projectile manifestation is optional presentation via `WeaponDefinition.ProjectileVisual`,
not a change to the shared ranged simulation configuration (see Projectile expiry and detached trails).

`WeaponInstanceModifiers` is the active runtime source for player weapons, including persistence
and Equipment, under [Item Instances §§2, 6.2](ItemInstanceArchitecture.md#62-damage). It has optional
primary and secondary `WeaponScalingModifier` slots using grades E through S.
`WeaponScalingGrade.None` is only the default serialization sentinel and normalizes to an absent
slot. A present primary must match the weapon's natural Strength, Dexterity or Intelligence attribute.
A present secondary requires a primary and may use any other character attribute. Coefficients are
fixed by grade: E=0.25, D=0.40, C=0.55, B=0.70, A=0.85 and S=1.00.

`WeaponOffensiveScaling` is legacy template configuration, not a parallel runtime source. Plain
instances (purchase, migration, fallback) inherit a primary grade equal to that template coefficient;
zero means no scaling. They have no sockets or gems
([Item Instances §4.4](ItemInstanceArchitecture.md#44-plain-instances)). All 14 current weapon
templates have coefficient 0, so plain instances preserve their current damage. Runtime contributions resolve
values from the confirmed `CharacterAttributeState` already owned by the Raid participant.
Installed gems add no damage: `WeaponGemDamageBonusResolver` and the flat gem term were removed by
TASK-343, and the conventional gems of TASK-345 do not add one either
([Item Instances §6.2](ItemInstanceArchitecture.md#62-damage)). Their effects (contract, aggregation, caps, failure
behavior) are owned by [Item Instances §6.5](ItemInstanceArchitecture.md#65-conventional-gem-effects-task-345-as-built);
in combat they change two things only: Rapidez divides the normal Attack Interval
(`PlayerWeaponEquipmentNetworkController.CreateExecutionParameters` sets the executor `CooldownSeconds` to
`GemEffectRules.AttackInterval`; damage, range, release delay, execution window, reload and ability cooldowns are unchanged,
and attacks are refused while the gem configuration cannot be resolved), and Protección Física/Mágica add a mitigation layer
(below). The canonical runtime rule, also used by Town statistics and the instance tooltip, is:

```text
EffectiveDamage = floor(BaseDamage * (1 + sum(AttributeValue/100 * Coefficient)))
```

**Current rollout (F3/T5):** Town inventory, stash and prepared Equipment retain their confirmed
`EquipmentInstance`; Town statistics and their tooltips resolve its scaling using
the character's confirmed attributes and the existing loot catalog. Definition-only merchant offers
and remote Town preparation inspection remain template-only (remote instances/attributes are not
available). Raid combat reads the hand unit's own modifiers: the equipment controller replicates one
packed modifier word per hand slot (cleared whenever the slot is reassigned or emptied), and effective
damage resolves instance scaling from that word through the loot catalog; installed gems in the word add no damage. An empty
word projects the plain template instance, so plain weapons keep their damage ([Item Instances
§6.3](ItemInstanceArchitecture.md#63-raid-transport)). A local Town instance is never borrowed.

`WeaponDamageCalculator` is the only implementation of this pure arithmetic. Equipment performs the calculation when it
configures or rebuilds the active player weapon. `MeleeAttack` and `RangedAttack` retain the resolved
runtime value without modifying their shared `AttackConfig`. Non-player executors serialize their
own `AttackExecutionParameters`, keeping their existing behavior independent from Equipment.
The complete Template/Instance migration is owned by
[Item Instances](ItemInstanceArchitecture.md), separate from the historical US-36 scope.

`PlayerRuntimeStatistics` combines character-derived maximums with the current equipment defenses.
Its resource formulas add the aggregated equipment modifiers and the gem flat bonuses (Fortaleza, Energía, Maná) to maximum
Health, Stamina and Mana; the avatar cache is also keyed by the active Weapon Set.
The final projection invalidates on either effective-attribute revision or equipment projection
invalidation. Increasing maximum Health or Stamina does not recover the current resource, while
decreasing it authoritatively applies `NewCurrent = min(PreviousCurrent, NewMaximum)`. Maximum Mana
is projected only; there is no current-Mana runtime state yet.

`PlayerCharacter` applies compatible armor defense in the existing State-Authority damage pipeline.
Physical and Magical damage use their matching defense and the configured positive mitigation
constant `K` (initially 100): `floor(IncomingDamage * K / (Defense + K))`. Zero defense returns the
incoming amount exactly, and True Damage bypasses mitigation. No calculation mutates shared assets.

Protección Física and Mágica gems (`GemProtectionMitigation.Apply`, called from `PlayerCharacter.CalculateMitigatedDamage`)
are an independent multiplicative layer per damage type that follows the floored equipment defense and stays unrounded:

```text
DamageRequest.Amount -> equipment defense (floored) -> gem protection -> shield reduction -> DamageTakenMultiplier
```

True Damage bypasses it, elemental resistance is a separate layer, and an unresolvable gem configuration adds no layer.
Guardián only exists as the pure `GemEffectRules.GuardianBlockCost`: block Stamina cost is not implemented yet, so combat
does not charge it ([Item Instances §9](ItemInstanceArchitecture.md#9-open-points-to-confirm-during-implementation)).

---

## Melee Attack Flow

1. **Input Collection**: `PlayerInputReader` latches primary attack input.
2. **Transport**: `PlayerNetworkInput` transports buttons to `FixedUpdateNetwork` via Fusion.
3. **Trigger**: `PlayerCombatNetworkController` processes input. Neutral players update button history and stop. An active player requires authoritative strategy presence, a local implementation, enabled combat, a living character, and an expired `AttackCooldown`.
4. **Acceptance**: If authorized and ready, `MeleeAttack.TryAcceptRelease` validates the configuration and resolved statistics and commits a networked `MeleeAttackRelease` (direction, active Main Hand catalog identity and `ReleaseTick = AcceptedTick + ceil(AttackReleaseSeconds / Runner.DeltaTime)`). Damage is not resolved on the acceptance tick unless the delay is zero. Attack Interval begins at acceptance, not at release. An outstanding swing blocks another acceptance (reported as `CooldownActive`) even if the interval expires first.
   * **Release**: before reading input, State Authority advances the pending swing on forward ticks. At or after the exact deadline it consumes the swing (`Pending = false` is committed first), samples the current authoritative `_attackOrigin`, and calls `MeleeAttack.Execute(in AttackRequest)` with the committed direction and the release tick as `SimulationTick`, so `RecordResolvedDamage` and damage requests carry the release tick. A zero delay releases on the acceptance tick through the same consume-then-execute path.
   * **Cancellation**: death, Downed, phase exit and explicit combat disable cancel the swing without refunding the cooldown. Changing the active Main Hand weapon discards it immediately, and a swing whose weapon no longer matches at the deadline is consumed without damage. A failed or rejected execution marks presentation cancelled through `LastAttackCancellationTick`, exactly like a failed ranged release. Defense prevents same-tick acceptance but does not cancel an accepted swing. A cleared or reconfigured strategy does not stall or alter the pending swing.
   * **Host Migration**: `PendingMeleeRelease` is a networked value restored with the avatar; the Fresh Spawn initialization resets it only for non-restore spawns, like `PendingRangedRelease`.
5. **Direction**: Movement resolves the finite, normalized `PlayerMovementNetworkController.FacingDirection` before combat runs in the same tick; a valid primary-attack cursor direction overrides simultaneous locomotion-facing from the final simulated player position.
6. **Query Targets**: `MeleeAttack` delegates queries to `Physics2DAttackTargetQuery.FindTargets()`.
   * Center is computed as: `Origin + FacingDirection * (WeaponDefinition.Range - MeleeAttackConfig.Radius)`.
   * `WeaponDefinition.Range` is the effective distance from origin to the farthest edge of the circle; `Range < Radius` is invalid.
   * Targets are queried within `Radius` using `Physics2D.OverlapCircle` with a non-allocating buffer.
7. **Deduplication and Exclusion**:
   * Attacker's own `EntityId` is excluded.
   * Targets not registered in the `EntityRegistry`, dead, or invulnerable are ignored.
   * A character collider is eligible only when it belongs to that character's explicit damage-hitbox set; movement and interaction colliders remain identity mappings but cannot produce damage candidates.
   * Multiple eligible damage hitboxes belonging to the same entity are deduplicated (preserving only the closest hit point).
8. **Damage Request**: For each candidate target up to `MaximumTargets` (sorted by distance), a `DamageRequest` is built and passed to `IDamageResolver.Resolve()`.

## Confirmed local combat feedback

`DamageResolver` reports its final `DamageResolvedEvent` to an optional direct `IResolvedDamageFeedbackSink` on the attacker object. `PlayerCombatNetworkController.RecordResolvedDamage` accepts only applied results belonging to that attacker, advances one networked feedback sequence under State Authority, and sends a reliable result only to Input Authority. The result carries target, confirmed hit point/direction, actual applied damage, simulation tick, sequence, `DamageResult.IsFatal` and `Request.DamageType`, forwarded through `RPC_ReceiveCombatFeedback`
to `CombatPresentationEvent.IsFatal` and `.DamageType`. The compatibility constructor defaults to Physical;
presentation does not infer damage type from current Equipment.

`Core/WeaponAttackTag.cs` supplies presentation identity: source `EquipmentSlot`, accepted attack sequence, weapon catalog index plus one and `AttackType`. `HasWeaponTag` means a positive attack sequence; catalog resolution is a separate requirement for weapon-specific profiles. Synchronous melee execution supplies a controller-local scope, cleared in `finally`. Ranged release instead carries the committed tag through `ProjectileSpawnRequest` → four `[Networked]` projectile ints (`WeaponSourceSlotValue`, `WeaponAttackSequence`, `WeaponCatalogIndexPlusOne`, `WeaponAttackTypeValue`) → `DamageRequest.WeaponTag` → `RecordResolvedDamage`. The request tag takes precedence over the synchronous scope. `IsWeaponImpact` means `ConfirmedImpact` with a tag; `IsMeleeImpact` additionally requires `AttackType.Melee`. Existing melee constructor/member aliases remain compatibility shims.

Abilities, traps, enemies and legacy projectiles without metadata silently retain generic feedback; no current-equipment identity is invented and no missing-tag log is emitted. Host Migration's existing `NetworkObject.CopyStateFrom` preserves the projectile's networked tag; restored projectiles with absent legacy metadata remain generic, rather than requiring a new restorer path.

`CombatFeedbackPresenter` consumes this result during presentation and displays only the damage number from a fixed local TMP pool. Executed attacks without a target, wall impacts and rejected damage never produce a number. The target's Health-driven flash/scale pulse remains the generic reaction on every peer; tagged melee and ranged weapon impacts add the attacker-local reaction described below. Optional `CombatFeedbackPresenter._tintPalette` selects non-fatal number colors by the confirmed
`DamageType`; a missing palette/entry or white tint preserves the authored TMP color. Magical uses the
palette's arcane violet. Fatal style takes precedence over damage-type color. Fatal numbers use serialized `_killColor` (default gold `(1, .75, .2, 1)`) and `_killScaleMultiplier` (default 1.35); each pooled entry resets its presentation color/scale when reused. Sequence baselining and monotonic consumption prevent duplicates during proxy observation, resimulation and session rebinding.

A fresh attack press rejected specifically by `CooldownActive` uses the same sequenced local channel to pulse the bottom cooldown icon. For `Hold` configurations the rejection is still emitted only on the physical press edge. Feedback never calls an attack, applies damage or changes the cooldown.

### Melee hitstop

Confirmed weapon damage carries the tag above through the existing State Authority → Input Authority
feedback RPC, but `TryScheduleHitstop` accepts only `IsMeleeImpact`. Tagged ranged hits never schedule
attacker-clock hitstop or target Animator freeze; ranged definitions retain zero hitstop.
Hitstop is visible **only on the attacker's client**, not on target clients or proxies.
It adds no `[Networked]` state and is discarded on spawn/migration instead of restored or replayed.

`AttackHitstop` maps only the presentation seconds returned by `TryGetAttackPresentationSeconds`.
The four equipped-hand timelines and legacy timeline are independent; Main/Off weapon poses,
explicitly sampled attack animation and VFX consume the same mapped clock. Acceptance gates and
cancellation checks still use raw render time. A sequence can schedule once, so multi-target hits
and duplicate feedback never stack or restart its hold. A new attack replaces that hand's pause.
The start is `max(contact, current raw elapsed)`; lateness spends the configured hold budget. Less
than 0.01 seconds remaining drops the pause. Presentation never seeks backward to replay contact,
and resumes continuously at normal speed with the accepted delay retained through recovery.

`WeaponDefinition.Presentation.HitstopSeconds` is finite, 0–0.2 seconds (0 disables it). Initial visual
balance values are Rondel Dagger/Magic Cinquedea 0.04, Rapier/Spellbook 0.05, Arming Sword/Magic Sword
0.06, Long Sword 0.08, Zweihander 0.10 and Great Hammer 0.12 seconds; ranged definitions remain 0.
No global time scale, Fusion ticks, movement, collision, cooldown, damage or release timing changes.

The controller-owned `HitstopTargetFreeze` pauses the confirmed target's normally-playing Animators
on that same client, after any remaining contact delay, and restores each original speed on expiry
or replacement. It never freezes the attacker's Animator: only the matching attack clock is held,
so locomotion and the other hand retain their owners. A target player’s explicitly sampled attack
layer is **not** frozen by `Animator.speed`; only its normally-playing layers pause. The first accepted
target per attack receives the target pause; a later accepted hand/attack replaces it rather than
accumulating target freezes. Target death/Downed, pooling/unregistration and attacker cancellation,
death/Downed, consumption, combat/phase interruption, equipment change, disable or despawn restore
transient visual state, including inactive Animators. Equipment identity is catalog-level, matching
the existing presentation contract (same-template unit replacement is not distinguishable).

### Weapon hit reaction

`DamageFeedbackPresenter.TryPlayWeaponReaction` presents tagged melee or ranged damage on the **attacker's
client only**, for player and enemy victims. `TryPlayMeleeReaction` remains a compatibility wrapper. The victim and other peers retain the existing generic
Health-driven flash/pulse. `DamageRequest.Direction` travels through `RecordResolvedDamage`, the
existing State Authority → Input Authority RPC and `CombatPresentationEvent.HitDirection` (optional,
zero for legacy callers). Receipt normalizes finite directions; invalid/near-zero directions become
zero. No global event or additional networked state is introduced. Rejected/zero damage never enters
this route; self, dead, Downed, inactive or unavailable targets cannot start it.

`WeaponDefinition.Presentation.HitReaction` optionally references a validated `MeleeHitReactionProfile`;
null disables only this reaction. Initial art tuning in `Assets/Scriptable Objects/Combat/HitReactions/`:

| Profile | Weapons | Flash strength | Compression | Stretch ratio | Nudge (pixels) | Recovery (seconds) |
| --- | --- | --- | --- | --- | --- | --- |
| Light | Rondel Dagger, Magic Cinquedea | .75 | .06 | .5 | 1 | .08 |
| Medium | Arming Sword, Magic Sword, Rapier, Spellbook | .9 | .10 | .5 | 1 | .12 |
| Heavy | Long Sword, Zweihander, Great Hammer | 1 | .16 | .75 | 2 | .18 |

All use 16 PPU, white `FlashColor` and the optional `FlashMaterial` reference to
`Assets/Art/Shaders/HitFlash.mat`. Its `Grimhold/Combat/HitFlashSprite` URP unlit shader replaces art RGB
with HDR white `(4, 4, 4, 1)`, preserving texture/vertex/renderer alpha, sprite flipping and the art's
sampling filter. It is not dimmed by 2D lights. Bloom remains globally unchanged (currently intensity
zero): this is a bright white silhouette, not a promise of a glowing halo. Ranged weapons may optionally
reference the same profiles; the existing melee tuning table does not imply ranged asset assignments.
These are presentation values, not damage, knockback, stun or gameplay timing. Profiles validate normalized
fallback color/strength, compression 0–.25, stretch 0–1, whole-pixel nudge 0–4, and positive finite PPU/recovery.
A null material preserves the previous color-lerp flash for compatibility; the generic Health flash is unchanged.

`HitReactionPlayback` captures visual local position/scale, renderer colors and each `sharedMaterial` once.
Until the remaining contact delay expires it leaves the captured base unchanged; contact applies full flash,
compression and nudge, holds that peak for the **existing** remaining hitstop hold, then recovers with
cubic ease-out to exact base values. With a flash material, it swaps `sharedMaterial` while the cubic
weight is positive and `weight >= 1 - FlashStrength`; strength zero disables it. Light ends sooner,
Medium lasts longer and Heavy stays white until recovery completes. Outside that threshold the original
material returns immediately, even while deformation continues. There is no simultaneous color tint,
no access to `renderer.material`, and no per-hit material allocation. A confirmed hit still reacts with zero delay/hold when hitstop
scheduling is too late or disabled; scheduling and target Animator freezing retain their existing
semantics. Tagged ranged reactions use zero delay/hold and the confirmed event weapon's optional
profile, without requiring its old attack timeline still to be active. Later targets of a multi-target
melee swing can share its remaining contact clock without starting another freeze. The playback never writes `Animator.speed` or global time scale and uses
`Time.deltaTime`. Hitstop durations and gameplay are unchanged.

Deformation applies only to the assigned visual hierarchy (`VisualRoot` on players, `Body` on enemies),
not the authoritative character root or physics. Direction is converted to the visual parent's space;
compression follows its dominant X/Y axis, with perpendicular stretch and no rotation/shear. A zero
or invalid direction compresses Y without a nudge. Nudge components snap to the 1/PPU grid, scale
factors to 1/16 steps clamped to .75–1.25. Each frame writes captured base plus the current contribution,
never accumulated offsets. This bounds pixel-art distortion; it does not guarantee pixel-perfect
rasterization for arbitrarily rotated/scaled parents or non-integer camera scaling.

A recent generic pulse (default .15 s merge window) is restored then replaced by weapon reaction; a Health drop
within .15 s of accepted weapon playback is absorbed, even if a light recovery has already ended. An
older active generic pulse is preserved rather than replaced by an unrelated late confirmation.
Consecutive weapon confirmations within .05 s keep the current reaction without resetting direction
or extending its timeline; after that guard, a new hit restarts from captured base at contact. These
windows are serialized on the presenter; they are timing-based coalescing, not a damage-event identity
ledger, so unrelated damage inside the window may also be coalesced on the attacker's peer.

Death, Downed, invalid/despawned network objects, disable and explicit `CancelAndRestore` stop playback
and restore position, scale, colors and captured shared materials, including inactive renderers. Normal
completion and delayed retriggers restore exactly. This reaction adds one shared shader/material, no
sprites, animations, particles or sounds; confirmed contact particles are a separate path below. Host/Client visual approval and real
multi-process checks remain manual; deterministic EditMode coverage does not prove those visuals.

### Weapon impact particles

Tagged melee and ranged hits use the confirmed weapon's optional
`WeaponDefinition.Presentation.ImpactParticles` (`MeleeImpactParticleProfile`, retaining its historical name).
The Render drain independently calls hitstop, weapon reaction and weapon particles: only the first is melee-only.
The emitter accepts positive applied `IsWeaponImpact` against a registered character other than the attacker;
breakables, world geometry, untagged and rejected/zero damage do not enter this path.
The controller's Render feedback drain emits once per confirmed damage sequence, only on Input Authority,
at the pixel-snapped `HitPoint`, oriented by `HitDirection`. This call is separate from hitstop/reaction
scheduling: it also works when their hold is disabled/late and on killing blows while the character is
still registered. A controller-owned shared world-space emitter handles simultaneous targets, continues
on normal time during hitstop, and is disposed on despawn/destruction. No simulation or network state changes.

Contact sizes are Light 2 px, Medium 2–3 px and Heavy 3–4 px. Before emitting, the controller reads
the target's optional `CharacterDamageParticlePresenter.TryGetMeleeImpactColor` override: skeletons
(including the ranged variant) use light gray and each slime uses its body color. That target override
wins over optional `PlayerCombatNetworkController._impactTintPalette`, which otherwise selects an exact
replacement color by `CombatPresentationEvent.DamageType` (not a multiplication of the warm spark).
Missing/null palette or white tint preserves the profile's authored color; players without a target
override can therefore receive arcane Magic Sword/Cinquedea particles when the palette is assigned.
Overrides affect only this local emission, never shared profiles or generic particles.

Projectile character-impact particles are a separate **world-visible** layer for all projectiles, even
untagged ones. For one ranged burst, leave `WeaponDefinition.Presentation.ImpactParticles` unassigned;
assigning it intentionally stacks attacker-only weapon particles with the projectile layer.

The target's generic damage particles coalesce locally only when the confirmed `AppliedDamage` explains
the observed Health drop inside a short window; a larger drop includes another source and keeps its generic
burst. Other peers retain Health-driven particles. See [Game Feel Particles — Impactos de arma confirmados](GameFeelParticlesArchitecture.md#impactos-de-arma-confirmados)
for profile tuning, lifecycle, pixel-art constraints, coalescing limitations and test coverage.

## Fatal defeat contribution

`ExtractionProgressDefeatSource` is a separate co-located network component that owns only configured defeat reward, entity identity and runner-scoped registration. Player, base enemy and enemy variants serialize their own rewards. Characters, attacks, projectiles and traps contain no quota logic.

After `IDamageable.ApplyDamage` returns, `DamageResolver` contributes only for an applied fatal `DamageResult` under State Authority. It resolves reward by `TargetId` and the individual receiver by `AttackerId`, then performs a direct call carrying source type, target identity, amount and simulation tick. Invalid/environmental attackers, zero rewards, non-fatal or rejected damage and already defeated targets contribute nothing. The target's fatal health transition supplies the producer one-shot guarantee; the receiver stores neither ticks nor defeated identities, so two distinct fatal contributions in the same simulation tick remain valid.

---

## Ranged Attack Flow

Player ranged attacks have one gameplay-owned acceptance-to-release timeline. `RangedAttack.Execute`
remains an immediate executor for existing enemies/tests/other consumers; scheduling belongs only to
the player combat boundary. No Animator, animation event, VFX, local input or RPC releases a shot.

1. **Input and aim**: transport remains `PlayerNetworkInput`. Movement resolves the normalized networked `AimDirection` before combat; the shot direction is locked at acceptance.
2. **Acceptance**: ready State Authority captures the ranged config and resolved statistics by value: direction, prefab GUID, impact mask, spawn offset, speed, lifetime, damage/type, range and knockback (original PE, forwarded unchanged through `ProjectileSpawnRequest` and `DamageRequest` until receiver RE mitigation). The spawn offset is the weapon's own spawn distance when it sets one, otherwise the shared config offset. The existing presentation fields capture the original Main Hand catalog identity, acceptance origin/tick and sequence.
3. **Deadline and cooldown**: `ReleaseTick = AcceptedTick + ceil(ReleaseDelay / Runner.DeltaTime)`. `ReleaseDelay` is `AttackReleaseSeconds`, unless the shooter holds the aim stance of a two-handed `AimStance` weapon and it is fully drawn (`PlayerMovementNetworkController.IsAimStanceFullyDrawn`, from `AimStanceStartTick` and the weapon's `AimStanceDrawSeconds`); that aimed shot uses the weapon's shorter `AimedReleaseSeconds` instead. The choice is made once at acceptance and is part of the committed `ReleaseTick` (`RangedAttack.TryAcceptRelease` takes it as an optional override), so the release snapshot, resimulation and Host Migration need no extra state. `LastAttackAimed` and `AttackPerformedEvent.IsAimed` tell presentation which timing applies. Attack Interval begins now, not at release and is unchanged by the aimed delay. An outstanding shot blocks another acceptance even if that interval expires first; acceptance validates finite origin/direction/config/timing before committing anything.
4. **Continuation/cancellation**: the match phase comes from the runner-scoped `NetworkSpawnManager.MatchController` (the match is a spawned object, not necessarily a component on the runner). Before input processing, State Authority advances the pending value on forward ticks. Missing input, a cleared/reconfigured strategy or an Equipment switch cannot stall or alter it. Movement continues. Death, Downed, phase exit and explicit combat disable cancel it without refunding cooldown. Defense prevents same-tick acceptance but does not cancel an accepted wind-up.
5. **Consume and spawn**: at or after the exact deadline, sample current authoritative AttackOrigin plus committed offset along committed aim, and use the containing avatar's current EntityId. `RangedAttackRelease.TryConsume` attaches the source hand's accepted sequence, catalog identity and ranged type as `WeaponAttackTag`; it is presentation metadata, not a flight or damage rule. Commit `Pending = false` before calling the spawner. Invalid release origin, absent spawner or spawn failure consumes the attempt and marks presentation cancelled; no perpetual pending state or retry loop remains.
6. **Spawner validation**: `FusionProjectileSpawner` requires State Authority and a forward tick. A committed request supplies prefab/mask directly rather than the newly equipped config; legacy requests without a prefab retain the configured fallback. Validate finite projectile parameters before `Runner.TrySpawn`.
7. **Pre-initialization**: `onBeforeSpawned` initializes `NetworkProjectile` with the committed request and mask before replication, retaining its existing collision and trajectory rules.
8. **Kinematic Simulation**: `NetworkProjectile` updates in `FixedUpdateNetwork`:
   * Checks `LifetimeTimer` expiration.
   * Moves transform and Rigidbody2D based on `Direction * Speed * DeltaTime`.
   * Clamps final step if remaining range is exceeded.
9. **Collision Casting**: Casts the projectile collider shape along its displacement vector (`Collider2D.Cast`) using `ImpactLayerMask`.
10. **Target/Obstacle Resolution**:
    * Hits are queried against `EntityRegistry`.
    * Projectile owner colliders are ignored.
    * If a valid damageable hit is found under State Authority:
      * Projectile is aligned to the hit contact point.
      * `ImpactConsumed` is set to `true` (guaranteeing one-time damage).
      * `DamageRequest` is dispatched to `IDamageResolver`.
      * Spawner despawns the projectile via `Runner.Despawn()`.
    * If a blocking obstacle (wall) is hit, the projectile despawns without damage.

---

## Damage Pipeline

```text
DamageRequest ──► IDamageResolver ──► IDamageable (ApplyDamage) ──► DamageResult
```

### 1. `DamageRequest` & `DamageResult`
* **`DamageRequest`**: A plain C# struct transporting attacker ID, target ID, effective damage amount, damage type, direction, hit point, and execution tick. A weapon hit of an imbued weapon also carries its element; the target scales the whole hit by it (see "Elemental damage component" below). Environmental hazard damage also carries `EnvironmentalHazardId`; after an accepted knockback `DamageResolver` records a player pusher for causal hazard attribution (`DownedAndReviveArchitecture.md` section 11.1). For player weapons, Equipment resolves that amount before configuring the attack executor; `DamageResolver` does not calculate weapon scaling.
* **`DamageResult`**: Communicates target ID, execution success, damage amount applied (the whole adjusted and mitigated hit; an imbued weapon hit has no separate elemental part), remaining health, fatal flag, and detailed failure reason.

### 2. `DamageResolver`
A network component that validates damage rules:
* Prevents self-damage: returns `SelfDamageRejected` if target ID matches attacker ID.
* Queries target `IDamageable` from the `EntityRegistry`.
* Excludes targets that cannot receive damage or are dead.
* Calls `IDamageable.ApplyDamage()` on the target.

### Friendly Fire

TASK-245 (GD 19 §7, GD 10 §6.1) uses the Host's serialized
`TownRaidPreparationNetworkController._friendlyFireEnabled` default (`false`), captured and
replicated by Town State Authority, then frozen into `TownRaidPreparationSnapshot.FriendlyFireEnabled`
and immutable `RaidLaunchContext.FriendlyFireEnabled`. The development path uses
`SessionConnectionCoordinator._developmentFriendlyFireEnabled`; no UI toggle exists yet.
`NetworkSpawnManager.TryGetRaidFriendlyFireEnabled(out bool)` exposes the Raid policy; unavailable
policy means disabled. Retained launch context preserves it across Host Migration.

* An ally hit requires two `PlayerCharacter` instances and
  `AbilityAllyAffiliation.AreInitialTeammates`, using the initial Raid team roster and failing
  closed for unresolved affiliation. Environmental (`AttackerId = 0`) and creature damage are not ally damage.
* After target lookup, State Authority `DamageResolver` rejects disabled-policy ally hits with
  non-applied `FriendlyFireBlocked`: no damage, knockback, aggro or contribution. Allowed ally
  hits use serialized `_allyDamageMultiplier` (default 1.0); only the resolver rebuilds the
  request with `DamageRequest.IsAllyDirectDamage = true`. Pure math lives in `FriendlyFireRules`.
* `CharacterBase.ApplyDamage` clamps ally damage after mitigation to preserve at least 1 HP,
  bypassing fatal/Downed interception. Ally hits on Downed players neither reduce the reserve nor
  call `NotifyDownedDamaged`. Zero effective damage runs no damage-applied hooks and produces no
  Health loss for reviver interruption polling.
* Allowed ally hits may still apply eligible knockback at zero clamped damage. Zero-damage
  `AbilityImpact` pushes also pass through the resolver; `NetworkExplosiveBomb` logs an error
  and fails closed without one, never calling `ApplyDamage` directly. Aggro and contribution
  require `AppliedDamage > 0` and a non-ally hit.

No stun system exists and knockback does not become stun. Enemy-only targeting (Seismic Strike,
Vital Drain, Trap and `enemyOnly` projectiles) is unchanged by Friendly Fire: its valid enemies are creatures and
confirmed rival players, never teammates or the caster whatever the policy (see the single valid-target
predicate in [Ability System Architecture](AbilitySystemArchitecture.md#single-valid-target-predicate)).

### Elemental damage component (TASK-348, TASK-367)

Doc 25 section 10. A hit of an imbued weapon (contract in [Item Instances section 4.9](ItemInstanceArchitecture.md#49-schema-v6-elemental-imbuing-task-348))
carries an element and **no extra damage**: the imbuing assigns the element to the whole hit without raising its base damage or changing
its physical or magical type. The target scales the hit once, before its mitigations:
`D_adjusted = D_hit x affinity x (1 - resistance)`. An unimbued weapon deals exactly the previous damage.

* **Request.** `DamageRequest` carries `ElementalElement` (`HasElementalComponent` is derived: an element is set). An imbuing has no
  levels (TASK-363) and no damage percent: `Amount` is the weapon hit damage already scaled by the attacker's attributes (and by empower
  or the ally multiplier of Friendly Fire), before the target's adjustment. `DamageRequest.WithAmount` is the copy the target
  mitigates; it carries every other field as it is (damage type, knockback, attacker, hazard id, weapon tag, ally and bypass flags,
  element), and the knockback is not scaled with the amount.
* **Result.** `DamageResult.AppliedDamage` is the whole adjusted and mitigated hit; there is no separate elemental part. Fatal
  interception, the Downed path, the friendly-fire clamp, contribution credit, aggro and damage feedback read it. The original
  request, not the adjusted copy, reaches `TryApplyAlternateDamage`, `TryInterceptFatalDamage`, `OnDamageFullyMitigated` and
  `OnDamageApplied`.
* **Who carries it.** Only weapon hits: melee (captured in `MeleeAttackRelease` when the attack is accepted) and projectiles (captured in
  `RangedAttackRelease`, carried by `ProjectileSpawnRequest`, stored in a networked int of `NetworkProjectile` (the element) and fixed at fire time).
  `AttackExecutionParameters` holds the active weapon's element: only the active Weapon Set contributes its imbuing (the strategy is
  configured from the weapon that becomes active). Abilities, hazards, traps and enemy attacks never carry it (weapon-linked abilities
  are FIX-163). `BreakableObject` ignores it.
* **Target side.** `CharacterBase.ApplyDamage` keeps its guards on the original request (State Authority, alive, `CanReceiveDamage`,
  `Amount > 0`), then, for a hit with an element, builds the adjusted copy with `ElementalDamageRules.Adjust(request,
  ResolveElementalMultiplier(request))` and runs `CalculateMitigatedDamage` **once** on it. The multiplier is
  `ElementalDamageRules.GetMultiplier(affinityMultiplier, resistance)`, with the resistance capped at 75% (`ElementalResistanceRules.Cap`).
  Nothing is floored by the adjustment: a Normal affinity without resistance returns the amount unchanged, fractional hits included, and
  the existing mitigation chain keeps rounding where it did. An invalid affinity multiplier reads as Normal, never as Immune. An
  adjusted amount of zero (Immune) is an accepted, fully mitigated hit (`IsApplied` true, no failure reason, no damage) that skips the
  mitigation chain; `OnDamageFullyMitigated` still receives the original request. A hit without an element is mitigated as it always was.
  * *Enemies:* serialized per-element `ElementalAffinityProfile` (Vulnerable x2, Normal x1, Resistant x0.5, Immune x0), exposed as
    `GetMultiplier(element)`. Every element defaults to Normal and no prefab was changed; the values belong to Game Design (GD-28,
    FIX-162). An undefined affinity reads as Normal and logs. Enemies have no elemental resistance. The hit keeps its damage type, so the
    state immunity of an enemy (the incorporeal and fading states of the Specter in `SpecterRules.CalculateMitigatedDamage`) still
    applies to the adjusted amount: an imbued weapon cannot bypass it.
  * *Players:* no innate affinity (x1), PvP included. The resistance to an element is `1 - product(1 - 15%)` (`1 - 0.85^n` for `n` pieces of one element, Doc 25 section 10) over the imbued Helmet,
    Armor, Gloves and Boots plus a shield in either hand of the **active** weapon set, capped at 75%
    (`EquippedElementalResistanceProjection`, cached by equipment revision and active set). If the projection cannot be read, no
    resistance applies. The resistance reduces the hit **before** the physical or magical defense, gem protection, shield block and
    Sanctuary Heart, which then apply once to the adjusted amount (Doc 18 sections 4.2 and 4.4): the resistance is never counted twice.
  * The adjustment applies to every damage type of a request that carries an element, `TrueDamage` included; production weapon hits are
    physical or magical, so this only matters to fixtures.
* **Follow-ups.** Weapon-linked abilities (FIX-163); enemy affinity values (GD-28, FIX-162); the weapon tooltip and Town statistics
  resolve the weapon scaling without the template fallback the Raid applies (Town shows lower damage than the Raid once a template
  scales; no weapon asset has a non-zero coefficient today), and the equipment tooltip shows the catalog value, not the instance value.
* **Host Migration.** Only primitives are networked: [Host Migration recovery](HostMigrationRecoveryArchitecture.md).

### 3. Entity Registration (`EntityRegistry` & `CharacterBase`)
* Any damageable character must inherit from `CharacterBase` (which implements `IDamageable` and `ICharacter`).
* On `Spawned()`, characters retrieve the runner's `EntityRegistry` and invoke `TryRegisterDamageable()`, mapping their unique `EntityId` to the `IDamageable` instance, mapping all child `Collider2D` components to the `EntityId`, and registering the serialized `_damageHitboxes` subset for damage detection.
* On `Despawned()`, they call `Unregister()` to remove these references.
* This ensures that multiple colliders representing a single character map to the exact same `EntityId`, while only semantically configured body hitboxes can be selected by melee attacks, projectiles, or area hazards.
* Player and enemy prefabs keep a solid root collider dedicated to foot-level movement and world collision. `Kinematic2DMovementMotor` references only this collider.
* Each character also owns a root-level `DamageHitbox` child on the `Character` physics layer. Its prefab-configured trigger collider covers the animated body without participating in movement collision.
* `DamageHitbox` is independent from the visual `Body` hierarchy so presentation scaling, animation and defeat rotation cannot alter authoritative target detection. It is explicitly referenced by `CharacterBase`; the foot collider remains registered for identity but is excluded from damage detection.

Non-character world targets may register the same contracts without inheriting
`CharacterBase`. `BreakableObject` registers its Character-layer damage hitbox
and WorldCollision blocker under one `EntityId`, accepts the ordinary
`DamageRequest` pipeline, and removes both mappings after its authoritative
destruction. See `Docs/Architecture/BreakableLootArchitecture.md`.

---

## Combat Presentation & Character Defeat Cycle

The combat system coordinates gameplay state with the visual presentation layer through decoupled events and synchronized networked variables. This ensures visual changes have zero impact on the simulation's determinism.

### Read-only presentation seam

`IPlayerPresentationState` exposes attack performed/resumed events and their presentation clock;
alive, Downed and consumption state; equipment readability, catalog/slot lookups and active hands;
aim readability, directions, stance timing and Input Authority; shield defense, the consuming
item and the seconds left on its replicated timer. Locomotion remains on `IMovementState`, and armor
visuals on `IEquipmentVisualSource`. It is a read-only presentation boundary, not a simulation or
equipment authority.

### Consumable use presentation

`ConsumableDefinition.UseAnimation` opts an item into a body animation (`None` by default; Health and
Mana Potion use `Drink`). Other users of the consumption timer, such as the Arcane Detector and
deployable installs, keep locomotion. `PlayerConsumableNetworkController.TryGetConsumptionRemainingSeconds`
reads the remaining time of the replicated `ConsumptionTimer` on the render timeline (local for State
Authority, remote otherwise), like the aim stance clock; no presentation state is networked.

While a `Drink` item is consumed, `PlayerAnimatorView` seeks the code-driven `RightHand.Consume` state
every frame at the phase given by `ConsumableUseAnimationTiming`: raise and lower keep their authored
speed, the sip segment loops in between, and the lower ends exactly when the timer does. Deriving the
phase from replicated state is meant to give proxies, late joiners and a restored Host the same pose;
this is verified on a single runner only, and Host/Client, proxy and Host Migration presentation
remain pending manual validation. The seek runs after attack and stance
presentation, which consumption already gates. Completion, interruption by damage or any loss of the
timer hands the layer back to locomotion through `ResumeMainHandLocomotion`. The six directional
`Consume_Drink_*` clips key only `RightHandPivot/RightHand` (position and the direction's resting hand
sprite). The Drink animation moves an empty hand: `PlayerWeaponPresenter` shows no held item while a
`Drink` consumable is used, whereas consumables without the opt-in keep showing their world sprite in the
main hand. The clips, state and potion opt-in are authored by `ConsumableDrinkComposition` (Editor menu
`Grimhold/Author consumable drink animation`).

`NetworkPlayerPresentationState` is the default runtime adapter: it delegates 1:1 to the existing
controllers, preserving their network-validity guards, clocks and event payloads rather than
introducing another state store. Each consumer preserves its original `IsDowned` predicate:
the weapon presenter uses only the valid Downed controller, while the VFX presenter explicitly
selects `PlayerDownedGate.IsDowned(character)`. Neither source falls back to the other. The adapter
owns its event subscriptions, not the controllers; externally bound state remains caller-owned.

Internal preview entry points expose the existing lifecycle without changing runtime order:
`BindPresentationState` binds Animator/weapon/VFX state, `BindMovementState` binds the character
Animator's movement source, and `BindEquipmentVisualSource` binds armor. Unity callbacks delegate
to `InitializePresentation` (OnEnable), `BeginFrame` (Update, before Animator evaluation),
`PresentFrame` (LateUpdate) and `ReleasePresentation` (OnDisable, where cleanup is owned).
The weapon's BeginFrame restores the previous Off Hand overlay; post-Animator consumers retain
their existing execution order, with armor after weapons. Armor has no release entry point because
it owns no subscriptions or transient resources.

The [Editor Attack Animation Validator](../../Assets/Editor/AttackAnimationValidator/README.md)
is the only non-network consumer outside tests. It supplies deterministic
`PreviewPlayerPresentationState` and explicitly drives the real presenters on an isolated prefab;
it does not run combat simulation or establish runtime-only correctness.

### Modular Character Composition and Animator-Owned Weapon Presentation

`NetworkPlayer.prefab` owns one `PlayerWeaponPresenter` and one `PlayerAnimatorView` over the
modular hierarchy under `VisualRoot`. `NetworkPlayer.prefab` is the productive Raid avatar;
the legacy `NetworkPlayerMelee.prefab` and `NetworkPlayerRanged.prefab` remain only as
historical references. Weapon-specific grip point, angular correction and attack animation set
belong to `WeaponDefinition.Presentation`, while the sprite remains sourced from the linked
`LootDefinition`. Player prefabs do not select or override those values.

The character visual structure is modularized under `VisualRoot`:
* **`VisualRoot`**: Houses the single common `Animator` and `PlayerAnimatorView` for the character.
* **Modular Slots**: Contains independent `SpriteRenderer` components for `Legs`, `Body`, `Head`, `LeftHand`, and `RightHand`, sharing a uniform 96x96 canvas and local position origin `(0, 0, 0)`. `LeftHand` and `RightHand` are the sole visual hands of the character and are driven exclusively by the modular Animator clips.
* **Single Animator**: A single common `Animator` on `VisualRoot` acts as the ancestor for all modular slots, driving coordinated animation clips across the six visual directions.
* **Held visual hierarchy**: `RightHand/MainHandGrip/MainHandWeaponVisual/WeaponSprite` and `LeftHand/OffHandGrip/OffHandVisual` make each visual inherit the corresponding animated hand transform. A two-handed weapon remains a single visual; authored clips may move both hands without giving the weapon two parents. That visual is owned by `MainHandGrip` unless its definition gives the weapon its own pose through `WeaponPose` (see Weapon rig).

`PlayerWeaponPresenter` owns only Equipment presentation. It resolves the replicated active
Set through `PlayerWeaponEquipmentNetworkController`, assigns or clears Main Hand and shield
sprites, applies the weapon's static grip alignment and angular correction, and derives
front/back sorting from the six-direction facing bucket. It does not subscribe to attacks,
track swing time, capture input, add networked state, or write gameplay. It rotates no combat
pivot for a `BakedFacing` weapon; `FreeAim` and `AimStance` weapons are the exception (see
Weapon aim modes), which turn the held weapon, and for `AimStance` the arm, by a presentation-only residual.

Attack presentation follows one path:

```text
PlayerCombatNetworkController.AttackSequence
-> AttackPerformed during Render
-> PlayerAnimatorView: melee trigger / ranged confirmed-phase seek + pinned weapon configuration
-> Main Hand Combat Animator layer
-> RightHand transform
-> MainHandGrip
-> MainHandWeaponVisual
```

`DirectionalAttackAnimationSet` owns exactly six static clips in N, NE, NW, S, SE, SW
order; completeness requires every clip. `WeaponDefinition.Presentation` holds one
optional set reference instead of six clips. A complete set enables `HasGenericAttack`
and replaces only the six neutral `GenericAttack_*` slots in the local per-Animator
override controller. The generic `Attack` route is the only attack route and depends only
on `HasGenericAttack`; an unarmed weapon or missing/incomplete set disables it
and restores placeholder slots. Arming Sword, Rapier, Magic Wand, Magic Sword, Long Sword, Zweihander,
Great Hammer, Magic Staff, Spellbook, Long Bow and Compound Bow reference their respective Sword1H, Rapier, Wand, MagicSword, LongSword,
Zweihander, GreatHammer, MagicStaff, Spellbook, LongBow and CompoundBow sets. Rondel Dagger and Magic Cinquedea
reference the same Dagger asset containing the generated Rondel clips. Reassigning a set changes
presentation without editing `Character.controller` or branching on weapon identity.
`DirectionalAnimationGenerator` bakes each set from one south-authored `<Weapon>_Attack.anim`:
it rotates the RightHand position trajectory (values and tangents) per facing, keeps the
RightHand rotation art, derives MainHandGrip, hand sprite and north sorting from the facing's
idle, keeps the source clip length, and always emits a one-shot clip. The generator takes the
weapon's `WeaponHandedness` as an explicit input and never branches on weapon identity.
For one-handed weapons only the `RightHandPivot/RightHand` hierarchy is part of the output; other
source curves, such as the LeftHand motion authored in `MagicSword_Attack.anim`, are dropped because
LeftHand carries `OffHandGrip` and belongs to separately authored off-hand clips. Spellbook is instead two-handed,
Main Hand only, on the `HandHeld` rig with `SecondHandPresentation.FollowsAuthoredMotion`, like Magic Staff.
`Tools/Animations/Generate Spellbook Directional Attacks` keeps its source's authored LeftHand motion and
1.0 s one-shot length. Spellbook has no Off Hand attack set and cannot coexist with any Off Hand item.
A two-handed weapon blocks the Off Hand, so `OffHandGrip` stays empty and the authored
`LeftHandPivot/LeftHand` transform is its second hand, which the two-handed output therefore keeps.
Being two-handed equipment does not by itself mean the second hand holds the weapon:
`WeaponDefinition.Presentation.SecondHand` (`SecondHandPresentation`, static presentation data read only
by the generator) selects how that transform is baked, and only two-handed weapons may set it.
`HoldsSecondaryGrip` (the default) constrains the second hand to the handle as described below.
`FollowsAuthoredMotion` keeps a second hand that does not hold the weapon on its own authored path under
the main hand's rule: its position trajectory (values and tangents) turns with the facing at its authored
key times, its rotation art and depth stay authored, no `SecondaryGripPoint` is required, and no sorting is
emitted, so the LeftHand layer keeps owning its sorting and sprite. Magic Staff uses it:
`MagicStaff_Attack.anim` authors the left hand as a spell gesture on its own side of the body, rotating
against the main hand and never reaching the staff, whereas Long Sword and Zweihander author it turning
rigidly with the main hand on the handle. The staff's main hand grips `(0, -0.5)`, 8 px below the center
of the 24 px `MagicStaff.png`.
Long Bow, Compound Bow and Light Crossbow are baked by the weapon-driven rig described in Weapon rig below: the weapon owns its pose and both
hands are placed on it, so neither the main-hand trajectory rule above nor the second-hand modes position it.
With `HoldsSecondaryGrip` the second hand's rotation art, depth and every authored key time are preserved,
while its position is derived from the weapon's handle so the drawn second hand holds it. Such a two-handed
generic weapon serializes `SecondaryGripPoint` in `WeaponDefinition.Presentation`, in the same sprite
units as `GripPoint`: the main hand holds `GripPoint` and the second hand `SecondaryGripPoint`. The
generator receives the weapon definition, carries that point along the path the presenter gives the held
weapon (MainHandGrip turned by the main-hand rotation, then the facing with its left mirror and the
weapon's angle correction) and subtracts the facing's LeftHand idle sprite anchor, the opaque-pixel
centroid of that sprite at time zero measured from its pivot, so the drawn hand rather than its transform
origin lands on the handle. The held weapon visual must keep unit scale for those sprite units to hold.
Because the second hand follows the rotating handle, its position is keyed at the authored key times plus
the clip's frame grid. `LongSword_Attack.anim` and `Zweihander_Attack.anim` hold the blade across the facing:
both hands turn rigidly on a handle that rests transverse to the facing in S, with the tip toward the screen
left, and the strike brings the tip onto the facing. Both therefore use `AngleCorrection` `180`, like Great
Hammer. Long Sword grips `(0, -0.46875)` and `(0, -0.71875)`, the first and last of the five 3 px handle rows
(22 and 26) of the 13x30 px `LongSword.png`; that 4 px handle is shorter than the ~5.5 px spacing its source
animates, so its re-derived second hand stays within 3.5 px of the authored path. `Zweihander.png` has a
3 px handle between guard and pommel, and Zweihander grips `(0, -0.4375)` and `(0, -0.75)` (rows 23 and 28,
5 px apart, matching the ~5.3 px its source animates). Each source remains its weapon's single south source
and bakes through the same two-handed contract without weapon-specific code. The
second-hand sprite is not part of the output: the LeftHand layer keeps owning it. For a two-handed
HandHeld `HoldsSecondaryGrip` weapon with an empty Off Hand, `PlayerWeaponPresenter` reconciles the
animated OffHandGrip anchor onto the posed weapon's SecondaryGripPoint after the Animator, in idle,
walk and attacks. Shared locomotion already keys that grip using the opaque-pixel centroid convention;
no per-weapon locomotion clips or runtime texture reads are needed. The pin preserves animated rotation
and attack sorting, and restores its positional overlay before the next Animator pass and on release.
This also corrects separation introduced by non-planar authored support-hand rotation. Locomotion uses
support sorting -2 in northern facings and 25 in front facings; attacks retain their authored -5/25 rule.
One-handed items, shields, FollowsAuthoredMotion and WeaponDriven rigs do not participate in this pin.
`GreatHammer_Attack.anim` holds the hammer the same way: at rest its hands lie on a horizontal handle,
the head toward the screen left in S, and the strike at 0.55 s brings the head onto the facing. Great Hammer
therefore uses `AngleCorrection` `180` with grips `(0, -0.375)` and `(0, -0.8125)` (rows 22 and 29 of the
17x33 px `GreatHammer.png`, 7 px apart, the second on the last handle row above the collar) and `BladeTip`
`(0, 1)`. It is a two-handed `HoldsSecondaryGrip` weapon: both authored hands turn rigidly together, so the
bake re-derives the second hand onto the handle. Its clips keep the source's 1.05 s length rather than its
1.8 s attack interval. Its attack VFX is a provisional Slash alignment (see below).
The second hand draws over the handle and under the main hand: sorting order 25 in front facings (weapon 20,
attack VFX 21, main hand 30) and -5 in north facings (weapon -10, main hand -2), leaving the next slot for
its glove.
The legacy per-category routes (`LegacySword-Attack`, `LegacyRanged-Attack`) are retired: every catalog
weapon, melee or ranged, uses the generic `Attack` route through its `DirectionalAttackAnimationSet`.
`Character.controller` keeps no `WeaponAnimationCategory` parameter and `WeaponDefinition.Presentation`
serializes no animation category. `HasGenericAttack` is local presentation state,
not a replicated or authoritative combat decision.

Melee and ranged presentation both begin at confirmed acceptance, not at the damage or projectile spawn,
and both follow the shared release timeline (`HasReleaseTimeline`). A melee attack without a release timeline
(legacy or enemy consumers) keeps the trigger route. Local mouse input never starts the animation. Proxies
observe the same replicated sequence. Attack
clips are one-shot presentation only. They do not apply damage or emit gameplay decisions, and
Animation Events are not part of hit timing. The confirmed attack snapshot carries the deterministic
Main Hand catalog index captured at melee or ranged acceptance. Animation, held Main Hand
presentation, and attack-start audio resolve that snapshot identity rather than current Equipment,
so a Weapon Set change cannot rewrite an attack already in progress; once the tagged attack state
ends, presentation resumes reading current Equipment. The attack direction from the confirmed event
is held as the temporary visual facing until the Animator leaves its tagged attack state, while the
Base Layer preserves the replicated locomotion state so movement animation can continue.

Optional attack VFX is local presentation, independent of the directional attack animation set.
The effect is split by responsibility. An abstract `AttackVfxVisualDefinition` holds the shared art
(a sprite-only clip) and delegates geometry-specific placement and sizing to specialized subclasses:
`SlashVfxVisualDefinition` for arc-shaped swings (scaled by `TipRadius`), `ThrustVfxVisualDefinition`
for straight-line thrusts (scaled by path `Length` and shifted along the local +X axis from `BackX`)
`CastFlashVfxVisualDefinition` for point flashes emitted at the casting tip (never scaled, rotated
or mirrored; its art `Center` is placed on the cast point) and `BowShotVfxVisualDefinition` for a bow's
release impulse (never scaled; its art `Origin` is placed on the shot origin, pointed along the shot and
mirrored like the bow). Every archetype receives one length along the pose's +X axis and decides what it
measures: the span of its art for Slash and Thrust, the offset from the anchor to the cast point for Cast
Flash, the offset from the anchor to the shot origin for Bow Shot. The visual declares whether that length
uses the weapon: `UsesWeaponReach` is true by default and the length is the pose's reach offset plus the
blade reach; Bow Shot overrides it to false and the length is the reach offset alone. Only a visual that
uses the weapon reach requires a blade tip distinct from the grip point.
`WeaponDefinition.Presentation` references an `AttackVfxDefinition` that aligns one visual with
one attack: the start offset in the attack clip and six attack-relative directional poses (geometric anchor,
rotation, reach offset, mirror and sorting). Weapons with different attacks reuse the same visual
through their own alignments, so changing one attack's timing or geometry never moves another weapon's
effect, and the art is never duplicated.
The weapon owns its visual geometry: `BladeTip` sits in the weapon sprite's local units beside
`GripPoint`, and their distance is the blade reach. `AttackVfxDefinition` adds it only when its visual
uses the weapon reach. The presenter resolves each pose through the
visual's `TryResolvePose`, so weapons sharing an animation can share one alignment without
per-weapon sizes, and it never reads weapon-specific measurements.
`PlayerAttackVfxPresenter` snapshots confirmed weapon identity and direction from `AttackPerformed`,
not the currently equipped Set. An attack without a release timeline still waits for the matching RightHand clip and
samples its phase minus `StartSeconds` on the *existing* `VisualRoot` Animator root. Player melee and ranged attacks
instead sample the shared confirmed elapsed clock minus rounded wind-up duration plus `ReleaseLeadSeconds`: a release-relative
art lead, never an independent start timer or simulation authority. The VFX clip binds only `AttackVfx/SpriteRenderer.m_Sprite`, never hand transforms,
and finishes after its own clip duration. The renderer is a direct child of `VisualRoot`, not of
the animated hand or weapon pivot, so the effect never inherits the swing twice. The Sword Slash
visual plays four 100 ms sprite frames. Arming Sword aligns it from attack phase 0.1s and Magic Sword
from 0.25s, preserving their original visual timing; damage resolves at their respective contacts at
0.265s and 0.48s. Both Main slash poses now use mirrored playback
for the canonical +135 to -45 degree stroke; Off reflects it across the facing axis. Their positions,
rotations and reach offsets are regenerated from the body-centered arc and sprite centroids. The two-handed Long Sword aligns it from 0.08s, so frame 0 anticipates
its windup apex at 0.2s, frames 1-2 cover its counterclockwise strike to 0.4s and frame 3 the
recoil, mirrored like Arming Sword; its size follows the main-hand grip to blade tip reach only,
never `SecondaryGripPoint`. The two-handed Zweihander has its own alignment from 0.25s: frame 0
anticipates its windup apex at 0.3s, frames 1-2 cover its slower, roughly 190-degree
counterclockwise strike to 0.6s and frame 3 the strike end, mirrored like Long Sword; its arc
centers sit farther from the body because its hands travel farther, and its size also follows only
the grip to blade tip reach. Both two-handed sword alignments are fitted to the blade tip of their
six clips as presented with the blade across the facing and mirrored across its own axis in NW/SW:
each pose places the arc center where the tip path `grip + reach * axis` keeps a constant radius for any
blade reach, and its reach offset is that center's distance behind the grip.
Great Hammer's attack VFX is provisional: until Art delivers a dedicated Smash/Impact visual, its own
`GreatHammerSlashAttackVfx` alignment reuses the shared Slash visual, unchanged, and must be replaced by that
visual when it exists. The alignment is fitted the same way to the head (`BladeTip`) of its six clips. The hammer
winds up until 0.3s, strikes from 0.4s and its head reaches the facing, the impact, at 0.55s in every facing;
the alignment starts at 0.26s, so frame 0 anticipates the windup apex, frames 1-2 cover the strike up to the
impact and frame 3 the follow-through, mirrored like the two-handed swords. Rapier aligns the four 50 ms frames of the Thrust visual from 0.19s,
spanning the path to its extended blade tip across all six facings. Rondel Dagger reuses the same
Thrust visual through its own alignment from 0.14s: its stroke runs 50 ms earlier than Rapier's and its
hand tilts the blade about 14 degrees off the facing, so each axis is the facing plus 14 degrees and each
anchor is its own stroke-start grip. Magic Cinquedea plays the same Dagger clips, so it shares that
`DaggerThrustAttackVfx` alignment; its own blade reach, damage-type tint and optional release-burst
particles can distinguish it without duplicating the shared thrust art.
Magic Wand is the first Cast Flash consumer. Its clips wind up until 0.2s, flick forward until the
tip stops at 0.35s and recover until 0.6s in every facing. `MagicWandCastFlashAttackVfx` anchors
each facing at the grip of that stop with the grip to tip axis as rotation and no reach offset, so
the flash lands on the tip of any wand length; `BladeTip` is `(0.03125, 0.46875)`, the single top
pixel of the 4x16 px sprite. Its four 50 ms frames start at 0.325s: frame 0 ignites as the tip
arrives, frame 1 bursts on the hold and frames 2-3 fade where the cast happened while the wand
recovers, because a flash is emitted in place rather than carried. The visual holds no wand data,
so another caster reuses it through its own alignment.
Magic Staff is the second Cast Flash consumer: `MagicStaffCastFlashAttackVfx` aligns the same
`CastFlashVfxVisual` with its own cast. Its clips charge raised until 0.65s, pull back until 0.8s and
strike forward until the gem peaks at 0.9s in every facing, then recover until 1.1s. Each facing anchors
the main-hand grip at that peak with the grip to gem axis as rotation and no reach offset; `BladeTip` is
`(-0.0625, 0.53125)`, the center of the 5x5 px gem of the 13x24 px sprite. Its four frames start at
0.875s, so frame 0 ignites as the gem arrives and frames 2-3 fade in place while the staff recovers.
Sorting sits just above the held staff (21 in front facings, -9 in north facings). The staff's left hand
is an independent authored gesture outside the main-hand chain, so it never moves the cast point.
Spellbook is the third Cast Flash consumer and the first on a melee attack: `SpellbookCastFlashAttackVfx` aligns the same
`CastFlashVfxVisual` with its own cast. Its `AttackReleaseSeconds` is 0.65 at strike-hold arrival;
`ReleaseLeadSeconds` is 0.025, preserving `StartSeconds` at 0.625. Its clips thrust the main hand forward from 0.5s, arrive at the strike hold
at 0.65s and hold it until 0.75s in every facing, then recover until the 1.0 s end. Each facing anchors the main-hand
grip at that hold with the grip to top-edge axis as rotation and no reach offset, so the flash lands on the book's top
edge. `BladeTip` is `(0, 0.46875)`, the middle of the two top pixels of the 16x16 px `Spellbook-Front.png`; the grip
is `(0, -0.15625)`, the center of the lowest solid row of its center columns, and the book is held top toward the target
with `AngleCorrection` `-90`. The four frames start at 0.625s, so frame 0 ignites as the book arrives and frame 1 bursts
on the hold; frames 2-3 fade in place while the hand recovers and the flash ends at 0.825s, inside the clip (the
presenter drops an effect that does not fit). Poses are never mirrored and sort like the wand's (21 in front facings,
-9 in north facings). The weapon definition has no directional art, so only the Front sprite is used for the icon, the
world sprite and the held book; `Spellbook-Back.png` is imported but unreferenced. The flash is provisional: it reuses the
shared Cast Flash art until Art delivers a dedicated spellbook visual.
Long Bow is the first Bow Shot consumer. `VFX-BowShot.png` is four 96x96 px cells at 16 PPU with centered
pivots: a release flash, then a streak, rings and remnants that travel along +X from the flash center. That
center, `(-0.875, -0.03125)` in sprite local units, is the `BowShotVfxVisual` origin in every frame.
`LongBowBowShotAttackVfx` plays the four 50 ms frames from 0.45s, the end of the Long Bow stringing sequence
where the string hand releases. This authored phase calibrates the weapon's gameplay release
configuration; stringing is presentation, not the runtime timing authority. Each facing
anchors the bow's pivot at that release: the grip on `WeaponPose`, with the facing as rotation, because the
presenter turns the bow along its shooting axis. The reach offset is 0.09375, from the grip to the limb's
front edge on the center column of `LongBow.png`, so the flash leaves the bow's front in every facing. NW
and SW mirror like the bow, and sorting sits just above the held bow (21 in front facings, -9 in north
facings). The shot is a release impulse, not a trajectory, so neither the blade reach nor the projectile's
range sizes it; the bow configures no blade tip for it.
Compound Bow is the second Bow Shot consumer: `CompoundBowBowShotAttackVfx` aligns the same `BowShotVfxVisual`
with its own attack. It starts at 0.4s, the end of the Compound Bow stringing sequence, and anchors each facing
at `WeaponPose` in that clip at the release, with the facing as rotation. Its reach offset is also 0.09375, from
the `(0, 0.09375)` grip to the limb's front edge on the center column of `RecurveBow.png`. Mirroring and sorting
follow the same rules as Long Bow's.
Light Crossbow is the third Bow Shot consumer: `LightCrossbowBowShotAttackVfx` aligns the same `BowShotVfxVisual`
with its own attack. Its baked clips are 0.5 s: the authored recoil at 0.2 s, delayed by the 0.1 s weapon-driven
blend, is both the gameplay release (`AttackReleaseSeconds` 0.3) and the calibrated key. The 0.2 s shot would end
exactly where the clip does, and the presenter drops an effect that does not fit inside the clip, so the art
ignites 25 ms before the release (`ReleaseLeadSeconds` 0.025, `StartSeconds` 0.275), like Magic Wand's flash, and
ends at 0.475 s. The crossbow has no stringing art, so it configures no `WeaponAttackSpriteAnimation`. Each facing
anchors at `WeaponPose` at the release, with the weapon's shooting axis as rotation. The authored hands carry a constant
4.434 degree rotation that `WeaponPose` inherits, so that axis leaves the facing by 4.434 degrees in every facing and
the poses follow the weapon rather than the facing. The reach offset is 0.65625, from the grip to the front tip
of `LightCrossbow.png` on its center column. Mirroring and sorting follow the same rules as the bows'. Loaded and
reload presentation (GD 09 section 13) is not part of this alignment.
Each alignment uses poses fitted to its own directional attacks; a weapon without an alignment has no VFX reference. The effect clears on interruption,
defeat, disable or completion. Proxies observe the same confirmed attack snapshot; no VFX-only
network state, Animator layer/state, second Animator, animation events or gameplay timing authority
is introduced.

Attack VFX tint is local presentation derived from the confirmed attack, so a neutral sprite serves elemental
variants without new art. `AttackVfxTintPalette` (`Assets/Scriptable Objects/AttackVfxTintPalette.asset`) is
static configuration with exactly one entry per `DamageType` value; `TryValidate` rejects a missing or duplicate
entry and `TryGetTint` is an allocation-free scan. `PlayerAttackVfxPresenter` references it through a serialized
`_tintPalette`, validates it in `OnEnable` and disables itself with a logged error when it is absent or incomplete.
When it resolves a confirmed attack it reads the damage type of the weapon in that attack's snapshot, never the
current Equipment, and sets the `AttackVfx` renderer color from the palette; `Clear` resets the color to white so
a tint never outlives its effect or reaches the next one. The renderer keeps the default Sprites material, whose
vertex color multiplies the sprite, and the VFX clips bind only `m_Sprite`, so they never animate the color. The
presenter hardcodes no damage type, weapon or archetype and the tint adds no networked state. The palette colors
are provisional art values until Art approves them: Physical is white, so every physical effect keeps its authored
colors; Magical is a soft arcane `(0.75, 0.6, 1, 1)`; TrueDamage is white until it has an elemental look.

Optional `WeaponDefinition.Presentation.WindupChargeVfx` references a `WindupChargeVfx` particle profile.
`WindupChargeWindow` resolves `[0, ScheduledWindupSeconds)` on the same confirmed presentation clock;
`WindupChargePresentation` owns independent Main/Off Hand instances through `PlayerAttackVfxPresenter`.
Charge requires a Cast Flash visual and follows its resolved cast origin (`pose.Position + Center`),
after `PlayerWeaponPresenter` evaluates the current grip. It uses the confirmed weapon's palette tint,
pose sorting and authored particle scale times a linear .25→1 ramp (configurable profile defaults).
A fully drawn AimStance attack/stance multiplies scale by 1.5 by default (including Staff).
Release clears charge immediately; cancellation, unavailable clock, death/Downed, consumption, disable
or replacement stops and clears it. Resume restores only the remaining phase, never a release burst;
once ended, charge cannot restart on a clock rewind.

Optional `Presentation.ReleaseBurstParticles` accompanies slash, thrust or cast at the resolved VFX
position/rotation/sorting with the same tint. It fires once when the release-relative VFX window opens
(`ReleaseLeadSeconds`, not a new gameplay deadline); thus a cast's .025 s art lead also applies here.
Late notification outside that visual window is consumed silently. `AttackReleaseBurstLifetime` makes
the clone one-shot, waits for child particles, then deactivates it and uses it again under the same root. Neither optional effect changes release,
damage, mana, projectile speed/lifetime or the shared `RangePlayerAttackConfig` values.

Visual authoring keeps those responsibilities explicit. The presentation grip point is
serialized in `WeaponDefinition` in the weapon sprite's local units. It identifies the
point inside the visible handle that must coincide with `MainHandGrip`, so grip tuning
remains per-weapon static configuration instead of a player-prefab override or code
constant. The animated hand moves the complete weapon pose; the internal grip
point must not be used to compensate for an incorrect hand animation.

the six discrete visual directions (N, NE, NW, S, SE, SW) resolved by `CharacterVisualDirectionResolver`
serve as the common facing buckets for body, hands and held visuals. The shield remains under
`OffHandGrip`. The authored south source `Shield_Block.anim` animates only the
`LeftHandPivot/LeftHand` transform. `DirectionalAnimationGenerator.GenerateOffHandAssets` bakes it into
non-looping `Shield_Defend_{N,NE,NW,S,SE,SW}` clips that turn its position trajectory with the facing under
the Main Hand rule while keeping its rotation art, depth and key times, so south reproduces the source and a
state that keeps playing a clip holds its final pose. The generator rejects an off-hand source that animates
anything else. As idle clips key `MainHandGrip` on the drawn right hand, each Defend clip keys `OffHandGrip`
on its facing's drawn LeftHand idle anchor and keeps that idle hand sprite, so the shield rides the drawn hand.

The `LeftHand` Animator layer owns defense presentation: its `Defend` clips override the locomotion
`OffHandGrip` keys while `IsDefending` is true. Their initial grip anchors match the facing's Idle keys.
Its `Defend` state blends the six clips on
`MoveX`/`MoveY` at the locomotion facings, entered from either locomotion state and left for the matching one
with instant transitions on the `IsDefending` bool; Base Layer and `RightHand` never observe it. Movement and
Main Hand locomotion continue while defending. `PlayerAnimatorView` only mirrors
`PlayerShieldDefenseNetworkController.IsDefending` into that parameter, so every peer presents the replicated
state and Set change, shield removal, defeat or phase exit leave the pose when gameplay clears it.
The held shield's six facing sprites live in a `DirectionalShieldSpriteSet` presentation asset referenced by
the shield's `LootDefinition.DefenseSprites`, separate from the gameplay `ShieldDefinition`.
`PlayerWeaponPresenter` shows the active Off Hand shield's sprite for the visual direction in Idle, Walk and
Defend; the world sprite is only a fallback when directional art is unavailable. Defense changes the
authored hand pose, not the selected shield art.

The holding hand and its weapon stay on the same side of Body (order 2). In back facings N/NE/NW,
both hands rest at -2 and weapons draw at -10. RightHand Idle/Walk clips key that rest depth; generated
body locomotion clips key LeftHand depth so Write Defaults cannot restore the prefab's order 4.
In Walk and Sprint a hand's depth follows where its arm is relative to the torso
(`DirectionalAnimationGenerator.ResolveLocomotionHandSortingOrders`). On a diagonal the arms sit on either side
of the torso as the camera sees it: the near hand (Main Hand in SE/NE, Off Hand in SW/NW) draws in front of the
body for the whole cycle and the far hand stays at -2, because the near hand is drawn almost entirely over the
torso and sorting it by swing height would hide it, and the weapon it holds, behind the body for most of the
cycle. Toward and away from the camera (S, N) both arms swing along the view axis: the half of the swing nearer the camera
passes between the camera and the torso and the other half passes behind it. Each hand therefore draws in
front of the body (Off Hand 22, Main Hand 30) for the camera-side half of its drawn swing and at -2 for the
rest, keyed per sprite frame by `DirectionalAnimationGenerator.ResolveWalkSwingSortingOrders` (LeftHand on
the body clip, RightHand on its own Walk clip). The body clip keys the same depth on the flat `LeftHand` and
`RightHand` bindings, which only a rig without hand pivots (SocialPlayer) has, so the Town avatar follows the
same rule; its Idle keeps the prefab orders. Idle keeps a constant depth.

A held item follows its hand across the body, so hand and weapon still stay on the same side. `PlayerWeaponPresenter`
reads the holding hand's evaluated order each frame and `PlayerWeaponPresentationMath.ResolveHeldItemSortingOrder`
picks the item's front order (20) while the hand is above Body and its back order (-10) while it is below, both
just under the hand orders of their side; a shield then applies its `max(itemOrder, holdingHandOrder + 2)` rule
on that result. Two cases keep the facing's depth instead: a weapon-driven weapon, whose holding hand the
presenter sorts from the facing, and an Off Hand item while an Off Hand attack overlay poses its hand.

Sprint has its own sheets and clips (`Assets/Art/Character/**/Sprint/`, `Assets/Animations/Player/Sprint/`)
but is not an Animator state. The `Movement`, `RightHand-Movement` and `LeftHand-Movement` states keep their
transitions; each one's motion is a 1D tree on the float `SprintBlend` whose children are the Walk (0) and
Sprint (1) directional trees. `PlayerAnimatorView` sets `SprintBlend` to 1 only while
`IPlayerPresentationState.IsSprinting` (the replicated `PlayerMovementNetworkController.IsSprinting`) is true
and the character is moving, so gameplay alone decides when sprint applies. Sprint clips reuse the Walk key
grid; the Sprint trees play at time scale 0.78 under the 1.5 sprint playback rate, about 14 frames per second.
Sprint hands use the same per-frame swing depth as Walk, written by the same generator; their art keeps the
hands level on the flight frames so the camera-side half of the swing covers the sides of the torso under
armor. Sprint grips follow the drawn hands exactly as in Walk, and every equipment definition maps each Sprint
base sprite to its overlay.
In front facings S/SE/SW, Off Hand stays at 22, Main Hand at 30, and weapons at 20; gloves follow one
slot above their hand. Shared Defend clips use the same LeftHand depths (-2 back, 22 front), including
when Main Hand holds the shield and Off Hand holds a weapon. Shields alone draw at
`max(itemOrder, holdingHandOrder + 2)`, giving a front Off Hand shield order 24 without hiding the
weapon-holding hand when the shield occupies the other slot.
The Animator never owns mitigation or coverage rules. Both held
renderers stay on the existing `Characters` Sorting Layer and derive front/back order from the
resolved visual bucket.

### Confirmed ranged presentation clock

Installed Fusion 2.1.1 XML defines `LocalRenderTime` and `RemoteRenderTime` relative to Tick 0.
Projectiles have no Input Authority: use LocalRenderTime on State Authority, RemoteRenderTime on
all observing Clients (including the predicted player's Input Authority). The latest confirmed
attack snapshot is not presented before its acceptance tick reaches that clock. Observation latency
never restarts its phase at zero. `AttackTiming.ClipSeconds` maps the rounded wind-up to the original
weapon's authored release point, then preserves recovery speed; only the RightHand layer is sought.
Locomotion and off-hand defense keep their existing owners.

Ranged and melee animation, held-weapon stringing and release VFX read this one clock, and the gameplay
release (projectile spawn or melee damage) happens on the same deadline. Bow VFX has zero lead;
wand/staff Cast Flash ignites 0.025 s ahead of gameplay release, preserving the authored 0.325/0.875 s
alignment without making VFX timing gameplay configuration. Ranged VFX never rewinds an observed
impulse and clears on completion or authoritative cancellation. No new VFX network state is added.
The replicated cancellation tick also ends the ranged attack pose and pin; a failed release uses
the same presentation-stop contract.

`Spawned` baselines completed sequences without replay. Only a pending ranged wind-up or melee swing reconstructs
presentation from its saved phase through `AttackPresentationResumed`; that event is separate from
`AttackPerformed`, so migration/late spawn never replays release audio. `WeaponAudioPresenter` uses
one `WeaponAudioCue` per hand plus legacy timeline: Swing (melee) and Cast > Shoot (ranged) play once at
`ScheduledWindupSeconds` on `TryGetAttackPresentationSeconds`, not at acceptance. Resume consumes
the release cue silently; cancellation suppresses it. Non-player events without a release timeline
retain immediate audio. Audio remains presentation, not a timing authority. Sequence replication retains
the existing latest-attack semantics, not an event history: intermediate attacks missed entirely between
snapshots are not reconstructed.

### Release audio, committed aim and draw completion

- **Confirmed weapon audio.** Hit sound resolves `CombatPresentationEvent.WeaponCatalogIndexPlusOne`,
  not current Equipment (`Attack` > `Hit` for characters, `Block` otherwise, unchanged). Optional ranged
  `Cast` replaces `Shoot`; absent `Cast` keeps `Shoot`. Alias selection tests key presence, so an authored
  but empty Attack/Cast entry does not fall through. Missing/untagged identity uses
  the serialized fallback audio config. Registry lookup stays on the avatar's runner (or explicit
  reference); there is no global runner/object search. Melee scenery Block checks occur at release.
- **Charge.** Optional `Charge` starts once per confirmed sequence/hand while still in wind-up,
  using a stoppable attached source from `AudioManager`'s shared mixer-routed SFX source factory.
  No clip is required. Release, cancellation/interruption, disable or replacement cuts that hand's source.
  Resume consumes Charge and release audio silently; a late observation after release never starts Charge.
- **Reload.** `TryGetAttackReloadPresentation` reads `HandAttacks[i].Reload`, matching the accepted
  sequence/catalog identity and `UsesReload`. `WeaponAudioCue` plays Reload when `Reloading` starts
  with a new `ReloadEndTick`, gated by the confirmed clock. It is not a fixed .25-second delay or
  inferred cooldown. Legacy strategies have no reload state and synthesize no Reload cue.
- **Committed wind-up aim.** `CommittedAimDirection` selects the accepted ranged direction from
  acceptance until release on the confirmed clock; idle, cancellation and post-release pose return
  to live smoothed aim. Main and Off Hand resolve independently. `PlayerAnimatorView`,
  `PlayerWeaponPresenter` and `PlayerAttackVfxPresenter` share this rule; release VFX retain the
  shot's committed axis even on the release frame. The animated grip still supplies the VFX anchor.
  No new aim state is replicated and melee is unchanged.
- **Draw-complete cue.** `PlayerMovementNetworkController.Render` derives `AimStanceDrawCompleted`
  from replicated stance/start tick and the tick-rounded draw duration on the shared render clock.
  `AimStanceDrawCue` consumes once per `AimStanceStartTick`; a newer start re-arms it, rewind cannot
  replay it, and completion more than .1 s late is silently consumed (including late join/resume).
  First observation at most .1 s late may play. Optional `AimStanceDrawPresenter` plays spatial
  sound through `AudioManager` on each peer and pulses an assigned visual root, restoring its scale
  on completion/disable. Missing outputs are quiet; the cue never changes gameplay draw state.

### Projectile expiry and detached trails

`NetworkProjectile` commits `[Networked] ExpiryConsumed` before lifetime/range despawn. In
`Despawned`, `ImpactConsumed` raises `ImpactResolved`; otherwise `ExpiryConsumed` raises the local
`Expired(position, direction)` event once. A proxy reads the authoritative cause instead of inferring
range expiry from interpolation. Missing state, runner shutdown (including migration teardown) and
external despawn without a terminal cause do not produce a fizzle. Existing snapshot copying retains
terminal state; no presentation event is replayed solely because migration disposes a runner.

Optional `WeaponDefinition.ProjectileVisual` references a `ProjectileVisualProfile`: sprite, Animator
controller, explicit tint or damage-type tint, visual trail prefab, impact and fizzle particles.
`ProjectileVisualProfilePresenter` resolves the replicated `WeaponAttackTag` via the prefab-assigned
`LootDefinitionCatalog.TryGetByIndex(indexPlusOne - 1)`; an explicitly assigned Equipment source is a
fallback only when no catalog is assigned, never a lookup of the currently equipped weapon.
Missing/stale/untagged identity or null profile quietly retains defaults on every peer.
A controller override enables the assigned Animator; a sprite-only profile disables the arrow Animator
so it cannot overwrite the sprite. Damage-type tint, when enabled and resolvable from the optional
palette, wins over explicit profile tint and uses the projectile's networked `DamageType`.

A profile with `StickOnImpact` leaves a local `StuckProjectileVisual`: a world-rooted copy of the
current flight sprite with its tip cropped away so only the trailing `StickVisibleFraction` of the
sprite length shows outside the surface (the arrow reads as embedded). The crop runs along the sprite
axis that follows the flight direction (seen through the renderer rotation and flips), keeps at least
one pixel, and places the sprite pivot on the cut edge, which sits `StickPenetration` (default 0) plus the
oblique-hit sinking below past the contact surface point along the flight direction. `LocalEffectPool` owns the cropped `Sprite` and shares it between equal cuts;
Tight-packed sprites fall back to the uncropped sprite. The copy is held `StickHoldSeconds`,
faded over `StickFadeSeconds` and returned to `LocalEffectPool`. It is presentation only and never extends flight
gameplay. For every terminal impact the authority records the presentation-only `[Networked]`
`ImpactSurfacePoint` (the contact surface point of the terminal contact, not the projectile center,
which stops a collider radius short; exposed by `TryGetImpactSurfacePoint`, reset in
`InitializeNetworkState`). The cut edge is placed there (falling back to the event position). For a
body impact it also records `ImpactTargetIdValue` and `ImpactTargetOffset` (`surface point - body root`)
so every peer places the copy on the body via `EntityRegistry.TryGetTransform`, follows it, mirrors its
`EntityVisibilityPresenter` opacity, uses `StickBodySortingLayer` and ends when the body is destroyed.
The cut edge is perpendicular to the flight, so on an oblique hit one of its ends would hang off the
surface (about 1 px at 45 degrees). Each peer therefore computes the surface normal locally, with no new
networked state: a short `Physics2D.Raycast` along the flight across the contact point (same impact mask,
triggers included, skipping the projectile's own colliders and protective orbs, preferring the anchor
collider; it works on composite and tilemap walls). The cut edge sinks an extra
`s = (StickEdgeWidth / 2) * |p.n| / max(|f.n|, 0.35)` along the flight, clamped to `[0, StickEdgeWidth]`
(`f` flight, `p` its perpendicular, `n` the normal), and the crop keeps `s` more sprite length so the
visible length outside the surface is unchanged. `StickEdgeWidth` is the projectile's visible width at the
cut in world units (0 disables); with no surface found the hit counts as head-on (no extra depth).
Each peer also resolves, once per impact, an anchor `Collider2D` under the stuck point
(`Physics2D.OverlapPoint` on `NetworkProjectile.ImpactLayerMask`, triggers included, skipping the
projectile's own colliders and `ProtectiveOrbCollider`; inside the body hierarchy for body impacts). The
visual expires immediately when the anchor is destroyed, disabled or deactivated (for example a broken
`BreakableObject`, which only disables its colliders and renderers) and, with no body, follows the
anchor's transform. No resolvable collider (e.g. composite/tilemap walls) leaves it unanchored.
Interceptor (orb) terminations (`WasImpactIntercepted`) leave nothing; geometry impacts stay fixed in
the world.

Non-null profile impact/fizzle independently supersede the corresponding default presenter (not the
attacker-only weapon particle layer). Profile clones are one-shot; default impact clones preserve
authored looping. `ProjectileImpactParticlePresenter` now emits on character as well as
geometry terminal impacts for **all projectiles**, with its own optional damage-type palette even
without a weapon profile/tag. Null palette keeps authored particle color. Profile trail roots are
registered through `ProjectileTrailDetacher.Register`; they must contain only visual components,
never NetworkObjects/gameplay. In Play Mode those roots come from `LocalEffectPool` and return to it when
their tail ends. Terminal subscribers consume profile overrides before `RestoreDefaults`
restores sprite, Animator controller/enabled state and tint; disable and new flight also restore them.
Raid runners recycle projectiles and world pickups through `PooledNetworkObjectProvider` (TASK-410): a
component of those prefabs that keeps local state across `Despawned` must restore it in
`IPooledNetworkObjectState.ResetForReuse`. The Town runner keeps Fusion's default provider.

Optional `ProjectileExpiryParticlePresenter` subscribes/unsubscribes with enable/disable and instantiates
a direction-aligned fizzle with looping disabled and `StopAction.Destroy`. `ProjectileTrailDetacher`
detaches only explicitly assigned visual child trails/particles on normal despawn, stops emission and
schedules cleanup after trail time or remaining particle life (plus particle-trail lifetime). Teardown
leaves children owned by the projectile. It does not extend projectile simulation or search the hierarchy;
particle-tail capture allocates once per despawn, not per frame. All `[CombatTrace]` logs were removed;
configuration errors remain one-shot diagnostics.

### Weighted deal-shake

`LocalPlayerCameraShakeBinder` weights positive confirmed character hits through `CombatShakeWeights`.
An enabled `WeaponDefinition.Presentation.DealShake` (`WeaponDealShake`) overrides intensity/duration;
otherwise `CameraShakeConfig` supplies them. Fatal hits multiply intensity and directional kick by
`KillMultiplier` (default 1.5), not duration. Kick follows normalized `HitDirection` and
`DirectionalKickStrength` (default 0: off until tuned). Invalid/zero direction yields no kick.
`CameraShakeController.RequestDirectionalImpulse` adds bounded impulses through the existing
`ShakeOffset`, alongside trauma noise, respecting `MaxOffset` and `AccessibilityScale`. Task-286
camera aim compensation therefore covers the kick too; simulation aim and damage are untouched.

### 1. Damage Feedback Visuals
Damage-number damage-type palette and fatal-style precedence belong to `CombatFeedbackPresenter`
(see Confirmed local combat feedback); they do not recolor the generic Health-driven reaction below.
When a character takes damage (authoritatively confirmed by `Health` changes on State Authority):
* `DamageFeedbackPresenter` observes replicated Health in `LateUpdate` and triggers procedural feedback.
* **Sprite Flash**: Temporarily overrides the character's material colors to a bright flash color to signify a hit.
* **Scale Pulse**: Briefly scales the character's transform down/up to provide physical impact feedback.
* These reactions run completely client-side in `LateUpdate`; confirmed attacker-local weapon reactions can replace/coalesce this generic feedback as described in **Weapon hit reaction**.


Players do not go from Active straight to definitive Defeat. The lifecycle is
**Active -> Downed -> definitive Defeat**; the pipeline below describes the final step and
only runs when the Downed reserve is exhausted.

**Downed state.** `PlayerDownedStateNetworkController` owns `[Networked] IsDowned`, `DownedHealth`
and `DownedCycle`. Only State Authority writes them; `Spawned()` skips fresh initialization on
Host Migration restore spawns.
* `Health` stays `0` while Downed and `PlayerCharacter.IsAlive` stays `true` (`Health > 0 || IsDowned`).
  Systems that must distinguish the two read `PlayerCharacter.IsDowned` (via `PlayerDownedGate`).
* **Damage routing.** The hit that takes `Health` to zero enters Downed and is non-fatal; its
  excess damage is discarded and the reserve starts full (`_initialDownedHealth`, 75 baseline).
  While Downed, reserve damage is `mitigated damage x _downedDamageMultiplier`, after the normal
  mitigation. The hit that depletes the reserve is fatal.
* **Drain.** State Authority drains the reserve each tick (`_downedDrainPerSecond`, 2.5/s baseline).
  Depletion clears `IsDowned` in the same tick and then resolves definitive Defeat exactly once.
  Pure rules live in `DownedHealthRules`.
* **No corpse or loot while Downed.** Corpse conversion runs only on definitive Defeat.
* **Healing and Sanación.** `CharacterBase.ApplyHealing` resolves the received amount through the virtual
  `ResolveReceivedHealing` before the maximum Health clamp; `PlayerCharacter` multiplies it by the Sanación gem bonus
  ([Item Instances §6.6](ItemInstanceArchitecture.md#66-special-gem-effects-task-346-as-built)). The revive from Downed
  (`TryRestoreFromDowned`) restores its own value and is not scaled; enemies receive the requested amount.
* **Rejected while Downed:** conventional healing (`CanReceiveHealing`), and status effects
  (`CanReceiveStatusEffects` is `IsAlive && !IsDowned`; this is a predicate only, no CC system exists yet).
* **Action gates** (`PlayerDownedGate`, enforced on State Authority): primary attack, shield
  defense, equipment/weapon-set changes, consumables, loot transfer, loot drop and world
  interaction. Extraction is intentionally allowed.
* **Presentation.** Weapon visuals are hidden while Downed and restored on exit
  (`PlayerWeaponPresenter`, `PlayerAttackVfxPresenter`). Voluntary movement is limited, see
  `PlayerMovementArchitecture.md`.
* **Disconnect and Host Migration.** A disconnected Downed player keeps draining, see
  `RaidDefeatAndSpectatorArchitecture.md` and `HostMigrationRecoveryArchitecture.md`.
* **Full contract.** Ownership of every transition, recovery, Accelerated Resolution, attribution,
  extraction and Host Migration rules are defined in `DownedAndReviveArchitecture.md`.
* **Out of scope (follow-ups):** Revive, Self-revive, Accelerated Resolution, a dedicated Downed
  pose/HUD, and PvP last-hit attribution.

### 2. Player Defeat and Persistent Body
When player health drops to or below zero, a strict death/defeat pipeline is executed:
* **Gameplay Simulation Disabling**: 
  * The character's alive status (`IsAlive = false`) immediately disables movement input and combat actions in `FixedUpdateNetwork`.
  * Ongoing attack timers and active projectile spawns are halted.
  * The shared authoritative damage path calls `PlayerCharacter.HandleDeath`, which delegates co-located corpse-loot conversion to `PlayerCorpseGenerationController`. This is not driven by presenters, Animator events, polling, or `Update`. The controller's networked terminal state prevents duplicate conversion during repeated calls or resimulation.
  * The defeated avatar/body retains its existing `NetworkObject`. Its initially unavailable `NetworkLootContainer` receives and verifies the exact temporary-inventory snapshot before that inventory is cleared, then becomes available. A load or clear failure leaves the container empty and unavailable while preserving the inventory; no replacement corpse is spawned. The separate `NetworkRaidParticipant` remains the stable PlayerObject and participation identity.
* **Presentation Transition**:
  * Visual presentation components (`PlayerDefeatPresenter`, `PlayerAnimatorView`) detect the transition to the dead state and retain the player's own final defeat pose.
  * **Immediate Action Hiding**: Combat visual effects, attack animations, and movement indicators are stopped immediately (visual priority: Defeat > Damage Feedback > Attack > Locomotion).
  * **Persistent Body**: The shared transition rotates the visual and moves its sprite alpha toward the configured defeated value. `PlayerDefeatPresenter` overrides `HideBodyVisualAfterTransition` to `false`, so the body root and its renderers remain enabled after the transition. The delayed cleanup hides only combat-specific presentation such as the weapon or combat visual root.
  * Gameplay components (such as `NetworkObject`, health variables, colliders, and network controllers) remain active to support the multiplayer session lifecycle.
* **Remote Proxy Synchronization**:
  * Proxies observe replicated health and reproduce the same local defeat transition without creating or replacing a network entity. Exact Host/Client pose and visual consistency remain manual validation.

---

## Prefab and Asset Dependencies

### 1. Player Prefab
* Must contain:
  * **`PlayerCombatNetworkController`**:
    * `_characterSource` -> Reference to `PlayerCharacter` or character component.
    * `_attackOrigin` -> Transform indicating weapon output position.
    * `_activeAttackSource` -> Optional initial local strategy source. Empty on the productive neutral prefab; Equipment assigns it at runtime.
    * `_movementController` -> Reference to `PlayerMovementNetworkController`.
  * **Shared defeat and loot composition**: `PlayerCharacter`, `PlayerLootReceiver`, `PlayerCorpseGenerationController`, `NetworkLootContainer`, `NetworkLootContainerInteractable`, `InteractionPromptMetadata`, and the dedicated interaction trigger share the root `NetworkObject`.
  * The base `NetworkPlayer.prefab` contains inactive/configuration-free `MeleeAttack` and `RangedAttack` strategies, their shared query/projectile dependencies, and `PlayerWeaponEquipmentNetworkController`. It intentionally has no active serialized strategy.
  * `NetworkPlayerMelee.prefab` and `NetworkPlayerRanged.prefab` are legacy variants kept for historical tests and reference only. Productive runtime composition does not select them from equipped weapon identity.

### 2. Projectile Prefab (e.g. `Arrow.prefab`)
* Must contain:
  * **`NetworkObject`** & **`NetworkTransform`**.
  * **`Rigidbody2D`** (Kinematic, Simulated).
  * **`Collider2D`** (Trigger recommended, configured on Projectile layer).
  * **`NetworkProjectile`** script with assigned references.
* Must be registered in the **Network Project Settings** under Fusion's prefab catalog.

### 3. Enemy Melee Prefab
* Must contain:
  * A component deriving from `CharacterBase` (e.g. implementing health and `IDamageable`).
  * Collider components (on a layer included in combat masks).

### 4. Configuration Assets
* **`MeleeAttackConfig`** asset: Saved as a scriptable object, referenced in the character's `MeleeAttack` component.
* **`RangedAttackConfig`** asset: Saved as a scriptable object, referenced in `RangedAttack` and `FusionProjectileSpawner` components.

### 5. Weapon Content Set

`Assets/Scriptable Objects/Loot/Definitions` contains one `LootDefinition` and one
`WeaponDefinition` for each weapon currently represented in `Assets/Art/Weapons`. The Shield
uses its own `ShieldDefinition`. Normal weapon identities are registered in `LootDefinitionCatalog`
and reachable through `DefaultLootContainerContentTable`; `arming_sword` remains normal loot.
Training weapons are catalogued but not dungeon loot. The Trainer supplies the chosen training
weapon, and Ready requires a valid equipped weapon (training or normal). No automatic weapon is
granted or equipped at launch. This supersedes the recovery-weapon contract under TASK-278 L20/L22,
following GD Doc 04 §13 / Doc 09 §15. Training short sword, dagger and wand are one-handed and share
their family's Main/Off Hand animation sets; catalog validation includes all nine one-handed weapons.

The base templates have no offensive scaling coefficient. Their configured requirements, damage,
interval, range and Stamina cost are static playtest baselines. Weapon instances own scaling
variation under [Item Instances §6.2](ItemInstanceArchitecture.md#62-damage).

| Loot id | Hands | Attack config | Attack animation |
| :--- | :---: | :--- | :--- |
| `arming_sword` | 1 | `PlayerMeleeAttackConfig` | Sword1H set |
| `rapier` | 1 | `PlayerMeleeAttackConfig` | Rapier set |
| `magic_sword` | 1 | `PlayerMeleeAttackConfig` | MagicSword set |
| `long_sword` | 2 | `PlayerMeleeAttackConfig` | LongSword set (two-handed) |
| `zweihander` | 2 | `PlayerMeleeAttackConfig` | Zweihander set (two-handed) |
| `great_hammer` | 2 | `PlayerMeleeAttackConfig` | GreatHammer set (two-handed) |
| `rondel_dagger` | 1 | `PlayerMeleeAttackConfig` | shared Dagger set (Rondel clips) |
| `magic_cinquedea` | 1 | `PlayerMeleeAttackConfig` | same Dagger set |
| `long_bow` | 2 | `RangePlayerAttackConfig` | LongBow set (two-handed, held by the left hand) |
| `compound_bow` | 2 | `RangePlayerAttackConfig` | CompoundBow set (two-handed, held by the left hand) |
| `magic_wand` | 1 | `RangePlayerAttackConfig` | Wand set |
| `magic_staff` | 2 | `RangePlayerAttackConfig` | MagicStaff set (two-handed, authored second hand) |
| `spell_book` | 2 | `SpellbookMeleeAttackConfig` | Spellbook set (Main Hand only, authored second hand) |

Grip points are expressed in sprite-local units from the centered pivot to the point that must
coincide with the owner of the weapon pose (`MainHandGrip` by default). Vertical weapon art uses a `-90` degree correction to align its
forward axis with the presenter's `+X`; the two-handed weapons whose sources hold them across the facing
(Long Sword, Zweihander, Great Hammer) use `180` instead. Bow art spans its limbs horizontally and shoots along sprite
`+Y`, so every bow uses the same `-90` correction.
A left facing mirrors the held weapon across its own art axis (sprite `+Y`), not across the facing axis.
`PlayerWeaponPresenter` and `DirectionalAnimationGenerator` share `PlayerWeaponPresentationMath.ResolveAngleCorrection`:
under the reflected facing pivot the mirrored visual takes `-180 - AngleCorrection`. Art laid along the
facing (`-90`) is therefore unchanged (`-180 - -90 = -90`), while art held across the facing keeps its side
and its strike toward the facing instead of flipping to the opposite side.
These values are static per-weapon presentation data and do not introduce LootId branches in the presenter.

### Weapon rig

The equipped Main Hand weapon has exactly one held visual hierarchy (`MainHandWeaponVisual` →
`WeaponSprite`). `WeaponDefinition.Presentation.Rig` (`WeaponRig`, static presentation data, never
replicated) selects what owns its pose:

- `HandHeld` (default): the main hand. The visual follows `RightHandPivot/RightHand/MainHandGrip`. Every
  weapon except the bows uses it.
- `WeaponDriven`: the weapon. The visual follows `WeaponPose`, a transform on the Animator root beside the
  hand pivots and inside no hand. Long Bow and Compound Bow use it.

`PlayerWeaponPresenter` reparents the same visual under the selected owner when the presented weapon
changes, and back to `MainHandGrip` when unarmed. The facing rotation, the left-facing Y mirror, `GripPoint`
and `AngleCorrection` (resolved for the mirror by `ResolveAngleCorrection`, so the held weapon mirrors across
its own art axis) apply unchanged under either owner. The rig is presentation only: equipment still
treats the weapon as Main Hand, a two-handed weapon still blocks the Off Hand, and `OffHandGrip` still
belongs only to the Off Hand item. Validation allows `WeaponDriven` only for a two-handed weapon whose second
hand is `FollowsAuthoredMotion`.

A weapon-driven attack is derived from its south source instead of rotating hand transforms:

- The source is read as drawn positions: each hand transform plus its south idle sprite anchor, turned by
  the hand's rotation.
- The authored bow-arm (left) hand is the weapon grip, so its drawn path becomes the `WeaponPose`
  trajectory. `WeaponPose` also takes that hand's rotation art.
- The authored drawing (right) hand, relative to the weapon, is the string-hand target.
- Both turn with the facing about the aim center, a point on the body axis at the south string hand's
  height during its authored draw hold (the first two equal consecutive main-hand keys). A source that authors
  no hold, such as Light Crossbow, whose hands recoil together at the shot, aims from its first key, the ready pose.

Rotating drawn points about that aim center, rather than rotating hand transform offsets about the root and
adding unrotated sprite anchors, keeps the aim height in place. A south draw toward the target therefore
turns into an upward draw in N instead of a pull toward the feet. The runtime hands are then keyed so each
drawn centroid lands exactly on its point in every frame: the left hand on `WeaponPose` (the bow grip),
the right hand on its string target. The hands never carry the bow, and moving the string hand never
moves it. South reconstructs the source exactly, because its turn is the identity.

A weapon-driven source starts and ends in its authored ready pose, away from the locomotion rest, while the
generic Attack transitions are instant. So the bake delays the whole authored motion by
`DirectionalAnimationGenerator.WeaponDrivenBlendSeconds` (0.1 s) and keys the facing's idle pose on both
sides: `WeaponPose` at the idle drawn left hand, both hand transforms at their origin, nothing rotated.
While a weapon-driven weapon is presented, `PlayerWeaponPresenter` owns the sorting of the holding left hand
in idle, locomotion and attacks alike: order 25 in front facings, the second-hand slot `HoldsSecondaryGrip`
uses (over the front weapon at 20 and its VFX at 21, under the main hand at 30, with the glove one slot
above), and the hand's authored order in back facings. Weapon-driven clips never key that sorting, and
switching to another rig restores the authored order once so hand-held clips keep animating it. The
clip therefore eases out of and back into locomotion instead of snapping. For Long Bow the clip grows from
0.7 s to 0.9 s, its attack interval, and the authored release plays 0.1 s later. Compound Bow keeps its own
authored timing: its clip grows from 0.6 s to 0.8 s and is not stretched to its 1.8 s attack interval, because
the gameplay cooldown and the presentation length are separate responsibilities. The Animator controller
and every hand-held weapon are unchanged.

Outside attacks, `WeaponPose` and `OffHandGrip` rest in the drawn left hand. The Idle and Walk body clips
key both positions, stepped, at every LeftHand sprite frame of the matching
`LeftHand_<Motion>_<Facing>` clip, on the opaque-pixel centroid of that frame, and hold the final
anchor through the body clip's end. `WeaponPose` also keys rotation to zero. The
`Tools/Animations/Generate Weapon Pose Locomotion` menu writes those keys; no runtime item-specific
offset or branch is needed. A weapon-driven attack bake requires none of them.

Long Bow grips `(0, 0.125)` of the 27x7 px `LongBow.png`: the center of the three-row limb in the sprite's
center column (outline, wood, outline), 2 px above the centered pivot. The string lies on the bottom row.
After the `-90` correction the bow shoots along the facing in every direction. The left-facing mirror
flips only its symmetric limbs, and the grip lies on the shooting axis, so NW and SW keep the
string → bow → target order.

Light Crossbow bakes from `Crossbow_Attack.anim`, the south source authored for its `LightCrossbow.png` art, into
its own `LightCrossbow_Attack_<Facing>` clips; `DirectionalAnimationGenerator` takes that source name explicitly. Unlike
the bows it is a recoil, not a draw: both hands rest together, kick back at 0.2 s and settle, and it authors no draw
hold, so its aim center is the string hand's ready height. It is a two-handed weapon-driven weapon (`FollowsAuthoredMotion`,
`AngleCorrection` `-90`) held by the left hand. It grips `(0, -0.125)` of the 16x17 px `LightCrossbow.png`: the center of the
plain foregrip rows of its 2 px wide stock (rows 4-8 from the bottom, between the limb bar of row 9 and the band of row 3),
2 px below the centered pivot. After the `-90` correction the crossbow points along the facing, plus the 4.434 degree
rotation its authored hands carry.

Compound Bow bakes from `RecurveBow_Attack.anim`, the south source authored for its `RecurveBow.png` art, into
its own `CompoundBow_Attack_<Facing>` clips; `DirectionalAnimationGenerator` takes that source name explicitly.
The source is the same gesture as Long Bow's with its own timing: the draw hold spans 0.25 s to 0.3 s and the
string hand draws to chest height rather than chin height. Its lower aim center therefore brings the north
facings' bow closer to the body, mostly behind the torso, while the draw still points at the target. Compound
Bow grips `(0, 0.09375)` of the 23x6 px `RecurveBow.png`: the center of the three-row limb in the sprite's
center column, 1.5 px above the centered pivot, with the string on the bottom row.

### Weapon aim modes

`WeaponDefinition.Presentation.AimMode` (`WeaponAimMode`, static presentation data, never replicated)
selects how the held weapon follows the continuous `AimDirection`. The body and both hands always play the
authored six-bucket animation; an aim mode only adds a presentation-only residual on top of it.

- `BakedFacing` (default): the weapon follows the baked bucket pose. Melee weapons, two-handed Spellbook and every
  weapon not listed below.
- `FreeAim` (Magic Wand): the weapon follows the aim whenever there is one. Validation requires a ranged attack.
- `AimStance` (Long Bow, Compound Bow, Light Crossbow, Magic Staff): a two-handed ranged weapon that follows the
  aim only while the aim stance is held or an attack faces the aim; otherwise the baked pose plays unchanged.
  Validation requires a ranged attack and a two-handed weapon, so the stance, which takes `SecondaryAction`
  (the right mouse button), can never meet a shield. The stance-only fields (`AimStanceDrawSeconds`,
  `AimedReleaseSeconds`, `AimStanceDrawnClipSeconds`, `AimStanceTorsoPivot`, `AimStanceOutwardOffset`,
  `AimStanceNockPoint`) are rejected on other modes, and the drawn clip time may not pass the attack release.

**Aim and body facing.** `PlayerAnimatorView` samples live aim every frame, including during attacks;
`CommittedAimDirection` overrides its presented result with accepted ranged aim during wind-up.
`AimDirectionSmoothing` returns it unchanged for the owning player and turns it through the shortest arc at
a bounded rate on proxies; an unusable aim falls back to `FacingDirection`. A `FreeAim` weapon uses the hybrid
selection `FreeAimFacingSelection`: the body keeps the bucket of `FacingDirection` while the aim stays within
`_freeAimArcHalfWidthDegrees` (default 45, with 5 degrees of hysteresis) of that bucket's canonical direction,
and switches to the aim's own bucket outside it. An `AimStance` weapon uses the plain `FacingDirection` bucket;
the simulation already turns that facing toward the cursor while the replicated `IsAimStance` is accepted
(see Player Movement Architecture), so proxies need no presentation-only input. Front/back sorting still derives
from the bucket shown.

**Residual.** `FreeAimResidual.AngleDegrees` is the signed turn, wrapped to the shortest arc, from the canonical
direction of the bucket shown to the aim. `FreeAimResidualPolicy` applies it to `FreeAim` whenever there is an
aim, and to `AimStance` only while the facing is aim-driven (`PlayerAnimatorView.IsAimDriven`: an attack facing
window or the replicated stance). With no residual the baked pose is restored exactly.

- `FreeAim` rotates the weapon pivot about the holding hand's grip by the residual. The weapon stays attached to
  the hand that the Animator poses.
- `AimStance` keeps the weapon pivot baked and turns the whole arm as one rigid block about the per-weapon
  `AimStanceTorsoPivot` (Visual Root space): the left hand pivot, the right hand pivot and, for a
  weapon-driven rig, `WeaponPose` rotate by the residual (`AimBlockRotation`, `PointRotation`). The hand pivots
  carry no clip curves and are set absolutely from their captured rest pose; `WeaponPose` is animated, so its
  freshly evaluated value is read and rewritten. The staff's second hand rides the block without a pin.
- **South outward offset.** The authored south drawn poses sit across the hips, so the block also moves outward
  along the aim by `AimStanceOutwardOffset`, scaled by the draw progress and by the aim's southward component
  (`-aim.y`): full facing south, partial toward SE and SW, and exactly zero from horizontal to north, which stay
  as authored.
- **String-hand pin.** For weapon-driven bows and the crossbow the right hand grip is moved onto
  `AimStanceNockPoint`, a weapon-space point that follows the posed weapon and mirrors with it in left facings.
  The pin weight is the draw progress while the stance is held, stays at 1 for an aimed shot until its authored
  release time, and is 0 from the release frame and for an unaimed attack.

**Drawn pose.** While the replicated stance is held, `PlayerAnimatorView` plays the weapon's own attack clip in the
aim bucket from its start to `AimStanceDrawnClipSeconds` over `AimStanceDrawSeconds`, then holds that frame
(`AimStanceDraw.DrawClipSeconds`); the staff uses its pre-cast frame. Leaving the stance without firing plays the
idle pose. An aimed shot continues from the drawn frame to the authored release over the aimed delay
(`AttackTiming.AimedClipSeconds`), so nothing is drawn twice. Proxies derive all of it from the networked stance,
`AimStanceStartTick`, the render clock and the attack event.

**Ordering and VFX.** `PlayerWeaponPresenter` runs with `[DefaultExecutionOrder(100)]`, after `PlayerAnimatorView`,
whose timed attack evaluates the Animator, so the presenter always writes last. While a non-baked weapon is
posed it pushes the live weapon pivot (anchor, angle, mirror, front/back) to `PlayerAttackVfxPresenter` every
`LateUpdate`. `FreeAimAttackVfxPose` rebuilds the VFX pose from that pivot, keeps the authored reach and depth,
and a playing VFX re-anchors when the push starts or stops; without a push the baked pose applies.
For a confirmed ranged release impulse the anchor remains grip-driven, but the axis uses the committed
shot direction rather than a later live pivot angle.

### Weapon attack sprite animation

A weapon whose own art changes during its attack, such as a bow drawing its string, references an optional
`WeaponAttackSpriteAnimation` from `WeaponDefinition.Presentation.AttackSpriteAnimation`. It is static
presentation data: a `StartSeconds` in the weapon's attack clip time and ordered frames, each a sprite and a
positive duration. Validation requires a complete attack animation set and a sequence that ends inside all six
attack clips. Weapons without it are unchanged.

The sequence only swaps the held visual's sprite. `WeaponPose`, both hands, `GripPoint`, `AngleCorrection`, the
facing rotation and the left-facing mirror keep owning the spatial pose, so every frame is authored in the frame
of reference of the weapon's world sprite: the same orientation and pixels per unit, with a pivot that keeps
`GripPoint` on the same pixel of the art. One sequence therefore serves all six facings.

`PlayerAnimatorView.TryGetPresentedAttackSeconds` reports the clip time while the `RightHand` layer plays an
`Attack`-tagged state whose current clip belongs to the pinned confirmed attack weapon's own set.
`PlayerWeaponPresenter` shows the frame for that time, and the world sprite before the start, after the last
frame, outside the attack and on proxies without a confirmed attack. It adds no Animator, layer, controller,
networked state or weapon identity branch, and it is independent from the attack VFX pipeline.

Long Bow uses `LongBowStringingAttackSpriteAnimation` over the four `Weapon-LongBow-Stringing.png` frames (rest,
two partial draws, full draw). Its frames lie in the world sprite's orientation (limb up, string on the bottom
row), at 16 PPU with point filtering, and frame 0 is pixel-identical to `LongBow.png`. Each pivot sits 3.5 px
below the top of the limb, on the center column, so the `(0, 0.125)` grip stays on the limb's center. The frames
follow the baked attack: the draw starts at 0.1 s after the ease-in, draws through 0.2 s and 0.25 s, reaches the
full draw at 0.35 s while the hands peak at 0.4 s, holds, and releases at 0.45 s, when the string hand leaves the
hold. The world sprite then shows the string at rest.

Compound Bow uses `CompoundBowStringingAttackSpriteAnimation` over the four `Weapon-CompoundBow-Stringing.png`
frames (rest, two partial draws, full draw), stored like Long Bow's in the world sprite's orientation (limb up,
string on the bottom row) at 16 PPU with point filtering. Each pivot sits 3 px below the top of the limb, on the
center column, so the `(0, 0.09375)` grip stays on the limb's center. The frames follow its own baked attack, not
Long Bow's: the draw starts at 0.1 s, reaches the partial draws at 0.2 s and 0.25 s and the full draw at 0.3 s
while the hands peak at 0.35 s, holds, and releases at 0.4 s, when the string hand leaves the hold. Its rest frame
spans the world sprite's 23 px and grip, but its art is one row deeper than `RecurveBow.png`, so the string shifts
by one pixel when the sequence starts and at the release.

There is no weapon animation category: attack presentation varies only by the weapon's
`DirectionalAttackAnimationSet`, with no per-weapon or per-category Animator route.

`shield` preserves `0.5` damage reduction and a `120` degree defensive cone. Shield defense remains
independent from attack animation categories.

`LootDefinitionCatalog` derives network indices by ordinal-sorting loot ids, not by serialized
list order, so appending content shifts the indices of existing entries by design. This is safe
because indices are recomputed identically on every peer from the same catalog and are only used
for in-flight replication; local persistence stores `LootId` strings.

The same-catalog assumption is enforced, not just assumed: every session start sets the Photon
`AppVersion` to a fingerprint of the loot, ability and mission ids (`ContentFingerprint`,
`SessionAppSettings`), so a Host and a Client with different catalogs live in separate Photon worlds
and never share a session or map one index to two items. See `SessionLifecycleAndSpawning.md`,
"Build/content segregation".

---

## Acceptance Criteria Matrix

| Criterion | Status | Code Evidence | Manual Validation Required |
| :--- | :--- | :--- | :--- |
| **Authorized attack execution** | Implemented | [PlayerCombatNetworkController.cs:L116-124](file:///c:/Users/Dani/OneDrive/Documentos/GitHub/ProjectGrimhold/Project%20Grimhold/Assets/Scripts/Player/Combat/PlayerCombatNetworkController.cs#L116-L124) | Yes (validate host-only decisions) |
| **Configurable cooldown** | Implemented | [PlayerCombatNetworkController.cs:L200-208](file:///c:/Users/Dani/OneDrive/Documentos/GitHub/ProjectGrimhold/Project%20Grimhold/Assets/Scripts/Player/Combat/PlayerCombatNetworkController.cs#L200-L208) | Yes (validate with modified configs) |
| **Correct attack direction** | Implemented | [PlayerCombatNetworkController.cs:L165-188](file:///c:/Users/Dani/OneDrive/Documentos/GitHub/ProjectGrimhold/Project%20Grimhold/Assets/Scripts/Player/Combat/PlayerCombatNetworkController.cs#L165-L188) | Yes (verify mouse aim vs facing fallback) |
| **Valid target filtering** | Implemented | [Physics2DAttackTargetQuery.cs:L97-113](file:///c:/Users/Dani/OneDrive/Documentos/GitHub/ProjectGrimhold/Project%20Grimhold/Assets/Scripts/Combat/Physics2DAttackTargetQuery.cs#L97-L113) | Yes (verify against non-damageable layers) |
| **Attacker and owner exclusion** | Implemented | [Physics2DAttackTargetQuery.cs:L91-95](file:///c:/Users/Dani/OneDrive/Documentos/GitHub/ProjectGrimhold/Project%20Grimhold/Assets/Scripts/Combat/Physics2DAttackTargetQuery.cs#L91-L95) / [NetworkProjectile.cs:L121](file:///c:/Users/Dani/OneDrive/Documentos/GitHub/ProjectGrimhold/Project%20Grimhold/Assets/Scripts/Combat/NetworkProjectile.cs#L121) | Yes (verify projectile ignores owner) |
| **One damage application per target/projectile** | Implemented | [MeleeAttack.cs:L163-167](file:///c:/Users/Dani/OneDrive/Documentos/GitHub/ProjectGrimhold/Project%20Grimhold/Assets/Scripts/Combat/MeleeAttack.cs#L163-L167) / [NetworkProjectile.cs:L224-226](file:///c:/Users/Dani/OneDrive/Documentos/GitHub/ProjectGrimhold/Project%20Grimhold/Assets/Scripts/Combat/NetworkProjectile.cs#L224-L226) | Yes (confirm no double-damage on walls/enemies) |
| **Authoritative projectile spawn** | Implemented | [FusionProjectileSpawner.cs:L45-50](file:///c:/Users/Dani/OneDrive/Documentos/GitHub/ProjectGrimhold/Project%20Grimhold/Assets/Scripts/Combat/FusionProjectileSpawner.cs#L45-L50) | Yes (client-side execution check) |
| **Synchronized projectile observation** | Implemented | Spawns via network-replicated Fusion object. | Yes (visible on remote proxies) |
| **Configurable speed and lifetime** | Implemented | [RangedAttackConfig.cs:L10-14](file:///c:/Users/Dani/OneDrive/Documentos/GitHub/ProjectGrimhold/Project%20Grimhold/Assets/Scripts/Combat/RangedAttackConfig.cs#L10-L14) | Yes (verify values change projectile behavior) |
| **Lifetime and range despawn** | Implemented | [NetworkProjectile.cs:L161-179](file:///c:/Users/Dani/OneDrive/Documentos/GitHub/ProjectGrimhold/Project%20Grimhold/Assets/Scripts/Combat/NetworkProjectile.cs#L161-L179) | Yes (verify ranges/durations) |
| **Shared damage pipeline** | Implemented | [DamageResolver.cs](file:///c:/Users/Dani/OneDrive/Documentos/GitHub/ProjectGrimhold/Project%20Grimhold/Assets/Scripts/Combat/DamageResolver.cs) | Yes (verify damage application logs) |
| **Enemy melee damage integration** | Implemented | Evaluates `IDamageable` registered from `CharacterBase`. | Yes (verify enemy health reduction) |
| **Independence from animation playback** | Implemented | Simulation executes entirely in `FixedUpdateNetwork` tick loops. | Yes (test with empty animation parameters) |
| **No player/enemy-specific logic in core** | Implemented | Systems interact strictly via interface models. | Yes |
| **Stable participant plus persistent defeated avatar** | Implemented | `NetworkRaidParticipant` remains the PlayerObject; `PlayerCharacter.HandleDeath` delegates to the avatar's co-located `PlayerCorpseGenerationController`, and no replacement corpse is spawned. | Yes (Host/Client participant/body observation) |
| **Persistent inspectable player body** | Implemented | `PlayerDefeatPresenter.HideBodyVisualAfterTransition` is `false`; the co-located generic loot endpoint becomes available only after authoritative conversion. | Yes (final pose and interaction on both peers) |

---

## Known Limitations and Technical Debt

* **Game-feel asset wiring and visual approval remain manual**: optional ranged HitReaction/ImpactParticles, weapon deal-shake overrides, directional kick tuning (default off), fizzle prefabs, detached trail children, draw-complete sound/pulse and audio keys require assignment/inspection. No new art/audio assets are supplied. Verify release-synced Swing/Cast/Shoot, event-weapon hit sound, reload interruption/restart, committed wind-up aim and fatal number pool reuse on Host and Client; inspect attacker-only reaction/particles versus generic target/proxy feedback and unchanged melee hitstop/freeze. Single-runner tests do not prove visual quality or multi-peer delivery.

### M7 wiring — pending manual assignment and checks

- [ ] Assign optional Charge/Cast clips in weapon audio configs; check per-hand cut/resume, Shoot fallback,
  Attack > Hit character sound and unchanged Block on Host/Client.
- [ ] Assign `WeaponDefinition.ProjectileVisual`; add `ProjectileVisualProfilePresenter` on projectile root
  with catalog, explicit child SpriteRenderer/Animator, optional palette and `ProjectileTrailDetacher`.
  Set the default impact presenter's palette separately. Use visual-only trail prefabs; verify sprite-only
  Animator suppression, controller override, profile/default supersession, tint, fizzle and tail cleanup.
- [ ] Assign `Presentation.WindupChargeVfx` and/or `ReleaseBurstParticles` on intended magic weapons;
  verify tip/depth, .25→1 ramp, Staff full draw ×1.5, cancel/resume and Main/Off Hand slash/thrust poses.
  Dedicated thrust burst-pose assertion is still absent; visual approval is not automated proof.
- [ ] Assign `AttackVfxTintPalette.asset` to controller `_impactTintPalette` and feedback `_tintPalette`;
  check target-color precedence, violet magical numbers, fatal style and pooled reset.
- [ ] Verify world-visible projectile character impacts versus attacker-only weapon/generic layers on all
  peers. Leave ranged `Presentation.ImpactParticles` empty for a single projectile burst; opt in to stacking.
  Asset assignment and Host/Client aesthetic approval remain pending; no new art/audio assets are supplied.

### Other limitations

* **Migration with projectiles in flight still needs a real multi-process check**: snapshot copying preserves tags; legacy missing metadata must degrade silently to generic feedback, and teardown must not emit expiry/fizzle/trails. Confirm restored hits and no replay with Host plus at least two Clients.
* **No client-side prediction of attack start or projectiles**: deliberately out of scope; these cues follow confirmed state and its observation latency.

* **Load state identity is template-based**: a hand's Unloaded state belongs to the weapon catalog identity that fired. Replacing that slot's weapon resets the state to Loaded. Raid carries weapon modifiers, never backend instance IDs ([Item Instances §6.3](ItemInstanceArchitecture.md#63-raid-transport)); this does not define a new reload-identity rule. Reload audio observes the replicated hand state; dedicated reload art/HUD remains absent, while availability reflects it through `TryGetAttackStatus`.

* **Layer Configuration Dependency**: The system requires strict layer separation. If targets or obstacles are not on the correct layers specified in `MeleeAttackConfig` and `RangedAttackConfig`, collision queries will fail to report hits.
* **Component Casting**: Configured strategies rely on a serialized `MonoBehaviour` cast to `IAttack`. An empty source is a valid neutral state; a non-empty source must implement the contract.
* **Armor modifiers remain template-owned**: armor statistics and maximum-resource modifiers are applied through the equipped `LootId` definitions, and inventory tooltips expose those same definition-owned values. Armor and shields are unique instances but have no instance modifiers ([Item Instances §§1–2](ItemInstanceArchitecture.md#2-model)).
* **Equipment instance boundary**: every equipment unit is a non-stackable instance. Town/backend persist backend-issued IDs; Raid Inventory, Equipment and world loot carry modifiers, not those IDs ([Item Instances §§2, 6.3](ItemInstanceArchitecture.md#63-raid-transport)).
* **Town preparation covers all eight slots**: `PreparedEquipmentLoadout` and `TryInitializePreparedEquipment` carry both hands of Set A and Set B plus Helmet, Armor, Gloves and Boots. A valid weapon in either hand is required to launch (`04 - Character Build Design` §15.1); armor and Off Hand are optional and are never granted by the recovery guarantee.
* **Free-aim visual tip versus projectile spawn**: the spawn point is a per-weapon distance along the aim, while the posed weapon is a rigid, hand-anchored visual that cannot match a fixed distance at every aim. The gap is measured per weapon and bounded by `FreeAimSpawnConsistencyTests` with a per-weapon tolerance, measured in the fully drawn aim-driven state. Unaimed shots, fired before the stance is drawn or with the stance released, are posed differently from aimed ones and are not covered by that tolerance.
* **Game Design conflict (pending a Game Design update)**: "09 - Diseño de Equipamiento" maps the Off Hand to the secondary attack input, but for two-handed ranged weapons `SecondaryAction` now means "aim". Game Design is not edited by this contract.
* **Gamepad aim is out of scope**: no right-stick aim input action exists, so `AimDirection` comes only from the cursor.
* **Unused pure math**: `RangedWeaponAimPoseMath` and `RangedWeaponAimPose` remain with their tests but are not used by the presenter.
* **Dual Wield**: TASK-222 adds independent equipped-hand intervals and release snapshots; see the equipped-hand contract above. No new dual-wield art is authored.
* **Armor Presentation**: `PlayerArmorPresenter` handles the visualization of equipped armor (`Helmet`, `Armor`, `Gloves`, `Boots`) by reading the slot presence from `PlayerWeaponEquipmentNetworkController`. It dynamically overlays and tints copies of the base modular sprites to provide visual feedback during testing. Proxy players synchronize this presentation entirely through the replicated `EquipmentRevision` and slot definitions, without additional networked state.

---

## Manual Validation Guide

For thorough multi-peer validation, configure two instances (Host and Client) and follow these steps:

### 1. Melee Combat Test
* **Setup**: Place an Enemy Melee prefab within the scene. Spawn a Player character.
* **Action**: Execute a melee attack while facing the Enemy.
* **Expected Result**: The combat controller triggers target search. Enemy takes damage as shown in host simulation logs. Local gizmo outline correctly overlaps target.

### 2. Ranged Projectile Combat Test
* **Setup**: Deploy Player and Enemy.
* **Action**: Perform ranged attack targeting the Enemy.
* **Expected Result**: Projectile spawns at configured offset. It travels at defined speed, detects the Enemy collider, inflicts damage, and despawns immediately on impact. Projectile is visible on both Host and Client viewports.

### 3. Obstacle Collision Test
* **Setup**: Place a wall obstacle (with static collider) on the impact layer.
* **Action**: Fire a projectile directly at the wall.
* **Expected Result**: Projectile travels and despawns instantly on wall contact. No damage request is generated.

### 4. Range & Lifetime Expiration Test
* **Setup**: Fire a projectile into open space.
* **Action**: Observe projectile travel.
* **Expected Result**: Projectile despawns automatically when either travel distance exceeds `MaxRange` or duration exceeds `LifetimeSeconds`.

### 5. Client Authority Verification
* **Setup**: Launch Client instance.
* **Action**: Force Client to trigger `IProjectileSpawner.Spawn` directly.
* **Expected Result**: Spawner rejects command immediately due to missing `HasStateAuthority` validation check.

### 6. Player Defeat, Persistent Body and Loot Handoff
* **Setup**: Launch Host and Client, give one player temporary inventory, and defeat that player.
* **Action**: Observe the defeated entity from both peers and inspect it from the surviving player.
* **Expected Result**: The original `NetworkPlayer` remains spawned and visible in its final pose with the same network identity. Its generic container becomes interactable only after the authoritative inventory handoff, opens `ScreenMode.ContainerLoot`, remains available when emptied, and disappears only when that original player object is despawned or the session ends.
* **Boundary**: The loot transaction, UI, registry and lifecycle details are defined in `LootInteractionArchitecture.md`, `PlayerInteractionArchitecture.md`, and `RaidInventoryUIArchitecture.md`; combat presentation does not own those states.
