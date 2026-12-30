# ODD Execution Tracker — TASK-409 (#1089): Harness de benchmark y presupuesto de rendimiento

- **HacknPlan:** TASK-409 (#1089), parent US-108 (#1088), Sprint 23. Moved to In progress on 2026-12-29.
- **Branch:** `New-Testing` (no branch or worktree requested).
- **Related, not duplicated:** FIX-108 (#906, Completed; its residual allocation diagnosis is absorbed here), FIX-128 (#938, Planned; owns the enemy AI per-tick cost, only measured here).
- **Architecture read:** none changed. Sources of truth for later tasks: `PathfindingArchitecture.md`, `VisibilityArchitecture.md`, `DungeonPressureArchitecture.md`.
- **Task size:** substantial.

## Acceptance criteria (quoted from HacknPlan)

- [x] El harness se ejecuta de forma determinista sin intervención manual y produce un reporte con frame time P95/P99, GC allocs/frame, draw calls y métricas de red.
- [x] Queda registrada la línea base medida antes de iniciar TASK-410 a TASK-414.

Validation required by the item: Editor/PlayMode run **and** a Host + Client session, both recorded.

## Design

- Test-only code in `Assets/Tests/PlayMode/Performance/`, `[Explicit]`, so normal suites and CI skip it. No production scene, prefab or gameplay change.
- Metrics through `Unity.Profiling.ProfilerRecorder` and Fusion's `FusionStatisticsManager`; no new package.
- The single-runner scenarios own frame time, GC, draw calls and object churn. The Host + Client scenario owns traffic only: both peers share one process and `PeerMode.Multiple` isolates their physics, so its frame time and combat are not representative.
- Budgets catch gross regressions on the machine that recorded the baseline. They are not cross-machine limits.

## Steps

- [x] S1 Pure core: percentiles, summaries, JSON report, run comparison, budget evaluation (EditMode).
- [x] S2 Dense combat scenario (`CatacombsMap`): mixed enemies, projectiles, pickups, fog, Collapse.
- [x] S3 Multilayer scenario (`CatacombsElevationTest`): cross-cota pursuit and simultaneous repath.
- [x] S4 Host + Client traffic scenario.
- [x] S5 Isolated allocation measurements for bomb detonation and Arcane Detector (FIX-108).
- [x] S6 Baseline recorded and budgets documented.

## Findings

- The item's line numbers are still current for the bomb (`NetworkExplosiveBomb.cs:205`) and the detector (`PlayerConsumableNetworkController.cs:807`).
- `CatacombsBatBiteAttack.cs:215` also calls the allocating `Physics2D.OverlapCircleAll`; not named by any of these items.

- A single-runner scenario must count ticks from the start of its load: the grid build of `CatacombsElevationTest` alone consumes more than 180 ticks.
- `EntityVisibilityPresenter.LateUpdate` searches the scene on every frame while no `EntityVisibilitySystem` exists. Both maps have one; the traffic scenario adds its own.
- Wwise logs missing events for `BoneGolem` and `SkeletonWarrior*` during the dense scenario. Not investigated here; the benchmark ignores log errors.
- Traffic scenario limits: no walls, no Collapse, and combat queries read the default physics world, so shots expire instead of hitting.

- An independent review found that the first baseline hid two costs. Scripted spawns ran outside every tick metric, and the player stood still, so moved targets were never exercised. Both are fixed: spawns have their own metrics, and the player walks and changes cota on a fixed script.
- Natural repaths are synchronized: once every path is renewed together, all enemies repath again 32 ticks later. The control window avoids that tick.

## Evidence (2026-12-29, commit d8a917a4 plus this uncommitted task)

- S1 RED: the test file alone did not compile (`PerformanceReport` missing). GREEN: `PerformanceReportTests` 12/12, including the four versioned budgets.
- S2 to S5: every benchmark passed twice in a row on Editor/PlayMode; `HostAndClient_Traffic` is a real Photon Host + Client room.
- Budget check: with an impossible limit `IsolatedAllocations_BombAndDetector` failed with the exceeded metric; with the versioned limit it passed.
- S6: `Project Grimhold/Docs/Performance/` holds the baselines, budgets, usage and measured noise.

| Baseline | Mean | P95 | P99 |
| --- | --- | --- | --- |
| Dense: 8-projectile burst ms | 18.63 | 26.10 | 45.43 |
| Dense: 8-projectile burst bytes | 140007 | 234880 | 236288 |
| Dense: tick ms | 2.06 | 3.87 | 5.07 |
| Dense: frame ms (Editor) | 33.84 | 53.14 | 65.94 |
| Dense: GC bytes per tick | 11234 | 48148 | 100823 |
| Dense: GC bytes per frame | 127135 | 430490 | 1396415 |
| Dense: draw calls | 396.44 | 458.50 | 473.50 |
| Dense: SetPass calls | 173.46 | 220.50 | 232.00 |
| Dense: instantiated per tick | 2.51 | 2.51 | 2.51 |
| Multilayer: tick ms | 3.37 | 4.73 | 70.86 |
| Multilayer: mass repath peak ms | 38.62 | 85.14 | 85.14 |
| Multilayer: control peak ms | 4.01 | 9.99 | 9.99 |
| Host to Client bytes/s | 28918 | 31852 | 31852 |
| Bomb detonation bytes | 2010 | 9200 | 17392 |
| Arcane Detector pulse bytes | 1459 | 2000 | 2000 |

Full EditMode and PlayMode suites: not run yet; planned once at the end of US-108.
