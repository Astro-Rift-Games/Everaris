# TASK-362 — Gemas elementales sin fusión y de tamaño único (Doc 25)

HacknPlan #1033 (parent US-93 #966), Sprint 21. Branch `New-Testing` (no new branch requested; unrelated dirty Minimap assets are left untouched). Delivery: commits need explicit user authorization.
Test commands: Unity EditMode through unity-pipeline (Unity Test Framework); backend `npm test` and `npm run test:integration` from `backend/`.

## Specs (HacknPlan acceptance criteria, verbatim)

- S1 "Las cuatro gemas elementales existen en un único tamaño con ObjectValue 180, compra 750 y venta 225, sin diferencia entre elementos."
- S2 "Intentar fusionar gemas elementales se rechaza sin consumir gemas ni Oro y sin cambiar el inventario; la fusión de convencionales conserva sus costos de 50, 150 y 350 Oro."
- S3 "Una gema elemental generada no tiene tamaño variable y los 4 tipos se eligen con la misma probabilidad."
- S4 "Las gemas elementales siguen sin poder engarzarse."
- S5 "La decisión de migración queda registrada y, una vez aplicada, es idempotente y deja los perfiles existentes válidos."

Design sources (Doc 25, modified 2026-12-06 13:15, read live):
- §2: "Gemas elementales (4): Fuego, Hielo, Electricidad y Tóxico. Tamaño único, sin niveles ni efectos secundarios. No se fusionan ni se engarzan: se consumen para imbución."
- §4: "Elementales y especiales tienen tamaño único y no realizan tirada de tamaño. Dentro de cada categoría, la gema específica se selecciona uniformemente (9 / 4 / 3 tipos respectivamente)."
- §5: "Las gemas elementales y especiales no admiten fusión."
- §13: "Gemas elementales de tamaño único: ObjectValue fijo de 180 por unidad, independiente del elemento. Compra: 750 Oro; venta: 225 Oro. [...] No se aplican los valores anteriores por tamaño."

Out of scope (HacknPlan): family split per source (TASK-364), Arcanist rotation and stock (TASK-365), imbuing rules and costs (TASK-363), gem icons (ART-48), final balance (Doc 25 §14).

## Plan defaults (orchestrator)

- Surviving definition: `GEM_<TYPE>_GEM` (already 750/225/180; GEM-size instances need no conversion). Removed: `GEM_<TYPE>_{FRAGMENT,SHARD,PERFECT}` for FIRE, ICE, LIGHTNING, TOXIC (55 → 43 definitions).
- Forced consequences of the catalog cut (not new scope):
  - Backend permanent gem offers skip elementals (otherwise `CommerceRotationService` builds offers for removed ids). Overlaps TASK-365 scope 2.
  - Mission rewards `missionCatalog.js:69,104` (elemental SHARD/FRAGMENT) move to the single size.
  - Imbuing keyed by gem size (Unity `GemImbuingRules.GetLevel`, backend `gemImbuing.js`) keeps compiling; every elemental now resolves to the GEM-size row. Redesign belongs to TASK-363.
  - Unity GemDefinition/LootDefinition assets of removed ids deleted after a GUID reference check; catalogs updated through Unity CLI.
  - Wire-contract fixtures updated.

## Tasks

| ID | Specs | Status | Commit |
| --- | --- | --- | --- |
| T1 | S2 | done, uncommitted — fusion rejects elementals (Unity + backend + player text) | |
| T2 | S3 | done, uncommitted — elemental loot/rewards without size roll | |
| T3 | S1, S4 | done, uncommitted — catalog 55 → 43 (Unity rules/assets, backend catalog/economy/fixtures) | |
| T4 | S5 | done, uncommitted — backend migration deleting elemental FRAGMENT/SHARD/PERFECT instances (L3); Unity tolerates no stale ids | |

## Log

- L1 (2026-12-09, user): "revisa la tarea con el titulo TASK-362 — Gemas elementales sin fusión y de tamaño único (Doc 25) y empeza la implementacion siguiendo ODD"
- L2 (2026-12-09): exploration done. Evidence: Unity `GemCatalogRules.cs:10` (55), `:144-151` ladder for elementals; `GemFusionRules.cs:172-176` blocks only Special; `GemLootRules.cs:35-43` size roll for non-Special; backend `shopCatalog.js:101-114`, `GemOperations.js:105-107`, `CommerceRotationService.js:281-283`, `missionCatalog.js:69,104`. Backend stores loot id strings, so removing ids without migration leaves invalid profiles. Blocker: migration decision for existing elemental FRAGMENT/SHARD/PERFECT instances (Inventory, Stash, buyback ledger). Next: ask the owner.
- L3 (2026-12-09, user decision for S5): "borralas, las cuentas creadas son cuentas de testing, lo importante es que no haya errores". Decision: existing elemental FRAGMENT/SHARD/PERFECT instances (Inventory, Stash, buyback ledger and any other stored location) are deleted without compensation by a manual, idempotent backend migration; profiles must load and operate without errors afterwards. T3/T4 unblocked. Next: T1-T4 through two workers (Unity, backend), then one verifier.
- L4 (2026-12-09, backend worker): backend T1-T4 implemented test-first. RED then GREEN per behavior: fusion guard (`inventory.gems.fusion.test.js`, elemental fused to PERFECT / INSUFFICIENT_FUNDS before), catalog 43 + values (`gem.catalog.test.js`, `gem.economy.values.test.js`), permanent offers (`gem.shop.catalog.test.js`, TypeError on a removed id before), random elemental reward without size and mission rewards (`gem.rewards.test.js`), migration (`migrate.elemental.single.size.test.js` + integration). Decisions: fusion rejects with the existing 409 `GEM_FUSION_MAX_SIZE` (Unity already maps it as a no-mutation rejection); mission rewards SEM_005/SEM_009 become `{ family: 'elemental', size: 'GEM', amount: 1 }` (Unity ReferenceId must be `elemental:GEM`); no schema bump (deleting the entries restores validity); migration is `backend/scripts/migrate_elemental_single_size.js`. Results: `npm test` 1894/1895 pass (only `mission.catalog.parity.test.js` waits for the Unity mission assets, ReferenceId elemental:GEM; measured against the in-progress Unity working tree), `npm run test:integration` 304/304, `npm run test:concurrency` 53/53.
- L5 (2026-12-09, Unity worker): Unity T1-T3 and the stale local-cache drop are implemented, not committed. RED: 53 failures in the 8 gem rule/loot/asset fixtures before the change. GREEN: the same fixtures 309/309 after it. Filters `Gem Imbue Merchant LootProvenance WeeklyMission RaidLootValue RetiredLootIdsProfileTests`: 2566 passed, 3 failed, all unrelated (GemInstanceBackendTests.SchemaAboveSix_IsRejected failed in the pre-change baseline; RaidLootValueCatalogTests index 80 = UTIL_PORTABLE_LADDER/UTIL_ROPE, absent from RaidLootValueCatalog at HEAD; MerchantShopUIBoundaryTests prefab header). PlayMode GemLootContainerPlayModeTests 2/2. Full EditMode: the Light2D MissingReferenceException failures are shared Editor state and disappear after a domain reload; the remaining failures are non-gem (Catacombs scene/minimap, animation, prefabs, NetworkPlayer word count, StashTransferCoordinator Sort_*, DailyContract weekly claim, schema-14 marker). Assets: 12 GemDefinition + 12 LootDefinition (+ .meta) deleted; their GUIDs were referenced only by LootDefinitionCatalog (12 lines) and RaidLootValueCatalog (24 lines), both cleaned through AssetDatabase; Mission_Weekly_05/09 ReferenceId now elemental:GEM. RetiredLootIds also lists the 12 removed ids so a stale local cache drops them (otherwise they survive as unknown content drift and fail RaidLoadoutRules.TryValidate, RaidAdmissionData.cs:590, and the backend 422 UNKNOWN_LOOT_ID); remote hydration already skips unknown ids (ApplicationStashServiceBootstrapper.cs:525). backend parity run (mission/gem.fusion/item.instances/shop.catalog): 9/9 pass. Docs still stating 55 gems: ItemInstanceArchitecture.md:777, LootInteractionArchitecture.md:245, backend/README.md:688; LocalPlayerPersistenceArchitecture.md "Retired loot ids" now lists more than `bone`.
- L6 (2026-12-09, verifier + orchestrator): independent verifier: S1-S4 PASS, S5 PARTIAL on two change-caused blockers: `backend/tests/migrate.retired.loot.ids.test.js` mirror test (Unity `RetiredLootIds` now also lists the 12 removed elemental ids) and `tools/dev-grant/grant.test.js` fixtures using `GEM_FIRE_SHARD`. Fixed: the mirror test pins Unity to `RETIRED_LOOT_IDS ∪ REMOVED_ELEMENTAL_GEM_IDS`, the dev-grant fixtures use `GEM_FIRE_GEM`, and stale docs were updated (LootInteractionArchitecture size rule, ItemInstanceArchitecture catalog, LocalPlayerPersistenceArchitecture retired ids, backend README). Re-run: `npm test` 1895/1895; `node --test tools/dev-grant/grant.test.js` 14/14; Unity recompile with no errors; EditMode RetiredLootIds 8/8. Earlier verifier runs: integration 304/304; EditMode Gem 1694/1695, Imbue 476/476, Merchant 349/350, WeeklyMission 7/7, LootProvenance 27/27; PlayMode GemLootContainer 2/2. The remaining Unity failures were classified, by reading the tests and the code they exercise, as pre-existing or environmental (Light2D render loop, dirty scenes); no HEAD baseline was run. `LiberationSans SDF - Fallback.asset` changed as a TMP dynamic-atlas side effect (U+2212); keep it out of the commit. Pending manual checks: migration dry-run and apply on a copied DB, Arcanist in Town, and a Raid with an elemental drop on Host and Client. Deploy order: backend, then the migration, then clients.
- L7 (2026-12-09, user: "corre la migracion", then "Sí, esa base" for the MONGODB_URI of backend/.env): ran scripts/migrate_elemental_single_size.js. Dry-run: 6 characters scanned, 1 planned (loadout: 1 GEM_FIRE_FRAGMENT), 0 aborted, 0 conflicts, 0 stored results. --apply: migrated 1, unchanged 5, exit 0. Second --apply: planned 0, migrated 0, unchanged 6, exit 0 (idempotent). No backup was taken before apply.
