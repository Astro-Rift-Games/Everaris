# Environmental Hazards & Traps Architecture

## Context and Decision

Environmental hazards and traps (e.g. `BaseTrap`, `SpikesTrap`, `DartTrap`) are authoritative network entities (`NetworkBehaviour`) placed in scenes to add tactical level hazards to Project Grimhold.

Traps execute a synchronous, tick-driven state machine controlled exclusively by State Authority in `FixedUpdateNetwork`. State changes, phase durations and active triggers are synchronized over the network using `[Networked]` properties (`State` and `PhaseTimer`). Presentation components consume this replicated state without modifying simulation logic.

## State Machine (`TrapState`)

All traps transition through a standard four-phase lifecycle defined in `BaseTrap`:

```text
       [Ready]
          │ (OnTriggerEnter2D / Player Detection)
          ▼
    [Telegraphing] ── (activationTime expired) ──► [Active]
                                                     │
                                                     ▼ (resetTime expired)
    [Ready] ◄── (cooldown expired) ───────────── [InCooldown]
```

| Phase | Description | Detection Collider | Presentation / Effect |
| :--- | :--- | :--- | :--- |
| **`Ready`** | Idle state waiting for target detection. | Active (`enabled = true`) | Neutral state (Visual: Green tint). |
| **`Telegraphing`** | Warning phase after trigger entry. Prepares attack. | Active / Disabled | Warning cue (Visual: Yellow tint). |
| **`Active`** | Attack phase. Damage or projectile emission occurs. | Disabled (`enabled = false`) | Hazard active (Visual: Red tint). |
| **`InCooldown`** | Recovery phase after attack completion. | Disabled | Cooldown state (Visual: Gray tint). |

## Trap Taxonomy and Implementations

### 1. Base Trap (`BaseTrap`)
* **Network Boundary**: Extends `NetworkBehaviour`.
* **State Authority**: Only State Authority handles state transitions in `FixedUpdateNetwork` using Fusion's `TickTimer`.
* **Trigger Detection**: Uses `OnTriggerEnter2D` on State Authority to set `_triggerEntered` when an entity enters the detection collider.
* **Phase Hooks**: Provides virtual lifecycle methods (`OnEnterTelegraphing`, `OnEnterActive`, `UpdateActive`, `OnEnterCooldown`, `OnEnterReady`) for subclasses.
* **Authority Tick Hook**: `OnAuthorityTick` runs on State Authority every tick, in any phase, before phase transitions, so same-tick damage observes that tick's exposure.

### 2. Spikes Trap (`SpikesTrap`)
* **Behavior**: Instant area-of-effect damage upon entering the `Active` phase.
* **Target Query**: Uses non-allocating `Overlap` queries (`ContactFilter2D`, `_colliderBuffer`) on its dedicated `_impactCollider`.
* **Target Resolution**: Maps detected colliders to gameplay entities via `EntityRegistry.TryGetEntityId` and `TryGetDamageable`.
* **Deduplication**: Prevents duplicate hits on the same `EntityId` during a single spike pulse using `_processedTargets`.
* **Damage Pipeline**: Constructs an authoritative `DamageRequest` with source `EntityId(0)` (environment origin) and `EnvironmentalHazardId` set to the trap's `NetworkObject` raw id, and passes it directly to `IDamageResolver`.
* **Causal Exposure**: In `OnAuthorityTick` it overlaps the same impact area and reports each player inside to `PlayerHazardExposureCausalityNetworkController.ReportHazardPresence`, so a knockback into the trap keeps its causal attribution while the target remains inside (see `DownedAndReviveArchitecture.md` section 11.1).

### 3. Dart Trap (`DartTrap`)
* **Behavior**: Ranged hazard firing a sequence of networked projectiles during the `Active` phase.
* **Projectile Spawner**: Integrates `FusionProjectileSpawner` and reads static configuration from `RangedAttackConfig`.
* **Burst Control**: Replicates `DartsShot` count and `DartIntervalTimer` (`TickTimer`) across tick updates.
* **Projectile Simulation**: Spawns `NetworkProjectile` entities with source `EntityId(0)` and `environmentalHazardId` set to `HazardId`. Darts use the exact same continuous collision cast and kinematic simulation as player and enemy ranged attacks, forwarding `EnvironmentalHazardId` into the resulting `DamageRequest` on impact. After a Host Migration, `HostMigrationSnapshotRestorer` remaps the hazard id of a dart in flight to the restored trap and gives the dart that trap's `DamageResolver`.
* **Causal Exposure**: In `OnAuthorityTick` it queries the firing corridor / trajectory collider and reports each player inside to `PlayerHazardExposureCausalityNetworkController.ReportHazardPresence(HazardId)`, so a player knocked into the line of fire attributes provisional Last Hit to the enemy pusher if downed by a dart (TASK-247, FIX-89).
* **Ownership**: `TrapInfo` supplies damage (`5`) and Physical damage type. `DartTrap` supplies its effective range (`5`), while `RangedAttackConfig` supplies projectile behavior. The previously serialized attack-config knockback was never passed to the projectile request; this refactor preserves zero knockback.

## Mandatory Causal Attribution Contract for Environmental Hazards

Any current or future environmental threat (floor traps, projectile hazards, Collapse rifts, lava pools, falling debris) that can down or damage a player must implement this contract to participate in knockback PvP credit attribution (Doc 18 §6.5, Doc 19 §8, TASK-247, FIX-89):

1. **Stable Authoritative Identity**: The hazard must expose an authoritative `EntityId` derived from its network identity: `new EntityId(unchecked((int)Object.Id.Raw))`.
2. **Pre-Damage Presence Reporting**: Every tick on State Authority (`OnAuthorityTick`), the hazard must perform a non-allocating query over its threat/exposure area (prior to damage execution) and report each present player via `player.HazardExposureCausality.ReportHazardPresence(hazardId)`.
3. **Causal Damage Tagging**: All damage inflicted by the hazard (whether direct area damage or indirect projectile impact) must construct its `DamageRequest` with `AttackerId = EntityId(0)` (environment origin) and `EnvironmentalHazardId = hazardId`.
4. **Corridor / Trajectory Continuity**: For projectile-based hazards, the trajectory/corridor collider must remain enabled and queried during active firing phases so that victim exposure is continuously recognized while projectiles are in flight.
5. **Neutrality Guarantee**: Damage inflicted without a preceding causal push must leave `CreditCauser` as `EntityId(0)`, ensuring that natural environmental deaths award no kill credit or assists to any participant.

### 4. Collapse Floor Rifts (`CollapseHazardDirector` — US-91 / TASK-335, TASK-336, TASK-339)
* **Authoritative Replication**: Managed by `CollapseHazardDirector` (`NetworkBehaviour` on `NetworkMatchController.prefab`) via `[Networked, Capacity(256)] NetworkArray<CollapseRiftNetState>` and deterministic placements (`CollapseRiftPlacementService.GeneratePlacements` with sorted exclusions). No solid or trigger `Collider2D`s are added to the scene (Doc 20 §4).
* **Lifecycle**: `Hidden` → `Spawning` → `Dormant` → `Telegraph` → `Erupting` → `Cooldown` → `Dormant` (or `Disabled` on absolute closure). Occupied or harmless rifts ignore activations.
* **Ability Activation (TASK-337)**: `TryActivateRiftsInRadius` (`ICollapseRiftActivationSink`) is the local seam for abilities whose `AbilityDefinition.ActivatesCollapseRifts` is set (first Golpe Sísmico). It runs only on State Authority, reaches rifts within the radius (inclusive edge, `CollapseRiftLifecycleRules.IsWithinActivationRadius`), starts the full telegraph, never raises a global wave, and the eruption keeps the same environmental attribution.
* **Causal Exposure & Single-Shot Impact**: Every tick on State Authority, active rifts run non-allocating `Physics2D.OverlapCircle` queries and report players via `PlayerHazardExposureCausalityNetworkController.ReportHazardPresence(CollapseHazardIdUtility.ForFloorRift(Object.Id.Raw, index))`. Eruption damage (`AttackerId = EntityId(0)`, `EnvironmentalHazardId = hazardId`) and radial knockback apply once per cycle to players and PvE enemies, with a configurable per-target `EnvironmentalKnockbackProtectionTracker` window that suppresses chained environmental knockbacks while allowing damage to accumulate (Doc 20 §5).
* **Global Rupture Waves & Absolute Closure**: `CollapseWaveScheduler` emits global warnings before activating eligible dormant rifts in `CriticalPressure` and `Collapse` (never damaging directly). On absolute closure (`HandleAbsoluteClosure`), pending waves and `Telegraph` rifts are cancelled immediately, while already-`Erupting` rifts finish their functional impact once and transition directly to `Disabled` without affecting extracted participants (Doc 20 §11).

### 5. Collapse Rockfalls (`CollapseHazardDirector` — US-91 / TASK-338)
* **Agreed rule (Game Design decision, 2026-11-28; pending transcription into Doc 20)**: harmful rockfalls are spawned only by global rupture waves while the phase is `Collapse` (E3), at points next to wall rifts or near Raiding players, and deal environmental damage only (no knockback). They are distinct from the decorative debris of `DungeonPressureAmbientPresenter`, which is unchanged.
* **Authoritative Replication**: `[Networked, Capacity(CollapseRockfallRules.MaxRockfalls)] NetworkArray<CollapseRockfallNetState> Rockfalls` plus `RockfallSequence` on the same director; read through `TryGetRockfallState(slot, out state)`. Fresh spawn clears the slots; Host Migration restore keeps them. No `Collider2D`, geometry or navigation change (Doc 20 §4).
* **Selection**: `CollapseRockfallRules.SelectRockfallPositions` is deterministic from (`PlacementSeed`, `WaveSequence`). Each rockfall picks its source by `RockfallWallSourceWeight` (wall landing = the walkable floor row directly in front of the wall rift; player = walkable floor cell within `RockfallPlayerScatterRadius` of a Raiding avatar, avatars ordered by `EntityId`) and falls back to the other source when the preferred one has no eligible candidate. `MinRockfallSpacing` is kept from rockfalls selected in the same wave, rockfalls in `Warning` and rifts in `Telegraph`/`Erupting`, so hazards do not stack into unavoidable overlaps (Doc 20 section 4). Players come from `ICollapseRockfallPlayerPositionSource` (production: `RaidAvatarCollapseRockfallPlayerSource`, queried only at wave time, skipping extracted or dead avatars).
* **Wall landing geometry**: the wall rift anchor sits half a sprite above the floor/wall seam (`CollapseRiftPlacementService`), so no fixed offset from it is trusted. At build time `CollapseRockfallRules.TryResolveWallLanding` takes the anchor's cell and the same `ICollapseSurfaceGrid` the rifts were generated from: landing x = anchor x, landing y = centre of the floor row just south of the seam (`AnchorCell.y - 1`), and every front cell under that x (two when an even wall width puts the anchor on a cell boundary) must be walkable floor (`HasFloorTile` and no blocking overlay). A wall rift that fails the check is not a rockfall source (a warning is logged) and the other source is used. `RockfallWallLandingOffset` no longer exists.
* **Sanctuary exclusion (owner decision 2026-11-29, "Excluir Santuarios")**: neither wall nor player-sourced rockfalls land within the Sanctuary exclusion radius. The director reuses the floor rifts' source: Extraction Sanctuary centers (`CollectSanctuaryCenters`, the same list `CollectSortedFloorExclusions` uses) and `CollapseRiftConfig` `SanctuaryExclusionRadius` (`BuildPlacementSettings`), computed once with the placements. A zero radius excludes nothing, as for the rifts. The exclusion tests the landing centre only: a target standing between the exclusion edge and the rockfall radius can still be hit.
* **Lifecycle**: `Inactive` → `Warning` (`RockfallWarningSeconds`) → `Impact` (single damage resolution, then `RockfallImpactLingerSeconds` of presentation only) → `Inactive`.
* **Causal Exposure & Single-Shot Impact**: while in `Warning`, State Authority reports presence of players inside `RockfallRadius` with `CollapseHazardIdUtility.ForRockfall(Object.Id.Raw, slot)` (domain distinct from `ForFloorRift`). The impact shares the eruption area-damage helper: once per target, `AttackerId = EntityId(0)`, `EnvironmentalHazardId = hazardId`, `knockbackForce = 0`, skipping extracted participants. Downed and definitive defeat follow the normal damage pipeline (Doc 20 §10).
* **Absolute Closure**: `HandleAbsoluteClosure` cancels `Warning` rockfalls without damage; an `Impact` already resolved only finishes its visual linger (Doc 20 §11).
* **Closure-tick order**: a rockfall whose `ImpactTick` equals the closure tick has not started executing yet (only effects already executing complete, Doc 20 section 11), so closure wins: it is cancelled without damage. This must not depend on component order: `CollapseHazardDirector` carries `[DefaultExecutionOrder(1)]` so it always steps after `DungeonPressureController` (order 0), which calls `HandleAbsoluteClosure` from its own `FixedUpdateNetwork`. Floor rift telegraphs and waves share that guarantee as a side effect.
* **Host Migration**: ticks are absolute and the director returns early while the recovery window is open, so ticks pass without stepping. `CollapseRockfallRules.RearmOverdueWarning` restarts the full `RockfallWarningSeconds` of any `Warning` whose `ImpactTick` is already in the past on the first tick after recovery (a warning that was never overdue is untouched), then the normal `Step` runs; a rockfall therefore never impacts unannounced. Restored state is preserved: `Spawned()` still only clears slots on a fresh start. `Impact` slots past their `EndTick` simply retire.

## Data Contracts and Configuration (`TrapInfo`)

Static configuration parameters are stored in `TrapInfo` ScriptableObjects:
* `activationTime`: Duration (in seconds) of the `Telegraphing` warning phase.
* `resetTime`: Duration (in seconds) of the `Active` hazard phase.
* `cooldown`: Duration (in seconds) of the `InCooldown` recovery phase.
* `damage`: Base damage value passed to `DamageRequest` or `ProjectileSpawnRequest`.
* `DamageType`: Damage classification (Physical, Elemental, etc.).

Runtime state (`TrapState`, `PhaseTimer`) remains separate in `BaseTrap` networked properties and is never stored in ScriptableObject assets.

## Sources of Truth and Network Authority

- **State Authority**: Evaluates trigger collisions, state transitions, `TickTimer` progression, area overlap queries, damage requests, and projectile spawning.
- **Proxy Clients**: Replicate `State` and `PhaseTimer` for rendering and local audio/visual presentation in `Render()`. Proxies do not execute physics queries or trigger damage logic.
- **Environment Origin**: Traps specify `EntityId(0)` as the damage origin to signify environmental hazard damage. Area hazards also tag `EnvironmentalHazardId` and report presence so an indirect knockback responsible can be resolved; the direct source remains the environment.

## Presentation Boundary

Visual feedback (sprite color modulation or animation state) is handled in `Render()` by observing the networked `State` property. Presentation does not drive state machine transitions or apply gameplay damage.
