# FIX-30 — Residual extraction states and per-tick log

HacknPlan FIX-30 (ID 701), parent FIX-US-05 (ID 686). Branch `New-Testing`, from `9d0fd5eb`.
Execution tracker only: scope and acceptance come from the HacknPlan item; nothing here re-scopes it.

## Specs (quoted from HacknPlan #701)

- **S1**: "Tras reiniciar con un miembro derrotado, ningún controlador queda InProgress."
- **S2**: "Un ritual cancelado deja el Santuario utilizable según la regla definida."
- **S3**: "Un fallo persistente de preparación registra a lo sumo un error por intervalo de reintento."
- Out of scope: changing ritual rules.

## Tasks

| ID | Specs | Status |
| --- | --- | --- |
| T1 | S1 | done: `TeamExtractionCoordinator` tracks the controllers of each countdown and releases them on restart, cancel and completion |
| T2 | S2 | done: `ExtractionSanctuary.CanInteract` accepts a `Cancelled` ritual under the existing member gate |
| T3 | S3 | done: `PlayerExtractionLootSaver` paces preparation with `RetryTimer` |
| T4 | S1-S3 | done: `ExtractionArchitecture.md` |
| T5 | S1-S3 | pending (human): Host + Client validation |

## Log

- **L1** Defeat and abort clear `CurrentAvatarId`, so the roster lookup used by the cancel path cannot reach the member either.
- **L2** The #701 evidence for S2 predates shared Sanctuaries: a cancelled ritual no longer blocks other teams. What remained was a
  living team locked out after a technical cancellation (lost timer or composition). GD 06 sections 11 and 20 keep total defeat terminal.
- **L3** RED: `TeamExtractionCoordinatorTests` 5/22, `TeamSanctuaryTests` 1/17, and both new `ExtractionProgressPlayModeTests` cases
  (defeated controller stayed `InProgress`; one error on every tick, two on the first).
- **L4** S3 is covered in PlayMode because `RetryTimer` is networked state and needs a running runner.
- **L5** `CancelExtraction` now requires a valid network object before reading authority: a definitive disconnect can despawn a tracked
  avatar during a countdown. Defensive only; no test reproduces the despawned case in a player build.
- **L6** GREEN, after L5: `TeamExtractionCoordinatorTests`, `TeamSanctuaryTests` (all cases) and `ExtractionProgressPlayModeTests` 20/20.
- **L7** Full EditMode, run before L5: 14658/14667. None of the nine failures is in extraction code:
  - `AudioConfigKeyValidationTests`: known baseline failure.
  - `EnemySpawnIntegrationTests` (`blood_golem`) also fails alone: `MvpEnemyCatalog.NormalizeId` turns `_` into `-`.
  - `RaidLootOriginWordCountTests` (580 words, 576 pinned) also fails alone: `93944c826` added two networked `long` properties to
    `PlayerExpeditionExperienceLedger`.
  - `ProjectileVisualAssignmentTests` (5) and `ConsumableUseAnimatorTests` (1) pass when run alone.
- **L8** Full PlayMode has no result: the run never started. Run by class instead, after L5: `CollapseHazardAuthority` 21/21,
  `UtilityExpedition` 11/11, `RaidBackpackSort` 7/7, `ImbuedUnitEquipment` 8/8, `RaidMinimapVisibility` 9/9, `PlayerEquipment` 73/74.
  The failure, `ArmorMutations_RebuildRuntimeStatisticsAndPreserveCurrentResources` (stamina 100.3125), passes 3/3 alone.
  `RaidDefeatedReconnectPlayModeTests` was not run: it is `[Explicit]` and needs Photon connectivity.
- The failures in L7 and L8 were not rerun against `HEAD` without this change.
