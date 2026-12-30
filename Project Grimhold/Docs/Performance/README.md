# Performance benchmark (US-108 / TASK-409)

On-demand PlayMode benchmarks with a fixed load. They are `[Explicit]`, so the normal suites and CI skip them.
Code: `Assets/Tests/PlayMode/Performance/`.

| Test | Scenario | Owns |
| --- | --- | --- |
| `DenseCombat_Catacombs` | 15 enemies, projectiles, pickups, fog and Collapse waves on `CatacombsMap` | Frame and tick time, GC, draw calls, object churn |
| `MultilayerPursuit_ElevationMap` | 15 enemies on three cotas of `CatacombsElevationTest`; every path is invalidated every 60 ticks | The same, plus the peak tick of each mass repath |
| `IsolatedAllocations_BombAndDetector` | One bomb detonation and one Arcane Detector pulse at a time | Managed bytes per call |
| `HostAndClient_Traffic` | Real Host and Client; two players 120 units apart, each with its own enemies | Bytes, packets, object updates and words per second on each peer |

## Run

Open the project, keep the Game view visible, stay out of Play Mode and save the open scene. Run one test at a time:

```powershell
unity command test run --mode PlayMode --filter DenseCombat_Catacombs --include-explicit true --async-tests
```

Each run writes `Logs/Performance/<scenario>-<time>.json` (not versioned) and logs a before/after table against
`baseline-<scenario>.json`. Exceeding a limit of `budget-<scenario>.json` fails the test.
`HostAndClient_Traffic` needs working Photon connectivity.

## Read the results

- Each value is the median of three windows; `P95Min` and `P95Max` show their spread.
- Compare runs only on the same machine and resolution, and in the Editor. These are not player-build numbers.
- Tick time, managed bytes, object counts and traffic are the numbers to compare. Frame time in the Editor is noisy.
- The traffic scenario runs both peers in one process and an empty scene, so it reports no frame time.
- A run fails instead of reporting when its load was not real: missing enemies, no pursuit, no rendering, or a Host
  below its frame rate.

- Peers send more packets at a higher frame rate, so the traffic scenario caps both at 20 FPS. Check `frames_per_second`
  before comparing two traffic reports.

## Update the baseline and the budget

The baselines are the state before US-108, so that every task is compared with the same start. Each task records its gain
in its tracker and lowers the budgets that it improved, so a later change cannot lose the gain unnoticed. Replace a
baseline only when the whole story has been accepted. The traffic baseline was measured again in TASK-410, with Fusion's
default object provider, because the frame rate cap changed.

## Noise measured on the baseline machine

Two consecutive full passes of the same code differed by this much, so a smaller change is not evidence. An earlier pair
of passes drifted more in draw calls (9%), SetPass calls (20%) and frame time (10%): take several runs per side for those.

- Traffic means: 2%. Managed bytes per tick, burst or isolated call (means): 1%.
- Tick time and mass repath peak: 2% on the mean, 6% on P95. Projectile burst time: 8% on the mean, 21% on P95.
- Objects created and destroyed per tick: 1%. The per-frame counts depend on the frame rate; do not compare them.

The dense and multilayer baselines are the mean of two passes.

`texture_memory_bytes` is reported but has no limit: it includes the windows and resources of the Editor, and the same content gave from
383 to 618 MB in different Editor sessions.

## What the scripted metrics mean

- `projectile_burst_*` is one call that spawns 8 projectiles and `pickup_spawn_*` one that spawns a pickup. They run
  outside `tick_ms`, so add them to compare whole ticks.
- `repath_burst_peak_tick_ms` is the slowest of the 10 ticks after invalidating every path;
  `repath_control_peak_tick_ms` is the same measurement without repaths. The difference is the cost of the mass repath.
- `cross_cota_enemies` proves that the pursuit is multilayer: how many enemies stand on another cota than the player.

## Threshold for TASK-412

A mass repath must fit in one simulation tick: `repath_burst_peak_tick_ms` P95 at or below 15.6 ms (64 ticks per second).
The baseline does not meet it (see the tracker), so the budget only caps regressions until TASK-412 lowers it.
