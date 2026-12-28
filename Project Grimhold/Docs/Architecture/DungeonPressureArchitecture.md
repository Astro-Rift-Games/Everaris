# Dungeon Pressure System Architecture

## 1. Context and Objective

The Dungeon Pressure system acts as the instance timeline and escalating tension director within Raid matches. Its purpose is to guide players naturally toward extraction by escalating environment danger, dynamic monster reinforcements, visual communication, and final collapse closure. It orchestrates dynamic PvE escalation during a Raid through a phased expedition timer (Normal, Reinforcements, CriticalPressure, Collapse) and dynamically spawns reinforcement enemies based on configured budgets and live population tracking.

**Collapse Goal and Absolute Closure (TASK-192):**
- **Goal (Game Design):** An absolute closure of the dungeon after the Collapse phase, resulting in the definitive Defeat of any players remaining inside.
- **Implemented Contract (TASK-192):** When the normal/critical timer reaches 0, the dungeon enters the `Collapse` phase. During Collapse, the controller counts down `CollapseRemainingTicks` configured by `DungeonPressureConfig.CollapseDurationSeconds` (default: 120s, for a total of 17:00). When the collapse duration expires, `DungeonPressureController` transitions to `Stopped` and triggers `NetworkSpawnManager.DefeatRemainingRaidingParticipantsForAbsoluteClosure()`. This authoritatively forces canonical Definitive Defeat on all remaining raiding participants (clearing Downed state, zeroing health, and generating corpse loot) and marks disconnected participants terminal. With all participants resolved, `NetworkMatchController` naturally closes the raid (`RaidClosureReason.NaturalCompletion`).

The shipped `DefaultDungeonPressureConfig.asset` uses 900 seconds before Collapse,
120 seconds of Collapse (17:00 total), and remaining-time phase thresholds of 240/60
seconds. If canonical defeat cannot complete (including a missing avatar), the
participant remains tracked and an error is logged; disconnected participants are
not marked terminal or removed from retention while still `Raiding`. There is no
avatar-less defeat route that bypasses canonical corpse/material resolution.

This document defines the technical contracts and ownership boundaries for the system, ensuring it integrates securely with the existing Raid generation lifecycle, Host Migration, and authoritative gameplay simulation.

## 2. Ownership and Boundaries

- **State Authority:** Server/Host is the sole authority writing to `DungeonPressureController`, `EnemyReinforcementDirector`, and `CollapseHazardDirector`.
- **DungeonPressureController:** Sole source of truth for the active pressure phase, remaining instance time, and state transitions. Replicated across all clients.
- **EnemyReinforcementDirector:** Governs spawn evaluation intervals, budget calculations, and reinforcement requests to `NetworkSpawnManager`.
- **CollapseHazardDirector (US-91 / TASK-335, TASK-336, TASK-339):** Authoritative `NetworkBehaviour` co-located on `NetworkMatchController.prefab`. Replicates up to 256 floor collapse rifts via a single delta-compressed `NetworkArray<CollapseRiftNetState>`, schedules phase-escalating global rupture waves (`CollapseWaveScheduler`), reports Doc 19 causal presence prior to single-shot eruption damage & radial knockback (with configurable consecutive environmental knockback protection), exposes `ICollapseRiftActivationSink` on `EntityRegistry` for compatible abilities (TASK-337: consumed by abilities whose `AbilityDefinition.ActivatesCollapseRifts` is set, first Golpe Sísmico, for a local activation within the ability's radius), and executes deterministic absolute-closure cutoffs (cancelling telegraphs/waves while allowing in-flight eruptions to complete once before transitioning directly to `Disabled`). Uses query-only `Physics2D.OverlapCircle` with zero colliders or navigation mutations (Doc 20 §4).
- **Collapse rockfalls (US-91 / TASK-338):** Also owned by `CollapseHazardDirector`. Global waves in `Collapse` spawn up to `RockfallsPerWave` harmful rockfalls into a replicated `NetworkArray<CollapseRockfallNetState>`; each warns, resolves damage-only environmental impact once per target, and disappears without colliders. The director steps after `DungeonPressureController` (`[DefaultExecutionOrder(1)]`) so absolute closure is deterministic within a tick. Contract details: `EnvironmentalHazardsArchitecture.md` section 5.
- **CollapseHazardConfig:** Inspector-configurable `ScriptableObject` (`DefaultCollapseHazardConfig.asset`) storing rift damage, knockback, radius, cycle durations, environmental knockback protection window, wave cadence ranges, overlap limits, global wave cue intensity, and rockfall count per wave, warning, radius, damage, damage type, impact linger, source weight, player scatter radius and spacing (TASK-338; wall rockfalls land on the floor row in front of the wall, derived from the placement geometry).
- **CollapseRiftPresenter:** Local presentation mirror of `CollapseHazardDirector` (retaining offline EditMode preview when no director is present). Mirrors replicated floor rift stages without running local activation timers and suppresses historical eruption particle bursts on late-join, reconnect, and Host Migration.
- **PvePopulationTracker:** Owns active PvE population tracking and informs the director of current headroom.
- **EncounterRegistry (TASK-330):** Room Encounter reactivation reads the current `DungeonPressurePhase` (configurable allowed phases; gate closed when the controller is not running) and the global capacity from `PvePopulationTracker`/`DungeonPressureConfig.MaxGlobalEnemies`. It does not use the Reinforcement budget. See `EncounterLifecycleArchitecture.md#34-reactivation`.
- **DungeonPressureAmbientPresenter:** Local client presentation component. Modulates global ambient lighting, camera trauma shake, post-process vignette, and falling ceiling debris particles without mutating simulation or networked state.
- **DungeonLightProp:** Local client presentation component. Modulates local point lights (torches, braziers, candles) with organic flickering, unstable drafts, and extinction support.
- **DungeonPressureAudioPresenter:** Local client audio presenter. Plays phase entry SFX, periodic tremor sounds, and executes crossfades to Collapse background music.

## 3. Session Lifecycle and Boundaries

### 3.1. Initialization and Raid Start
- Bootstrap spawns monsters according to initial room policies.
- Once players spawn and match begins, `DungeonPressureController` starts ticking down instance time.
- Successive thresholds trigger phase changes: `Normal` -> `Reinforcements` -> `CriticalPressure` -> `Collapse`.

### 3.2. Raid Closure and Absolute Collapse
- When Collapse duration expires, `DungeonPressureController` halts time, changes state to `Stopped`, and requests `NetworkSpawnManager` to defeat any remaining raiders who failed to extract.

## 4. Host Migration Recovery

- When a new host is elected, the runner snapshot reconstructs `DungeonPressureController` state, remaining ticks, and active phase.
- `PvePopulationTracker` repopulates its tracking set from active living enemy entities in the scene.
- Presenters resolve the current state idempotently without replaying obsolete transitions or historical shake bursts.

## 5. Technical Contracts by Stage

- **Stage 1 (Phases & Timers):** Networked state holds remaining ticks and current `DungeonPressurePhase`.
- **Stage 2 (Spawning Flow):** Requests flow through `NetworkSpawnManager.SpawnEnemyFromPressure(...)`.
- **Stage 3 (Reinforcement Points):** `SpawnGroupType.Reinforcements` is added. The bootstrap flow explicitly ignores this group (`SpawnKind.ReinforcementPoints`).
- **Stage 4 (Population Tracker):** Enemies inform the tracker upon `Spawned()` and `HandleDeath()`. Defeated enemies stop consuming population, even if their network object remains alive as a loot container.
- **Stage 5 & 6 (Director & Config):** The Director retrieves the policy from `DungeonPressureConfig.GetPolicy(Phase)`. `Validate` enforces strict rules: `Normal` must have 0 budget, `Collapse` must have >0 budget, `MaxSpawnsPerAttempt` cannot exceed `PopulationBudget`, and successive phases (Reinforcements -> CriticalPressure -> Collapse) must have an equal or greater `PopulationBudget`, an equal or lesser `EvaluationIntervalSeconds`, and an equal or greater `MaxSpawnsPerAttempt` compared to the previous phase. On every phase change the evaluation timer is restarted with the new policy's interval, so a transition never triggers an instant wave. It surfaces rejections through the `ReinforcementRejection` enum.
- **Real threat cost in the wave plan (TASK-375):** `ReinforcementSpawnPlanner.Plan` chooses the wave composition up front from the enemy candidates (`WeightedEnemySelector.TrySelect` against the remaining budget), capped at `min(MaxSpawnsPerAttempt, global headcount capacity)`, and returns the chosen candidates and their summed `PlannedThreatCost`. The director spawns exactly those candidates (`NetworkSpawnManager.TrySpawnReinforcement` with a pre-selected candidate), so the plan and the discount agree. The discounted pool is the phase policy's `PopulationBudget` minus the summed threat cost of living `Reinforcement`-origin enemies (a threat pool, not a headcount); `MaxGlobalEnemies` stays a separate headcount cap across origins. Each spawned enemy carries the threat cost it was spawned with (`EnemyCharacter.ThreatCost`, networked, restored by the state copy) and the population tracker registers that value, never a hardcoded per-type cost. A candidate whose cost could not be read from configuration (`HasDefinedThreatCost == false`: invalid or unloadable prefab) is logged once when candidates are resolved and is never planned as a reinforcement; when no candidate fits the remaining budget the director reports `NoAffordableCandidate`. Enemy candidates are resolved on first use after `StartGame` (`NetworkSpawnManager.TryEnsureEnemyCandidates`), never in `InitializeForRunner`: before `StartGame` the runner has no prefab table, and resolving there turned every enemy into the generic fallback (cost 1, weight 45, any environment), which also hid the Specter's configured cost 2, weight 10 and Catacombs restriction from room Encounters. Pacing (intervals, minimum time between spawns, per-attempt cap) is unchanged. Whether this per-phase reinforcement pool is the budget Game Design intends (Doc 10 §10.3 names a local Threat Budget and global population budgets) is pending confirmation.
- **Stage 7 (Host Migration):** Validates the snapshot integration, tracker reconstruction, and recovery pause logic.
- **Stage 8 (Debug):** Provides a strict `#if UNITY_EDITOR` overlay for timeline manipulation and spawn verification.
- **Stage 9 (Ambient Communication & Collapse Presentation - #479, #520):** `DungeonPressureAmbientPresenter` translates the replicated `DungeonPressurePhase` into global environmental presentation without modifying gameplay or adding networked state. Uses `DungeonAmbientConfig` for global light modulation, screen shake (entry shake, sustained continuous tremor, and periodic interval tremors) via `CameraShakeController`, native URP post-process vignette modulation via `Volume` and `Vignette`, and falling ceiling debris & dust particles via `ParticleSystem` following active camera viewport. Modulates local props (torches, braziers) via `DungeonLightProp` and `DungeonLightPropConfig` with customizable effect patterns (`Steady`, `TorchFlicker`, `UnstableFlicker`, `Pulse`) and unlit sprite/flame extinction. `DungeonPressureAudioPresenter` transitions background music to Collapse track with crossfade and triggers synchronized tremor SFX. Supports late join, host migration, and offline editor preview idempotently without replaying past transition shakes.
- **Ambient post-process profile:** besides the pressure-driven `Vignette`, `DungeonAmbientVolumeProfile` carries static `Bloom` (high threshold, so only HDR flame and magic glow blooms), `SplitToning` (cool shadows, warm highlights) and a minimal `FilmGrain`. `DungeonPressureAmbientPresenter` only resolves and writes the `Vignette` override through `VolumeProfile.TryGet` (adding it with `Add<Vignette>` when the profile lacks one), so the other overrides are presentation-only and independent of pressure phases.

### 5.1 Hybrid Instability Progression (Doc 20 §7-§8, TASK-238, FIX-83, FIX-84)

The Dungeon Pressure timeline progresses through two concurrent drivers: elapsed expedition time and player-generated instability events.

* **Instability Events & Point Values:**
  - **PvE Monster Defeats (`TryRecordEnemyDefeat`):** Ordinary enemies (+5), Elite enemies (+15), Bosses (+50), Reinforcement enemies (+2 regardless of tier).
  - **PvP Combat Exclusion:** Defeating other players does not generate instability (`DamageResolver.TryRecordFatalInstability` checks `!_registry.IsPlayerEntity(targetId)`).
  - **Treasure First Acquisitions (`TryRecordTreasureFirstAcquisition`):** ConventionalTreasure (+10), DivineTreasure (+20), CursedTreasure (+25), ChaosTreasure (+30). Unknown families warn and fall back to conventional points.
* **Saturation & Phase Advances:**
  - Instability points accumulate up to the active phase's threshold (`_e0InstabilityThreshold`, `_e1InstabilityThreshold`, `_e2InstabilityThreshold`, default: 100/100/100) and saturate at the cap while awaiting minimum phase intervals (`_e0MinIntervalSeconds`: 180s, `_e1MinIntervalSeconds`: 120s, `_e2MinIntervalSeconds`: 60s).
  - When the threshold is satisfied and the minimum phase interval has elapsed, the phase advances immediately and accumulated instability points/overflow reset to 0. The minimum interval is measured from the start of the current phase (`phaseElapsedTicks`, which resets on every phase change).
* **Time Milestones Anchored to Expedition Start (TASK-328):**
  - `RemainingTicks` is the countdown to the natural Collapse, anchored to expedition start: it loses exactly one tick per step while the clock is `Running` and the phase is not `Collapse`, and an instability advance from `Normal` to `Reinforcements` or from `Reinforcements` to `CriticalPressure` never rewrites it (entering `Collapse`, by either route, sets it to 0). Without instability, `Reinforcements`, `CriticalPressure` and `Collapse` start at `TotalDurationSeconds - ReinforcementsThresholdSeconds`, `TotalDurationSeconds - CriticalPressureThresholdSeconds` and `TotalDurationSeconds` elapsed.
  - An instability advance only brings forward the current transition. The time-driven phase is still resolved from `RemainingTicks` (`DungeonPhaseResolver.Resolve`) and never reverts an advanced phase, so the later milestones keep the anchor above.
  - No new replicated field is involved: the clock remains a pure function of the replicated state (`RemainingTicks`, `CollapseRemainingTicks`, state, phase, instability, `phaseElapsedTicks`, `totalElapsedTicks`), so peers and Host Migration restore see the same values.
* **Minimum Collapse Start (E3) & Absolute Closure:**
  - Collapse (E3) cannot start before `_minCollapseStartElapsedSeconds` (default: 480s / 08:00) by any route (instability or time expiration). If the countdown reaches 0 before 08:00 (a configuration whose natural Collapse is earlier than that) or instability is saturated in `CriticalPressure`, the controller remains in `CriticalPressure` until `totalElapsedSecs >= 480s`.
  - Absolute closure remains strictly anchored at `TotalDurationSeconds + CollapseDurationSeconds` (default: 900s + 120s = 1020s / 17:00). When early Collapse triggers at or after 08:00, `CollapseRemainingTicks` extends to `(TotalDurationSeconds + CollapseDurationSeconds) - totalElapsedSeconds`, ensuring the 17:00 hard closure deadline is never compromised.
  - Instability thresholds must be strictly positive (`> 0`); values `<= 0` are rejected by `DungeonPressureConfig.Validate()`.

### 5.2 Reinforcement Rewards (Doc 10 §9.2, Doc 20 §9, US-105)

Every enemy spawned by `EnemyReinforcementDirector` carries `[Networked] EnemyCharacter.PopulationOrigin = Reinforcement`, set before `Spawned()`; room encounter enemies, including reactivations, carry `Bootstrap`. The origin survives Host Migration restore as networked state.

Authoritative design parity (Doc 10 §9.2, Doc 20 §9, US-105, superseding Sprint 21 TASK-376): reinforcements across phases E1-E3 (`Reinforcements`, `CriticalPressure`, `Collapse`) grant reduced defeat rewards, while pre-existing `Bootstrap` encounter enemies keep 100% of their rewards.

| Reward | Reinforcement behavior (E1-E3) | Owner |
| :--- | :--- | :--- |
| Loot | Rolled at spawn using dedicated enemy loot tables with a `x0.25` probability multiplier applied independently per rolled stack (preserving stack quantities, allowing empty corpses when no stack passes). | `EnemyReinforcementDirector`, `NetworkSpawnManager`, `LootContainerContentRoller`, `EnemyReinforcementRewardRules` |
| Kill and assist XP | `25%` of base XP (`KillExperienceSource._killExperience` stored as `float`, preserving decimals during calculation and rounded `AwayFromZero` on grant); one-shot per kill/assist. | `EnemyReinforcementRewardRules`, `KillExperienceSource`, `DamageResolver` |
| Expedition Progress | Same as an encounter enemy; once per defeat through the single fatal transition. | `DamageResolver` |
| Mission progress | Same as an encounter enemy. | `EnemyMissionProgressDefeatSource` |
| Instability | `_reinforcementEnemyPoints` regardless of tier; rejected during `Collapse` like every source. | `DungeonPressureConfig`, `DungeonPressureController` |

`DefaultDungeonPressureConfig.asset` scales reinforcement `PopulationBudget` (`20` / `40` / `48` for E1 / E2 / E3) to match the MVP threat costs (`GreenSlime = 4`, `RedSlime = 5`, `SkeletonRanged = 6`, `SkeletonWarrior = 6`, `Specter = 8`, `BoneGolem = 12`). Pacing remains bounded by `MaxSpawnsPerAttempt`, `EvaluationIntervalSeconds`, and `MaxGlobalEnemies`.

## 6. Verification Criteria Mapping

| Criterio de Aceptación (#455, #478, #479, #520) | Sección / Entidad |
| :--- | :--- |
| **Única fuente de verdad para la fase temporal** | [2. Ownership and Boundaries](#2-ownership-and-boundaries) (`DungeonPressureController`) |
| **Bootstrap y refuerzos tienen responsabilidades separadas** | [3.1. Initialization and Raid Start](#31-initialization-and-raid-start) |
| **Owner de la población PvE activa** | [2. Ownership and Boundaries](#2-ownership-and-boundaries) (`PvePopulationTracker`) |
| **NetworkSpawnManager no es owner del sistema de presión PvE** | [2. Ownership and Boundaries](#2-ownership-and-boundaries) (`NetworkSpawnManager`) |
| **Qué estado se restaura tras Host Migration** | [4. Host Migration Recovery](#4-host-migration-recovery) |
| **State Authority es el único escritor** | [2. Ownership and Boundaries](#2-ownership-and-boundaries) |
| Representación de fases temporales | [5. Technical Contracts by Stage](#5-technical-contracts-by-stage) (`Normal`, `Reinforcements`, `CriticalPressure`, `Collapse`) |
| Configuración estática de tiempos, budgets y cadencias | [2. Ownership and Boundaries](#2-ownership-and-boundaries) (`DungeonPressureConfig`) |
| Owner del sistema de refuerzos | [2. Ownership and Boundaries](#2-ownership-and-boundaries) (`EnemyReinforcementDirector`) |
| Interacción con NetworkMatchController | [3.1. Initialization and Raid Start](#31-initialization-and-raid-start) |
| Limpieza del estado al finalizar Raid | [3.2. Raid Closure](#32-raid-closure) |
| Cierre absoluto de Dungeon y derrota de participantes | [1. Context and Objective](#1-context-and-objective), [5. Technical Contracts by Stage](#5-technical-contracts-by-stage) |
| Comunicación ambiental y luces de props por fase | [5. Technical Contracts by Stage](#5-technical-contracts-by-stage) (`DungeonPressureAmbientPresenter`, `DungeonLightProp`) |
| Presentación completa del Colapso (polvo/rocas, audio, música, extinción, accesibilidad) | [5. Technical Contracts by Stage](#5-technical-contracts-by-stage) (`DungeonPressureAmbientPresenter`, `DungeonPressureAudioPresenter`, `CameraShakeController`) |

## 7. Pending / Technical Debt

- **[Game Design]** The TASK-338 rockfall rule (waves in `Collapse` only, wall-rift and near-player points, damage only) was agreed on 2026-11-28 and still has to be written into live Doc 20 by its owner, together with the 2026-11-29 owner decision "Excluir Santuarios": rockfalls never land inside an Extraction Sanctuary exclusion radius (same source and radius as the floor rifts).
- **[Game Design / Balance]** Final values for time phases, Threat Costs, Spawn Weights, Population Budgets, and EvaluationIntervals are pending testing and balance adjustments.
- **[Art Assets]** The `Torch`, `Brazier`, `Candle` and `Multiple Candles` prefab variants under `Assets/Prefabs/Lighting Props/` already assign lit and extinguished sprites and a flame Animator controller (`Assets/Animations/Props/*Flame.controller`, driving the `*_Flame_Flicker.anim` clips). Final art polish of those sprites and flames remains with the Art team.
