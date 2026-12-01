# ODD Task Tracker: TASK-343 — Catálogo de gemas, identidad por instancia y migración del corte provisional (Doc 25)

HacknPlan #969 (TASK-343), parent US-93 (#966); blocked-by FIX-157 (#968, pending: placeholder values used, see L2).
Branch `feat/task-343-gem-instances` (from `New-Testing` 199f7d675). Sources: GD Doc 25 §2, §3, §3.1, §13; GD Doc 14 §5, §9.1, §14; `Project Grimhold/Docs/Architecture/ItemInstanceArchitecture.md`.
Commits only with explicit user authorization (repository AGENTS.md). Delivery strategy: `ask-on-risk`; forecast well above 400 authored lines, slice boundaries recorded per task.

## Specs

**S1 — Catalog.** HacknPlan acceptance criterion, verbatim: "Cada una de las 55 definiciones del Doc 14 existe con su tipo y tamaño, y los materiales no pueden engarzarse."
Doc 25 §2, verbatim:
- "Gemas convencionales (9): Rapidez, Fortaleza, Protección Física, Protección Mágica, Guardián, Energía, Maná, Agilidad y Concentración."
- "Gemas elementales (4): Fuego, Hielo, Electricidad y Tóxico. No se engarzan: se consumen para imbución."
- "Gemas especiales (3): Estabilidad, Sanación y Recuperación. Únicamente tamaño Gema; no se fusionan a Perfecta."
- "Tamaños de gemas convencionales y elementales: Fragmento → Esquirla → Gema → Perfecta."
- "Materiales: Fragmento Rúnico (desbloqueo de ranuras) y Gema de Afinación (desbloqueo de ranuras); no son gemas engarzables."
Doc 14: "Las gemas son no acumulables (Stackable=false; StackMax=1)." Doc 14 §9.1: `RES_RUNE_FRAGMENT` (StackMax 10, Value 15), `RES_ATTUNEMENT_GEM` (Mejora, StackMax 3, Value 100).
Doc 25 §13 per size (Compra / Venta / ObjectValue): Fragmento 50 / 15 / 20; Esquirla 200 / 60 / 60; Gema 750 / 225 / 180; Perfecta sin secundario "No comprable" / 825 / 540; Gema especial (solo Gema) "No comprable" / 450 / 300.
Technical contract (parent decision): 55 LootDefinitions `GEM_<TYPE>_<SIZE>` each referencing one GemDefinition (type, size; family derived from type). Types: `SWIFTNESS, FORTITUDE, PHYSICAL_PROTECTION, MAGIC_PROTECTION, GUARDIAN, ENERGY, MANA, AGILITY, FOCUS` (conventional), `FIRE, ICE, LIGHTNING, TOXIC` (elemental), `STABILITY, HEALING, RECOVERY` (special, size `GEM` only). Sizes: `FRAGMENT, SHARD, GEM, PERFECT`. Display names in Spanish (e.g. "Fragmento de Rapidez", "Esquirla de Rapidez", "Gema de Rapidez", "Gema Perfecta de Rapidez"). Values per §13 as placeholders, editable in the Inspector; buy prices/listing are TASK-350 (out of scope). Only conventional and special gems are socketable; elemental gems and both materials are rejected by every install path.

**S2 — Non-stackable instances.** Verbatim: "Dos gemas del mismo tipo y tamaño son instancias distintas con identificadores distintos y nunca se apilan."
Doc 25 §3: "Cada gema es una unidad no apilable (Stackable=false; StackMax=1), con ItemDefinition de tipo/tamaño y un InstanceID único." "Cada instancia conserva Origin individual y, cuando corresponda, efecto secundario."
Wire contract (schema v4): gem entry `{ slot, lootId, amount: 1, instance: { instanceId, origin, secondaryEffect? } }`; `instanceId` backend-issued (24 hex, same issuer as equipment); `origin` = `"town"` or `"dungeon"` (map id deferred to the Docs 07/05 Origin contract dependency); `secondaryEffect` optional, only on `PERFECT` size, a conventional or special type different from the primary type. Gem instance ids share the uniqueness check with equipment instances. `receiveItem` never merges gems; each unit takes its own slot.

**S3 — Installed identity.** Verbatim: "Una gema instalada conserva su identidad y Origin al guardar, cargar y extraer."
Doc 25 §3: "Las gemas engarzadas conservan identidad y Origin propios dentro de la instancia de equipamiento." "Cambiar de dueño, transferir, engarzar, equipar, saquear cadáveres o mover entre contenedores no modifica Origin."
Wire contract: socket `gems: [null | { instanceId, lootId, origin, secondaryEffect? }]`. Install request gains `gemInstanceId`; the gem entry must match both `gemLootId` and `gemInstanceId`; the installed socket keeps the same `instanceId`/`origin`. Town/backend preserve identity across save, load, move, stash, equip, sell/buy-back and install. Raid (user decision L3): Raid state keeps carrying catalog indices only; on extraction commit each gem unit (loose or installed) gets a new instance id; Origin is taken from a reserved gem instance of the same lootId the player brought into the Raid (consumed one-to-one), otherwise `"dungeon"`. Provisional until the Origin/XP contract of Docs 07/05.

**S4 — Placeholder migration.** Verbatim: "Un personaje con gemas placeholder apiladas o instaladas queda migrado según GD-27, sin errores de carga."
User decision L2 (FIX-157 pending): configurable mapping table in backend config with placeholder defaults: `RES_RUBY_GEM → GEM_FORTITUDE_FRAGMENT`, `RES_SAPPHIRE_GEM → GEM_MANA_FRAGMENT`; `RES_ATTUNEMENT_GEM` becomes the material — a loose stack stays a material stack, an installed one leaves the socket and returns to the Inventory list as a material unit (lowest free slot, then overflow address, never discarded). Changing the table before running the script is the only edit needed once FIX-157 decides. Legacy `RES_RUBY_GEM` / `RES_SAPPHIRE_GEM` are retired from the Unity and backend catalogs; only the migration knows them.

**S5 — Schema and no loss.** HacknPlan scope 4, verbatim: "Migración de inventarios, Stash y equipamiento existentes según la decisión de GD-27, con versión de esquema y sin duplicar ni perder gemas."
`inventory.inventorySchemaVersion = 4`. Explicit, idempotent one-time script v3 → v4 following `backend/scripts/migrate_item_instances.js`: a gem stack of N becomes N instances (`origin: "town"`, first keeps the slot, rest lowest free slots, then overflow); installed lootId gems become socket instances; covers stash, loadout, preparedEquipment, pendingReservation, buyback entries and stored results; saves with `revision + 1`. Unity local save schema bumps from 15 and older caches stay readable until hydration.

**S6 — Architecture.** HacknPlan scope 5, verbatim: "Actualización de ItemInstanceArchitecture.md o creación de la arquitectura de gemas con el contrato nuevo."

**S7 — Catalog capacity (user decision L4).** Raid catalog index widens from 7 to 8 bits: `RaidLootOriginPackedBuffer.MaximumCatalogEntries` 128 → 256 and the weapon modifiers word uses two 8-bit gem fields (30 bits; upper 2 reserved and zero). Network word-count ceilings re-measured.

**S8 — No gem effects yet (user decision L5).** The flat weapon damage of the placeholder gems is removed; installed gems do not change stats until TASK-345/346.

## Tasks

| ID | Specs | Route | Status | Commit |
| --- | --- | --- | --- | --- |
| T1 | S1, S8 | Unity worker: GemDefinition shape (type/size/family), editor generator for 55 gem assets + catalog registration, materials non-socketable, flat damage removed, legacy defs retired from catalog | done | ea0785a5f |
| T2 | S7 | Unity: 8-bit catalog index in Raid packing and weapon modifiers word (risk item 3/4, own commit) | done (manual Host/Client check pending) | bd2079c66 |
| T3 | S1 | Backend worker: GEM_CATALOG 55 entries (type, size, family, socketable, sellValue, objectValue) + parity with Unity assets | done | 0dfa6b4b1 |
| T4 | S2, S3, S5 | Backend worker: schema v4 gem instances (validators, receiveItem, shop, install by instance, sale, reservation/extraction origin) | done | 0dfa6b4b1 |
| T5 | S4, S5 | Backend worker: v3 → v4 migration script + configurable mapping (risk item 1, own commit) | done | b3a72cdbd |
| T6a | S2, S3, S5 | Unity worker: v4 DTOs, hydration, request JSON and local save codec for gem instances and socket instances | done | 093384d1b |
| T6b | S2, S5 | Unity worker: v4 Town protocol — header 4, widen schema gates (3 → 3|4) in LocalProfileStore, RemoteInventoryService, RemoteShopTransactionService, StashTransferCoordinator, TownUpgradeSession; result builders keep the snapshot schema; gem-instance-aware local remove/shop/sale | pending | — |
| T6c | S3 | Unity worker: install gem by instance (TryInstallGem overload with GemInstance, InstallGemRequest.gemInstanceId, TownGemInstallSession gate, GEM_NOT_SOCKETABLE message) + Raid admission/extraction round-trip check on v4 | pending | — |
| T7 | S6 | Parent: ItemInstanceArchitecture.md gem contract | pending | — |
| T8 | S1-S8 | Independent verification (gentle-ai-verify) + pre-change save load check | pending | — |

## Log

- **L1 (user request, verbatim):** "revisa la tarea con el titulo TASK-343 — Catálogo de gemas, identidad por instancia y migración del corte provisional (Doc 25) y empieza la implementacion con ODD. Hay un conflicto con game design, pero si podemos avanzar con valores placeholders o de alguna otra manera que despues se pueda modificar desde el editor mejor"
- **L2 (user decision, migration):** "Tabla de mapeo configurable (Recomendado)" — RUBY → Fragmento de Fortaleza, SAPPHIRE → Fragmento de Maná, ATTUNEMENT → material; table changed before running the script once FIX-157 decides.
- **L3 (user decision, identity scope):** "Pueblo y backend; Raid sigue el contrato (Recomendado)" — identity across the Raid is a follow-up.
- **L4 (user decision, catalog limit):** "Ampliar a 8 bits (Recomendado)".
- **L5 (user decision, flat damage):** "Sin efecto hasta TASK-345 (Recomendado)".
- **L6 (evidence):** loot catalog holds ~88 entries; `RaidLootOriginPackedBuffer.MaximumCatalogEntries = 128`; backend has no Origin/map in extraction (`ExtractionCommitService.js`); `RaidLootOrigin` is Dungeon/Player participant only; Unity `LocalProfileSnapshot.CurrentSchemaVersion = 15`.
- **L7 (backend worker evidence, T3-T5):** v4 behind new `INVENTORY_GEM_PROTOCOL_GATE` (header 4). Install body adds `gemInstanceId`; new `409 GEM_NOT_SOCKETABLE`; receipt intent adds `gemInstanceId` (v3 shape never replays). Raid boundary stays ID-free (`{lootId, amount:1}`, sockets `[lootId|null]`). Extraction Origin pooled per lootId from the reservation (loose/installed pools, then `"dungeon"`); known limit: same-lootId gems with different Origin may swap Origin. `npm test` 1200/1197 (3 fail: 2 pre-existing ladder/rope parity, 1 `item.instances.parity` waiting for Unity GEM_* loot defs); integration 294/278 (16 = base-commit failures); concurrency 52/52. Attunement sell value kept 70 (Doc 25 §13 lists Venta 75; prices are TASK-350).
- **L8 (parent decision):** an Attunement installed in a weapon held in a buy-back entry is removed from that socket (not returned to Inventory): the sale already paid its value; counted in the migration report. Materials from owned sockets go to loadout (or reservation items when reserved).
- **L9 (Unity worker evidence, T1+T2):** first T1 worker cancelled (session shutdown); resumed. Catalog 140 entries; generator idempotent (rerun 0/0/0), non-overwriting. Gem LootDefinitions live in `Loot/Definitions/` (moved, GUIDs kept). T2: `MaximumCatalogEntries` 256, `KeyBits` 13, gem fields 14-21/22-29, bits 30-31 reserved, max gem index 254. Word counts (before→after): container 1416→1436, enemy 1518→1538, player 1977→1997, pickup 27→27; old pins already stale. EditMode 9352: 9316 pass / 36 fail (pre-existing by isolation, not HEAD-baselined); PlayMode 219/219 on 9 files. Backend parity 1/1 (parent spot check). Side effect: EditMode generator tests (`DirectionalAnimationGenerator` via `CanonicalSlashGeneratorTests`/`DirectionalAnimationGeneratorTests`; minimap regeneration test) rewrite 24 `.anim` (strip `m_Events`) and 2 minimap assets — parent restores after each Unity run; out of TASK-343 scope (follow-up). Cost note: T1+T2 worker run ~90 min; next Unity work split into smaller handoffs.
- **L10 (user decision):** commit T1-T5 in 4 slices before T6 and continue (`commit-slices`). Commits: bd2079c66 (T2), ea0785a5f (T1 + tracker), 0dfa6b4b1 (T3+T4), b3a72cdbd (T5). Not pushed. T6 split into T6a-T6c with tight per-worker check budgets.
- **L11 (T6a worker evidence):** `GemInstance` (InstanceId, `GemOrigin` Town/Dungeon, SecondaryEffect `GemType`) on `StashItem.GemInstance` and `WeaponGemSocket.Instance`; `StashItem.IsUniqueInstance` for equipment and gems; `WeaponGemData` string-or-object socket converter; `secondaryEffect` uses uppercase type tokens; local save schema 16, v15 readable; publish and Raid projections stay id-free. 30/30 new tests; touched fixtures green except PhysicalProfileSlotTests ×3 and ReservationAdmissionMarkerTests ×1 (same set listed pre-existing in L9). Open: Town operations still gated on schema 3 and header 3 (fail-safe; no live v4 doc until header flips) → T6b; install by instance → T6c. Minimap side-effect files rewritten again (not .anim).
- **L12 (user decision):** commit each T6/T7 slice when its checks pass, no push (`commit-each`).
- **L13 (T7 evidence):** ItemInstanceArchitecture.md updated (§1, §2, new §2.1 catalog, §3, §4.5-§4.7, §5, §6.1-§6.3, §7-§10). Contradicted statements in LocalPlayerPersistence, Extraction, PlayerCombat, LootInteraction, RaidInventoryUI and Commerce architecture docs sent to a docs writer. Gap found: Doc 25 §13 "La recompra admite todas las gemas y materiales comerciables previamente vendidos", but loose gems are not buy-back eligible today (eligibility follows the Unity category) — economy follow-up for TASK-350, not TASK-343.
- **L14 (user decision):** Wwise audio-event errors in `.anim` are expected during the Wwise migration; keep restoring them, never commit them. Minimap: make the tests read-only (hash compare or temp folder) and regenerate/commit the two layouts once, as a separate `fix(minimap)` commit (outside TASK-343).
