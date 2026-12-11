# ODD Execution Tracker — TASK-375 (#1030): Coste de amenaza real en el planificador de refuerzos

- **HackNPlan Task:** TASK-375 (#1030), Sprint 21 (`Everaris`, projectId `239834`). No parent story.
- **Branch:** `feat/task-375-reinforcement-threat-cost` (from `origin/New-Testing` at `293183b1e`)
- **Authoritative sources:**
  - HackNPlan TASK-375 (#1030); related, not duplicated: TASK-376 (#1031), QA-09 (#901)
  - Live Game Design (`grimhold-docs`): `10 - Reglas de Sesión de Dungeon` §5.2, §9.1, §10.3, §13; `20 - Sistema de Colapso de Dungeon` §8; `Espectro de Catacumbas` §8
  - Architecture: `Project Grimhold/Docs/Architecture/DungeonPressureArchitecture.md`

## Activity 1: which budget the director discounts today (pending Game Design)

Recorded from code on `293183b1e`:

- `EnemyReinforcementDirector` discounts reinforcements from `DungeonPressureConfig.GetPolicy(phase).PopulationBudget`
  minus the summed threat cost of living `Reinforcement`-origin enemies (`PvePopulationTracker.GetAvailableCapacity`,
  scoped by origin). Despite its name, `PopulationBudget` is a threat pool (a sum of costs), not a headcount.
- A separate headcount cap applies across every origin: `DungeonPressureConfig.MaxGlobalEnemies`
  (`PvePopulationTracker.GetAvailableGlobalCapacity`).
- Neither is an Encounter's local Threat Budget (Doc 10 §10.3). Shipped values (`DefaultDungeonPressureConfig.asset`):
  budget 0/5/10/12 and `MaxSpawnsPerAttempt` 1/1/1/2 for Normal/Reinforcements/CriticalPressure/Collapse.
- **Open:** Game Design confirms whether this per-phase reinforcement threat pool is the intended budget. This blocks
  closing the task, not implementing it: the change only makes the plan match the pool already in use.

Also found: the tracker registered a hardcoded cost (`EnemyThreatCost.GetCost(EnemyCharacter)`: Specter 2, others 1)
while the spawn path reported the candidate's configured cost. They agree today only because no prefab carries
`EnemySpawnMetadata`; an authored cost would desynchronize plan and discount.

### Discovery: candidates are resolved before the runner has its config (blocker)

- Probe (PlayMode, 2026-12-11): `NetworkRunner.Config` is null before `StartGame`, so `EnemySpawnCandidateResolver.ResolveCandidate`
  cannot load prefabs and returns its fallback (`enemy`, weight 45, cost 1, no environment).
- `NetworkSpawnManager.InitializeForRunner` calls `RefreshEnemyCandidates` before `StartGame` on both the normal path
  (`NetworkRunnerFactory.TryCreate`) and the Host Migration replacement runner; nothing resolves candidates again after start
  (`TryEnsureEnemyCandidates` refreshes only on a length mismatch).
- Consequence today: every enemy, the Specter included, is selected as cost 1, weight 45 and any environment, for both room
  Encounters and reinforcements. The Specter's cost 2 only exists in tracker registration. The task's evidence ("1 y 2 en la
  configuración") holds for the tracker, not for selection.
- Fixing the resolution timing is required for TASK-375's criteria in production, but it also changes room Encounter composition
  (Specter: cost 2, weight 10, Catacombs only), which the task lists as out of scope.
- **User decision (2026-12-11): "Incluirlo en TASK-375".** Candidates now resolve on first use after `StartGame`.
  Side effect to communicate: the Specter now uses its configured cost 2, weight 10 and Catacombs restriction in room
  Encounters too, and no longer appears in scenes whose environment is not `catacombs` (for example `Graybox` resolves to
  `graybox`). Standard enemies keep an empty `ZoneId`, so they stay eligible everywhere.

## Acceptance criteria

- [x] Cost-2-only composition admits at most half (rounded down) of the cost-1 count; remaining budget coherent with the plan.
  (`Plan_WithOnlyCostTwoEnemies_AdmitsHalfOfTheCostOneCountRoundedDown`, `CollapseWave_WithCostTwoEnemies_TrackerDiscountsExactlyThePlannedThreat`)
- [x] The plan never exceeds the budget; an enemy whose cost exceeds what is available does not appear.
  (`Plan_NeverExceedsTheAvailableBudget`, `Plan_WhenEveryEnemyCostsMoreThanTheAvailableBudget_PlansNothing`, `CollapseWave_WhenTheRemainingBudgetIsBelowTheEnemyCost_SpawnsNothing`)
- [x] Changing an enemy type's cost in configuration changes the plan without touching logic.
  (`Plan_WhenTheConfiguredCostChanges_ThePlanChangesWithoutOtherInput`, `StartedRunner_ResolvesEachEnemyWithItsConfiguredThreatCost`)
- [x] An enemy without a defined cost leaves a clear log and never falls back to a silent fixed value.
  (`EnemySpawnCandidateResolver_MissingPrefab_HasNoDefinedThreatCostAndLogsIt`, `Plan_NeverPlansAnEnemyWithoutADefinedThreatCost`, `Plan_WhenNoEnemyHasADefinedThreatCost_PlansNothing`)
- [x] With every enemy at cost 1, the result matches the previous behavior.
  (`Plan_WithAllCostOneEnemies_MatchesPreviousFixedCostCount` and the eight ported planner tests with unchanged expectations)
- [x] Reinforcement frequency and timing do not change. Director timers untouched; the wave still starts the minimum spawn
  interval (`EditorMinSpawnTimerTicks` assertion) and the planner keeps its rejection order.
- [ ] Manual Host + Client wave: same composition and count on both peers, logs recorded.
- [ ] Game Design decision on the discounted budget recorded.

## Execution log & evidence

- Unity Editor open on another worktree (`gear-fx`); tests run in batchmode against this worktree.
- RED (before behavior code, Unity `6000.6.8f1` batchmode):
  - `ReinforcementSpawnPlannerTests` (EditMode): 25 FAIL / 49 pass (passes are rejection-order regressions or vacuous with the stub).
  - `EnemySpawnIntegrationTests` (EditMode): 1 FAIL (`MissingPrefab_HasNoDefinedThreatCostAndLogsIt`) / 8 pass.
  - `ReinforcementThreatCostPlayModeTests` (PlayMode): 2 FAIL (planned threat 0 instead of 4; `SpawnFailed` instead of `NoAffordableCandidate`).
- First GREEN attempt (PlayMode): blocked by the resolution-timing discovery above; the undefined-cost error fires at
  `InitializeForRunner` for every prefab. The PlayMode tests inject candidates and do not prove production resolution.
- RED for the resolution timing: `StartedRunner_ResolvesEachEnemyWithItsConfiguredThreatCost` and
  `CollapseWave_WithConfiguredCosts_OnlyAffordableEnemiesSpawnAndTheTrackerMatchesThePlan` (no injected candidates) FAIL.
- GREEN: EditMode `ReinforcementSpawnPlannerTests` 74/74, `EnemySpawnIntegrationTests` 9/9, `WeightedEnemySelectorTests` 14/14,
  `PvePopulationTrackerTests` 10/10, `EncounterCompositionPlannerTests` 21/21, `EncounterSpawnAssignmentTests` 16/16 (144/144);
  PlayMode `ReinforcementThreatCostPlayModeTests` 4/4.
- Regression, full suites in batchmode: EditMode 13502/13578, PlayMode 1389/1467 (10 skipped, 28 inconclusive).
  Area suites all green: `EncounterReactivationPlayModeTests` 17/17, `EncounterRegistryPlayModeTests` 20/20,
  `CollapseHazardAuthorityPlayModeTests` 21/21, `KillExperienceSourcePlayModeTests` 16/16, `SocketAltar*`, `Specter*`.
  - One failure was caused by this change and fixed: `RaidLootOriginWordCountTests` enemy pin 1584 -> 1585 (`EnemyCharacter.ThreatCost`, +1 word).
  - Baseline-verified pre-existing (21): re-run in isolation with graphics, the identical set fails on the base commit
    `293183b1e`: 1 EditMode (`SessionCompositionConfigurationTests` shared inventory UI contract) and 20 PlayMode (weapon
    audio, Wwise, elevation, minimap, lobby stash, town abilities, render).
  - Fail in full order but pass in isolation: the AudioManager singleton cascade (`AudioSpatialPolicyTests`,
    `AudioManagerSingletonTests`, `EnemyAudioPresenterTests`) and `CatacombsSceneCompositionTests` (needs clean open scenes
    and graphics). The first AudioManager failure (03:47:36) precedes the first `ReinforcementThreatCostPlayModeTests` test
    (03:52:26), so the new fixture is not the leak.
  - Not re-run, unrelated by reference (no reference to any changed type): the remaining full-run EditMode failures
    (attack animation validator, generated animation sandboxes, stash sort, gem backend schema, daily contracts, merchant
    and chest prefabs, extraction sanctuary prefab, charcoal UI, screen damage shaders).
- Impact checks: no scene or asset authors `AllowedEnemies` or an `EncounterProfile`, so the new per-type `EnemyId`
  values (previously all `enemy`) change no room filter; the only composition change is the Specter's configured cost,
  weight and environment. Raid scenes load with `LoadSceneMode.Single` and `DungeonEnvironment` is evaluated per call.
  The productive enemy list (`Systems.prefab`, 7 entries) has no empty reference.
- Not run (manual): multi-process Host + Client reinforcement wave (same composition and count on both peers); real Host
  Migration restore of `EnemyCharacter.ThreatCost`; a Specter still appears in CatacombsMap.
