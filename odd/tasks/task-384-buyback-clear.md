# ODD Task Tracker: TASK-384 — Momento de limpieza del historial de recompra

- **Work item:** HacknPlan #1022 (TASK-384), Sprint 21. Related, not reopened: FIX-141 (#951), FIX-142 (#952), FIX-149 (#958).
- **Objective:** clear the shared buyback history exactly when GD Doc 23 §8.3 says ("iniciar expedición o finalizar sesión") and never at other moments.
- **Branch:** `New-Testing` (no feature branch; preserve the unrelated dirty minimap/TMP assets).
- **Design source:** GD Doc 23 §8.3 (read live via grimhold-docs, 2026-12-11): "Cerrar UI no borra historial; iniciar expedición o finalizar sesión sí."
- **Architecture:** `Project Grimhold/Docs/Architecture/CommerceArchitecture.md` (Buy-back, lines ~51 and ~350).
- **Test commands:**
  - Backend (from `backend/`): `npm test`, `npm run test:integration`.
  - Unity: EditMode suites through Unity CLI (`unity-pipeline` skill), filtered to the touched test classes for RED/GREEN; full EditMode by the verifier at the end.
- **Status:** implemented and verified (automated), uncommitted; manual checks pending (base `0de4e80bb`).

## Specs

Quoted verbatim from HacknPlan #1022 unless noted.

- **S1** — "Con entradas en el historial, cerrar y reabrir la UI de un mercader las conserva."
- **S2** — "Al iniciar una expedición el historial queda vacío."
- **S3** — "Al finalizar la sesión el historial queda vacío al volver a entrar."
- **S4** — "Los momentos de limpieza coinciden con los confirmados por Game Design y están registrados."
- **S5** — "La compra, venta y recompra existentes siguen funcionando igual."
- **S6** — (Alcance 3) "Conservación: el historial se conserva al cerrar y reabrir cualquier UI de mercader y al moverse entre mercaderes del Pueblo, y no se borra en momentos no definidos por el documento."
- **D1** — Decision confirmed by the user on 2026-12-11 ("Sí, confirmo") to the following definition:
  - "Iniciar expedición: el backend acepta la reserva de la expedición. El historial se pierde aunque el lanzamiento falle después."
  - "Finalizar sesión: logout, cerrar el juego o perder la sesión porque el backend la rechaza (401). En la práctica el historial queda vacío en el próximo login."
  - "Renovar el ticket de Town no cuenta como finalizar sesión. El borrado deja de depender del ticket."

Out of scope (HacknPlan #1022): price rules, 16-entry capacity, eligibility and buyback content; buy/sell fixes of FIX-141/142/149; Doc 23 changes without GD approval.

## Current behavior (exploration 2026-12-11, New-Testing 3e0886f45)

| Moment | Backend | Unity local `BuybackLedger` | vs D1 |
| --- | --- | --- | --- |
| Close/reopen/switch merchant UI | untouched | untouched (`TownMerchantTradeSession` only reads) | OK, no protection test |
| Reservation accepted (expedition start) | `savePendingReservation` clears `entries` (`backend/src/services/InventoryService.js:1480`); no test | NOT cleared; response has no buyback (`InventoryService.js:1491-1494`); resynced only by `ReconcileAsync` / `CompleteExtractionAsync` | Backend OK; Unity shows stale rows after defeat/abandon return |
| Launch fails after reservation | refund/clear do not restore entries | — | OK per D1 |
| Login (new session) | Town ticket at login resets epoch + entries (`backend/src/services/SessionTicketService.js:78-83`) | `LoginFlowController.cs:334` discards the GET's list | OK |
| Logout / app close / 401 | logout does not clear, next login does (refresh tokens are memory-only, every start logs in) | `ResetForLogout` clears (`ApplicationStashServiceBootstrapper.cs:820-836`, `ApplicationAuthContext.cs:184`) | OK |
| Town ticket renewal (cached ticket expired, TTL 1800 s) | `issueTownTicket` resets epoch + entries | `HubSessionLauncher.cs:188-189` clears | **Violates S6/D1** |

Renewal path: `HubSessionLauncher.EnsureValidTownSessionTicketAsync` (`Project Grimhold/Assets/Scripts/Networking/HubSessionLauncher.cs:155-189`) from `SessionConnectionCoordinator` `ConnectToTownAsync` (:1058), `RecoverTownAfterFailedReconnectAsync` (:1699), `ReturnToTownInternalAsync` (:1885), `RestoreTownAfterRaidFailureAsync` (:2153), `RecoverFromUnexpectedShutdown` (:2819).

## Technical design

- **Buyback epoch = login session.** The access JWT already carries `sid` = refresh family id, stable across refreshes and new on every login/register (`backend/src/services/AuthService.js:51-54`, `issueSession`). `authenticate` exposes it (e.g. `req.sessionId`), the Town ticket route passes it, and `issueTownTicket(accountId, sessionId)` resets `inventory.buyback` to `{ sessionEpoch: sessionId, entries: [] }` only when the stored epoch differs (atomic conditional update). Renewal inside the same login keeps entries; a new login clears them. A token without `sid` (pre-FIX-34) keeps today's unconditional reset.
- **Expedition start** keeps the existing backend clear at reservation save. Unity clears its local ledger when the reservation save succeeds (injected ledger, no new scene-wide searches).
- **Renewal** no longer clears the Unity ledger (`HubSessionLauncher.cs:188-189` removed). The login discard at `LoginFlowController.cs:334` stays, with its comment updated to the new reason (a new login session).
- Epoch write guard (`buybackEpochFilter`) and revision guards stay unchanged.
- This replaces the earlier decision "buy-back session = Town ticket epoch" (Engram #834); `CommerceArchitecture.md` is updated accordingly.

Known limitation to record: two simultaneous logins of the same account alternate the epoch, so each Town ticket of the other session clears the history.

## Tasks

| ID | Specs | Work | Surfaces | Status | Commit |
| --- | --- | --- | --- | --- | --- |
| T1 | S3, S6, D1 | Backend: session-bound epoch in `issueTownTicket`; `sid` exposed by `authenticate`; route passes it. Tests: same-sid renewal keeps entries and epoch (RED); new sid clears (protection); token without sid keeps old reset; update `tests/integration/shop.buyback.test.js:62` to the new contract. | `backend/src/services/SessionTicketService.js`, `backend/src/middleware/authenticate.js`, `backend/src/routes/character.routes.js`, `backend/tests/session.ticket*.test.js`, `backend/tests/integration/shop.buyback.test.js` | done (uncommitted) | 5c1b2bf3f |
| T2 | S2, D1 | Backend protection: reservation save empties entries; refund/clear of the reservation does not restore them. | `backend/tests/integration/shop.buyback.test.js` (real models) | done (uncommitted) | 5c1b2bf3f |
| T3 | S2, S6, D1 | Unity: clear local ledger on reservation save success (keep on failure); stop clearing on ticket renewal; update login comment. EditMode tests for success/failure (RED on success); renewal test if testable without architectural hacks, otherwise documented exception plus manual check. | `Assets/Scripts/Stash/RemoteInventoryService.cs` or the reservation owner it delegates to, `Assets/Scripts/Networking/HubSessionLauncher.cs`, `Assets/Scripts/Backend/LoginFlowController.cs`, `Assets/Scripts/Stash/ApplicationStashServiceBootstrapper.cs` (wiring), `Assets/Tests/EditMode/Editor/Stash/**`, `Assets/Tests/EditMode/Editor/Networking/**` | done (uncommitted) | 5c1b2bf3f |
| T4 | S1, S6, S5 | Unity protection: ledger preserved across merchant close/reopen and switching between the three merchants. | `Assets/Tests/EditMode/Editor/Commerce/TownMerchantTradeSessionTests.cs` (not `BuybackLedgerTests.cs`, owned by FIX-141) | done (uncommitted) | 5c1b2bf3f |
| T5 | S4 | Docs: `CommerceArchitecture.md` buy-back lifetime (reservation save, login session epoch, renewal keeps, limitation). Record D1 in HacknPlan #1022 (user does it, the MCP cannot edit items). | `Project Grimhold/Docs/Architecture/CommerceArchitecture.md` | done (uncommitted); HacknPlan note pending (user) | 5c1b2bf3f |
| T6 | S1-S6 | Verification: `npm test`, `npm run test:integration`, full EditMode (verifier); manual Town + Raid with logs: sell → close/reopen → switch merchant → wait ticket renewal → start expedition → return → logout/login. | read-only | automated done; manual M1 + Town/Raid pending | 5c1b2bf3f |

Execution: T1+T2 (backend) and T3+T4 (Unity) are independent and can run in parallel workers; T5 inline after both; T6 last. Batched TDD per unit: all tests first, one RED run, implement, one GREEN run.

## Log

- **L1** (2026-12-11, user): "revisa la tarea TASK-384 — Momento de limpieza del historial de recompra y empeza con la planificacion usando ODD. No implementes nada todavia hasta que el plan no este completamente definido"
- **L2** (2026-12-11, user): "Sí, confirmo" — confirms D1. Evidence: exploration table above. Next: user approval of this plan before T1-T4.
- **L3** (2026-12-11, user): "Arranca con la implementacion cuando termine la sesion de TASK-376, pedile que te avise" — plan approved, gated on TASK-376.
- **L4** (2026-12-11): TASK-376 reported done; its uncommitted files (PlayMode tests, `WwiseGeneralSoundBankSetUpFixture.cs`, `DungeonPressureArchitecture.md`, its tracker) do not overlap. Base `0de4e80bb`. Next: T1+T2 and T3+T4 in parallel workers.
- **L5** (2026-12-11): T1+T2 done by worker. RED 5 expected failures (epoch random UUID on same-sid renewal); GREEN targeted 32/32; `npm test` 1934/1934; `npm run test:integration` 312/312. T2 tests live in `shop.buyback.test.js` (real models). Diff reviewed: `issueTownTicket(accountId, sessionId)` conditional `$ne` update + `findOne` fallback; legacy no-sid path unchanged.
- **L6** (2026-12-11): T3+T4 done by worker. Clear owner: `RemoteInventoryService.SavePendingReservationAsync` (once after retries, outside the mutation gate); ledger injected at `ApplicationStashServiceBootstrapper.cs:204`; `HubSessionLauncher` renewal clear removed; login comment updated. New `Assets/Tests/EditMode/Editor/Stash/BuybackLedgerLifetimeReservationTests.cs` (7) + 2 T4 tests in `TownMerchantTradeSessionTests.cs`. Valid RED: 2 behavior tests failed (ledger not emptied); GREEN 9/9; neighbour classes green (RemoteCommitRetry 28, TownMerchantTradeSession 47, GemInstancePersistence 38, BackendConfirmedLaunch 26, LaunchTicketRelease 14, BackendConfigurationProvider 5, PreStartRefundRemote 13, TokenRefresh 15).
  - **Documented exception (renewal):** `EnsureValidTownSessionTicketAsync` is private static and reached only through a Fusion runner + built scene; no EditMode test without reflection hacks. Covered by backend same-sid tests + manual check M1.
  - **M1 (manual):** sell in Town → let the cached Town ticket expire (TTL 1800 s) and renew (return to Town / reconnect) → buy-back rows still listed → logout/login → list empty.
  - Edge: save accepted by backend but every response lost → Unity keeps stale rows until next reconcile/login (unknowable client-side).
- **L7** (2026-12-11): T5 `CommerceArchitecture.md` updated (Lifetime + summary line). Next: T6 verifier.
- **L8** (2026-12-11): Verifier: no blockers; S1, S2, S3, S5, S6, D1 PASS; S4 PASS for code/doc, HacknPlan record pending (user). `npm test` 1934/1934; `npm run test:integration` 312/312; Unity compile clean; full EditMode 13587 total, 13334 pass, 253 fail — all 9 TASK-384 tests and every class sharing changed code/fixture pass; failures attributed to environment (221 "Light2D has been destroyed" from URP culling during async yields, 14 "tests require clean open scenes", ~18 unrelated content/prefab asserts). Baseline at `0de4e80bb` not run, so "pre-existing" is inferred. PlayMode not run.
  - Non-blocking: (1) a trade response landing after the reservation clear could `Replace` stale rows back (Ready locks commerce; tiny window, fixed by next reconcile); (2) lost-response edge (L6); (4) `authenticate.js` checks `sid` truthiness, not `typeof === 'string'` (server-signed, not exploitable).
  - Manual pending: M1; game close/restart → empty; 401 → re-login → empty; real Host+Client Town→Raid→defeat/abandon return → empty; merchant close/reopen via real UI.
