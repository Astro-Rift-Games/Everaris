# ODD Execution Tracker — TASK-412 (#1092): Pathfinding multicapa y presupuesto por tick

- **HacknPlan:** TASK-412 (#1092), parent US-108 (#1088). Absorbs FIX-125 (#935).
- **Threshold (TASK-409):** `repath_burst_peak_tick_ms` P95 <= 15.6 ms.
- **Task size:** substantial.

## Acceptance criteria (quoted from HacknPlan)

- [x] Las rutas calculadas y la lógica de persecución vertical producen exactamente los mismos resultados funcionales válidos sin asignaciones por frame/llamada en el camino caliente.
- [x] Ante un recálculo masivo simultáneo (por ejemplo 15+ enemigos activos tras ruptura o refuerzo), el tiempo de CPU del Host se distribuye según el presupuesto por tick sin superar el umbral fijado en TASK-409.

## Design

- The open set is a heap ordered by `(f, insertion)`. `BinaryMinHeap` was not reused: integer costs and no tie rule would change routes.
- `TargetHasMoved` did two jobs. Following a walking target is now bounded by the cadence. A goal that jumps is a new destination,
  which also clears the arrival flag; without that, an enemy that stops pursuing would report that it is already home.
- Budget of 4 searches per tick (`PathfindingGridConfig`). Same-tick requests are served in call order while budget remains;
  priority applies to those that wait.

- An enemy that finishes its path while the target walks on follows it in a straight line over walkable nodes until the cadence allows
  a search. Without that, bounding the searches made close chases stop (found by `ChasingAWalkingTarget_NeverStops`).

## Steps

- [x] S1 Heap solver with exact parity and no allocations.
- [x] S2 `PathRequestScheduler` and navigator integration; FIX-125.
- [x] S3 Benchmark, budgets, regressions and architecture document.

## Evidence

- **RED:** post-fall check allocated; first request waited; walking target searched 13 times in 100 ticks instead of 4; no budget existed.
- **GREEN:** `LayeredAStarSolverTests` 9 (480 random queries equal to the previous solver in result, route and iterations),
  `PathRequestSchedulerTests` 5, `EnemyPathfindingNavigatorRobustnessTests` 19 (door closed on 8 pursuers, no managed allocation in a repath across cotas).
- `MultipleNavigatorsActivatedOnSameTick_StaggerInitialPathRequests` asserted the delay that FIX-125 removes; the budget test replaces it.
- **Benchmark, multilayer, two passes before and two after in the same Editor session (15 enemies):**

| Metric | Before | After |
| --- | --- | --- |
| Burst peak tick, mean (ms) | 58.8 / 61.5 | 7.9 / 8.0 |
| Burst peak tick, P95 (ms) | 138.1 / 154.3 | 12.9 / 13.4 |
| Tick, mean (ms) | 5.00 / 5.47 | 3.13 / 3.04 |
| Final run after the chase fix: burst peak mean / P95 (ms) | | 6.6 / 11.9 |
| Ticks until the whole burst is served | not measured | 3 |

- **Regressions:** 7 EditMode classes (39 tests) and 5 PlayMode classes (46 tests) of enemies, elevation and grid pass.
- `gc_alloc_tick_bytes` did not move (about 5990 B): what remains is outside pathfinding.
- **Not covered:** the repath requests are measured with a forced invalidation, not with a real floor rupture under 15 enemies.
