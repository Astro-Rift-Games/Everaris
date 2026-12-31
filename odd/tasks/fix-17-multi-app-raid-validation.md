# FIX-17 — Multi-application validation of the Party raid cycle

HacknPlan FIX-17 (ID 684). Branch `New-Testing`, from `01dfbb86`. Execution tracker only; scope comes from the HacknPlan item.
Matrix, procedure and feasibility report: `docs/fix-17_validacion_multi_aplicacion.md`.

## Specs (quoted from HacknPlan #684)

- **S1**: "Cada caso de la matriz tiene resultado y evidencia registrados."
- **S2**: "Ningún caso deja al jugador trabado sin mensaje ni con estado que obligue a reiniciar."
- **S3** (scope 2): "reporte de factibilidad y arquitectura de pruebas".
- Scope change by the owner: HacknPlan excludes fixing new defects, but the owner asked to fix defects 1-10 before closing.

## Tasks

| ID | Specs | Status |
| --- | --- | --- |
| T1 | S1 | done: 32-case matrix with expected results and evidence procedure |
| T2 | S3 | done: feasibility report; CLI 1.4.0 drives the MPPM clone (confirmed by PID) |
| T3 | S1, S2 | done: every case has a result; C5 blocked (no memory for a third process) |
| T4 | S1, S2 | done: play cases driven remotely; combat XP and a second team at the Sanctuary not verified |
| T5 | S2 | done: defects 1-10 fixed test-first; affected cases repeated live |
| T6 | S1, S2 | done: full suites run; the only failure caused by FIX-17 is fixed (see L18) |

## Log

- **L1** Dependencies: FIX-07 to FIX-09 and FIX-11 to FIX-16 read as Testing. QA-12 (ID 904) lists FIX-01 to FIX-06 as Testing. The FIX-10
  item (ID 677) could not be read (tool error); its parent FIX-US-02 is in Testing.
- **L2** No second Editor was started: the machine had 0.5 to 1.7 GB of free RAM out of 15.6 GB, with 15.5 GB committed by Unity.
- **L3** Pipeline `eval` works on the main Editor. `[Explicit]` fixtures cannot be selected through the CLI.
- **L4** 2026-12-30, after an Editor restart: both Editors ran in Play Mode together. A first attempt was stopped by the memory cutoff.
- **L5** An earlier reading that the clone answered `eval` was wrong: the CLI had resolved to the main Editor (same Photon user id).
- **L6** A first B1 run was discarded: the driver called the presenter and skipped the view's weapon check. Rerun through the button.
- **L7** Backend preference and import worker settings restored; in-memory backend stopped.
- **L8** Unity CLI updated to 1.4.0 with the user's approval. Two Editors drove five valid Duo launches: A2 2/2, A3 1/3.
- **L9** A3 root cause not isolated: both failing runs lacked the client diagnostic, and both diagnosed runs passed. No host stall was logged in the failing runs.
- **L10** Party continuation is cleared one frame after capture (temporary observer). Defects 2-4 are in the report; no HacknPlan task created yet.
- **L11** Play stopped, backend preference and import workers restored on both Editors, in-memory backend stopped.
- **L12** Defects 1-7 fixed and their cases repeated (A3, E4, E1-E3, B6, B11). Architecture docs updated.
- **L13** Defect 8: exact-id rollback retry. Live check through a fault-injecting proxy: the reservation came back, was released and the next launch succeeded.
- **L14** Defect 9: bounded retry of identity rejections. Live: 4 simultaneous returns, the race hit twice and recovered in about 1 s.
- **L15** Defect 10: `Failed` without a runner leaves to the main menu with the reason and a retry; no new screen. Live check with Photon unreachable.
- **L16** C4 with a killed Host process: Host Migration in about 16 s. Killing an MPPM clone opens a modal in the main Editor that freezes it, so a watcher has to answer it at once.
- **L17** Play stopped, backend preference and import workers restored, local backend and proxy stopped.
- **L18** Full EditMode 14707/14717, full PlayMode 1641/1687. One failure was ours: `CharcoalUiMigrationTests` pinned the old button width;
  the manifest was updated and the class passes 6/6. The full suites were not repeated. The other 9 EditMode failures match FIX-30 L7.
  45 PlayMode failures match the FIX-45 audio baseline; `TownPartyDirectoryMembership` is a flaky heap probe and passes 2/2 after a reload.
