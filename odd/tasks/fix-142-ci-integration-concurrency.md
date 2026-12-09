# FIX-142 — CI de New-Testing en rojo: integración de compra, venta y recompra y concurrencia de gemas

HacknPlan: FIX-142 (work item 952, Sprint 21). Execution tracker only; HacknPlan owns scope.
Branch: New-Testing (no commit/branch/push/PR without explicit user authorization).
Test commands (from `backend/`): `npm test`, `npm run test:integration`, `npm run test:concurrency`, `npm run test:coverage`.

## Specs

- **S1** (AC): "npm run test:integration y npm run test:concurrency pasan completos."
- **S2** (AC): "El precio de recompra de placeholder_helmet coincide con el Doc 23 y el catálogo."
- **S3** (AC): "El workflow de CI de New-Testing vuelve a verde."
- **S4** (Alcance 1-3): "Identificación del commit que introdujo cada grupo de fallos y de si el precio 128 o el 8 es el correcto según el Doc 23 y el catálogo." / "Corrección de producto o actualización de tests según corresponda, con la justificación registrada." / "Diagnóstico de los 2 fallos de concurrencia de gemas."
- Out of scope (HacknPlan): "Cambios de reglas de comercio no ligados a los fallos."

## Tasks

- [x] T0 — S4 — Bisect and classify every failure (see L2-L5). Commit: —
- [x] T1 — S1, S2 — Update stale integration tests (`inventory.slots`, `inventory.split`, `shop.buyback`, `shop.trade`) to the current catalog, preserving each case's intent. No product change. Commit: —
- [x] T2 — S1 — Full local `npm test`, `test:integration`, `test:concurrency`, `test:coverage`. Commit: —
- [x] T3 — S3 — CI run on New-Testing after the user push. Commit: c0a9454c7

## Classification

| Failure | Class | Root cause |
| --- | --- | --- |
| `inventory.slots.test.js:102` sell/buyback unitPrice 8 vs 128 | Stale test | `5b5770aca` (2026-11-17) set `placeholder_helmet` sellValue 5 → 85; buyback `ceil(1.5 × 85) = 128` |
| `shop.buyback.test.js:26` unitPrice 8 vs 128 | Stale test | Same |
| `shop.trade.test.js` 11 subtests (prices, `RES_WITHERED_BONE` not offered, funds) | Stale test | Same commit removed `RES_WITHERED_BONE` from the buy catalog and repriced helmet/potions |
| `inventory.split.test.js:96` header `'6'` expects 426, gets 400 | Stale test | `490a9117f` (TASK-348, 2026-12-05) made protocol 6 valid; `'6'` no longer means "unknown protocol" |
| Concurrency `item.instances.real.test.js` subtest `sell` (2 = leaf + parent) | Stale test, already fixed | `5b5770aca` gave `arming_sword` sellValue 60, so a winning sale pays 620; the old test asserted 500 unconditionally. Rewritten with a stronger invariant in `0dfa6b4b1` (TASK-343, 2026-12-01); CI Concurrency green since `e4097824b` |

## Log

- **L1** (user, original request, 2026-12-08): "revisa la tarea con el titulo FIX-142 — CI de New-Testing en rojo: 16 fallos de integración en compra, venta y recompra (precio 128 en lugar de 8) y 2 de concurrencia de gemas y empeza la implementacion"
- **L2** (baseline, HEAD `6fae77f7b`): `npm run test:integration` → 303 tests, 285 pass, 18 fail (16 from the ticket + split gate subtest and its parent). `npm run test:concurrency` → 53/53 pass. CI run 48194678830: Unit and Concurrency green, Integration red, Coverage not run.
- **L3** (bisect, archived trees with shared node_modules): `shop.buyback` + `shop.trade` integration at `5b5770aca^` → 39 pass / 0 fail; at `5b5770aca` → 25 pass / 14 fail (`128 !== 8`). Old `item.instances.real.test.js` at `5b5770aca^` → 5/0; at `5b5770aca` → 3 pass / 2 fail (`sell`). `5b5770aca` updated unit tests but not integration tests.
- **L4** (Doc 23 live, modified 2026-12-06): §7 and §8.3 buyback = "ceil(1,5 × Oro realmente pagado al jugador por unidad)"; player sale = OV × 1.0 floor. `tests/commerce.catalog.doc23.test.js:52-53` maps `placeholder_helmet` to the Mago Arcano helmet, OV 85 (Doc 23 §6.2). So sale 85, buy 170, buyback 128 match Doc 23; 8 has no Doc 23 basis. `RES_WITHERED_BONE` is not in any Doc 23 NPC offer list.
- **L5** (coordination): FIX-31 (703, receipt idempotency) and FIX-24 (694, catalog parity) do not reprice `placeholder_helmet`; neither changes this fix.
- **L6** (T1 done, 2026-12-08): updated the four stale integration tests to the current catalog; no `backend/src/` change. `inventory.slots`/`shop.buyback`: buyback `unitPrice` 128 (`ceil(1.5 × 85)`, Doc 23 §8.3) kept as explicit literal, currencies derived from named constants (sell 85). `shop.trade`: purchase item `RES_WITHERED_BONE` → `CON_MANA_FRAGMENT` (buy 16, permanent offer); sums recomputed (sale 85, potion sell 20 / buy 40); `final funds` now buys 3 potions (120 > 85 proceeds) to stay a true INSUFFICIENT_FUNDS; v3 gem case funded with 200 (sword 60 + socket 60 + legacy gem 70 = 190 sale; 200 + 190 − 2×170 = 50) and its buyback assertion changed from `[]` to one `arming_sword` entry at 285 (`ceil(1.5 × 190)`) because the sword is now buyback-eligible. `inventory.split`: unsupported-protocol header `'6'` → `'99'`. Evidence: 4-file run 94/94 pass; `npm run test:integration` 303/303; `npm run test:concurrency` 53/53; `npm test` 1778/1778 (RED was 285/303).
- **L7** (T2, orchestrator rerun, 2026-12-08): `npm run test:integration` → 303/303; `npm run test:concurrency` → 53/53; `npm run test:coverage` → 1778/1778, all files 96.40%% lines (CI has no coverage threshold). Review of the T1 diff: no `backend/src` change; each case keeps its named intent. Note for owner: the v3 gem trade case now asserts an `arming_sword` buyback entry at ceil(1.5 × 190) = 285, which is current product behavior (sword with a socketed legacy gem is buyback-eligible), not a rule this fix introduces.
- **L8** (T3, 2026-12-09): user pushed c0a9454c7 and b1f794e06 to New-Testing. CI Quality Gate run 48208304028 on b1f794e06: success (Backend Suites & Parity Contracts, Secret & Credential Scan, Quality Gate Summary all green), first green run since 2026-11-27. Ran on a push to New-Testing, not on a PR.
