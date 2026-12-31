# Elevation, Verticality & Traversal Architecture (Doc 24 / US-94)

This document defines the authoritative technical architecture and cross-system contracts for
**24 - Sistema de Elevación, Verticalidad y Desplazamiento** (`US-94`, `TASK-351` through `TASK-360`).

All runtime parameters come from `ElevationConfig` (`ScriptableObject`, immutable during gameplay)
seeded with the initial reference values of Doc 24 §13.

---

## 1. Spatial Identity (`Floor`, `XY`, `ElevationBand`, `LogicalHeight`)

Every world surface, connection, entity, projectile, pickup, container and interactable has a canonical
spatial identity (`SpatialIdentity`):

| Field | Type | Semantics |
| --- | --- | --- |
| `FloorIndex` | `byte` | Dungeon floor (`0 = PB`, `1 = P1`, distinct from local elevation). |
| `Position` | `Vector2` | World XY coordinates. |
| `Band` | `ElevationBand` (`sbyte`) | Discrete local cota: `Lower = -1` (`Z-1` Fosa/Osario), `Base = 0` (`Z0` Base), `Upper = +1` (`Z+1` Terraza/Galería). Maximum delta = `2`. |
| `LogicalHeight` | `float` | Continuous logical vertical position in cota units `[-1f, +1f]` during transitions (`StructuralStair`, `Climbing`, `Falling`). During `Grounded` on a flat surface, `LogicalHeight == (float)Band`. |
| `EffectiveBand` | `ElevationBand` | Derived (`ElevationMath.ToEffectiveBand(LogicalHeight)`): nearest discrete cota used for melee, interaction and same-cota rules. |

---

## 2. Collision Separation Between Cotas — Decision Record

### Alternatives Evaluated

1. **Dedicated Physics2D Layer per Cota (Layers 12/13/14) only:**
   - *Pros:* Hardware broad-phase filtering via `LayerMask`.
   - *Cons:* Breaks existing `WorldCollision` (layer 6) assumptions in `CatacombsMap`, `Gameplay`,
     `CatacombsStairCollisionTests`, `VisibilitySettings`, `PathfindingGridConfig` and serialized prefabs;
     requires mutating `TagManager.asset` and re-layering all existing scenes before any elevation can run.
2. **Physics2D Z-depth (`minDepth`/`maxDepth`):**
   - *Pros:* Native to `ContactFilter2D`.
   - *Cons:* Couples gameplay elevation to `Transform.position.z`, breaking URP 2D rendering, Y-sort,
     `NetworkTransform`, `PlanarAudioListener` (`z = 0`) and camera clipping planes.
3. **Selected — Hybrid Elevation-Tagged Collider Filtering (`ElevationSurfaceCollider` + `ElevationColliderRegistry` + Optional Band Layer Masks):**
   - **Rule:** Existing `WorldCollision` (layer 6) colliders without an `ElevationSurfaceCollider` tag
     default to `ElevationBand.Base` (`Z0`), guaranteeing **100% backward compatibility** with all current
     scenes, prefabs and regression tests (`CatacombsStairCollisionTests`, `VisionOcclusionPlayModeTests`, etc.).
   - Authored elevated/lower surfaces carry `ElevationSurfaceCollider` (declaring `ElevationBand`, optional
     `SpansAllBands` for full-height structural walls/pillars, and `FloorIndex`).
   - `ElevationColliderRegistry` caches `Collider2D -> ElevationSurfaceInfo` in O(1) dictionary lookups (no
     `GetComponent` in tick/frame hot paths).
   - `ElevationCollisionRules.ShouldCollide(entityBand, colliderInfo, isFalling)` decides whether a collider
     blocks a cast/overlap:
     - Same floor AND (`colliderInfo.SpansAllBands` OR `colliderInfo.Band == entityBand`).
     - Entities in `VerticalMovementState.Falling` do NOT physically block other entities until landing
       (Doc 24 §11).
     - Two entities sharing XY on different cotas NEVER collide (`CA-01`).
   - `ElevationConfig` also supports optional per-band `LayerMask` overrides so Level Design may optionally
     split high-density geometry across dedicated layers in the future without changing code.
   - **Performance & Prediction:** `Kinematic2DMovementMotor` filters cast/overlap hits using a pre-allocated
     non-alloc buffer (`CastHitCapacity = 16`). Because both State Authority and Input Authority share the
     same deterministic surface metadata and `[Networked]` `ElevationBand`, Fusion prediction and
     resimulation remain identical and deterministic.

---

## 3. Replicated Simulation State & Host Migration

### Per-Entity State (`EntityElevationNetworkController`, `DefaultExecutionOrder(-11)`)

Runs immediately before `PlayerMovementNetworkController` (`-10`) and `PlayerCombatNetworkController` (`-7`).

`[Networked]` fields (restored automatically by `NetworkObject.CopyStateFrom`):
- `FloorIndex` (`byte`), `CurrentBand` (`sbyte`), `LogicalHeight` (`float`)
- `VerticalState` (`VerticalMovementState`: `Grounded`, `Climbing`, `Falling`, `Landing`)
- `ActiveConnectionType` (`ElevationConnectionType`), `ActiveConnectionNetworkId` (`int`)
- `ClimbDirection` (`sbyte`), `ClimbProgress` (`float`)
- `FallStartHeight` (`float`), `FallTargetBand` (`sbyte`), `FallStartTick` (`int`), `FallDurationTicks` (`int`)
- `FallOriginPosition` (`Vector2`), `FallTargetPosition` (`Vector2`), `FallCauseAttackerIdValue` (`int`)
- `LandingEndTick` (`int`), `LandingSlowEndTick` (`int`), `LandingFallDistance` (`float`)
- `SavedStepDistance` (`float`) — walked distance for breakable floor wear (not animation frames). The Host accumulates it in a local field and saves it at most every 16 ticks, for Host Migration only.

### World Elevation State
- `WorldObjectElevation` (`NetworkBehaviour` or static component): replicates `FloorIndex` and `CurrentBand`
  for pickups (`NetworkLootPickup`), containers (`NetworkLootContainer`), corpses, traps and interactables.
- `NetworkBreakableFloor`: replicates `FloorState` (`Inactive`, `Intact`, `Warning`, `Broken`),
  `CurrentIntegrity`, `WarningEndTick`, `UpperBand`, `LowerBand`, `ReceptorWorldPosition`, plus deployed
  connection state (`InstalledConnectionType`, `CurrentOccupantEntityIdValue`, `InstallingEntityIdValue`,
  `InstallEndTick`, `PendingInstallType`).

### Host Migration Contract
- Every `Spawned()` initialization is guarded with `if (HasStateAuthority && !HostMigrationRestoreUtility.IsRestoreSpawn(this))`.
- `HostMigrationSnapshotRestorer.ApplyEntityIdFixups()` remaps:
  - `EntityElevationNetworkController.FallCauseAttackerIdValue` (clears to `0` if attacker is not in snapshot).
  - `NetworkBreakableFloor` / `NetworkDeployableConnection` occupant and installer `EntityId`s (clears safely
    if absent from snapshot so a connection is never permanently deadlocked).
- `PathfindingGrid` and `LayeredNavigationGraph` rebuild locally on the replacement Host after snapshot
  restore, immediately re-ingesting all restored `Broken` floors and installed connections.

---

## 4. Cross-System Contracts

### 4.1 Movement & Prediction (`PlayerMovementArchitecture.md`)
- `PlayerMovementNetworkController` queries `EntityElevationNetworkController` each tick:
  - `Grounded` (flat or `StructuralStair`): normal movement at `100%` speed (`StructuralStairZone` interpolates
    `LogicalHeight` continuously and updates `CurrentBand` at thresholds).
  - `Climbing` (portable ladder / rope): vertical progression along connection (`65%/80%` ladder, `40%/60%` rope),
    pausable and reversible at **0 Stamina cost** (`CA-08`); releases occupancy on exit or fall.
  - `Falling`: deterministic fixed trajectory from `FallOriginPosition` to `FallTargetPosition` over
    `FallDurationTicks`; zero air control; no physical entity blocking; transitions to `Landing` on arrival.
  - `Landing`: blocks sprint, attacks and abilities (`60%` speed for `0.25s` after 1 cota; `30%` for `0.70s`
    after 2 cotas), followed by post-landing slow (`70%` for `0.75s` / `50%` for `1.50s`) where actions resume.
- Knockback during `Climbing` scales effective power by `50%` (portable ladder) or `100%` (rope) and detaches
  the climber into `Falling` when exceeding `ElevationConfig.ClimbDetachKnockbackThreshold`.
- Knockback across an open edge with a valid receptor initiates `Falling` and stores `FallCauseAttackerId`
  from the causal pusher (`DamageResolver` / `PlayerHazardExposureCausalityNetworkController`).

### 4.2 Fall Damage & Attribution (Doc 24 §8, Doc 19)
- Piecewise linear formula: `p(d) = 0.08 * d` for `0 <= d <= 1`, `p(d) = 0.08 + 0.22 * (d - 1)` for
  `1 < d <= 2` (`p(0.5)=4%`, `p(1)=8%`, `p(1.5)=19%`, `p(2)=30%`).
- Rounding: `FallDamageRoundingMode.Ceiling` (`Mathf.Ceil` on non-integer results, matching Doc 24 §8 v0.1
  and yielding exact `8/12/20` and `30/45/75` for `100/150/250` Max HP). Configurable in `ElevationConfig`
  for future balance validation.
- Applied via `DamageResolver.Resolve` with `DamageType.TrueDamage` so armor, shields and attributes never
  mitigate it; lethal falls feed directly into existing Downed / Definitive Defeat and PvP kill attribution
  when `FallCauseAttackerId != default`.

### 4.3 Combat & Projectiles (`PlayerCombatArchitecture.md`)
- **Action blocking:** Attacks and abilities are rejected during `Climbing`, `Falling` and `Landing`
  (allowed on `StructuralStair`). Damage is ALWAYS received in all states. Floor rupture triggers forced
  interruption of active attacks, abilities and channels.
- **Melee (`Physics2DAttackTargetQuery`):** Requires same `EffectiveBand` and `|ΔHeight| <= MaxMeleeVerticalReach`.
- **Projectiles (`NetworkProjectile`):** Replicates `OriginHeight` and `VerticalSlopePerUnit` fixed at spawn via
  `ContextualHeightAimRules` (prioritizes visible same-cota targets under cursor; if aiming at a visible
  target on another cota, aligns vertical slope only—never corrects horizontal direction, never predicts,
  never homes). Hits target only when XY AND `LogicalHeight` intersect `[targetHeight, targetHeight + bodyHeight]`.
  Solid walls/floors on the projectile's current band intercept the flight.
- **AoE & Traps (`NetworkTrap`, abilities):** Filtered to their origin cota and vertical ground volume;
  suspended `Climbing`/`Falling` entities above the volume are not hit.

### 4.4 Visibility, Dynamic Occlusion & Fog of War (`VisibilityArchitecture.md`)
- **Cross-cota LOS:** Same vision radius on all cotas; bidirectional LOS when unobstructed; walls and solid
  floors block; open floor apertures (`FloorOpening` / broken `NetworkBreakableFloor`) permit partial vision
  between cotas when the sight ray passes through the aperture.
- **Dynamic Local Occlusion (`DynamicOcclusionController`, `DynamicOcclusionSector`):** Presentation-only,
  per local player (independent in Duo, `CA-02`), zero effect on physics/nav/network. Entering under an upper
  sector hides it to `0%` in `0.15s`; leaving restores it to `100%` in `0.25s`. No manual cota toggle.
- **Fog of War Memory (`ElevationFogOfWarMemory`):** Individual per `(player, floor, cota)` exploration
  states (`Unknown`, `Explored`, `Visible`), reset on every new expedition (`CA-03`). Preserves last-observed
  snapshots of stateful static objects (containers, ruptures, installed connections); never updates from
  unobserved changes; never exposes dynamic entities in `Explored` state. Single-cota scenes with no active
  consumer incur zero per-frame sampling cost (flushed lazily on read or explicit
  `SetFogOfWarTrackingEnabled(true)`), while active tracking uses dirty-gated, throttled radial ray-marching
  (`12–32` `VisionQuery.CastOcclusion` rays) and distance-culled static object observation.

### 4.5 Multi-Layer PvE Navigation & Sound Perception (`PathfindingArchitecture.md`)
- **Multi-cota Graph (`LayeredNavigationGraph` + `LayeredAStarSolver`):** Host-only, identifies nodes by
  `(FloorIndex, X, Y, ElevationBand)`. Single-cota maps remain 100% compatible with existing `PathfindingGrid`.
- **Dynamic Links:** Structural stairs = static bidirectional links; floor rupture = marks upper cells
  unwalkable; deployed ladder/rope = adds dynamic bidirectional link; active occupancy = temporarily blocks link.
- **Archetype Capabilities (`EnemyVerticalCapabilities`):** Configurable per enemy archetype; standard
  terrestrial preset (and Specter): structural stairs Yes, portable ladder/rope No, wear/break floor Yes,
  voluntary opening descent No, involuntary fall/damage Yes, free cota change No.
- **Fallback Patrol:** If an involuntary fall strands an enemy without a valid path back to `HomeAreaPosition`,
  it establishes an alternative patrol area on its current cota (`CA-09`).
- **Sound Perception (`NoisePerceptionRegistry`):** Authoritative gameplay noise events
  (`Walk=20`, `Sprint=40`, `Combat=60`, `HeavyImpact=80`, `FloorRupture=100`) propagate across cotas
  independently of client audio volume (`CA-11`), communicating event position/cota without auto-revealing
  emitter identity.

### 4.6 Interaction, Loot & Extraction
- Loot pickup, container opening, revive (`PlayerDownedRecoveryNetworkController`), trap triggers and
  extraction sanctuaries require matching `EffectiveBand` on the same `FloorIndex` (Doc 24 §11).
- Pickups and corpses on a breaking floor fall to the lower cota's validated receptor preserving full content.

### 4.7 Audio Attenuation (`AudioArchitecture.md`, `TASK-360`)
- `ElevationAudioAttenuationRules` scales world SFX volume by acoustic path multipliers configured in
  `ElevationConfig`: same cota unobstructed `1.00`, different cota via open connection `0.80`, `1` solid
  barrier `0.50`, `2` solid barriers `0.25`. Same-cota sounds play identically to existing behavior.

---

## 5. Level Design Authoring Convention (for GD-27)

1. Tag elevated (`Z+1`) and lower (`Z-1`) walkable/blocking Tilemaps or collider roots with
   `ElevationSurfaceCollider` (setting `Band` and `FloorIndex`; `Z0` colliders on `WorldCollision` work
   automatically without tagging).
2. Place `StructuralStairZone` triggers on structural staircases linking two adjacent cotas (`|ΔZ| == 1`).
3. Place `NetworkBreakableFloor` prefabs on potential rupture sites (recommended 12 potential -> 6 active)
   and link each to an `ElevationReceptorMarker` on the lower cota (verified walkable, non-extraction,
   `ΔZ ∈ [1, 2]`, with safe structural exit).
4. Place `ElevationDropEdgeZone` volumes on non-breakable open elevated ledges (balconies, broken railings)
   and link each to an `ElevationReceptorMarker` on the lower cota (`ΔZ ∈ [1, 2]`, never inside an
   `ExtractionSanctuary`).
5. Tag `EnemyPatrolRoute` objects with their `FloorIndex` and `Band` (defaults to `0 / Base`) so fallen
   enemies select fallback routes only on their current cota.
6. Group upper-level roof/gallery renderers under `DynamicOcclusionSector` bounds for local player fade.
7. Add a `WalkableFloorSurface` to every Tilemap the player can stand on, stairs and other accesses included, with
   its `FloorIndex` and the lowest and highest cota it belongs to (stairs span the two they join). A scene without
   Tilemaps declares a rectangle instead, and so does `CatacombsDoor.prefab`, because doorway cells may have no tile. Floors have no collider, so this is the only way gameplay can tell ground
   from void: Trap placement rejects any position that is not declared (TASK-400). `NetworkBreakableFloor` openings and
   `ElevationDropEdgeZone` volumes are subtracted at runtime and need no extra tag.
8. Run `Grimhold/Elevation/Validate Scene Elevation Setup` (Editor validator) to verify `CA-10` invariants.

---

## 6. Temporary QA Sandbox Access (US-94)

- The standalone sandbox scene `Assets/Scenes/CatacombsElevationTest.unity` is decoupled from the main Raid
  flow (`Systems.prefab` remains configured to `CatacombsMap`, and `TownRaidNpc` / Raid queue are untouched).
- Access via `TempElevationSandboxNpc` in `Assets/Scenes/Lobby-Town.unity`
  (`TownElevationSandboxNpcInteractable` ->
  `SessionConnectionCoordinator.TryEnterTemporarySandboxSceneAsync("CatacombsElevationTest")`) is strictly
  gated to the **Unity Editor and Development builds** via `DevelopmentRaidRouteAvailability.IsAvailable`:
  - In Release builds (`!DevelopmentRaidRouteAvailability.IsAvailable`), `TownElevationSandboxNpcInteractable`
    disables itself on `Awake`/`Spawned` (never registering with `EntityRegistry`) and rejects all
    interaction, while `SessionConnectionCoordinator.TryEnterTemporarySandboxSceneAsync` refuses immediately
    with `SessionTransitionResult.ServiceUnavailable` before any validation or loadout reservation.
  - `ElevationSandboxBuildGuard` (`IPreprocessBuildWithReport`) blocks non-Development (Release) player
    builds if `CatacombsElevationTest.unity` is still enabled in `EditorBuildSettings`.
- In Editor / Development builds, entering through the NPC launches a solo `GameMode.Host` session
  (`RaidCode 900094`) using the active dev profile's loadout reservation and confirmation flow (same
  reservation pattern as `StartDirectRaidForDevelopmentAsync`); testers should therefore use a development
  profile rather than expecting Stash reservations to be bypassed.
- To remove after QA sign-off: delete `TempElevationSandboxNpc` from `Lobby-Town.unity`, delete
  `TempElevationSandboxNpc.prefab`, `TownElevationSandboxNpcInteractable.cs`, and
  `ElevationSandboxBuildGuard.cs`, remove `TryEnterTemporarySandboxSceneAsync` from
  `SessionConnectionCoordinator.cs`, and remove `CatacombsElevationTest.unity` from
  `ProjectSettings/EditorBuildSettings.asset`.
