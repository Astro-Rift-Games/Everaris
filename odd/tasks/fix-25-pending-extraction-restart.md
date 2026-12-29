# FIX-25 — Pending extraction recovery after an application restart

HacknPlan FIX-25 (ID 696), parent FIX-US-05 (ID 686). Branch `New-Testing`, from `6b36a0bf`.
Execution tracker only: scope and acceptance come from the HacknPlan item; nothing here re-scopes it.

## Specs (quoted from HacknPlan #696)

- **S1** (AC1): "Con extracción pendiente y reserva de otra raid, la reserva no se confirma ni se pierde."
- **S2** (AC2): "Tras la recuperación, nivel/XP/puntos locales coinciden con el backend sin requerir otra hidratación."
- **S3** (AC3): "No es posible reservar mientras haya un commit de extracción pendiente."
- **S4** (Alcance 2): "manejando explícitamente resultados ya consumidos o ausentes"; "feedback visible".
- Out of scope: republishing results from the client; the decision is documented in the architecture.

## Tasks

| ID | Specs | Status |
| --- | --- | --- |
| T1 | S1 | done: `pendingReservation.raidId` on the wire, `ConfirmPlayedReservationOnLogin`, completion beside a later reservation |
| T2 | S3, S4 | done: reservation gate, `ExpeditionPreparationResult.ExtractionPending`, Town message |
| T3 | S4 | done: settled codes retire, login replay retries transient failures |
| T4 | S2 | already met: `TryCompleteExtractionCommit` hydrates progression in the same write (`PostExtractionRehydrationTests`) |
| T5 | S1-S4 | pending (human): Host + Client restart with a pending extraction, with logs |

## Log

- **L1** (user, 2026-12-29): "hace el commit de los cambios y segui con fix-25".
- **L2** RED with behaviour-preserving stubs: `PendingExtractionRecoveryTests` 12/33 failed, `PostExtractionRehydrationTests`
  2/11, backend `extraction.login.recovery.test.js` 1/1, Town message 1/28.
- **L3** The gate alone would lock a player out after a final error or one network failure, so T3 is part of the same fix.
- **L4** The parent story excludes backend changes; the backend change here is one additive read-only response field.
- **L5** Three existing tests reserved with a pending extraction; they now clear it first. `RESULT_ALREADY_CONSUMED` moved from the
  "retained" cases to the "retired" ones, as the item asks.
- **L6** Review found a second loss path: with a pending defeat and a pending extraction, the extraction retry still received the
  unproven orphan id. RED `Login_WithAPendingDefeat_LeavesTheReservationToItsReceiptBoundCompletion` (1/34), then GREEN.
- **L7** GREEN: 257/257 across the 12 affected EditMode classes, with assemblies newer than the sources. Backend: unit 2139/2140 (the
  failure is `qs.compatibility.test.js`, a stale local `body-parser` install), integration 323/323, concurrency 53/53.
- **L8** A first full EditMode run was cancelled by its 25-minute limit and gives no result.
- **L9** Follow-up, not in scope: the backend's `assertNoPendingExtractionResult` is account-wide, so an uncreditable result of raid A
  can keep blocking the loss clear of a later admitted reservation.
- **L10** Full EditMode: 14582/14583. The failure is `AudioConfigKeyValidationTests` (`BoneGolemAudioConfig.asset` lacks required keys),
  an asset this fix does not touch.
- **L11** Full PlayMode: 752/1653, not usable as evidence. 870 of the 901 failures are the audio engine's `Voice Starvation` error, which
  hides each test's own assertions; the other 31 are in audio, Bone Golem, corpse loot and enhancement rendering classes. Classes that use the
  changed code, rerun alone: preparation view 44/44, Stash 42/42, abilities 19/19, merchant 7/7, trainer 1/1; raid inventory 51/81, its 30
  failures all `Voice Starvation`. `RaidDefeatedReconnectPlayModeTests` is explicit (needs Photon) and was not run.
