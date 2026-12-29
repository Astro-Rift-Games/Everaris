# US-102 — Trazabilidad de loot por unidad (Doc 07)

HacknPlan US-102 (`#1019`, *In progress*, Sprint 21) and child task TASK-383 (`#1021`, *In progress*, Sprint 21). Execution tracker only: scope and acceptance live in HacknPlan.
Branch: `feat/us-102-loot-traceability` created from `New-Testing` (`ce8255f8f`).
Commits and pushes require explicit user authorization.

## Specs

Quoted verbatim from HacknPlan US-102 (`#1019`) and TASK-383 (`#1021`):

US-102 (`#1019`):
- **S1** — "Cada unidad registra jugador y expedición de adquisición, y jugador y expedición de primera extracción, y esos registros no se sobrescriben (TASK-383)."
- **S2** — "Los registros se conservan en transferencias, stacks, Stash, equipamiento, gemas y recompra (TASK-383)."
- **S3** — "Los objetos existentes siguen siendo válidos tras el cambio (TASK-383)."
- **S4** — "La tarea existe y está vinculada a esta historia."

TASK-383 (`#1021`):
- **S5** — "Una unidad obtenida en la Dungeon registra a su adquirente y su expedición; una comprada en el Pueblo registra Origin=Pueblo."
- **S6** — "Tras una extracción exitosa la unidad registra jugador y expedición de primera extracción; una segunda extracción no cambia esos registros."
- **S7** — "Una unidad transferida a un compañero, movida al Stash y devuelta, o recomprada conserva todos sus registros."
- **S8** — "Un stack con unidades de distinta trazabilidad conserva el registro de cada unidad tras Split y Merge, y la cantidad total no cambia."
- **S9** — "Un reintento de la misma extracción no duplica ni altera los registros."
- **S10** — "Los objetos guardados antes del cambio cargan sin error y el inventario, la extracción y el comercio siguen funcionando igual."

Out of scope (HacknPlan):
- "Cambios a CON_E_005 y CON_E_006 (FIX-104) y a otros contratos."
- "Cálculo de XP por loot extraído y de Valor de Objeto."
- "Interfaz que muestre la trazabilidad al jugador."
- "Cambios a las reglas de comercio y recompra más allá de conservar los registros."

## Decisions (resolved)

- **D1 (Existing items migration — Option A, owner-approved 2026-12-12):** Pre-existing items without origin (equipment, pre-v7 stackables) migrate to `origin: "town"`, `hasBeenExtracted: true`, and unassigned IDs (`""`). Pre-existing v7 stackables with `origin: "dungeon"` + `expeditionId` and v4-v7 gems with `origin: "dungeon"` preserve `origin: "dungeon"`, set `hasBeenExtracted: true`, map `acquisitionRunId = firstExtractionRunId = expeditionId` (`""` for gems), and keep `acquiredByPlayerId`/`firstExtractedByPlayerId` unassigned (`""`).
- **D2 (Mixed stacks, Doc 07 §6):** Schema v8 / Protocol 9 reverses the `FIX-104` S16 non-merge deviation so compatible stackables merge across different traceability using FIFO `lots`, selecting for consume/drop/split/partial-transfer in order: (1) `hasBeenExtracted === true`, (2) `origin === "town" && !hasBeenExtracted`, (3) `origin === "dungeon" && !hasBeenExtracted`, FIFO within each tier.
- **D3 (Canonical PlayerID):** `Character._id` (Unity `ProfileId`, 24-hex).
- **D4 (Raid Host authority):** State Authority owns runner-scoped `RaidLootTraceabilityLedger`; Host Migration fails closed for carried traceability like `_admittedProvenance`.

## Tasks

- [x] **T0** (S4) — Create branch `feat/us-102-loot-traceability`, ODD tracker + Engram mirror, verify baseline `npm test`. Route: inline. (Baseline `npm test`: 2087/2087 pass)
- [x] **T1** (S1, S3, S5, S8, S10) — Backend core: `LootTraceability.js` (6 fields, FIFO lots, Doc 07 §6 priority, validation), Schema v8, Protocol 9 (`INVENTORY_TRACEABILITY_PROTOCOL_GATE`), `Character.js` & `ItemInstances.js` & `InventoryEntries.js` backward-compatible support. Route: inline, TDD. (`loot.traceability.test.js` + parity/protocol tests: 279/279 pass)
- [x] **T2** (S2, S5, S7, S8, S10) — Backend Town operations: `InventoryEntries`, `InventoryService` (Stash↔Loadout, mixed merge/split, shop buy/sell/buyback, equipment, gems), `GemOperations`, `MissionClaimService` delivery bridge. Route: inline, TDD. (`inventory.traceability.test.js` 5/5 + Stage 2 regression batch 236/236 pass)
- [x] **T3** (S1, S2, S5, S6, S7, S9) — Backend Raid boundary: `SessionTicketService` admission traceability, `AuthoritativeExtractionResult` & `RaidResultService` validation, `ExtractionCommitService` raid-wide reservation reconciliation + pre-seal XP-eligibility hook + atomic idempotent first-extraction sealing. Route: inline, TDD. (Stage 3 batch: 63/63 pass)
- [x] **T4** (S3, S10) — Backend migration script `migrate_loot_traceability.js` (v7→v8, Option A, dry-run default) & wire contract fixture `loot-traceability-wire-contract.json` + parity tests. Route: inline, TDD. (`migrate.traceability.test.js` + `loot.traceability.parity.test.js`: 4/4 pass)
- [x] **T5** (S2, S3, S5, S7, S8, S10) — Unity Town: `LootTraceability`, `LootTraceabilityLot`, `LootTraceabilityLotRules`, `StashItem`, `EquipmentInstance`, `GemInstance`, `ProfileInventoryRules` mixed merge/split, `InventoryProtocol = "9"`, `LocalProfileSaveCodec` v21 (v1..v20 compat), `BuybackLedger`, `RemoteInventoryService`, `MissionProgressEngine` compat bridge. Route: inline, TDD EditMode. (`stage5-verify` batch: 384/384 pass, 0 fail)
- [x] **T6** (S1, S2, S5, S6, S7, S8) — Unity Raid runtime: `RaidLootTraceabilityLedger`, admission v8 DTOs/mapper & participant mapping, Dungeon acquisition & Duo Drop→Pickup→Container→Corpse conservation, equip/socket/consume hooks, extraction publish wire enrichment (keeping 2-RPC <= 480 B bound), fail-closed HM reset. Route: inline, TDD EditMode + PlayMode. (`RaidLootTraceabilityLedgerTests` + `WeaponInstanceGenerationDefaultsTests` + `LootProvenanceTests` + `LootTraceability` = 45/45 pass; `RaidLootTraceabilityPlayModeTests` + `DefeatedPlayerLootIntegrationPlayModeTests` = 19/19 pass)
- [x] **T7** (all) — Full backend & Unity regressions, architecture docs update (`LocalPlayerPersistenceArchitecture.md`, `ItemInstanceArchitecture.md`, `LootInteractionArchitecture.md`, `ExtractionArchitecture.md`, `backend/README.md`), manual Duo validation checklist. Route: inline. (`npm test` 2109/2109, `test:integration` 312/312, `test:concurrency` 53/53, `security:scan` 0; Unity EditMode combined 659/659 & PlayMode 19/19 pass)
- [x] **T8** (S1, S2, S7) — Reopened (audit 2026-12-28): units taken by a Duo teammate lose their records when the previous holder closes the raid first (extraction, defeat or loss), because the commit reconciles only against reservations that are still pending. Route: inline, TDD against in-memory MongoDB. (RED 6/8 of `integration/extraction.traceability.closed-raid.test.js`, GREEN 8/8, plus 2 tests for L8; `test:integration` 323/323, `test:concurrency` 53/53, `npm test` 2139/2140 — the failure is `qs.compatibility`, a stale local `body-parser` 2.3.0 that predates the change)
- [ ] **T9** (all) — Manual Duo validation (transfer, holder closes first, teammate extracts) with logs. Pending: not run.

## Log

- **L1** — User request: "revisa la user story con el titulo US-102 — Trazabilidad de loot por unidad (Doc 07) y sus respectivas tareas, diseña el plan de implementacion y sus etapas, para darse por terminada la tarea tienen que cumplirse todos los criterios de aceptacion de cada tarea y de su historia madre."
- **L2** — Exploration (2026-12-12): HacknPlan `#1019` (`US-102`, In progress) has 1 child `#1021` (`TASK-383`, In progress). `New-Testing` already contains `FIX-104` Schema v7 (`origin`, `expeditionId` on stackables with non-merge deviation S16) and `US-95` Protocol 8 / local save v20.
- **L3** — User decision (2026-12-12): "Vamos con la opcion A" (strict fail-closed Option A for existing items migration).
- **L4** — User approval (2026-12-13): "si" — start TDD implementation on `feat/us-102-loot-traceability`.
- **L5** — User authorization (2026-12-28): "Empezar TASK-383" — fix the Duo traceability loss found by the audit of items in Testing. No commit or push authorized.
- **L6** — Design (2026-12-29): the closed reservation stays on the same `Character` document so it is written atomically with the clear; a separate collection or a snapshot at publication would leave a gap. The debug-only `commitExtraction` route records nothing.
- **L7** — Known limitation, unchanged: each commit rebuilds the evidence pool, so two participants could present the same carried record. Item quantities are not affected.
- **L8** — Separate defect found while testing T8: once a defeated Host commits its defeat, `RaidResultService` rejects its later publication for the teammate with `403 HOST_NOT_IN_RAID` (reproduced against in-memory MongoDB): membership accepted only a pending reservation or an extraction receipt. Fixed on user request (2026-12-29, "Corregirlo"): a progression receipt of that raid also proves membership. It has no HacknPlan item.
