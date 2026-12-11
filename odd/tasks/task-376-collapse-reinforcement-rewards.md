# TASK-376 — Refuerzos del Colapso sin recompensas explotables (Docs 10 y 20)

HacknPlan #1031 (no parent), Sprint 21, stage In progress. Branch `New-Testing` (HEAD 3e0886f45). Delivery: commits and HacknPlan edits need explicit user authorization.
Test commands: Unity EditMode/PlayMode through unity-pipeline. Batched TDD (user decision 2026-12-11): all tests first, one RED run, implement, one GREEN run. Full regression suites run once at the end by the verifier.
Status: DONE pending delivery (L10): commit and HacknPlan update need explicit authorization; manual multiplayer checks remain.

## Specs (HacknPlan acceptance criteria, verbatim)

- S1 "La línea base de la actividad 1 queda registrada en la tarea, con el resultado por fase y tipo de recompensa."
- S2 "Un refuerzo del Colapso no otorga las recompensas que Game Design decida restringir, en ninguna de las fases en que aparezcan refuerzos."
- S3 "Un enemigo del encuentro original otorga las mismas recompensas que antes."
- S4 "Un refuerzo derrotado sigue contribuyendo a la inestabilidad con su valor independiente."
- S5 "Derrotar un refuerzo no produce recompensas duplicadas y el estado es igual en Host y Client."
- S6 "La decisión de Game Design sobre qué recompensas se restringen queda resuelta antes del cierre."

Design sources (read live 2026-12-11):
- Doc 10 §5.1: E1 "Comienza un aumento gradual de presión PvE mediante refuerzos." (10:00), E2 13:00, E3 15:00 natural / desde 08:00 anticipado.
- Doc 10 §5.2: "Los enemigos generados específicamente como presión de Colapso no deben convertirse en una fuente adicional explotable de recompensas."
- Doc 20 §8: Refuerzos PvE "Pueden contribuir; utilizan valores independientes de los enemigos iniciales para controlar la retroalimentación del Colapso."
- Doc 05 §6: "La implementación debe impedir que un mismo evento de derrota se procese más de una vez."
- Doc 06 §6: Derrota de criatura, "Una vez por identidad/evento de criatura."
- Espectro de Catacumbas §8: "Los refuerzos del Colapso respetan las restricciones generales de recompensas para evitar su explotación."

Out of scope (HacknPlan): pressure thresholds, phases, Collapse duration and reinforcement pacing (QA-09 #901); threat cost and budgets (TASK-375); reward changes for original encounter enemies; XP/loot/progress rebalancing.

## Baseline (activity 1, static code evidence 2026-12-11; runtime confirmation pending T1)

Code phases: `Normal` = E0, `Reinforcements` = E1, `CriticalPressure` = E2, `Collapse` = E3 (`DungeonPressurePhase.cs`).

Origin marker: `[Networked] EnemyPopulationOrigin PopulationOrigin` on `EnemyCharacter` (`EnemyCharacter.cs:13-14`), set in onBeforeSpawned (`NetworkSpawnManager.cs:4796-4798`). Reinforcements spawn through `TrySpawnReinforcement` with `Reinforcement` (`NetworkSpawnManager.cs:4580-4584`); encounters (initial and reactivation) use `Bootstrap` (`:1228`, `:1740`, `:4706`). The distinction exists in every phase.

Reinforcement prefab pool (`Prefabs/Systems.prefab` `_enemyPrefabs`, shared with encounters): Green/Blue/Red Slime (kill XP 10, defeat progress 10), Ranged (15/15), Specter (kill XP 45, defeat progress 0).

| Enemy | Phase at spawn | Loot | Kill XP | Assist XP | Expedition Progress | Mission progress | Instability |
| --- | --- | --- | --- | --- | --- | --- | --- |
| Encounter (Bootstrap) | any | Yes | Yes | Yes | Yes | Yes | Tier value (+5/+15/+50) |
| Reinforcement | E1 | Yes | Yes | Yes | Yes | Yes | +2 |
| Reinforcement | E2 | Yes | Yes | Yes | Yes | Yes | +2 |
| Reinforcement | E3 | No (empty container) | Yes | Yes | Yes | Yes | None (controller rejects all instability in Collapse) |

Evidence:
- Loot is rolled at spawn; the gate is phase-at-spawn only: `DungeonPhaseResolver.GeneratesWithoutLoot(phase) => phase == Collapse` (`DungeonPhaseResolver.cs:22-25`), read at `EnemyReinforcementDirector.cs:135`, applied at `NetworkSpawnManager.cs:4808-4816`. An E2 reinforcement alive into E3 keeps its loot.
- Kill XP: `DamageResolver.TryAwardFatalKillExperience` (`DamageResolver.cs:322-345`) → `KillExperienceSource` (one-shot `[Networked] IsGranted`). Assist XP: `TryAwardFatalAssistExperience` (`:266-320`). No origin check.
- Expedition Progress: `DamageResolver.TryAwardFatalProgress` (`:347-371`) with `ExtractionProgressDefeatSource`. No origin check; once-only is implicit through the single fatal transition (`CharacterBase.ApplyDamage` rejects dead targets, `Health` is networked).
- Mission progress: `EnemyMissionProgressDefeatSource`. No origin check.
- Instability: `DamageResolver.TryRecordFatalInstability` (`:528-550`) passes the origin; `DungeonPressureConfig.GetEnemyPoints` returns `_reinforcementEnemyPoints` for reinforcements; `DungeonPressureController.TryRecordEnemyDefeat` rejects during `Collapse` (existing behavior, not a S4 failure).
- Enemy corpse containers: `NetworkEnemy.prefab` has first-open progress 0 and first-open XP 0, so opening a corpse grants nothing extra.
- Doc 05 §8 XP for extracted loot is downstream of loot only.

## T2 evidence (D5, static reading 2026-12-11)

Config: `Assets/Scriptable Objects/DefaultDungeonPressureConfig.asset` (overrides the C# defaults).

| Phase | Window (natural, asset) | `PopulationBudget` | `EvaluationIntervalSeconds` | `MaxSpawnsPerAttempt` | Max spawn rate |
| --- | --- | --- | --- | --- | --- |
| E1 Reinforcements | 11:00-14:00 (remaining 240 s of 900) | 5 | 15 | 1 | 4/min |
| E2 CriticalPressure | 14:00-15:00 (remaining 60 s) | 10 | 5 | 1 | 12/min |
| E3 Collapse | 15:00-17:00 (`_collapseDurationSeconds` 120) | 12 | 4 | 2 | 30/min |

`_maxGlobalEnemies` 20. Asset phase times differ from Doc 10 §5.1 (E1 10:00, E2 13:00): QA-09, out of scope.

Mechanics (code):
- `PopulationBudget` is a concurrent cap, not a per-raid total: `PvePopulationTracker.GetAvailableCapacity` = budget − active threat of living reinforcements (`PvePopulationTracker.cs:63-68`); defeated enemies stop counting. Killing reinforcements refills the budget.
- The only throughput limit is the evaluation cadence: one wave of up to `MaxSpawnsPerAttempt` every `EvaluationIntervalSeconds` (`EnemyReinforcementDirector.cs:98-174`). `TotalSpawnsGenerated` is a counter, not a cap. No per-raid reinforcement total exists.
- Hybrid progression lets instability advance phases early: E1 from 03:00 (`_e0MinIntervalSeconds` 180), E2 from 05:00 (`_e1MinIntervalSeconds` 120), E3 from 08:00 (`_minCollapseStartElapsedSeconds` 480); Collapse then lasts until the 17:00 close (Doc 10 §13 "2–9 min").

Upper bound of reinforcements per raid if every reinforcement dies as soon as it spawns:

| Scenario | E1 | E2 | E3 | Total | With loot (E1+E2) |
| --- | --- | --- | --- | --- | --- |
| Natural timeline (asset) | 180 s → 12 | 60 s → 12 | 120 s → 60 | 84 | 24 |
| Earliest phases (instability) | 120 s → 8 | 180 s → 36 | 540 s → 270 | 314 | 44 |

Rewards per reinforcement (pool `_enemyPrefabs`): kill XP 10-45 (mean ≈ 17), Expedition Progress 0-15 (mean ≈ 9).
- Kill XP bound, natural: 84 × 10-17 ≈ 840-1,400 XP; earliest: 314 × 10-17 ≈ 3,100-5,300 XP. Doc 05 §14 curve: levels 1→8 need ≈ 808 XP, levels 1→20 = 2,961 XP. Assist XP adds half value per contributor on top.
- Expedition Progress: quota 100 (solo) / 150 (duo) (`ExtractionConfig.asset`); progress has no persistent overflow (Doc 06), so its exploit value is limited to unlocking extraction.
- Loot: up to 24-44 rolled corpse containers per raid (E1/E2 spawns).

Reading: pacing limits the rate but not the total. In Collapse the director can sustain up to 30 enemies/min with a refilling budget, each granting full kill XP. The real ceiling is how fast players can kill, which no configured parameter bounds. The D1 condition ("el ritmo y los presupuestos de spawn ya alcanzan para que no sea explotable") is not supported by this evidence for kill XP (and assist XP); it is plausibly supported for Expedition Progress (capped quota) and arguable for loot (E1/E2 only). Decision returned to the user (L5).

## Decisions

- D1 (user, 2026-12-11, L3): no reward is restricted ("No tocar nada"), conditional on arguing with evidence that reinforcement pacing and spawn budgets already keep reinforcements from being an exploitable reward source. T2 becomes: gather that evidence (configured budgets, intervals, caps per phase; upper bound of rewards obtainable from reinforcements per raid) and record it. If the evidence does not hold, reopen D1. D2 and D3 are on hold while D1 stands.
- D2 (orchestrator, default unless the user objects): the restriction applies to every enemy with `PopulationOrigin == Reinforcement`, in all phases (E1-E3), per Doc 10 §5.1-§5.2. The loot gate moves from phase-at-spawn to origin. Encounter reactivations (`Bootstrap`) are encounter enemies and stay unchanged (S3).
- D3 (orchestrator): one pure policy decides allowed rewards per origin; State Authority reads the replicated `PopulationOrigin` at spawn (loot) and at fatal resolution (XP, assist, progress, mission). No new networked state.
- D4 (orchestrator): the Expedition Progress once-guard stays implicit (single fatal transition). It is covered by a regression test, not redesigned, unless a test proves duplication.
- D5 (orchestrator, evidence method for D1): no exploitability threshold is invented. T2 computes, from the configured `DungeonPressureConfig` policies (per phase: `PopulationBudget`, `EvaluationIntervalSeconds`, `MaxSpawnsPerAttempt`), `MaxGlobalEnemies`, threat costs and the phase windows of Doc 10 §5.1 (E1 10:00, E2 13:00, E3 15:00 natural / 08:00 earliest, close 17:00), the upper bound of reinforcements per raid and of their loot, kill XP and Expedition Progress (per-prefab values of the `_enemyPrefabs` pool). It compares that bound with the rewards of the initial encounter population and with the respawn rate when players kill continuously (budget refill), and presents the numbers to the user, who judges whether D1 holds.

## Tasks

- T1 (S1, S3, S4, S5) Characterization tests for the baseline matrix plus once-only and Host Migration restore of `PopulationOrigin` (state copy). Status: done, 14/14 (L9-L10).
- T2 (S2, S6) Evidence of bounded pacing and budgets per D5, recorded in this tracker; read-only, no gameplay change. If the user judges it insufficient, D1 reopens and D2/D3 (origin-based policy and gates) come back. Status: done; user kept D1 (L7).
- T3 Architecture update: `DungeonPressureArchitecture.md` states that reinforcements grant the same defeat rewards as encounter enemies by design (D1), loot empty only when spawned in Collapse, and instability with the reinforcement value. Status: done (§5.2).
- T4 (S1, S6) Record the baseline and D1 in HacknPlan #1031. Status: needs explicit user authorization.
- T5 Final verifier pass: full EditMode/PlayMode regression (XP, loot, Expedition Progress, instability, Dungeon director, Host Migration). Status: done (L10).

Remaining manual checks (user): multi-process Host + Client raid reaching E1/E2/E3 with logs; real Host Migration with one Host and at least two Clients.

## Log

- L1 (2026-12-11, user request verbatim): "revisa la tarea TASK-376 — Refuerzos del Colapso sin recompensas explotables (Docs 10 y 20) y empeza con la planificacion usando ODD. No implementes nada todavia hasta que el plan no este completamente definido"
- L2 (2026-12-11): read HacknPlan #1031, Docs 10 §5/§13, 20 §8, 05 §6, 06 §6, `DungeonPressureArchitecture.md`; mapped spawn, origin, loot and defeat-reward code; read prefab reward values and the `_enemyPrefabs` pool. Baseline recorded above. Noted out-of-scope discrepancy: Doc 10 §13 "Inicio de refuerzos ~5:00 restantes" vs §5.1 E1 at 10:00 elapsed (pacing, QA-09). Next: user resolves D1, then finalize T2 tests.
- L3 (2026-12-11, user verbatim): "ok vamos entonces con la opcion No tocar nada: solo si se argumenta que el ritmo y los presupuestos de spawn ya alcanzan para que no sea explotable. Arrancamos cuando termine la sesion de Gamefeel de las gemas". D1 recorded. Work starts after the gem Gamefeel session ends. Next: T1 characterization tests + T2 evidence of bounded pacing/budgets.
- L4 (2026-12-11): the user confirmed in chat that L3/D1 is their decision ("si"). D5 defines the T2 evidence method; T2/T3 redefined accordingly. TASK-384 session asked to be notified when TASK-376 is fully finished (only uncommitted file so far: this tracker). Plan defined; waiting for the gem Gamefeel session to end before starting T1.
- L5 (2026-12-11, user verbatim): "la sesion de gamefeel esta en otro worktree, podes arrancar". T1 delegated to worker (tests only). T2 evidence recorded above: no per-raid cap; budget refills on kill; kill XP bound 840-5,300 XP per raid. D1 condition not supported for XP; asked the user whether to reopen D1. Next: user decision; T1 continues meanwhile.
- L6 (2026-12-11): T1 written by worker, NOT compiled or run (New-Testing Unity Editor not open; only the gear-fx worktree Editor was reachable and was not used). Files: `Assets/Tests/PlayMode/CollapseReinforcementRewardBaselinePlayModeTests.cs`, `Assets/Tests/PlayMode/Encounters/CollapseReinforcementSpawnBaselinePlayModeTests.cs`. Cover A1 loot gate per phase, A2 kill/assist XP + progress + mission source parity, A3 instability, A4 once-only, A5 CopyStateFrom restore (state copy, not real Host Migration). Risk: CopyStateFrom inside onBeforeSpawned. Next: open the New-Testing Editor, run both fixtures.
- L7 (2026-12-11, user verbatim): "Mantenemos eso sin cambios. Abri un editor nuevo para correr los test". D1 final: no reward is restricted, with the T2 evidence (kill XP bound 840-5,300 per raid, no per-raid cap) presented and accepted by the user. D2/D3 closed. S2 is satisfied by the decision (the set of restricted rewards is empty); S6 resolved. T1 tests stay as regression. Next: run T1 fixtures, T3 doc, T5 verifier.
- L8 (2026-12-11): T3 done (`DungeonPressureArchitecture.md` §5.2). Fixed two T1 compile errors (nonexistent `SecondPveKills` assertion removed; `GetInstanceID()` obsolete → reference set). Relaunched the New-Testing Editor (pid 73236) after Safe Mode. `unity command test run --mode playmode --async-tests true --filter CollapseReinforcement`: 14 total, 8 passed, 6 failed. All 6 failures are "Unhandled log message: [Error] WwiseUnity ... Event ID not found" for `ENEMY_DAMAGE_TAKEN` (1678451289) / `ENEMY_DEATH` (1205999388), not assertions. Same run of the existing `KillExperienceSourcePlayModeTests`: 16 total, 5 passed, 11 failed with the same Wwise errors → pre-existing environment regression since the 2026-12-09 enemy Wwise events (c1631091c, 7ed041073): PlayMode tests that damage enemies post events whose bank is not loaded. Because the error aborts the test, the 6 affected T1 tests are unverified (not GREEN). Next: user decides whether to fix the Wwise PlayMode environment.
- L9 (2026-12-11, user verbatim): "si, arreglalo aca". Root cause: test scenes lack `WwiseGlobal.prefab` (its `AkBank` loads the `General` SoundBank in entry scenes), so posted events are "Event ID not found". Fix: `Assets/Tests/PlayMode/WwiseGeneralSoundBankSetUpFixture.cs`, a global-namespace NUnit `[SetUpFixture]` that loads `General` through `AkBankManager.LoadBank` when the engine is initialized and unloads it afterwards. RED (existing): `KillExperienceSourcePlayModeTests` 16 total / 5 passed / 11 failed. GREEN: `unity command test run --mode playmode --async-tests true --filter KillExperienceSourcePlayModeTests`: 16/16 passed; `--filter CollapseReinforcement`: 14/14 passed. Next: T5 verifier (full suites).
- L10 (2026-12-11): T5 verifier (independent, read-only): checks 1, 3, 4 PASS; check 2 design PASS, build guard FAIL. Specs S1-S4, S6 PASS; S5 once-only PASS, Host/Client parity NOT VERIFIED (single peer). Commands: `test run --mode playmode --filter CollapseReinforcement`: 14/14; full EditMode: 13,578 / 13,319 passed / 259 failed (all pre-existing or Editor scene state: 221 Light2D, 14 clean-scene SetUp, 3 AttackPreviewValidator, ~21 prefab/catalog assertions; none Wwise/Collapse/Reinforcement); full PlayMode: 1,471 / 1,408 passed / 35 failed / 28 inconclusive, no Wwise or Collapse/Reinforcement failure (main group: duplicate AudioManager singleton leakage). Corrections: added `#if UNITY_EDITOR && UNITY_INCLUDE_TESTS` guard to the Wwise fixture; `script eval PlayerCompileCheck.cs` (`PlayerBuildInterface.CompilePlayerScripts`): `StandaloneWindows64 assemblies=53 hasCSharp=True`. A/B `Tests.PlayMode.Audio`: with fixture 63 / 33 passed / 30 failed, without fixture identical 30 failed → pre-existing (Wwise migration routes cues away from AudioManager clips), not caused by this task. Fixed §5.2 cadence wording and the 1→20 XP figure (2,961). Tracker line numbers predate the TASK-375 merge (HEAD now 0de4e80bb; e.g. `NetworkSpawnManager` 4580→4597, director :135→:150). Remaining: T4 HacknPlan update and commit (authorization), manual Host+Client raid E1-E3 and real Host Migration (Host + 2 Clients). Editor pid 73236 left open with auto_tick on.
