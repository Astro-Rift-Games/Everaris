# FIX-28 — Reject an unresolved team instead of falling back to Team 1

HacknPlan FIX-28 (ID 699), parent FIX-US-05 (ID 686). Branch `New-Testing`, from `645126f9`.
Execution tracker only: scope and acceptance come from the HacknPlan item; nothing here re-scopes it.

## Specs (quoted from HacknPlan #699)

- **S1** (AC): "Con equipo irresoluble, la contribución y la interacción con el Santuario se rechazan; el progreso del equipo 1 no
  cambia."
- Out of scope: changing team assignment.

## Tasks

| ID | Specs | Status |
| --- | --- | --- |
| T1 | S1 | done: 5 EditMode and 2 PlayMode cases failed first (L3) |
| T2 | S1 | done: removed the Team 1 fallback and the entity-id surrogates in the three listed files, with a traceable rejection |
| T3 | S1 | done: gave the PlayMode fixtures that relied on the fallback a real team |
| T4 | S1 | done: `ExtractionArchitecture.md` |
| T5 | S1 | pending (human): Host + Client validation |
| T6 | S1 | owner-approved extension (L9): removed the Team 1 fallback left in the two presenters and in `TeamExtractionProgress` |

## Log

- **L1** Every production start path (Town, development, sandbox, clients, Host Migration resume) requires a `RaidLaunchContext`, so
  only tests relied on the fallback.
- **L2** Once the fallback is gone, the paths that turned an entity id into a `RaidTeamId` become reachable, and an entity id can equal
  a real team number. They are the same defect, so T2 removes them too.
- **L3** RED: `TeamSanctuaryTests` 2/16, `SanctuaryAssignmentTests` 2/18, `PlayerExtractionProgressForwarderTests` 1/4,
  `ExtractionProgressPlayModeTests` 2/16 (`GameplayScene_...` returned `AssignmentNotFound`; the new contribution test only reported
  its missing warning, which hides its other assertions).
- **L4** Mutation check for the contribution part of S1: with the warning kept and the fallback put back, the new test fails with
  "Expected: False, But was: True". The fix was then restored.
- **L5** GREEN: the four classes above pass in full, plus `CollapseReinforcementRewardBaselinePlayModeTests` 7/7 and
  `RaidMinimapVisibilityPlayModeTests` 7/7 with fixtures that own a real team.
- **L6** Other affected classes: EditMode 219/219 (8 filters), PlayMode 205/206 (15 classes, run alone); the one failure,
  `BoneGolem_SeismicSlam_DeterioratesBreakableFloorsThreePerSlam_AndRespectsWalls`, also fails with the `HEAD` production code.
- **L7** Full EditMode with FIX-27 and FIX-28: 14593/14594. The failure is `AudioConfigKeyValidationTests` (existing baseline failure).
  Full PlayMode was not run: its baseline is unusable (`Voice Starvation`).
- **L8** Left out of scope, owner decision pending: `ExtractionSanctuaryPresenter` and `RaidMinimapPresenter` keep their own Team 1
  fallback (display only). `TeamExtractionProgress` still creates a Team 1 pool when there is no roster; it attributes no player to it.
- **L9** The owner approved the three cases of L8 as a separate commit. `TeamExtractionProgress` was reachable: a direct development
  start freezes every profile in Team 1 (`_developmentTeamSize: 0`), so three or more profiles make an invalid roster, and the
  fallback accepted contributions against a Solo quota. It now creates no pool and logs one error.
- **L10** Removing the presenter fallback alone would replay the private "assigned" cue when the local team resolves late, so a change
  of the resolved team takes a new baseline.
- **L11** RED: the five new tests failed first (1 EditMode, 4 PlayMode). GREEN: 13 affected PlayMode classes 186/187 and full EditMode
  14594/14595 (`AudioConfigKeyValidationTests`, existing). The PlayMode failure,
  `WeaponAudio_EquippedCrossbowReleasesOnClockAndReloadsFromReplicatedState`, also fails with the previous version of the three files.
  `RaidDefeatedReconnectPlayModeTests` is Explicit (real Photon connectivity) and was not run.
