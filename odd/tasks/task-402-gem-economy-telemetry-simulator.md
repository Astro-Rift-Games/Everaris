# ODD Execution Tracker — TASK-402 (#1079): Telemetría económica de gemas y simulador de balance

- **HacknPlan:** TASK-402 (#1079), no parent story. Related: TASK-297 (#810), GD-26 (#844).
- **Task size:** substantial. Backend only; branch `New-Testing`.
- **Delivery:** commits and pushes need explicit user authorization.
- **Out of scope:** dashboards, definitive price changes, gameplay events, UI/art telemetry.

## Acceptance criteria (quoted from HacknPlan)

- [x] Cada operación de comercio, modificación de gemas, pérdida en derrota y consumo destructivo emite su métrica diferenciada verificable
      en backend sin afectar la latencia ni atomicidad de la transacción.
      (Met for every operation the backend sees. Altar sacrifices are excluded, see Known gaps.)
- [x] El simulador ejecuta los tres escenarios de estrés y genera un reporte determinista reproducible por línea de comandos para análisis
      de balance.

## Sources

- Live Doc 22 §§5, 6, 8, 10, 14 and Doc 25 §§4, 5, 10, 11, 13, 14 (read 2027-01-01).
- `EconomyTelemetryArchitecture.md`: post-commit, fire-and-forget, at-most-once, never read by gameplay.

## Specs

- S1 Socket unlocks have their own Gold sink, `socket_unlock`. It replaces the TASK-344 rule that booked them with the piece.
- S2 `npc_sale` Gold is split by what was sold: gem, upgrade material, rest. The lines add up to the revenue.
- S3 Gem extraction, removal and installation emit one event each, with no Gold line (Doc 22 ECO-09).
- S4 Fusion, imbuing, extraction and removal record `gemsConsumed` and `merchant`.
- S5 `raid_close` breaks `lostValue` into bare equipment, installed gems, loose gems and the rest, plus the number of gems lost.
- S6 Exact aggregation of every metric, tested against real events. Socket events recorded before S1 are reclassified.
- S7 Deterministic simulator: profiles × success scenarios × loot −25/0/+25% × sell/keep, and recovery after consecutive defeats.
- S8 CLI without database or `.env`; same arguments, same bytes.

## Assumptions

- A1 A modified piece that is sold counts as equipment, not as a gem sale, even if it carries gems.
- A2 Upgrade materials are the ones the NPC upgrade tables and the Doc 25 §13 material table name.
- A3 The backend has no loot tables. The loot bundles of the simulator are an assumption built from real items, so price changes do move
  the result. They add up to the Doc 22 §10 figures at today's prices.
- A4 The Doc 22 §10 consumable spend (25 / 70 Gold) is kept as declared; no combination of catalog prices gives 25.
- A5 A player who cannot replace the kit enters with the free training weapon and the Naked odds and loot (Doc 22 §8).

## Known gaps

- Altar sacrifices happen inside the Raid and are never reported to the backend, so they are not measured.
- The backend does not hold the ObjectValue of plain resources, so the simulator does not estimate XP for TASK-297. That calibration needs
  real playtest data by its own acceptance criteria.

## Evidence

- Baseline (before the code): unit 2139/2140, integration 323/323, concurrency 53/53. The failure is `runtime body-parser resolves the patched
  compressed-body parser (>=2.4.0)`: the local `node_modules` has body-parser 2.3.0. Unrelated to this task, not worked around.
- RED: 8 updated telemetry tests and 15 of the 18 new ones failed by behavior (the other 3 check rejections that already held). The simulator
  tests failed on the missing module.
- GREEN: `economy.telemetry.gems.test.js` 18/18, `economy.simulator.test.js` 12/12.
- Final full run: unit 2169/2170 (same body-parser failure), integration 323/323, concurrency 53/53.
- CLI: two default runs gave the same SHA-256. Default markdown run about 1.2 s.
- Latency: events are recorded after the commit and not awaited. No latency benchmark was run.
- Not run: Unity suites (no Unity code changed), GitHub Actions, a real playtest database.
