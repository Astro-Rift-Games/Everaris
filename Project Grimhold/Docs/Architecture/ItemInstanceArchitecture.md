# Equipment Item Instance Architecture

**Status:** Approved (TASK-283, 2026-11-04); extended by TASK-343 (gems are instances, inventory schema v4) and
TASK-344 (gem sockets on every equipment piece, inventory schema v5, section 4.8), TASK-345 (effects of the nine
conventional gems, section 6.5), TASK-346 (effects of the three special gems, section 6.6) and TASK-347 (gem fusion,
extraction and removal, section 5.3) and TASK-348 (elemental imbuing: inventory schema v6, the Blacksmith operation and the Raid
transport of the imbuing, sections 4.9, 5.4 and 6.4; the combat contract is in `PlayerCombatArchitecture.md`) and TASK-349 (the
Dungeon socket Altar, the second way to unlock sockets, section 6.7) and TASK-350 (gem obtention and economy: the value tables, the instance
value of a gem, the equipment ObjectValue with installed gems and the mission reward rule, sections 2.2, 4.10 and 4.11; the loot sources are in
`LootInteractionArchitecture.md`, the shop in `CommerceArchitecture.md` and the extraction roll in `ExtractionArchitecture.md`).
**Owns:** equipment and gem instance identity, instance data, instance persistence/transport rules, the
gem catalog contract, the conventional and special gem effect contracts, gem Origin, Town gem incrustation and Town gem fusion, extraction and removal. Values marked *provisional* follow the
project rule of placeholder values until balance; Game Design corrections are a separate final step.

Doc 09 §20 defines the conceptual split: a shared **Template** (`LootDefinition` + its functional
definition) and a unique **Instance** that exists in Inventory, Stash, Equipment, the world,
containers or corpses. This document is the technical contract for that split.

---

## 1. Scope

| In scope | Out of scope |
| --- | --- |
| Every equipment item (Weapon, Shield, Helmet, Armor, Gloves, Boots) is an instance | Instances for Resource, Treasure, Consumable, Utility (gems are the exception, below) |
| Weapon modifiers: optional primary/secondary scaling, 0-2 gem sockets (0-4 from schema v5, section 4.8) | Shield modifiers other than gem sockets |
| Armor modifier: `upgradeLevel` 0-3 only (§4.4) | Any other armor modifier |
| Town-only gem incrustation ("Engarzar gema") | Directed secondary of Perfect gems (disabled by configuration, section 5.3); other artisan NPCs (GD-25) |
| NPC equipment upgrades: backend (§5.1, TASK-302) and Unity flow (§5.2, TASK-303) | B/A/S NPC upgrades; armor level carried through the Raid (follow-up) |
| Raid transport of modifiers, extraction re-issue | Server-side Raid registry, signed host results |
| Equipment buy-back keeps the instance (§4.3) | Buy-back redesign (Game Design follow-up) |
| Gems are non-stackable instances with `instanceId` and Origin: 55-definition catalog (43 since TASK-362), identity (loose and installed), Origin, schema v4 and the v3 → v4 migration (TASK-343, sections 2.1 and 4.5 to 4.7) | NPC socket unlock, install into non-weapon pieces and gem compatibility by effect type (TASK-344, sections 4.8, 5.1 and 6.4); the Dungeon Altar unlock (TASK-349, section 6.7) |
| Gem sockets on every equipment piece: maximum per piece, persisted shapes, schema v5 and the v4 → v5 migration (TASK-344, section 4.8) | |
| Gem install by instance (§5) | Effects of a conventional secondary on a Perfect gem (§9) |
| Effects of the nine conventional gems: configurable values, aggregation, caps, runtime application and presentation (TASK-345, §6.5) | Final balance of the values (Doc 25 §14) |
| Effects of the three special gems (Estabilidad, Sanación, Recuperación): configurable values, aggregation, caps, knockback and received-healing application, tooltip lines (TASK-346, §6.6) | Application of Recuperación: no Stamina consumable exists (§9) |
| Gem Origin assigned on extraction commit (section 7); gem values, buy prices and the equipment ObjectValue with installed gems (TASK-350, sections 2.2 and 4.10) | Final balance of gem probabilities and prices (Doc 25 section 14); delivery of gem rewards at the mission Claim (section 4.11) |
| Town gem fusion (Arcanist), extraction (Arcanist) and gem removal (Blacksmith): three backend routes, request addressing (stash/loadout slot or equipped piece), identity, capacity, receipts and replay (TASK-347, section 5.3) | Gem identity carried across the Raid (follow-up, §9) |
| Elemental imbuing (TASK-348, extended to Necklaces in US-95): optional `modifiers.imbue = { element }` (no levels, TASK-363) on non-training weapons (physical or magic), shields, Helmet/Armor/Gloves/Boots, and Necklaces, schema v6 and its migration (section 4.9), the Blacksmith operation (section 5.4), the Raid record bits, admission and extraction (section 6.4); combat in `PlayerCombatArchitecture.md` | Weapon-linked abilities (FIX-163); enemy affinity values (GD-28, FIX-162); ObjectValue weights (FIX-165) |
| Dungeon socket Altar (TASK-349, extended to Necklaces in US-95): the Raid unlock of the sockets the NPCs do not unlock (including the single Collar socket), paid with materials or a sacrificed backpack piece, through the existing unit record and the existing extraction (section 6.7) | Loot generated with pre-unlocked sockets (a Loot Tables parameter); Altar art (ART-48) |

TASK-278 L20/L22 supersedes the `arming_sword` recovery fallback: there is no automatic weapon
grant or auto-equip at Ready/launch (GD Doc 04 §13 / Doc 09 §15). The Trainer provides the chosen
training weapon as a backend-issued instance. Ready requires a valid equipped weapon; training
weapons count, and reservation/admission retain that exact selection and its modifiers. Owned
`arming_sword` remains normal equipment and is never substituted for the selected training weapon.

## 2. Model

```text
EquipmentInstance
  instanceId   backend-issued opaque id (24 lowercase hex, Mongo ObjectId)   Town/backend only
  lootId       immutable Template reference
  modifiers    WeaponInstanceModifiers (weapons) or { upgradeLevel 0..3 } (armor pieces, §4.4);
               absent for shields and plain (+0) armor; from schema v5 also the sockets of section 4.8.
               Unity: EquipmentInstance.Modifiers /
               EquipmentInstance.ArmorUpgradeLevel
                 primary   { attribute, grade E..S } | none
                 secondary { attribute, grade E..S } | none
                 gemSocketCount 0..2                               (0..4 from schema v5, section 4.8)
                 gems[socketCount]  GemInstance | empty            (v3 and Raid: gem lootId | empty)

GemInstance                                                            Town/backend only
  instanceId      backend-issued opaque id, same issuer and id space as equipment
  lootId          immutable Template reference (GEM_<TYPE>_<SIZE>, §2.1)
  origin          town | dungeon (provisional until the Docs 07/05 Origin contract)
  secondaryEffect optional type token (Perfect size only, §2.1)
```

A gem is a loose Inventory/Stash entry or, once installed, the value of a socket. Installing moves
the same `GemInstance` into the socket; `instanceId`, `origin` and `secondaryEffect` never change.

- Validation is `WeaponInstanceModifiers.TryValidate(naturalAttribute)`: primary matches the
  Template natural attribute, secondary requires a primary and uses a different attribute, grades
  are E-S, socket count 0-2 (0-4 from schema v5, section 4.8), and no gem beyond the last socket. An installed gem must be a
  **socketable** catalog gem (`LootDefinition.GemDefinition != null`, family conventional or special,
  §2.1).
- An instance always has quantity 1. Equipment and gem entries never merge, stack or split.
- **Origin rule.** Equipment instances carry no provenance. Only a gem instance carries `origin`
  (`town | dungeon`), a Town/backend field that is part of the instance and never changes on owner
  change, transfer, install, equip, corpse loot or container move. Raid origin buckets
  (`RaidLootOrigin`: Dungeon or a participant) stay Raid-only and never enter stash or backend storage
  (`ExtractionArchitecture.md`, "Raid provenance never enters stash or backend storage"); the only
  bridge is the commit-time assignment of §7. *Exception since schema 7 (owner decision S16, Sprint 21
  FIX-104):* stackable, non-instance entries persist `origin` (`town | dungeon`) and `expeditionId` and
  stacks of different provenance never merge; this reverses the quoted rule for stackables only, see
  [Loot provenance (schema 7)](LocalPlayerPersistenceArchitecture.md#loot-provenance-schema-7). The two values `town | dungeon` are *provisional*
  until the Origin/XP contract of Game Design Docs 07/05 defines the final set (e.g. a map id).
- The instance ID exists only in Town and backend storage. Raid state carries modifiers and catalog
  indices, not IDs (§6), because extraction re-issues IDs (§7). Gem identity across the Raid is a
  follow-up (§9).

### 2.1 Gem catalog

43 `LootDefinition`s `GEM_<TYPE>_<SIZE>` (55 until TASK-362), each referencing one `GemDefinition` (type, size; family is
derived from the type). Gems are non-stackable (`Stackable = false`, `StackMax = 1`; Doc 14, Doc 25 §3).
Display names are Spanish ("Fragmento de Rapidez", "Gema Perfecta de Rapidez").

| Family | Types | Sizes | Socketable |
| --- | --- | --- | --- |
| Conventional (9) | `SWIFTNESS FORTITUDE PHYSICAL_PROTECTION MAGIC_PROTECTION GUARDIAN ENERGY MANA AGILITY FOCUS` | `FRAGMENT SHARD GEM PERFECT` | Yes |
| Elemental (4) | `FIRE ICE LIGHTNING TOXIC` | `GEM` only (TASK-362, Doc 25 §2) | **No**: consumed for imbuement |
| Special (3) | `STABILITY HEALING RECOVERY` | `GEM` only | Yes |

9×4 + 4 + 3 = 43. Rules:

- Elemental gems have a single size (TASK-362, Doc 25 §2, §4, §5 and §13): they never fuse (`GEM_FUSION_MAX_SIZE`, like special gems), loot and rewards roll no size for them, and their value is fixed (buy 750, sell 225, ObjectValue 180). Their former `FRAGMENT`, `SHARD` and `PERFECT` ids are retired: stored copies are deleted without compensation by `backend/scripts/migrate_elemental_single_size.js` and dropped from the local profile by `RetiredLootIds` (`LocalPlayerPersistenceArchitecture.md`, "Retired loot ids").

- Only conventional and special gems are socketable. Elemental gems and the materials
  `RES_RUNE_FRAGMENT` (StackMax 10) and `RES_ATTUNEMENT_GEM` (StackMax 3) are rejected by every install
  path (backend `409 GEM_NOT_SOCKETABLE`, §5; Unity install validation). The materials are plain
  stackable items, not gems.
- `secondaryEffect` exists only on `PERFECT` size and names a conventional or special type different
  from the primary type. Special gems exist only as size Gem, so a special gem is never the primary of a
  Perfect gem (Doc 25 §2 and §5); a Perfect conventional gem may carry a special secondary, which acts at 100% (§6.6).
- A secondary is **generated** only when it is compatible with the primary (Doc 25 §5): offensive takes offensive or utility, defensive
  takes defensive or utility, utility takes only utility. `isCompatibleSecondary` in `backend/src/config/gemSockets.js` is the only copy of
  the rule, and loot, fusion and rewards use it. Instance validation does not check it: gems issued before the rule keep their
  incompatible secondary and stay valid.
- `RES_RUBY_GEM` and `RES_SAPPHIRE_GEM` are retired from the Unity and backend catalogs; only the
  v3 → v4 migration knows them (§4.7).
- Values follow Doc 25 section 13 and are **placeholders** tunable in the Inspector (*provisional*); buy prices,
  the instance value of a Perfect with a secondary and the shop listing are TASK-350 (section 2.2, the
  Commerce contract). The sell value and ObjectValue of a gem **without** a secondary:

| Size | Sell value | ObjectValue |
| --- | --- | --- |
| Fragment | 15 | 20 |
| Shard | 60 | 60 |
| Gem | 225 | 180 |
| Perfect | 825 | 540 |
| Special (Gem only) | 450 | 300 |
| Elemental (single size) | 225 | 180 |

- Authoring: the editor menu `Grimhold/Loot/Generate Gem Catalog` creates the missing gem assets and
  catalog entries idempotently and never overwrites values edited by designers. The backend keeps the
  same 43 ids and values in `GEM_CATALOG` (`{ type, size, family, socketable, sellValue, objectValue }`);
  `item.instances.parity.test.js` keeps both sides aligned.
- Conventional gems carry their effect by type and size in `GemEffectConfig` (§6.5); the `GemDefinition` holds only type and
  size. The three special gems keep their per-gem magnitude in the same asset (§6.6); elemental gems are never socketed: the Blacksmith consumes one to imbue a piece (section 5.4).

### 2.2 Gem and material values (TASK-350, as built)

**Status: as built (TASK-350, Doc 25 section 13).** The tests are written; the independent RED and GREEN run is recorded in
`odd/tasks/task-350-gem-economy.md`. The value of a gem has one source per side and a shared wire fixture that pins both.

**One source per side.**

- *Backend.* `backend/src/config/gemEconomy.js` is the only table: `GEM_VALUES_BY_SIZE`, `PERFECT_SECONDARY_VALUES`, `SPECIAL_GEM_VALUES`,
  `MATERIAL_VALUES` and the lookup `gemValues({ family, size, secondaryCategory })`, pure data with no imports. `shopCatalog.js` builds
  `GEM_CATALOG` and the material sell values from it (`gemBuyPrice(lootId)` is the buy price, `null` when a gem is never bought) and
  `ItemInstances.js` values an instance with it.
- *Unity.* `GemCatalogRules` (`Assets/Scripts/Player/Equipment/`) holds the buy price (`TryGetBuyPrice(type, size)`, `TryGetBuyPrice(id)`),
  sell value and ObjectValue by size of the 43 definitions; `GemEconomyRules` adds the one thing a definition cannot know, the value of a
  Perfect with a secondary effect, and the total of the installed gems. The category of a secondary always comes from
  `GemCatalogRules.GetFamily`, never from a second list. The two gem materials keep their values in their `LootDefinition` assets
  (`RES_RUNE_FRAGMENT` sell 12, ObjectValue 15, `BuyValuePerUnit` 40; `RES_ATTUNEMENT_GEM` sell 75, ObjectValue 100, `BuyValuePerUnit` 0; see below).
- *Parity.* `backend/tests/fixtures/gem-economy-wire-contract.json` (`contract`, `schema`, `gems`, `materials`, `equipment`) lists the buy
  price, sell value and ObjectValue of every gem loot id and secondary category, the two materials, and a set of legal equipment pieces
  with the ObjectValue and the NPC sale price the server computes. The backend test `gem.economy.parity.test.js` pins the published file to the
  production functions, and the Unity EditMode test `GemEconomyWireContractTests` reads the same file and compares every row against
  `GemCatalogRules`, `GemEconomyRules` and the Town preview. A second fixture, `gem-shop-wire-contract.json`, pins the shop state of
  the Arcanist (`gem.shop.parity.test.js`, the Unity `GemShopStateTests`; see `CommerceArchitecture.md`, Gem commerce).

**Values (Doc 25 section 13, *provisional* until Doc 25 section 14).**

| Item | Buy | Sell | ObjectValue |
| --- | --- | --- | --- |
| Fragmento, conventional or elemental | 50 | 15 | 20 |
| Esquirla | 200 | 60 | 60 |
| Gema | 750 | 225 | 180 |
| Perfecta without a secondary | never | 825 | 540 |
| Perfecta with a conventional secondary | never from the shop | 1,050 | 675 |
| Perfecta with a special secondary | never from the shop | 1,300 | 840 |
| Special gem (size Gema only) | never | 450 | 300 |
| `RES_RUNE_FRAGMENT` | 40 (permanent unlimited General offer, non-gem route) | 12 | 15 |
| `RES_ATTUNEMENT_GEM` | never | 75 | 100 |

A buy price is not an offer: which gems a merchant sells, and with what stock, is the catalog of `CommerceArchitecture.md`. Only
Fragmento, Esquirla and Gema of the 13 conventional and elemental types can be offered.

**Instance value of a gem.** The value of one gem instance is its row by size and, for a Perfect only, the category of its secondary effect
(`ItemInstances.gemSellValue(lootId, instance)` and `gemObjectValue(lootId, instance)`; Unity `GemEconomyRules.TryGetSellValue` and
`TryGetObjectValue`). A secondary effect on any other size, or one that is not a conventional or special type, adds nothing. Telemetry values a
carried gem with the same function (`EconomyTelemetry`). A legacy v3 gem string that is not a catalog id keeps the flat value the v3
backend gave it (`LEGACY_GEM_SELL_VALUE`, not in the fixture); those documents are migrated before any Town operation.

**Raid-record limit.** A Raid unit record stores an installed gem only as a catalog index, with no instance and therefore no secondary effect
(section 6.4). A Perfect with a secondary effect therefore counts by its size in a Raid record (540), while the Town counts it by its
instance (675 or 840). This is a consequence of the Raid transport, not a second rule; it is documented on
`NpcUpgradeRules.TryGetInstanceObjectValue` and pinned by a Unity test.

## 3. Ownership

| Concern | Owner |
| --- | --- |
| Issuing instance IDs (equipment and gems) | Backend only: purchase, migration, fallback, extraction commit |
| Durable instance data | Backend `Character.inventory` (stash, loadout, preparedEquipment, pendingReservation) |
| Local cache of the aggregate | `LocalProfileStore` / save codec (never an ID issuer) |
| Raid modifiers | Fusion state owned by the existing Raid owners (`PlayerLootReceiver`, equipment controller, pickups, containers, corpses) |
| Gem catalog values (type, size, sell/object value) | Unity `GemDefinition` / `LootDefinition` (Inspector-tunable placeholders); backend `GEM_CATALOG` mirrors them (parity test) |
| Conventional gem effect values and caps | Unity `GemEffectConfig` asset (`Assets/Scriptable Objects/GemEffectConfig.asset`), read through `GemEffectTable` (§6.5). Special gem per-gem values and caps: the same asset and table (§6.6) |
| Gem Origin | Backend issues and stores it; Unity only caches it. Raid never owns it |

## 4. Backend persistence

### 4.1 Schema v3

> Schema v4 (TASK-343) turns gems into instances and replaces the v3 socket shape; §4.5-§4.7 override
> the gem parts of this section. Equipment rules below are unchanged.

`inventory.inventorySchemaVersion = 3` gates the instance format; the existing v1/v2 gate rules
apply unchanged otherwise. Rollout uses a separate cutover flag, `INVENTORY_INSTANCE_PROTOCOL_GATE`
(default false): when true the backend requires inventory protocol header `3` and schema `3`, and
older clients receive the existing upgrade/migration error codes; when false the v2 gate behaves as
today while letting v3 documents pass its schema check. The header is a minimum version: the v2 gate
accepts `2` or `3`. Instance-capable Unity clients always send `3` and select v2 or v3 behavior from
the character's `inventorySchemaVersion`, so they need no protocol discovery before hydration.

Wire representation: `attribute` is a lowercase name (`vitality`, `resistance`, `strength`,
`dexterity`, `intelligence`, `luck`), matching the backend progression convention; `grade` is
`E`..`S`. Unity maps them to its enums.

```text
item            { slot, lootId, amount, instance? }
instance        { instanceId, modifiers? }
modifiers       { primary?: {attribute, grade}, secondary?: {attribute, grade},
                  gemSocketCount, gems: [lootId | null] }
preparedEquipment.<slot>   null | { lootId, instance }      (v2: lootId string)
pendingReservation.items   item[] (instances preserved per entry)
```

- Equipment category ⇔ `instance` present ⇔ `amount == 1`. Validators reject any other shape
  (`INVALID_INVENTORY`). In v4 the same holds for gems (§4.5).
- `receiveItem` never merges equipment; each unit takes the lowest free slot under the existing
  capacity/overflow rules (loadout 30, stash 60).

### 4.2 Migration v2 → v3

An explicit one-time script, following `scripts/migrate_inventory_slots.js`:

- Each equipment stack with `amount = N` becomes N entries with new IDs: the first keeps the
  original slot, the rest take the lowest free slots, then overflow addresses (`slot >= capacity`,
  reducing-only) when the list is full. Nothing is discarded.
- Each `preparedEquipment` lootId becomes `{ lootId, instance }` with a new ID.
- `pendingReservation` is migrated the same way.
- Stored extraction results stay ID-free (§7): equipment stacks become amount-1 entries and
  prepared-equipment slots become `null | { lootId, modifiers? }`; the commit issues fresh IDs for
  both result items and prepared equipment.
- Plain instances follow §4.4. The script is idempotent per character and saves with
  `revision + 1`, like the v2 migration.

### 4.3 Operations

| Operation | v3 rule |
| --- | --- |
| Move / order | Unchanged addressing; equipment moves as one entry with its instance |
| Split | Equipment rejects `409 INSTANCE_NOT_SPLITTABLE` |
| Equip / unequip | The entry (with its instance) moves between the list and `preparedEquipment`; equip requires `instanceId` |
| Buy | Each purchased equipment unit is a new plain instance |
| Sell | Every equipment instance is sellable, even for 0; unit price = the total ObjectValue of the instance, installed gems included at 100% (TASK-350, section 4.10; before it the sell value of each installed gem was added on top). Implemented in TASK-302 (`applyShopSale`). Loose gems: section 4.6. |
| Buy-back | Doc 23 §8.3 shared buyback applies to equipment: the entry keeps its instance; price = `ceil(received × 1.5)` (see "Equipment price" below) |
| Reservation / admission | Reserved entries keep their instances in `pendingReservation` and the admission snapshot |
| Gem incrustation | §5 |
| NPC upgrade | §5.1 |

**Equipment price (TASK-302, Doc 23 §7/§9.3).** Doc 23 §7: "Jugador vende al NPC | ObjectValue × 1,0 | floor";
"Jugador recompra su objeto | Oro efectivamente recibido al vender × 1,5 | ceil"; "El ObjectValue de la
instancia incluye sus modificaciones y gemas conforme a GD-09; no se recalcula retroactivamente el precio
de una recompra ya registrada." ObjectValue of an instance (`ItemUpgrades.objectValue`) is:

| Component | Bonus |
| --- | --- |
| Template value | `sellValue` of the Template |
| Weapon primary scaling | E +20, D +35, C +50 (cumulative from the base, replacing the previous grade's bonus) |
| First gem socket | +60 |
| Armor `upgradeLevel` | +1 → +15, +2 → +35, +3 → +60 (cumulative, replacing the previous level's bonus) |
| Imbuing (TASK-348, TASK-363) | A fixed 180 for any element; replacing it never accumulates (section 4.9) |
| Installed gems (TASK-350) | Each gem at 100% of its instance ObjectValue (section 4.10) |

Since TASK-350 the sale unit price is this total and adds nothing on top: installed gems are counted once, inside the ObjectValue, not
again by their sell value (a v3 document that was never migrated keeps the legacy flat 70 per gem inside the total, section 2.2).
Example without gems: a MagicSword with base 125,
primary scaling C and one socket is worth 125 + 50 + 60 = 235. Buy-back is frozen at
`ceil(received × 1.5)` of the gold actually paid at sale and is not recomputed afterwards.
Bonuses for B/A/S scaling and for a second socket are GD-09 and are not defined yet; they add 0.

### 4.4 Plain instances

A plain instance (purchase, migration, fallback) has no gems and no sockets. Its primary scaling is
the grade equal to the Template's legacy `WeaponOffensiveScaling` coefficient; a zero coefficient
means no scaling. All current weapon Templates have coefficient 0, so plain weapons keep their
current damage. Shields carry no modifiers.

Armor pieces (Helmet, Armor, Gloves, Boots) may carry `modifiers: { upgradeLevel: 0..3 }` and no other
key; an absent `modifiers` means +0, so plain armor and existing instances stay valid (`validModifiers`
rejects any other key or an out-of-range, non-integer level). Final defense is computed by Unity from
the `ArmorDefinition` base values (Doc 23 §9.2): `floor(base × (1 + 0.05 / 0.10 / 0.15))` for +1/+2/+3.
The bonus is cumulative over the base (not compounded) and applies to physical and magical defense
separately. The backend owns the level and the formula (`ItemUpgrades.upgradedDefense`); the base
defense lives only in Unity.

### 4.5 Schema v4: gem instances (TASK-343)

`inventory.inventorySchemaVersion = 4` gates gem instances. Rollout uses `INVENTORY_GEM_PROTOCOL_GATE`
(default false): when true the backend requires inventory protocol header **4** and a v4 document;
older clients get `426 CLIENT_UPGRADE_REQUIRED` and a v3 document gets
`409 INVENTORY_MIGRATION_REQUIRED`. With only the instance gate on, header `3` or `4` and v3 or v4
documents are accepted (new characters stay v3); with the v2 gate, `2`, `3` or `4`. A v3 document that
is not migrated stays readable (legacy gems as strings) while the gem gate is off.

```text
gem entry   { slot, lootId, amount: 1, instance: { instanceId, origin, secondaryEffect? } }
socket      modifiers.gems: [ null | { instanceId, lootId, origin, secondaryEffect? } ]
```

- `instanceId`: 24 lowercase hex issued only by the backend, same issuer and **same id space** as
  equipment. Uniqueness is validated across stash, loadout, prepared equipment, reservation and
  installed gems (`400 INVALID_INVENTORY` on a repeat).
- `origin` is `"town"` or `"dungeon"` (*provisional*, §2). `secondaryEffect` follows §2.1.
- A gem entry always has `amount = 1` and an `instance`; the Raid boundary stays ID-free (§7).
- v4 does not change equipment, upgrades or prices: `/inventory/upgrades` and the other instance
  routes behave the same on v3 and v4.

### 4.6 Gem operations (v4)

| Operation | Rule |
| --- | --- |
| `receiveItem` | Never merges gems. Each unit takes the lowest free slot under the existing capacity/overflow rules and gets a new id with `origin: "town"` from every Town source |
| Move / swap / order / transfer-all / equip / reservation | Keep `instanceId` and `origin` |
| Split | `409 INSTANCE_NOT_SPLITTABLE` |
| Sell | A loose gem sells per unit and per line (`sourceSlot`) at its instance sell value, a Perfect by its secondary effect (section 2.2); a piece sells for its total ObjectValue, installed gems included (section 4.10) |
| Buy-back | A sold weapon returns the same instance with its gems (ids and Origin). From schema 4 every loose gem and the two gem materials are buy-back eligible and return with their instance (TASK-350; a Perfect and a special gem can be bought back without being offered) |
| Buy | Only the Arcanist sells gems, from its weekly catalog and only through the trade cart: Fragmento and Esquirla of every conventional and elemental type, and two rotating Gema-size types (TASK-350, `CommerceArchitecture.md`, Gem commerce). A purchased gem is a new instance with Origin `town` |
| Install | §5 |

### 4.7 Migration v3 → v4

An explicit, idempotent one-time script (`backend/scripts/migrate_gem_instances.js`, supports
`--help` and `--dry-run`), following §4.2. Run it **without active traffic**, after backing up
`characters` and `authoritativeextractionresults`, and after v2 → v3; then enable
`INVENTORY_GEM_PROTOCOL_GATE`. It saves with `revision + 1`.

| Rule | Detail |
| --- | --- |
| Placeholder rule | **Deletion without compensation** (Game Design Doc 25 section 2, FIX-157 / GD-27); there is no mapping table. Explicit rule in `src/config/gemMigrationMap.js`: `RES_RUBY_GEM` and `RES_SAPPHIRE_GEM` are deleted everywhere (stacks and sockets); `RES_ATTUNEMENT_GEM` is deleted only when installed in a socket. A loose `RES_ATTUNEMENT_GEM` stack is the definitive Gema de Afinación material (same lootId) and is kept. Equipment, instance ids and unlocked sockets are kept: a deleted gem leaves its socket `null` and `gemSocketCount` does not change; instances cache no derived value, so ObjectValue and sell price are recomputed on read without the gem |
| Stacks | A stack of a placeholder (`RES_RUBY_GEM`, `RES_SAPPHIRE_GEM`) is deleted. A stack of a catalog gem that a v3 document may hold becomes N instances with `origin: "town"`: the first keeps the slot, the rest the lowest free slots, then overflow addresses |
| Installed gems | A placeholder socket becomes `null` (weapon id and `gemSocketCount` intact); an installed catalog gem becomes a socket instance of the same weapon |
| Attunement | A loose stack stays a material stack. An installed one is deleted, never returned to the Inventory list or the reservation; in a stored result its socket becomes `null` and no item is added |
| Buy-back | A line whose lootId is `RES_RUBY_GEM` or `RES_SAPPHIRE_GEM` is removed; a loose `RES_ATTUNEMENT_GEM` line stays. A sold weapon keeps its instance and its frozen `unitPrice`; only its placeholder sockets become `null` |
| Coverage | `stash`, `loadout`, `preparedEquipment`, `pendingReservation`, `buyback.entries` and stored results (which stay ID-free, §7) |
| Count checks | Per lootId, owned units after must equal owned units before minus the deleted placeholders, and the same for the buy-back ledger; the result must pass full v4 validation including id uniqueness. Any mismatch (`COUNT_MISMATCH`) or invalid v3 data aborts that character without writing and without repair |
| Report | Each character line carries `deletedPlaceholders: { owned, buyback, results }`, each `{ lootId: units }` (empty when nothing was deleted; dry-run included); the line's `results` counts the stored result documents rewritten. A stored result whose items are all deleted keeps `items: []`, which validates and commits |
| Idempotence | A migrated character is v4: a rerun reports `ALREADY_V4`, writes nothing and changes neither ids nor `revision` |

### 4.8 Schema v5: gem sockets on every piece (TASK-344)

`inventory.inventorySchemaVersion = 5` lets every equipment piece carry gem sockets up to its maximum in Game Design Doc 25
section 6. A valid v4 document is already a valid v5 document: v5 only widens what the sockets may hold. This delivery persists and
validates the sockets; NPC unlock, install into non-weapon pieces and gem compatibility by effect type are later TASK-344 deliveries
(a v5 document that already holds non-weapon sockets is only stored and validated here).

| Piece | Template category | Maximum | Stored `modifiers` at v5 | With 0 sockets |
| --- | --- | --- | --- | --- |
| Weapon | `Weapon` | 4 | `{ primary?, secondary?, gemSocketCount, gems }`, count 0..4 | unchanged (`gemSocketCount: 0`) |
| Shield | `Shield` | 4 | `{ gemSocketCount, gems }`, count 1..4 | no `modifiers` |
| Chest | `Armor` | 5 | `{ upgradeLevel, gemSocketCount?, gems? }` | both socket fields omitted |
| Gloves | `Gloves` | 2 | same as Chest | both omitted |
| Helmet | `Helmet` | 1 | same as Chest | both omitted |
| Boots | `Boots` | 2 | same as Chest | both omitted |

- The maximum and the category to piece-kind mapping (`PIECE_KIND_BY_CATEGORY`) live once in `backend/src/config/gemSockets.js`;
  the validators of `ItemInstances.js` and the Unity side reuse that table.
- `gems.length` equals `gemSocketCount`; each entry is `null` (empty) or a socket of section 4.5. `upgradeLevel` stays 0..3. The two socket
  fields of a Helmet, Armor, Gloves or Boots piece come together with 1..max sockets, or are both omitted: a piece with no sockets has
  one canonical form (no `gemSocketCount`, no `gems`), so an explicit `gemSocketCount: 0` (with `gems: []` or anything else), or either
  field alone, is invalid in the stored and the result shape. A shield never carries `upgradeLevel`.
- `backend/tests/fixtures/socket-wire-contract.json` publishes one table of documents with their expected verdict (generated by
  `backend/tests/item.instances.wire.contract.test.js`); the Unity codec test loads the same table, so a document one side accepts and
  the other cannot load fails a test.
- The Raid result shape is the same with socketable lootIds in `gems` and no ids (sections 6 and 7); `validateResultItems` and
  `validateResultEquipment` take the owner's schema, and without it apply the pre-v5 contract.
- Schema 4 and older are unchanged: a weapon holds at most 2 sockets, armor carries only `{ upgradeLevel }`, and a shield carries no
  modifiers. A document that breaks that is `400 INVALID_INVENTORY`.
- Installed gems of every piece share the one id space of section 4.5 (stash, loadout, prepared equipment, reservation, loose gems).
- Compatibility between a gem and a piece is not a persistence rule: it is enforced when a gem is socketed, never by the validators.

**Gate and rollout.** `INVENTORY_SOCKETS_PROTOCOL_GATE` (default false) requires `INVENTORY_GEM_PROTOCOL_GATE`: v5 implies v4, and
the flag alone changes nothing. When active the backend requires inventory protocol header **5** and a v5 document
(`426 CLIENT_UPGRADE_REQUIRED`, `409 INVENTORY_MIGRATION_REQUIRED`) and new characters are born v5. Lower gates also admit header 5
and v5 documents. Rollout order: (1) deploy the backend with v5 support **before any client or host that sends inventory protocol
header 5**; (2) deploy the clients and hosts able to read v5; (3) run the migration; (4) enable the gate. The order of (1) matters because a
backend without v5 support answers `426 CLIENT_UPGRADE_REQUIRED` to header 5 whenever any inventory gate is on (its accepted header list
ends at 4), so a v5 client shipped first cannot reach the inventory. A backend rollback to a version without v5 support after such
clients have shipped has the same effect, and it also cannot read migrated v5 documents: roll back only together with the clients.

**Migration v4 → v5.** `backend/scripts/migrate_socket_instances.js` (`--help`, `--dry-run`), following section 4.7 without active
traffic and after a backup of `characters`. It validates each v4 inventory and its v5 candidate, then raises the version to 5 with
`revision + 1` in one guarded write; it rewrites no inventory data and no stored result. An invalid v4 aborts that character
unrepaired; v5 and any other version are skipped. Re-running changes nothing.

### 4.9 Schema v6: elemental imbuing (TASK-348)

`inventory.inventorySchemaVersion = 6` adds one optional modifier, `modifiers.imbue = { element }`: the single elemental imbuing
of a piece (Doc 25 section 10). A valid v5 document is a valid v6 document. `INSTANCE_SCHEMA` stays 5; `IMBUE_SCHEMA` (6) and the table
below live in `backend/src/config/gemImbuing.js`, mirrored in Unity `GemImbuingRules` and pinned by `gem.imbuing.parity.test.js`.

- `element` is `FIRE`, `ICE`, `LIGHTNING` or `TOXIC` (the elemental gem type tokens); no `imbue` means not imbued. An imbuing has no
  levels (TASK-363, Doc 25 section 10): the shape before TASK-363, `{ element, level }`, is invalid (see the level-removal migration below).
  The imbuing takes no gem socket and does not change socket compatibility.
- Eligible pieces: weapons that are not training weapons (physical or magic, TASK-363 D2), shields, and Helmet, Armor, Gloves and Boots.
  A training weapon with `imbue`, an unknown element, a `level` or any extra key is `400 INVALID_INVENTORY`; below schema 6 the key is
  rejected too.
- The consumed elemental gem sets the element (the gem type); the elemental gems have one size (TASK-362). Applying or replacing costs a
  fixed 350 Gold:

| Concept | Value |
| --- | --- |
| Gold | 350 |
| Resistance of an imbued shield or armor piece | 15% to its element; `n` active pieces of one element give `1 - 0.85^n`, capped at 75% (Doc 25 section 10) |
| Elemental damage of an imbued weapon | none of its own (TASK-367): the imbuing assigns its element to the whole hit, which the target scales by affinity and resistance before its mitigations; no percent exists in Unity or the backend |
| ObjectValue (provisional, FIX-165) | 180 for the four elements |

| Piece | Canonical stored `modifiers` with an imbuing |
| --- | --- |
| Weapon | `{ primary?, secondary?, gemSocketCount, gems, imbue }` (the weapon keeps declaring its sockets, 0 to 4) |
| Helmet, Armor, Gloves, Boots | `{ upgradeLevel, gemSocketCount?, gems?, imbue }` (`upgradeLevel` stays required; the socket fields come together or are both omitted) |
| Shield with no sockets | exactly `{ imbue }` (`{}` and `gemSocketCount: 0` stay invalid) |
| Shield with sockets | `{ gemSocketCount, gems, imbue }` |

- The Raid result shape is the same, ID-free. `validateResultItems(items, schema)` and `validateResultEquipment(equipment, schema)` accept
  `imbue` only for an owner on schema 6 (without a schema they apply the previous strict contract); `equipmentToResult` and
  `resultEquipmentToInstances` keep it.
- ObjectValue: the instance value of a piece adds a fixed 180 for its imbuing, independent of the element (backend
  `objectValue(lootId, instance)` and its Unity mirror); replacing the imbuing leaves one 180 and never accumulates.
- `backend/tests/fixtures/imbue-wire-contract.json` (62 entries, generated by `item.instances.imbue.test.js`) publishes the documents
  with their verdicts; the backend tests, Unity `ImbueWireContractTests` and `ImbuingAdmissionTransportTests` consume the same table.
- Unity: `InventoryProtocol.Version` was `"6"` for v6 imbue (subsequently `"7"` for v7 provenance, and `"8"` in US-95 for `necklace`, while keeping inventory schema at `7` via `INVENTORY_NECKLACE_PROTOCOL_GATE` with no schema 8 migration). The local save was schema 19 for v6 imbue and is now schema **20** in US-95 (adds `necklace` to prepared equipment and reservations; v19 files load with an empty necklace and re-save as 20); a save at 18 still loads and its
  `{ element, level }` imbuings are read as `{ element }` (the level is dropped, see the level-removal migration below); a save at 17 or
  below loads unchanged and cannot carry `imbue`.

**Gate and rollout.** `INVENTORY_IMBUE_PROTOCOL_GATE` (default false) requires `INVENTORY_SOCKETS_PROTOCOL_GATE`: v6 implies v5, and the
flag alone changes nothing. When active the backend requires inventory protocol header **6** and a v6 document (`426
CLIENT_UPGRADE_REQUIRED`, `409 INVENTORY_MIGRATION_REQUIRED`) and new characters are born v6; lower gates also admit header 6. Rollout
order: (1) deploy the backend with v6 support **before any client or host that sends header 6**; (2) deploy the clients and hosts able
to read v6; (3) run the migration with `--apply`; (4) enable the gate. As in section 4.8, a backend without v6 support answers `426` to
header 6 whenever any inventory gate is on, and a rollback after v6 clients shipped has the same effect, so roll back only together
with the clients. With the gate off `gems/imbue` exists but answers `409 INVENTORY_MIGRATION_REQUIRED` to any character that is not v6.

**Migration v5 to v6.** `backend/scripts/migrate_imbue_instances.js` only raises `inventory.inventorySchemaVersion` from 5 to 6 with
`revision + 1` in one guarded write; it rewrites no inventory data and no stored result. Unlike the earlier migrations it is a **dry
run unless `--apply`** (`--dry-run` with `--apply` is a usage error). It follows section 4.7 (no active traffic, backup of
`characters`); an invalid v5 aborts that character unrepaired, and v6 and other versions are skipped. Re-running changes nothing. The
tables and codes are in `backend/README.md`, "Inventario: imbución elemental v6 (TASK-348)".

**Level removal (TASK-363, S7).** Doc 25 section 10 has no imbuing levels, so the stored shape changed from `{ element, level }` to
`{ element }` **without raising the inventory schema** (schemas 6 and 7 both carry the level-less shape; a bump would need the protocol
header, a new gate and the Unity protocol constants, and TASK-362 set the precedent of a hard cut plus a mandatory migration). Owner
decision D1 (2026-12-10, "Conservar elemento"): a piece that already had an imbuing keeps its element and becomes a 15% resistance and a
fixed 180 ObjectValue; nothing is refunded and no profile becomes invalid. `backend/scripts/migrate_imbue_levels.js` strips the level of
every stored imbuing in `characters` and `authoritativeextractionresults`. It is a dry run unless `--apply`, idempotent, and aborts
unrepaired on an `imbue` that is not exactly `{ element, level 1..4 }`. Until it runs, a stored `{ element, level }` makes the whole
inventory document invalid, so the backend, the Unity clients and hosts that no longer know the level and the migration deploy in one
maintenance window (no active traffic, backup of both collections). Unity upgrades an older local save the same way when it loads it.

### 4.10 Equipment ObjectValue with installed gems (TASK-350, as built)

**Status: as built (TASK-350, Doc 25 section 13).** The tests are written; the independent RED and GREEN run is recorded in
`odd/tasks/task-350-gem-economy.md`.

**Rule.** Doc 25 section 13: the ObjectValue of a piece is its base value plus scalings, sockets, installed gems, imbuing and armor upgrade,
and each installed gem contributes 100% of its own ObjectValue, with no multiplier. `ItemUpgrades.objectValue(lootId, instance)` therefore
adds `ItemInstances.socketedGemObjectValue(gem)` for every installed gem to the terms of section 4.3 (a Perfect by its secondary effect,
section 2.2). The Unity mirror is `NpcUpgradeRules.GetObjectValue(subject)` over `NpcUpgradeSubject.InstalledGemValue`
(`GemEconomyRules.InstalledObjectValue` of the piece's sockets; `NpcUpgradeSubject.From(definition, instance, schema)` builds the subject for
a weapon, armor or shield). Removing the gems returns the value the piece had without them; empty sockets add nothing.

**What reads it.** One total feeds every consumer, so none can diverge:

- *NPC sale.* `InventoryService.applyShopSale` prices a piece as the total ObjectValue (`unitSaleValue`) and no longer adds the separate sum
  of the installed gems' sell values; the buyback price derives from what was paid (`CommerceArchitecture.md`, Gem commerce).
- *Town preview.* `NpcUpgradeRules.Preview` adds the gems to the current and projected value of every upgrade operation, and the merchant
  preview prices a sale with the same total (`MerchantSalePricing`).
- *Telemetry.* `EconomyTelemetry` values carried equipment by the same total, and the upgrade outcome reports it (`objectValueAfter`).
- *Dungeon Altar sacrifice (TASK-349).* The sacrifice value is `NpcUpgradeRules.TryGetInstanceObjectValue`, which reads the same arithmetic
  from the unit record, so installed gems now count toward the sacrifice thresholds (section 6.7). The record stores a gem by catalog index,
  so a Perfect with a secondary counts by size there (section 2.2, Raid-record limit).

**Consequence.** A piece sold with a Gema installed adds the gem's ObjectValue (180) instead of its sell value (225), so that sale pays
less than before for the same gem; every other sale (a piece without gems, any non-gem item) is unchanged. The Altar sacrifice now counts
installed gems, so socketing a gem can make a piece a better sacrifice.

### 4.11 Gem rewards and the loot secondary (TASK-350, as built)

- *Mission and event reward rule.* `backend/src/services/GemRewards.js` is a pure module: `validateGemRewardSpec(spec)` normalizes a
  specification (a fixed `lootId`, or a random `family` and `size`; `amount`; `secondary` absent, guaranteed specific or random by category)
  and `resolveGemReward(spec, { origin, rng })` returns the loose gem entries with new instances, each unit resolved independently, with the
  Origin given by the caller (`town` for a reward delivered in Town, `dungeon` for an event that gives loot in the current expedition). A
  secondary effect is only valid on a conventional Perfect gem and must be compatible with the primary (§2.1); the limits live in `config/gemRewards.js`. It
  touches no store, Gold or loadout. **It is not called from the mission Claim in this task**: missions grant Gold only today and no event
  reward system exists, so delivery waits for an item-reward system.
- *Loot secondary.* The 10% secondary of a new Perfect from a Raid is rolled at the extraction commit, not in the Raid; see
  [Extraction](ExtractionArchitecture.md#loot-secondary-of-a-new-perfect-gem-in-the-extraction-commit-task-350). Its chances live in
  `config/gemRewards.js` (`LOOT_SECONDARY_CHANCE`).

## 5. Town gem incrustation

Player-facing name: **"Engarzar gema"**; context action **"Engarzar"** (renamed from "Incrustar" by the gem UI P3 pass). Code uses *InstallGem*.
Schema v4 or v5: a v3 document gets `409 INVENTORY_MIGRATION_REQUIRED`. From TASK-344 the target can be **any equipment
piece** (Weapon, Shield, Helmet, Armor, Gloves, Boots; Doc 25 section 6); a non-weapon target needs schema 5, a weapon works at 4 and 5.

`POST /character/me/inventory/gems/install`

```text
{ transactionId, weaponList, weaponSlot, instanceId, gemList, gemSlot, gemLootId, gemInstanceId, expectedRevision }
```

One revision-guarded `findOneAndUpdate` (the `writeSlotLists` pattern):

1. The target entry at `weaponList/weaponSlot` (`stash` or `loadout`) matches `instanceId` and is an
   equipment piece of any kind (`pieceKindOfCategory` of `gemSockets.js`). The field names stay for compatibility and
   mean "target list/slot". Equipped (prepared) pieces are not addressable (unequip first; installing into an equipped
   piece is a follow-up). A non-weapon piece at inventory schema 4 gets `409 INVENTORY_MIGRATION_REQUIRED`.
2. The gem entry at `gemList/gemSlot` matches **both `gemLootId` and `gemInstanceId`**, and
   `gemLootId` is a socketable gem of the backend catalog (§2.1).
3. The gem type satisfies `canSocket(type, pieceKind)` (offensive: weapon, shield, gloves; defensive: shield, chest,
   gloves, helmet, boots; utility: every piece), otherwise `409 GEM_INCOMPATIBLE`. This check runs after the gem
   checks and before the socket checks, and a rejection changes nothing (no write, revision or receipt).
4. The piece has at least one empty socket; the gem fills the lowest empty one, permanently,
   **keeping its `instanceId`, `origin` and `secondaryEffect`**. The canonical shape of each piece stays valid
   under the schema 5 validators (section 4.8).
5. The gem entry is removed (it is a single unit) and the target instance is rewritten in the same
   update, with one receipt and `revision + 1`. Any rejection mutates nothing (the gem is not
   consumed; lists, receipts and revision stay unchanged).

The receipt `intent` includes `gemInstanceId`: reusing a `transactionId` with another intent
(including a v3 receipt without it) rejects `TRANSACTION_ID_REUSED`; repeating the intent returns the
stored snapshot with `alreadySecured: true`.

| Rejection | Code |
| --- | --- |
| Malformed body, including `gemInstanceId` missing or not 24 hex | `400 VALIDATION_FAILED` |
| Not an equipment piece / instance mismatch | `409 INSTANCE_MISMATCH` |
| Elemental gem or material (`RES_ATTUNEMENT_GEM`, `RES_RUNE_FRAGMENT`): no path installs it | `409 GEM_NOT_SOCKETABLE` |
| No gem entry with that slot, `gemLootId` and `gemInstanceId`, or lootId outside the catalog | `409 GEM_NOT_AVAILABLE` |
| Gem type not compatible with the piece kind (Doc 25 section 6) | `409 GEM_INCOMPATIBLE` |
| Piece without sockets | `409 GEM_NO_SOCKETS` |
| All sockets occupied | `409 GEM_NO_EMPTY_SOCKET` |
| Revision changed | `409 REVISION_CONFLICT` |

The shared inventory codes also apply: `409 RESERVATION_PENDING`, `409 INVENTORY_MIGRATION_REQUIRED`
and `409 TRANSACTION_ID_REUSED`.

Replays with the same `transactionId` return the stored outcome (shop receipt pattern). Unity calls
it remote-first: the UI asks for confirmation ("¿Engarzar {gema} en {arma}? Es permanente."), shows
pending state, and applies the returned snapshot; it never mutates locally first. Unity's pure
`WeaponInstanceModifiers.TryInstallGem` mirrors the rules for previews and tests.

**Unity.** The Unity codec, hydration and local save carry gem instances, Town sends protocol header
5 and accepts schema 3 to 5 (`ApplicationStashServiceBootstrapper.IsInstanceSchema`). Installing a
gem selects the exact unit: `TownGemInstallSession` captures its `GemInstance`, `InstallGemRequest.gemInstanceId`
is sent on schema 4 or 5 (omitted on schema 3), the `WeaponInstanceModifiers.TryInstallGem` overload taking a
`GemInstance` keeps id, Origin and secondary effect in the preview socket, and the confirmed snapshot
shows the same instance in the socket. `409 GEM_NOT_SOCKETABLE` shows "Esta gema no se puede engarzar.";
the context action is never offered for elemental gems or materials. The Raid boundary stays id-free (§7).

### 5.1 NPC equipment upgrades (TASK-302)

Backend contract for the Town NPC upgrade services of Doc 23 section 9 (weapon primary scaling, armor +0 → +3)
and Doc 25 section 6 (gem socket unlock, TASK-344). The Unity flow is section 5.2.

`POST /character/me/inventory/upgrades` (schema v3, v4 and v5)

```text
{ transactionId, expectedRevision, merchant, operation, instanceId, location, slot }
```

- `merchant`: for `primary_scaling` and `armor_level`, `blacksmith` (physical weapons, all armor and shields) or `arcanist`
  (magical weapons); `unlock_socket` is always `blacksmith`, on every piece physical or magical (TASK-385, Doc 25 section 6).
  Physical weapons are the rotation pool plus `zweihander` and `long_bow`, which are upgradable but never offered in
  the weekly rotation (`UPGRADE_ONLY_PHYSICAL_WEAPONS`).
- `operation`: `primary_scaling` (none → E → D → C), `unlock_socket` (one more empty socket, see below;
  never installs or removes gems), `first_socket` (alias of `unlock_socket`, weapon only) or `armor_level`
  (next level up to +3).
- `location`: `loadout` (the Inventory list) or `equipment` (prepared equipment); `slot` is the
  Inventory slot number or the equipment slot name. The instance must match `instanceId`. Items in
  the Stash are not addressable.
- Gold and materials come from persistent currency and the Inventory only; Stash materials are never
  read. Costs follow the Doc 23 §9.1/§9.2 step tables (each armor row is the transition from the
  previous level; the basic material depends on the armor family).
- Location, `instanceId` and every other property of the instance are preserved; only `modifiers`
  change.

One revision-guarded `findOneAndUpdate` (no Mongo transactions) writes the Inventory, prepared
equipment, currency, `revision + 1` and an `upgrade` shop receipt together; any rejection mutates
nothing. A replay with the same `transactionId` and intent returns the stored outcome with
`alreadySecured: true`; the same id with another intent rejects `TRANSACTION_ID_REUSED`.

Response: the shop snapshot plus

```text
upgrade { operation, location, slot, lootId, instance, gold, materials, objectValue }, alreadySecured
```

| Rejection | Code |
| --- | --- |
| Malformed body | `400 VALIDATION_FAILED` |
| Location does not hold the instance | `409 INSTANCE_MISMATCH` |
| Item does not support the operation | `422 UPGRADE_NOT_ELIGIBLE` |
| Wrong NPC for the item | `422 UPGRADE_WRONG_MERCHANT` |
| Already at the NPC limit (C weapon scaling, armor +3) | `409 UPGRADE_LIMIT_REACHED` |
| Primary scaling B, A or S (the NPC never modifies it) | `409 UPGRADE_GRADE_LOCKED` |
| `first_socket` on a weapon that already has a socket | `409 UPGRADE_SOCKET_EXISTS` |
| `unlock_socket` with no NPC socket left (helmet always; at or above the piece's NPC count) | `409 UPGRADE_SOCKET_LIMIT` |
| Not enough gold | `409 INSUFFICIENT_FUNDS` |
| Materials missing from the Inventory | `409 INSUFFICIENT_MATERIALS` |
| `transactionId` reused with another intent | `409 TRANSACTION_ID_REUSED` |
| Revision changed | `409 REVISION_CONFLICT` |
| Raid reservation pending | `409 RESERVATION_PENDING` |
| Pre-v3 inventory, or `unlock_socket` on a piece other than a weapon below schema 5 | `409 INVENTORY_MIGRATION_REQUIRED` |
| Timestamped transaction id older than the receipt watermark | `409 TRANSACTION_RETENTION_EXCEEDED` |
| No character for the account | `404 CHARACTER_NOT_FOUND` |

**`unlock_socket` (TASK-344, Doc 25 section 6).** It unlocks the next NPC-unlockable socket of the target piece
using `config/gemSockets.js` (`nextNpcUnlock`, `resolveUnlockMerchant`, `pieceKindOfCategory`); Unity mirrors it
in `GemSocketRules.cs` (`gem.sockets.parity.test.js`). Gold only, no materials:

| Piece | NPC sockets (1st / 2nd Gold) | Merchant | Max (rest at the Dungeon Altar) |
| --- | --- | --- | --- |
| Weapon (physical or magical) | 2 (100 / 250) | `blacksmith` | 4 |
| Shield | 2 (100 / 250) | `blacksmith` | 4 |
| Armor (chest) | 2 (100 / 250) | `blacksmith` | 5 |
| Gloves | 1 (100) | `blacksmith` | 2 |
| Boots | 1 (100) | `blacksmith` | 2 |
| Helmet | 0 | none | 1 |

- The new socket is appended as `null` (empty); existing sockets, gems, scaling and `upgradeLevel` are untouched. A plain
  armor piece becomes `{ upgradeLevel: 0, gemSocketCount: 1, gems: [null] }` and a plain shield `{ gemSocketCount: 1, gems: [null] }`
  (the schema 5 canonical forms of section 4.8).
- Check order: eligibility (`UPGRADE_NOT_ELIGIBLE`), a piece without NPC sockets (`UPGRADE_SOCKET_LIMIT`, so the helmet
  is never a merchant error), merchant (`UPGRADE_WRONG_MERCHANT`), schema (`INVENTORY_MIGRATION_REQUIRED`), NPC limit
  (`UPGRADE_SOCKET_LIMIT`), then Gold (`INSUFFICIENT_FUNDS`). The NPC never goes past its own sockets even when the piece
  maximum is higher. The sockets above the NPC count are unlocked only at the Dungeon Altar, a Raid operation that never runs on the
  backend (section 6.7); this operation never goes past its own sockets.
- The unlock merchant is single-valued (`resolveUnlockMerchant(kind)`), so one unlock can never be charged at two NPCs. The Arcanist keeps
  the scaling of magical weapons (`primary_scaling`) but gets `UPGRADE_WRONG_MERCHANT` for any `unlock_socket` or `first_socket`; the
  Blacksmith gets it for `primary_scaling` on a magical weapon. The Unity listing is per operation: the Blacksmith lists a magical weapon
  for the unlock only and the Arcanist lists it for the scaling only (`NpcUpgradeRules.OperationsFor(merchant, definition)`).
- Pieces other than weapons only store sockets from schema 5; a weapon unlocks at schema 3, 4 or 5.
- `first_socket` stays as a backward-compatible alias: it is `unlock_socket` only for a weapon with 0 sockets (100 Gold, no
  materials; the former 180 Gold plus Attunement Gem and Rune Fragments are gone) and otherwise gives `UPGRADE_SOCKET_EXISTS`;
  on other pieces it is `UPGRADE_NOT_ELIGIBLE`.
- `ObjectValue` keeps the flat rule (weapon +60 with any socket, armor and shield ignore sockets): Doc 25 section 14 leaves the
  socket weights open. Telemetry books the Gold in `socket_unlock` for every piece (TASK-402),
  with the socket count as `levelAfter`.
- An outcome with no materials replays with `materials: {}` like the original response.

The C / +3 limit is the MVP value (Doc 23 §9.1, `WeaponNpcMaxScaling`). Limits come from the step
tables in `ItemUpgrades.js`, so extending the NPC to S means adding rows, not changing the contract.

### 5.2 Unity upgrade flow (TASK-303)

- **Armor shape.** `WeaponInstanceModifiersData` also carries the armor shape `{ upgradeLevel }`
  (`IsArmorShape`); weapon JSON is unchanged (`upgradeLevel` omitted, `ShouldSerialize*` keeps the weapon
  keys). v3 hydration, the local cache codec and the publish body round-trip the level
  (`EquipmentInstance.ArmorUpgradeLevel`). Raid admission validates the armor shape but does **not**
  carry the level into the Raid yet: an upgraded armor taken to a Raid returns +0 after extraction
  (follow-up; the Raid network word is weapon-only).
- **Defense.** `ArmorUpgradeDefense.Apply` is the single Unity formula (§4.4); the Town character sheet
  (`TownCharacterStatisticsBuilder`) applies it per piece. The Raid avatar still uses +0.
- **Preview.** `NpcUpgradeRules` mirrors `ItemUpgrades.js` for previews only (eligibility incl.
  upgrade-only `zweihander`/`long_bow`, step costs, Inventory-only materials, limits). The backend stays
  authoritative; `backend/tests/item.upgrades.parity.test.js` keeps the tables in parity. The socket unlock
  (`unlock_socket`, section 5.1) takes its Gold and merchant from `GemSocketRules`, pinned by
  `gem.sockets.parity.test.js`, not from `NpcUpgradeRules`.
- **Confirm.** `TownUpgradeSession` builds one request with a `ShopTransactionId`, confirms once through
  `StashTransferCoordinator` (shared Town queue and `RemoteInventoryService` lock) and
  `LocalProfileStore.ApplyConfirmedUpgrade` applies the response snapshot (gold, lists and prepared
  equipment) behind a revision guard, so an equipped item keeps its slot. Every non-success code that does
  not prove "nothing was applied" rereads the backend once and is never resent; messages follow the
  outcome status, then the backend code. UI: `CommerceArchitecture.md` §Mejoras tab.

### 5.3 Town gem fusion, extraction and removal (TASK-347)

Doc 25 sections 5, 11 and 12. Three Town operations on the router, auth, `X-Grimhold-Inventory-Protocol` header, `transactionId` and
`expectedRevision` of `gems/install`; the full request/response/error tables are in `backend/README.md`.

| Operation | Route | Request | Owner |
| --- | --- | --- | --- |
| Fusion | `POST /character/me/inventory/gems/fuse` | `gems`: exactly 3 distinct `{ list, slot, lootId, instanceId }`, `list` stash or loadout | Arcanist |
| Extraction | `POST /character/me/inventory/gems/extract` | `pieceList` + `pieceSlot` (stash or loadout) or `pieceList: "equipment"` + `equipmentSlot`, `instanceId` | Arcanist |
| Gem removal | `POST /character/me/inventory/gems/remove` | same as extraction | Blacksmith |

- **Fusion identity.** Three same-`lootId` gems below Perfect (conventional or elemental) are consumed and replaced by one gem of the
  next size with a new `instanceId` and `origin: "town"`; nothing is inherited. Specials never fuse (they exist only as size Gem).
  Gold by input size lives in `backend/src/config/gemFusion.js`, mirrored in `GemFusionRules` and pinned by
  `gem.fusion.parity.test.js`: 50 / 150 / 350. Only a conventional Perfect rolls the spontaneous secondary (15%: 12% conventional,
  3% special; compatible with the primary, §2.1); the roll is crypto-based and injectable in tests. The directed secondary is disabled by configuration
  (`directedSecondaryEnabled = false`): no route, no UI.
- **Extraction identity.** Every installed gem moves to the loadout keeping `instanceId`, `origin` and `secondaryEffect` (no new
  instances) and the piece is destroyed with its upgrades and imbuement. Free. Allowed on any equipment piece, magic weapons included.
  A piece without installed gems is rejected (`NO_GEMS_INSTALLED`).
- **Removal.** Destroys every installed gem; the piece keeps its place (equipped pieces stay equipped), `gemSocketCount` and upgrades.
  Free. Any compatible piece, physical or magic (TASK-366, Doc 23 section 9); the imbuement stays too. NPC upgrades
  still preserve installed gems (section 5.1).
- **Capacity.** Fusion output and extracted gems always go to the loadout, never the stash. Fusion is rejected whole when the loadout
  cannot receive the result (each input leaving the loadout frees its slot). Extraction counts a freed slot only when the destroyed
  piece was in the loadout; a stash or equipped piece frees none. Insufficient space rejects `INVENTORY_FULL` with no partial effect.
- **Equipped addressing.** An equipped piece is addressed with `pieceList: "equipment"` and `equipmentSlot` (the equipment slot names
  `upgradeItem` accepts); extraction clears that slot and both equipped responses carry `preparedEquipment`.
- **Atomicity and replay.** Gates as install: `RESERVATION_PENDING` blocks, gem schema 4 or later, non-weapon pieces schema 5. Lists,
  Gold and receipt are written in **one** revision-guarded write. Receipt types `fuse_gems`, `extract_gems`, `remove_gems` store the full
  outcome (new gem, rolled secondary, extracted list), so the same `transactionId` and intent replays it with `alreadySecured: true`
  and never rolls or charges again; another intent with that id is `TRANSACTION_ID_REUSED`. Fusion Gold updates the response
  `currency` and is booked as `gem_fusion` economy telemetry, once, on the first commit only.
- **Unity.** `GemFusionRules` (fusion preview incl. loadout capacity) and `GemPieceOperationRules` (`PreviewExtraction` with
  `PieceLocation`, `PreviewRemoval`) are previews only; the backend stays authoritative. `StashTransferCoordinator`
  (`FuseGemsAsync`, `ExtractGemsAsync`, `RemoveGemsAsync`) sends one `ShopTransactionId` per preview, resent unchanged on retry, and
  applies the server lists, revision, `currency` and `preparedEquipment`. Every operation needs a preview and an explicit confirmation,
  even the free ones (Doc 25 section 12); Cancel changes nothing.

### 5.4 Town elemental imbuing (TASK-348)

Doc 25 sections 10 to 13. One Blacksmith operation on the router, auth, protocol header, `transactionId`, `expectedRevision` and the
TASK-347 operation runner of section 5.3 (same gates, one revision-guarded write); the request/response/error tables are in
`backend/README.md`. The runner gained a `minSchema` option: imbuing requires schema 6, while fusion, extraction and removal keep
schema 4.

| Operation | Route | Request | Owner |
| --- | --- | --- | --- |
| Imbuing | `POST /character/me/inventory/gems/imbue` | `{ transactionId, expectedRevision, pieceList, pieceSlot, instanceId, gem: { list, slot, lootId, instanceId } }`; an equipped piece uses `pieceList: "equipment"` and `equipmentSlot` instead of `pieceSlot`; the gem comes from stash or loadout | Blacksmith |

- **Effect.** Consumes one elemental gem, charges a fixed 350 Gold and writes `modifiers.imbue = { element }`
  on the piece. An existing imbuing is always replaced, with no refund. The piece keeps its `instanceId`, sockets, installed gems and
  upgrades. Response: `MoveItemResult` (lists, revision, `alreadySecured`) plus `imbue`, `replacedImbue` (only when one was replaced),
  `consumedGemInstanceId`, `goldSpent`, `currency` and `preparedEquipment` for an equipped piece.
- **Errors.** New `GEM_NOT_ELEMENTAL` (the gem is conventional or special) and `IMBUE_PIECE_NOT_ELIGIBLE` (a training weapon, or a
  piece that cannot be imbued; a magic weapon can be imbued), both 409; everything else reuses the section 5.3 codes (`GEM_NOT_AVAILABLE`, `INSTANCE_MISMATCH`,
  `INSUFFICIENT_FUNDS`, `REVISION_CONFLICT`, `RESERVATION_PENDING`, `INVENTORY_MIGRATION_REQUIRED`, `TRANSACTION_ID_REUSED`,
  `VALIDATION_FAILED`). No rejection changes lists, equipment, Gold, receipts or revision.
- **Atomicity and replay.** Receipt type `imbue_gem` stores the full outcome; the same `transactionId` and intent replays it with
  `alreadySecured: true` and never charges or consumes again. Gold is booked as `gem_imbue` telemetry (gold sink and operation), on the
  first commit only.
- **Other operations.** Blacksmith gem removal and NPC upgrades (section 5.1) keep `imbue`; Arcanist extraction destroys it with the
  piece (section 5.3).
- **Unity.** `GemImbuingRules` mirrors the config and previews the operation (the backend stays authoritative); the transfer coordinator
  (`ImbueGemAsync`) sends one `ShopTransactionId` per preview, resent unchanged on retry, and applies the server lists, revision,
  `currency` and `preparedEquipment`. In the Blacksmith's Gemas tab the modes are Quitar gemas and Imbuir
  (`MerchantGemOperation.Imbuing`): one piece and one elemental gem are selected in the same list, the preview shows the result, the
  effect, the Gold cost, the consumed gem and a replacement warning, and confirmation takes two steps. The pending gates are shared with
  the other gem operations, trades and upgrades. The equipment tooltip shows one "Imbución" line.

## 6. Unity runtime

### 6.1 Local persistence

Save schema **v11** (TASK-283): `ItemData` and prepared equipment entries gain the optional instance
block of §4.1. v10 and older remain readable; a v10 equipment stack decodes as plain instances without
IDs only as a transient cache state, replaced by the next backend hydration. Legacy equipment-ownership
repair never runs on v11. `StashItem` gains an optional `EquipmentInstance`.

Save schema **v16** (TASK-343, current; v15 was the previous): adds the gem instance block. A
`GemInstance` (`InstanceId`, `GemOrigin` Town/Dungeon, optional secondary `GemType`) lives on
`StashItem.GemInstance` for loose gems and on `WeaponGemSocket.Instance` for installed ones;
`StashItem.IsUniqueInstance` covers equipment and gems, so gem units never merge or split in any
merge, move, capacity or transfer path. `WeaponGemData` reads a socket as a lootId string (v3 and
Raid), an instance object (v4) or `null`; `secondaryEffect` uses the uppercase backend type token.
Hydration accepts backend schema 4 with one id space for equipment, loose gems and socketed gems; v3
documents still load. v15 and older caches remain readable until the next hydration, but a v15 cache
claiming backend schema 4 is rejected. A v15 cache (or a v3 hydration) whose weapon sockets hold a retired
placeholder id decodes losslessly without a Unity-side mapping and sets `RequiresEquipmentHydration`, so equipment
operations stay blocked until the backend migration and hydration replace it. Only the three retired ids
`RES_ATTUNEMENT_GEM`, `RES_RUBY_GEM` and `RES_SAPPHIRE_GEM` are tolerated (`GemCatalogRules.LegacyV3GemIds`, mirrored
from the backend `LEGACY_V3_GEM_IDS` and pinned by `backend/tests/gem.legacy.parity.test.js`). Any other unknown or
non-socketable id in a socket is invalid and the whole document is rejected: the tolerance never hides an invalid
socket, so a legacy id next to an invalid one is rejected too. v16 and backend schema 4 data stays strict. Publish
bodies and Raid projections stay ID-free.

### 6.2 Damage

`WeaponInstanceModifiers` becomes the active runtime source for player weapons, replacing the
legacy `WeaponOffensiveScaling` path in the equipment controller and Town statistics:

```text
EffectiveDamage = floor(BaseDamage * (1 + sum(AttributeValue/100 * Coefficient)))
```

`WeaponDamageCalculator` stays the only implementation, and the instance tooltip shows the same value.
There is **no gem term**: TASK-343 removed the placeholder flat damage (`DamageBonus`,
`WeaponGemDamageBonusResolver`) and the conventional gems of TASK-345 add no damage either, so the damage of a weapon
is the same with or without gems (§6.5 lists the stats they do modify). The special gems of TASK-346 add no term here either (§6.6).

### 6.3 Raid transport

This is the TASK-283 weapon-modifiers design, superseded by section 6.4 for the record and its owners. Since TASK-344 T6a the Raid no longer carries `WeaponInstanceModifiersNetworkData` per weapon unit. Every equipment piece of every
kind, plain ones included, is its own unit with one two-word `EquipmentUnitNetworkData` record, in the player, the equipment
slots, containers, corpses, pickups, transfers, admission and extraction. The record layout, the owners, the Raid cap (the Town
maximum per kind, no longer two weapon sockets) and the Host Migration restore are in section 6.4. What remains of the TASK-283
design, still in force:

- The Raid carries gem catalog indices, never instance IDs: no `instanceId`, `origin` or `secondaryEffect` crosses it. The catalog
  must stay under 256 entries (`RaidLootOriginPackedBuffer.MaximumCatalogEntries`, widened from 128 by TASK-343 because the 55 gems
  raised the catalog to 140 entries), so the highest supported gem index is 254 (encoded as 255).
- Encoding and decoding reject unsupported attributes and grades, invalid socket combinations, reserved bits and missing or
  non-gem catalog references; they never clamp.
- Host Migration restores the networked fields with the existing `CopyStateFrom` path; `Spawned()` never rebuilds them.
- Container presentation: every equipment unit in a container, enemy drop or corpse is its own cell with its own tooltip, and the
  player takes exactly the selected unit (addressed by its unit position, like Inventory slots). World and enemy containers keep
  their limit of 6 distinct entries and each equipment unit counts as one entry; a corpse carries 30 Inventory units plus the 8
  Equipment slots.
- A unit is addressed by `LootTransferRequest.SourceUnitIndex` plus the observed record; the guard is the unit's record, not the
  container revision, so an unrelated change never stales the request and a replaced unit never substitutes another.
- Dungeon variants (T8): a table-rolled chest resolved on first interaction
  (`NetworkLootContainer.TryResolveRandomContent`) rolls one deterministic variant per weapon unit with
  `WeaponInstanceGenerator`, seeded from the chest seed, the template and the unit position
  (`WeaponInstanceGenerationDefaults.UnitSeed`). Provisional Balance values live in
  `WeaponInstanceGenerationDefaults`: primary scaling 40%, secondary 10%, grade weights E-S
  40/30/18/8/3/1, socket counts 0/1/2 at 80/17/3, 25% per socket to hold a gem from the nine conventional
  `GEM_<TYPE>_FRAGMENT` definitions (TASK-343 retired the old three-gem pool). Explicit initial content stays plain, and a catalog
  without the whole gem pool generates plain units. Table-rolled enemy drops roll the same per-unit variants when the container
  commits its pre-spawn content (the roll seed is the variant seed). Breakable drops roll a variant only for single-unit weapon
  pickups (amount 1), indexed by drop position; exact drops and stacks stay plain.

Replaced by TASK-344 T6a and widened in US-95 (see section 6.4): the packed 32-bit weapon word (primary and secondary scaling 12 bits, socket count 2
bits, two gem indices, bits 30-31 reserved), the "weapon unit" wording, the 34-unit container array (38 in T6a, now 39 equipment units in US-95), the
corpse list of modified weapon units (now every equipment unit) and the two-socket Raid cap. The one-word
`WeaponInstanceModifiersNetworkData` survives only as the lossless projection of a weapon record with at most two sockets for the
admission loadout matcher. Word counts are pinned in `RaidLootOriginWordCountTests` (section 6.4, "Host Migration restore and final
pins").

### 6.4 Raid transport of gem sockets on every piece (TASK-344 T6a, as built)

**Status: as built — TASK-344 T6a (units T6a-1 to T6a-6), widened to 9 Equipment slots (`Necklace = 9`) and 39 container units (`30 + 9`) in US-95.** Built: the `EquipmentUnitNetworkData` record and its rules (T6a-1, plus `GemSocketPieceKind.Necklace = 6` in US-95), the player's 30 Inventory records and
nine Equipment slot records, equip, unequip, swap and the corpse snapshot (T6a-2 / US-95 T3), the 39 container units (originally 38 in T6a-3), the ground pickup
record, the transfer request, RPC argument and guard, the corpse load and the container presentation (T6a-3), the ticket
projection, the loadout rules, the matcher, the admission codec and the spawn initialization (T6a-4), the unit-staging and
commit RPCs, the builder, the capture and the result body (T6a-5), the Results loot grid (T6a-5b), and the final word-count pins
and the Host Migration state-copy tests (T6a-6). Each point below is marked with the unit that built it. This subsection
supersedes the 32-bit word, the "weapon unit" wording and the Raid cap of two weapon sockets of section 6.3, which now keeps only
what this subsection does not replace. What is still not verified is listed in "Not verified" at the end of this subsection.
The numbers marked *unverified* are assumptions that were not measured.

**Problem.** Schema 5 (section 4.8) lets every piece hold sockets in Town (Weapon 4, Shield 4, Chest 5, Gloves 2, Helmet 1,
Boots 2). The Raid carries only weapons with at most two sockets (`WeaponInstanceModifiersNetworkData`, 30 of 32 bits used) and
rejects the rest at admission (`EquipmentInstance.TryValidateRaidTransport`, `RaidAdmissionSnapshotMapper`). Shields and armor
pieces have no per-unit state in the Raid at all: the equipment controller keeps a catalog index per armor slot, containers
keep them as aggregate counts, and the extraction payload implies plain units from aggregate amounts. The Raid also drops the
armor `upgradeLevel` (see "Armor level" below); T6a fixes that gap in the same record. By user decision of 2026-12-02 no
equipment of any kind stacks or aggregates in the Raid (see "No equipment stacking in the Raid"), so every equipment piece, plain
or not, becomes its own unit with its own record.

**Rule: lossless or rejected.** A socketed piece of any kind keeps every socket, its count and its gem catalog indices wherever
it lives in the Raid: equipped slot, backpack, container, corpse, ground pickup, admission ticket and extraction payload. It
survives admission, every move between those places, extraction and Host Migration. Wherever sockets cannot be represented the
operation is rejected explicitly; no path truncates, drops or reorders sockets.

#### Representation: `EquipmentUnitNetworkData` (one record, two Fusion words)

One `INetworkStruct` of two 32-bit words replaces `WeaponInstanceModifiersNetworkData` everywhere a unit's data is stored or
moved. Weapon scaling keeps its bit positions (bits 0-11 of word 0). Sockets are the same for every piece kind, and the armor
`upgradeLevel` of a Helmet, Armor, Gloves or Boots piece travels in the same record.

| Word | Bits | Field |
| --- | --- | --- |
| 0 | 0-2, 3-5 | primary scaling attribute, grade (weapons only; zero otherwise) |
| 0 | 6-8, 9-11 | secondary scaling attribute, grade (weapons only; zero otherwise) |
| 0 | 12-14 | socket count, 0..5 |
| 0 | 15 | reserved, must be zero |
| 0 | 16-23, 24-31 | gem 1, gem 2 |
| 1 | 0-7, 8-15, 16-23 | gem 3, gem 4, gem 5 |
| 1 | 24-25 | armor `upgradeLevel`, 0..3 (Helmet, Armor, Gloves, Boots only; zero otherwise) |
| 1 | 26 | imbued flag, 0 none, 1 imbued (TASK-348, TASK-363; weapons, shields, Helmet, Armor, Gloves, Boots). A Fire imbuing has element index 0, so the flag, not the element, tells imbued from plain |
| 1 | 27-28 | reserved, must be zero (they held the imbuing level before TASK-363, so a record of the former layout is refused) |
| 1 | 29-30 | imbuing element index, 0 Fire, 1 Ice, 2 Lightning, 3 Toxic (zero when there is no imbuing) |
| 1 | 31 | reserved, must be zero |

- A gem field is the gem's loot catalog index plus one; zero is an empty socket. The highest supported gem catalog index stays
  254 and the catalog stays under 256 entries (`RaidLootOriginPackedBuffer.MaximumCatalogEntries`), as in section 6.3.
- A gem field at or beyond the socket count must be zero. The all-zero record is a plain unit with no scaling, no sockets and armor level 0.
- The record never carries `instanceId`, `origin` or `secondaryEffect`; see "Gem identity and origin" below.
- The maximum per kind comes from the one table in `GemSocketRules` (Weapon 4, Shield 4, Chest 5, Gloves 2, Helmet 1, Boots 2),
  resolved from the template category. The record does not store its kind: encode and decode take the `LootDefinition`.
- Encoding rejects: a count above the kind maximum or above 5; more gems than sockets; a gem that is not a socketable catalog
  gem; a gem catalog index above 254; scaling on a non-weapon; an armor level above 3, or any level on a weapon or a shield;
  weapon scaling that fails the existing weapon validation. Decoding rejects the same cases plus reserved bits, and returns
  `false` with an error; it never clamps.
- Gem to piece compatibility is not a transport rule (section 4.8): a stored gem that no longer fits its piece, such as a
  Defensive gem socketed in a weapon before compatibility rules existed, is carried unchanged. Compatibility is enforced only when a gem is socketed.

**T6a-1 as built (the record, and the adapter for the owners that still store a word).** `EquipmentUnitNetworkData` (two words,
`EquipmentUnitNetworkDataTests`) is the one codec: it owns the layout, the reject list above and the `GemSocketRules` maximum.
`TryValidateFor(definition, catalog)` decodes a record against the kind of its template. Since T6a-2 the player stores the record
(see "T6a-2 as built" below) and since T6a-3 so do the container unit array, the ground pickup and the transfer request and RPC
argument (see "T6a-3 as built") and since T6a-5 the extraction RPCs carry the record too (see "T6a-5 as built"); only the
one-word weapon projection of the admission loadout matcher still uses the one-word
`WeaponInstanceModifiersNetworkData`, with its unchanged bit layout (count 12-13, gems 14-21 and 22-29). That
word is a lossless projection of the record for a weapon with at
most two sockets: it encodes and decodes through the record (`TryWiden`, `TryFromRecord`) and rejects, naming the Raid, whatever it
cannot hold (more than two sockets, a gem 3 to 5, an armor level, a reserved bit); it never truncates. The constant
`WeaponInstanceModifiers.MaxGemSocketCount` (2) therefore stays: it is the weapon generation cap (seeded variants, S10) and the cap
of this one-word Raid carrier, until T6a-3 and T6a-5 widen the remaining storage to the record. It is not removed. The Town cap of
four weapon sockets is `GemSocketRules.MaxSockets`. `EquipmentInstance.TryValidateRaidTransport` keeps rejecting non-weapon sockets
and three or more weapon sockets (now named by the carrier cap, `WeaponInstanceModifiersNetworkData.MaxCarriedSockets`) until T6a-4
lifts them. `LootDefinition.TryValidate` enforces `StackMax` 1 and `DefaultPickupQuantity` 1 for the six equipment categories.

**T6a-2 as built (backpack, eight slots, corpse snapshot).**
- *Storage.* `PlayerLootReceiver.LootModifiers` is a `NetworkArray<EquipmentUnitNetworkData>` of 30 records in lockstep with
  `LootInventorySlot`, and `PlayerWeaponEquipmentNetworkController` holds eight `[Networked]` records (the four hands, then
  `HelmetModifiers`, `ArmorModifiers`, `GlovesModifiers`, `BootsModifiers`). `SetCatalogIndexPlusOne` clears a slot record and the
  operation that equips writes the unit's record right after. Host Migration restores both by `CopyStateFrom`; `Spawned()` never
  rebuilds them. Measured `NetworkPlayer` words: 1997 to 2039 (+30 receiver, +4 hands, +8 armor slots), pinned in
  `RaidLootOriginWordCountTests`; container, enemy and pickup are unchanged at 1436, 1538 and 27.
- *Rules.* `LootInventoryRules.TryReceive/TryExtract/TrySplit` take record spans and `isEquipment`: every equipment piece, plain ones
  included, takes one slot with quantity 1 and never stacks or splits (a quantity other than 1 is `InvalidAmount`); N plain pieces
  arrive as N units. A record on a non-equipment item is rejected.
- *Entry of a record.* `PlayerLootReceiver.TryReceiveEquipmentUnit(lootId, origin, record)` (internal, State Authority) is the one
  entry that carries a two-word record into the backpack. The record must decode against the destination template kind
  (`EquipmentUnitNetworkData.TryValidateFor`): scaling on a shield, a level on a weapon, more sockets than the kind holds, a
  non-socketable gem or a reserved bit is rejected with `InvalidLoot` and no state change. T6a-3 and T6a-4 use it.
- *Moves inside the player.* Equip, container equip, unequip, swap and prepared-equipment initialization keep the exact record for
  every kind. The unit travels beside an origin-only `RaidLootOriginTransfer` through unit-aware overloads
  (`TryResolveInventoryUnitTransfer`, `CommitRaidLootExtraction` and `CommitRaidLootReceive` with a unit argument,
  `CanApplyInventoryExchange` with record lists, `TryFindInventoryUnit`). A container still hands over its one-word weapon carrier,
  which widens losslessly into the slot record and is accepted only for a weapon template.
- *Narrowing for the one-word owners (S8).* `WeaponInstanceModifiersNetworkData.TryFromUnit(record, kind)` is the only place a record
  becomes the weapon word: a weapon record that fits (two sockets, no level) narrows, the zero record of any kind narrows, and
  anything else (a shield or armor record that carries sockets or a level, a weapon with three or more sockets) is rejected, so a
  shield record is never read as weapon modifiers. The one-word views `TryGetInventorySlotModifiers` and `TryGetSlotModifiers`
  (and `TryResolveRaidLootOriginTransfer`, `TryResolveInventoryTransfer`) use it and return false for such a unit;
  `TryGetSlotModifiers` also needs the slot to be occupied, to know the kind. New record getters are `TryGetInventorySlotRecord`
  and `TryGetSlotRecord`.
- *Explicit failure where a one-word carrier cannot hold the unit.* `PlayerLootReceiver.ValidateExtraction` answers
  `NotTransferable` when a unit that does not fit the weapon word would leave the player toward a container or pickup, instead of
  failing after validation inside the transfer transaction. The corpse snapshot lists every unit
  (`PlayerExpeditionLootSnapshot.EquipmentUnits`, `ExpeditionEquipmentUnit`: backpack in address order, then the eight slots in
  `EquipmentSlotRules.AllSlots` order, plain ones included); `ModifiedWeaponUnits` stays as the narrowed projection the container
  still stores, and `PlayerCorpseGenerationController` fails the corpse through `FailAndCompensate`, before anything is loaded or
  cleared, when a unit does not fit it. Containers, pickups, the transfer RPC and extraction stay on the one-word carrier until
  T6a-3 and T6a-5.
- *Ordering constraint.* A corpse that cannot carry a unit fails, and the existing forced-defeat fallback then liquidates the
  player's ownership, which destroys the unit. No production path creates such a unit before T6a-4 lifts the admission rejections,
  so T6a-3 (container units) must land before T6a-4.
- *Presentation.* Backpack cells read the record (`RaidLootPanelPresenter`, `RaidInventorySlotData.CreateInventorySlot`); a backpack
  drag is addressed by slot and revision, so its record never leaves the receiver. `DragPayload`, `RaidLootTakeAllState` and the
  container paths address container units and stay on the one-word carrier until T6a-3. Raid socket tooltips are T6b.

**T6a-3 as built (containers, corpses, pickups, transfers and their guard).**
- *Container storage.* `NetworkLootContainer.EquipmentUnits` is a `NetworkArray` of 39 `ContainerWeaponUnit` (originally 38 in T6a-3, widened in US-95 T3; the type keeps its
  name; it is the equipment unit): a catalog index plus origin word and the two-word record, three words per unit, 30 Inventory
  slots plus the 9 Equipment slots of a defeated player (`MaxWeaponUnits` is 39, the constant keeps its name). Every equipment
  piece of every kind, plain ones included, is its own unit with its own address; an authored amount of N pieces expands into N
  units (table-rolled weapons still roll their own variant by the same seed and unit index, every other piece is the zero record).
  The per-template counters (`LootInventory`, `FirstAcquisitionEligibleInventory`) and the Raid origin buckets stay as derived
  accounting: each equals the number of units of its template, and `ValidateExtraction` and `HasExactContent` check that.
  Restored by the state copy; `Spawned()` never rebuilds a unit from a counter.
- *Entries.* A world container counts every equipment unit as one entry (`CountOccupiedEntries`, `CanHoldEquipmentUnits`): three
  identical plain boots take three of the six entries; a stack of a non-equipment item is still one entry whatever its amount.
- *Quantities.* Equipment never moves as a quantity: a container extraction or reception of equipment with an amount other than 1
  answers `InvalidAmount` (the player rules of T6a-2 already did). A unit leaves alone, by its address or, without an address,
  the lowest-address unit of the lowest origin, with its record.
- *Transfer carrier.* `RaidLootOriginTransfer.Record` carries the exact two-word record; `WithRecord` sets it. `Modifiers` and
  `WithModifiers` remain as the one-word weapon view for callers that still hold a word (the equipment controller, older tests): a
  record the word cannot hold answers `WeaponInstanceModifiersNetworkData.Unrepresentable`, which sets a reserved bit and never
  decodes, so such a reader rejects the unit instead of reading it as plain. `PlayerLootReceiver.TryResolveRaidLootOriginTransfer`
  and `TryResolveInventoryTransfer` now answer `WithRecord(unit)`, so a socketed or leveled unit leaves the player for a
  container or pickup whole; the `NotTransferable` narrowing of T6a-2 on that path is gone.
- *Guard (Risk item 4).* A unit withdrawal names the unit address and the record it observed (`LootTransferRequest.SourceUnitRecord`,
  `LootTransferRequestIdentity.SourceUnitRecord`). The container accepts it only while that address still holds the same template
  and exactly the same two words (`TryGetAddressedUnit`), so a taken, replaced or re-socketed unit never substitutes another; a
  record that differs only in word 1 (the armor level) is another unit. The transfer RPC sends the record as two ints
  (`sourceUnitWord0`, `sourceUnitWord1`), the identity hash combines both words, and the idempotency cache compares both.
  Reception validates the incoming record against the destination template kind (`TryValidateFor`) and rejects with `InvalidLoot`
  a record that does not decode (five sockets on a helmet, a level on a weapon) or that arrives on a non-equipment item.
- *Pickups.* `NetworkLootPickup.Modifiers` is the record (word count 27 to 28). A pickup holds exactly one equipment piece: an
  equipment amount other than 1 is rejected at spawn, and `BreakableObject` expands a drop that names N pieces into N single-piece
  pickups at the same offset (the first piece keeps its drop's variant index, so the same seed gives the same weapon variant).
  `AreModifiersValidFor` accepts a record only on an equipment template whose kind it decodes for. The pickup carries the record
  through `TryResolveRaidOriginTransfer` into the receiver, so the drop of a socketed unit and its pickup keep every socket.
- *Corpses.* `PlayerExpeditionLootSnapshot.EquipmentUnits` (30 plus 8) loads whole: `TryLoadExactContent`, `HasExactContent` and
  `TryClearExactContent` take `ExpeditionEquipmentUnit` lists (a listed unit keeps its record, any other unit of an origin bucket is
  created plain) and verify every counter against its units. The T6a-2 interim failure is removed; `TryEnsureCorpseContainerCanCarry`
  now fails only for a snapshot a container cannot represent (more than 38 units, a catalog index or origin that does not fit a
  container unit), before anything is loaded or cleared, so a socketed or leveled unit no longer fails the corpse. A training
  weapon is still excluded from the corpse and cleared from the player. `ModifiedWeaponUnits` and `ExpeditionWeaponUnit` stay as the
  one-word weapon projection that the admission loadout matcher compares (T6a-4).
- *Presentation.* `RaidLootPanelPresenter.RefreshContainer` shows every equipment unit of every kind as its own cell addressed by
  unit position (`RaidInventorySlotData.CreateContainerUnit` takes the record, `SourceUnitRecord`); `DragPayload` and
  `RaidLootTakeAllState` carry the record, so a drag or a Take All step moves exactly one unit with its record (Take All is one
  transfer per unit, and one per stack for non-equipment). Raid socket tooltips are T6b.
- *Extraction and admission.* Unchanged: `PlayerExtractionLootSaver` and `ExtractionPayloadBuilder` read the player through the
  one-word view (`TryGetInventorySlotModifiers`, `TryGetSlotModifiers`), which still rejects a record it cannot hold; the admission
  rejections stay until T6a-4 and T6a-5.
- *Measured network cost.* `LootContainer` 1436 to 1482 (+46: 34 two-word units become 38 three-word units), `NetworkEnemy` 1538
  to 1584 (it composes the same container component: confirmed), `LootPickup` 27 to 28, and `NetworkPlayer` 2039 to 2085 (+46:
  the player prefab carries a `NetworkLootContainer` of its own for its corpse, which the forecast of 2039 did not include).
  The 2048 ceiling of T6a-2 is a test pin, not a Fusion limit, and moves to 2085 on purpose in `RaidLootOriginWordCountTests`.
- *Container equip.* `PlayerWeaponEquipmentNetworkController` reads `RaidLootOriginTransfer.Record` (it used the one-word view, which
  rejected a weapon with three or more sockets and every socketed or leveled shield or armor piece). The record is validated against
  the destination template before it is stored (`TryValidateFor`), and the origin and the container unit leave together
  (`ContainerEquip_EveryKind_KeepsTheExactRecord_EvenBeyondTheOneWordCarrier`, `ContainerEquip_OfAPlainPiece_StillEquipsAPlainUnit`).
  The admission rejections are untouched (T6a-4).
- *Corpse projection.* `CorpseLootProjection.ExcludeTrainingWeapons` has an overload over `ExpeditionEquipmentUnit` lists that the
  corpse uses; the `ExpeditionWeaponUnit` overload stays because `CorpseLootProjectionTests` (outside this unit's surface) calls it.
- *Fusion size limit.* Fusion 2.1.1 Stable 2177 (`Assets/Photon/Fusion/build_info.txt`) documents no maximum size per NetworkObject or
  NetworkBehaviour: the Photon manual ("Networked Properties", "Network Collections") only says the declared `Capacity` is allocated
  whether used or not and that collection elements cost traffic only when they change; "Bandwidth Limits and Best Practices" gives
  about 2,200 bytes per network send shared by changed state, RPCs and input, with excess spread over later sends and nothing lost.
  The vendored runtime assemblies carry no per-object word limit (their strings and constants were searched). So 2085 words (8,340
  bytes) violates no documented limit, and the pin and ceiling stay at 2085; the join cost of a full-state send (about four sends
  of 2,200 bytes for the player alone) is the open point, with delta replication assumed, not verified, and the real Host plus two
  Clients check stays manual.
- *Compatibility.* A weapon with at most two sockets keeps its variant for the same seed and still answers in one word; a
  non-equipment stack keeps its aggregate, partial withdrawal and one entry per type; a record never truncates.
- *Host Migration.* `EquipmentUnits` and the pickup `Modifiers` are restored by the state copy (`CopyStateFrom`), and `Spawned()`
  does not rebuild them; state-copy tests read back a socketed or leveled unit of every kind and a plain unit from the container and
  the pickup. They are state-copy tests: the real multi-process check (Host plus two Clients) stays manual.

**T6a-4 as built (admission).**
- *Entry.* `LootEntry` carries the sockets and the level of a unit besides its weapon modifiers: `GemSockets` (a `GemSocketSet`, for a
  shield or armor piece) and `ArmorUpgradeLevel` (0..3); either one flags the entry as an equipment unit. The ticket projection
  (`RaidAdmissionSnapshotMapper.TryProject`) stays catalog-free: it reads the armor shape as a Chest-sized set plus the level, a
  shield block as weapon-shaped modifiers, and a weapon with up to four sockets, so the kind is bound later. With a catalog (tests) it
  binds at once. `AuthoritativeRaidAdmissionTicket.TryToRaidAdmissionData` rebuilds each unit as an `EquipmentInstance` with its
  sockets and level (`LootEntry.TryToEquipmentInstance`), and `ProfileInventoryRules.TryAggregate` and
  `RaidAdmissionData.TryAppendPreparedEquipment` copy them too, so no path drops them any more.
- *Bind point.* `LootEntry.TryToUnitRecord(definition, catalog, ...)` is the one first catalog-aware step. It re-kinds the provisional
  set to the kind of the template (so the maximum of section 4.8 applies: weapon 4, shield 4, chest 5, gloves 2, helmet 1, boots 2),
  rejects the wrong shape (weapon scaling on a shield, a weapon-shaped block on armor, the armor shape on a shield with sockets, an
  explicit empty shield block, a level on a weapon or shield) and builds the `EquipmentUnitNetworkData` record. It is called by
  `RaidLoadoutRules.TryValidate` (which `TryProjectLoadout`, the matcher and `PlayerLootReceiver.TrySetLoadout` use),
  `PlayerLootReceiver.TryEncodeModifiers` and `PlayerWeaponEquipmentNetworkController.TryEncodeEntryModifiers`
  (`TryInitializePreparedEquipment`, which writes the record into the slot). `TryProject` itself never needs the catalog.
  `EquipmentInstance.TryValidateRaidTransport` now only checks representability (the interim rejections are lifted).
- *Equipment is never an amount.* Every prepared equipment piece is its own amount-1 unit entry and its own reference. A legacy
  stack (an equipment entry that is not a unit and has an amount above one, from a version 11 or 12 token or a local reservation of
  items without an instance) is split into units, with the prepared references remapped, by `RaidAdmissionData.TryNormalizeEquipmentUnits`,
  which the catalog overload of `RaidAdmissionDataCodec.TryDecode`, `TryProjectLoadout`, `NetworkSpawnManager.TryInitializeRaidAdmission` and the
  matcher call; a stack that would not fit the 38 entries is refused ("Loadout exceeds physical stack capacity or item transport
  limits."). A new equipment stack is rejected in a ticket (`TryToRaidAdmissionData` already required amount 1) and in a version 13
  token. Non-equipment keeps its stacks.
- *Codec.* Version 13 uses the version 12 entry layout with the full modifier block (weapon with up to four sockets, armor with level and
  sockets, shield with sockets). The writer picks it only when a unit needs it (a socket on a non-weapon, a level, or more than two weapon
  sockets); otherwise the token stays version 11 or 12, which an older host still reads, and a version 13 token is refused by an
  older host instead of being read with its sockets dropped. Versions 11 and 12 keep decoding with their old rules (two weapon
  sockets at most). All `NetworkSpawnManager` decode sites use the catalog overload.
- *Matcher.* `RaidAdmissionLoadoutMatcher` compares the record of every unit (`PlayerExpeditionLootSnapshot.EquipmentUnits`, plain ones
  included) and of each of the eight slots (`TryGetSlotRecord`), so a spawned loadout that lost a socket or a level fails the match.
- *Extraction boundary until T6a-5 (replaced: the guard is removed and the extraction carries the records, see "T6a-5 as built").* The capture of an extraction (`PlayerExtractionLootSaver.TryCaptureModifiers`) reads the
  backpack and the four hands through the one-word view, which already refuses a unit it cannot hold. It did not read the four armor
  slots, so a leveled or socketed Helmet, Armor, Gloves or Boots piece would have been extracted plain without any error. T6a-4 adds the guard
  `TryValidateArmorRecordsCarriable`: the capture fails explicitly (an extraction error is logged and the extraction does not
  commit) when an armor slot record is not empty. **Player-facing consequence until T6a-5:** a player who extracts while carrying a
  weapon with three or four sockets, a socketed or leveled shield, or any socketed or leveled armor piece (equipped or in the
  backpack) gets the normal extraction failure ("the extraction remains pending") and must unequip or drop the piece to extract;
  nothing is extracted lossy. T6a-5 replaces this boundary with the unit-staging transport.
- *Backend.* No change: `SessionTicketService.admissionEquipment` already copies `instance.modifiers` (gems as lootIds) for every piece, so
  schema 5 armor `{ upgradeLevel, gemSocketCount?, gems? }`, shields `{ gemSocketCount, gems }` and weapons with three or four sockets
  already reach the ticket and the verification response (`payload.snapshot`). The Raid projection carries no inventory schema; the
  schema 4 gate on sockets stays in the backend, which never signs a ticket with shapes the owner's schema forbids.
- *Limits.* Without a catalog, a shield `{ upgradeLevel: 0 }` with no sockets projects as a plain armor-shaped entry and binds as a plain
  shield (a level above 0 or any socket on it is rejected). The real Host plus two Clients check is still manual.
- *Tests.* `RaidAdmissionSocketTransportTests` (the 37-entry fixture through the ticket path: every valid piece reaches the same
  record, as a backpack unit and as a prepared slot; every invalid one is rejected, except the schema 4 entries; legacy stack split;
  new stack rejected; version 13 round trip; worst-case size), `PlayerEquipmentPlayModeTests` (`RaidAdmission_*`: every kind reaches
  the backpack and the eight slots with the exact record, a legacy stack becomes units, an unrepresentable piece is rejected without
  mutation; `ExtractionCapture_*`: leveled or socketed equipped armor fails the capture, plain armor still captures),
  `ExtractionPayloadModifiersTests` (the guard).

**T6a-5 as built (extraction).**
- *Transport.* `RPC_StageExtractionUnitsOnInputAuthority` stages one catalog index and two record words per backpack equipment unit
  (30 at most, plain ones included) and two record words per equipment slot; `RPC_CommitExtractionOnInputAuthority` carries the
  non-equipment aggregates, the eight slot catalog indices, `stagedUnitCount` and `stagedDigest`. Input Authority pairs them on
  `resultSequence` with `ExtractionPayloadBuilder.TryPair` (incomplete waits, a disagreement is rejected with nothing committed).
  Measured worst case from the real parameter list: 440 bytes for the stage and 312 for the commit (bound 480 each).
- *Builder.* Every record is resolved by the template kind (weapon scaling and sockets, shield sockets, armor level and sockets), a zero
  record is a plain unit, and a record that does not decode is rejected, never truncated. The result body keeps the section 4.8 Raid
  result forms; an armor piece with a level and no sockets is `{ upgradeLevel }`, valid below schema 5.
- *Owner below schema 5.* A socketed non-weapon or a weapon with more than two sockets is rejected explicitly by Input Authority
  before its local commit (`ExtractionPayloadBuilder.TryRequireOwnerSchema`); the backend answers `400 INVALID_INVENTORY` for the
  publish. The old forms stay valid on schema 3 and 4.
- *Gem origin.* Unchanged: the backend resolution (an equivalent reserved gem, else `"dungeon"`); a socketed gem is not Raid XP
  eligible and carries no per-socket origin.
- *Local save.* The reader of the pending extraction commit (`LocalProfileSaveCodec`, pending-extraction branch) now passes
  `pieceSockets`, so a pending commit with a socketed non-weapon or a weapon with 3 or 4 sockets reads back
  (`SocketSchemaV5PersistenceTests.PendingExtraction_*`).

**Which units carry a record.** Every equipment unit of every kind (Weapon, Shield, Helmet, Armor, Gloves, Boots), whether
socketed, upgraded, scaled or plain. A plain unit carries the zero record; the record is never absent and a unit is never implied
by a count. Each unit has its own backpack slot, its own equipment slot, its own container entry or corpse unit, its own ground
pickup and its own entry in the extraction payload, and it never merges, splits or stacks, whatever its template says. Non-equipment
items (resources, consumables, utilities, gems) keep their stacks and aggregates as today.

#### No equipment stacking in the Raid

User decision, 2026-12-02, verbatim: "ningun tipo de equipamiento tiene que apilarse". It replaces the earlier design under
which plain armor and shields stayed aggregated.

Rules:

- `StackMax` and `DefaultPickupQuantity` of every equipment category must be 1. Today `LootDefinition` forbids stacking only for
  Treasure and gems, and all 42 equipment assets happen to be 1 (none serializes another value; the three training weapons
  serialize 1), so this becomes an enforced validation, next to the Treasure check, instead of a data accident.
- An equipment entry with an amount above 1 is not a valid Raid entry in any structure. Authored container content, loot-table
  rolls, breakable and discard drops that name N pieces expand into N units (container units, or N single-unit pickups) before
  they enter the structure; an admission ticket or loadout entry that arrives as an equipment stack is rejected.
- Scope of "no aggregates" (orchestrator technical decision, 2026-12-02): no stacking in storage, capacity, transport and
  presentation. The per-template counters that already exist for weapons stay as internal accounting for origin and XP, because
  the player never sees them as stacks: the container `LootInventory` and `FirstAcquisitionEligibleInventory` dictionaries, the
  Raid origin buckets (`RaidLootOriginPackedBuffer`) and the loot quantity readers. They are derived mirrors, never storage,
  capacity or transport, and each must equal the number of unit records of that template. Removing them would rewrite Raid origin
  and XP accounting and is not part of T6a.

What today's code aggregates equipment in (current behavior the implementation must change; paths under
`Project Grimhold/Assets/Scripts`):

| Place | What it does today | Change |
| --- | --- | --- |
| `Loot/LootDefinition.cs:39`, `:185`, `:256-261`, `:106`, `:190` | `StackMax` defaults to 1 and only Treasure (and gems, `:400-405`) forbid more; `DefaultPickupQuantity` has no equipment rule | Validation: equipment categories require `StackMax` 1 and `DefaultPickupQuantity` 1 |
| `Gameplay/LootInventoryRules.cs:26-27`, `:34-35` | Unit semantics (`isWeapon`: amount 1, own slot, record) only for weapons; other categories use `definition.StackMax` | Unit semantics for every equipment category |
| `Gameplay/PlayerLootReceiver.cs:351-357`, `:379`, `:722-731`, `:761-763`, `:802-809`, `:864` | Weapon-only unit path (`amount <= 1` or non-weapon goes to the stack path; extraction by `Quantity` for non-weapons); `:162-183` capacity by `StackMax` | Every equipment category takes the unit path; quantity 1 per slot |
| `Gameplay/NetworkLootContainer.cs:59-63`, `:69-70` | `LootInventory` and `FirstAcquisitionEligibleInventory` are per-template counts; only weapons have `WeaponUnits` records | Derived mirrors for all equipment; units for all equipment |
| `Gameplay/NetworkLootContainer.cs:511`, `:673-691`, `:771-773`, `:822-823`, `:865-866`, `:932-938`, `:957`, `:977`, `:997`, `:1122`, `:1416-1418` | Branches on `IsWeapon`; non-weapon equipment is added, removed and generated as a count (random content skips non-weapons at `:511`) | Branch on "is equipment"; non-weapon equipment is generated, added and removed as units |
| `Gameplay/NetworkLootContainer.cs:1443-1450`, `:1463-1475` | `CountOccupiedEntries` counts each non-weapon type as one entry whatever the amount; `CanHoldWeaponUnits` separates `nonWeaponTypes` from weapon units | Every equipment unit is one entry; N pieces of one template take N entries |
| `Gameplay/NetworkLootPickup.cs:47`, `:82`, `:432`, `:561-566` | One pickup holds `SynchronizedAmount` N of any item, equipment included; modifiers are valid only for a weapon with amount 1 | Equipment pickups have amount 1; producers (breakable and discard drops, initial content) spawn one pickup per unit |
| `Gameplay/RaidLootOriginPackedBuffer.cs:15-16` | Origin buckets are per catalog index with an amount (38 stacks) | Kept as the derived mirror above; unit origin is carried by the slot or the container unit |
| `Player/PlayerExpeditionLootSnapshot.cs:6`, `:65` (`Combined`), `:271` | Aggregated snapshot per `LootId`; per-unit list only for units with modifiers (`ModifiedWeaponUnits`) | `ExpeditionEquipmentUnit` for every equipment unit; aggregates only for non-equipment |
| `Player/Extraction/PlayerExtractionLootSaver.cs:370-395`, `:980` | `BuildSnapshot` aggregates every `catalogIndex` with an amount; the unit arrays hold only units whose modifiers are non-empty | **Built (T6a-5).** Equipment leaves the aggregate arrays; every unit goes in the staged arrays (`TryCaptureUnits`) |
| `Player/Extraction/ExtractionPayloadBuilder.cs:57-92` | Equipment amount N is rebuilt as N plain units "implied by the aggregate" (`:86-89`) | **Built (T6a-5).** No implied units: a plain unit is a staged zero-record unit |
| `Gameplay/LootEntry.cs:13` | An equipment `LootEntry` may be a stack (amount above 1) when not flagged `IsEquipmentUnit` | **Built (T6a-4).** Equipment entries are units of amount 1 (a legacy stack is split by `RaidAdmissionData.TryNormalizeEquipmentUnits`; `LootEntry` also carries the sockets and the armor level) |
| `Networking/RaidAdmissionData.cs:213-214`, `:262-290`, `:352`, `:438`, `:500-501` | Prepared equipment without an instance is folded into entries by amount; slots are `ceil(amount / StackMax)` | **Built (T6a-4).** Every prepared equipment piece is its own unit entry; a legacy backpack aggregate is split into units by the projection |
| `Networking/RaidAdmissionDataCodec.cs:29`, version 11 | Canonical aggregate form (no `IsEquipmentUnit`) | **Built (T6a-4).** Version 13 carries units only (a stack is rejected on decode); versions 11 and 12 still decode, and the catalog overload of `TryDecode` splits their stacks into units |

Persisted and backend data: no equipment amount above 1 exists at schema 3 or later. The backend validators require `amount === 1`
for equipment items (`backend/src/services/ItemInstances.js:112` for stored items, `:210` for Raid results), and
`ExtractionCommitService` gives every equipment unit one free slot and never merges. Schema 2 stacks were split into one entry per unit by the migration of section 4.2, and stored legacy
results became amount-1 entries; the migration precedes rollout. The older non-instance form (`normalizeItems`) is only
used for owners below schema 3 and is not reachable from a Raid of this contract.

What the player visibly gets, and what does not change:

- World containers and enemy drops: identical pieces no longer share an entry. Three plain boots of one template used to take one of
  the six entries and now take three, so a chest holds fewer identical armor pieces; each piece shows as its own cell, as weapons
  already do. A corpse keeps its own capacity (30 backpack units plus 8 equipment slots), unchanged in kind.
- Ground: a pickup that holds a stack of N equipment pieces becomes N pickups. Take All is one transfer per unit.
- Backpack: no change for the current assets, since each piece already takes one slot (`StackMax` 1; admission already counts
  `remaining` equipment entries as slots). The guarantee is now enforced instead of implied by data.
- Results screen (built, T6a-5b; user decision 2026-12-02, "Sí, pieza por pieza"): the Results loot grid, for the extracted summary and for the
  lost summary and the Town loss notice, lists equipment one entry per piece and never as an aggregate; a repeated piece never
  shows "x2". Non-equipment keeps one entry per `LootId` with its amount. The Results code and the contract are in
  `ExtractionArchitecture.md`, "Results loot grid".

#### Transport points

| Point | How sockets travel (as built; the unit that built it is marked) | Rejected when |
| --- | --- | --- |
| Admission ticket and verification response (`AuthoritativeRaidAdmissionTicketCodec`, `RaidAdmissionVerifier`, `RaidAdmissionSnapshotMapper.TryProject`) | **Built (T6a-4).** Shape per section 4.8 (Raid result shape, socketable lootIds, no ids). `LootEntry` gains a socket set for non-weapon units (`GemSocketSet`, as `EquipmentInstance.GemSockets`) and the armor `upgradeLevel` (as `EquipmentInstance.ArmorUpgradeLevel`). The mapper keeps the raw socket list and the level; the template kind is bound at the first step that holds the catalog (see Admission rules) | The cases of the record rejection list (a level above 3, more sockets than the kind holds, a non-socketable gem, scaling on a shield) plus a wrong shape for the kind (a weapon-shaped block on armor, the armor shape on a shield with sockets) |
| Admission data built from the reservation (`RaidAdmissionData`, prepared equipment: `new LootEntry(eqLootId, 1, instance.Modifiers, isEquipmentUnit: true)`) | **Built (T6a-4).** Before T6a-4 this dropped `instance.GemSockets` and `instance.ArmorUpgradeLevel` of a shield or armor piece without any error. It must copy the socket set and the level into the `LootEntry`, so a non-weapon unit stays an equipment unit, and it stops folding equipment into amounts (`:213-214`, `:262-290`): every prepared and backpack equipment piece is its own entry of amount 1 | A prepared slot whose instance has sockets that the entry cannot hold is rejected, never built without them; an equipment entry with an amount above 1 |
| Admission token codec (`RaidAdmissionDataCodec`, versioned binary: versions 11, 12 and 13) | **Built (T6a-4).** Before T6a-4 it wrote and reads only `entry.Modifiers`, so a new socket set would be dropped silently. A new codec version writes the socket count, the gem lootIds and the armor level of each equipment unit; versions 11 and 12 keep decoding as before | A block that fails the socket rules fails the whole `TryEncode` or `TryDecode`; the token is never written without the sockets of a unit |
| Host admission validation and staging (`NetworkSpawnManager`: the `admission.TryProjectLoadout(_lootCatalog, ...)` sites for token validation and spawn, and the staging call that feeds `PlayerLootReceiver` and the equipment controller) | **Built (T6a-4, widened in US-95 T3).** The one catalog-aware step: binds each socket list to its template kind and maximum, then hands the records to the receiver and the nine equipment slots | See Admission rules |
| Prepared equipment, nine slots (`PlayerWeaponEquipmentNetworkController`: four hand modifier fields plus catalog indices for Helmet, Armor, Gloves, Boots, Necklace) | **Built (T6a-2); initialization from admission built (T6a-4); 9th slot Necklace added in US-95 T3.** Nine `[Networked]` `EquipmentUnitNetworkData` records, one per `EquipmentSlot`; `GetSlotModifiers` and `SetSlotModifiers` cover all nine; `CopyStateFrom` restores them and `Spawned()` never rebuilds them | A slot whose record fails decode for its template |
| Raid Inventory (`PlayerLootReceiver.LootModifiers`, 30 words) and its rules (`LootInventoryRules`) | **Built (T6a-2).** `NetworkArray` of 30 `EquipmentUnitNetworkData` records, in lockstep with `LootInventorySlot` through `LootInventoryRules`; every equipment unit of every kind takes its own slot with quantity 1 and a record (zero when plain); `TryReceiveEquipmentUnit` is the entry for a record | A record on a non-equipment item or that does not decode for its template kind; an equipment unit asked to stack, split or merge; quantity above 1 for equipment |
| Containers, enemy drops and corpses (`NetworkLootContainer.EquipmentUnits`, formerly `WeaponUnits` with 34 units, 38 in T6a-3, 39 in US-95 T3) | **Built (T6a-3, widened in US-95 T3).** `EquipmentUnits` array of 39 (30 backpack slots plus 9 equipment slots), unit = catalog index and origin word plus a record, for every equipment piece of every kind. The aggregate dictionary keeps only a derived per-template count (see "No equipment stacking in the Raid") | No free unit record; the container entry limit of 6 (every equipment unit is one entry, plain or not); a record that does not decode for its template; an equipment amount other than 1 |
| Ground pickup and breakable drops (`NetworkLootPickup.Modifiers`, `BreakableObject`) | **Built (T6a-3).** `Modifiers` is a record; an equipment pickup always has amount 1 and the zero record when plain; `AreModifiersValidFor` accepts a record only when it decodes for its equipment template's kind; `BreakableObject` spawns N pickups for N pieces | Amount above 1 for an equipment template; a record on a non-equipment template; a record that does not decode for its template |
| Loot transfer between any two places (`RaidLootOriginTransfer.Record`, `LootTransferRequest.SourceUnitRecord`, `LootTransferRequestIdentity`, the `sourceUnitWord0` and `sourceUnitWord1` RPC arguments) | **Built (T6a-3).** The transfer carries the record; the guard compares the full record (two words), so a replaced unit never substitutes another. The RPC argument is two ints and the identity hash combines both | The observed record differs from the unit at the source (`ContainerUnavailable`) |
| Equip, unequip, container equip (`RaidLootOriginTransfer` through `SetSlotModifiers`) | **Built (T6a-2) inside the player; container equip built (T6a-3).** The record moves between backpack and equipment slot beside an origin-only transfer, for armor, shields and necklaces too. A container hands over the record on the transfer and `PlayerWeaponEquipmentNetworkController` reads it (`TryReadCarriedUnit`), so equipping from a container keeps a weapon with three or four sockets and a socketed or leveled shield/armor or imbued/socketed necklace whole | A record that does not decode for its template (`ItemNotOwned`) |
| Corpse capture (`PlayerExpeditionLootSnapshot.EquipmentUnits`, `ExpeditionEquipmentUnit`, `PlayerCorpseGenerationController`) | **Snapshot built (T6a-2), container built (T6a-3), widened to 39 in US-95 T3.** `PlayerExpeditionLootSnapshot.EquipmentUnits` (`ExpeditionEquipmentUnit`) lists every equipment unit, plain ones included: backpack slots first, then the nine equipment slots. The corpse container loads all of them with their records (`TryLoadExactContent` over the units); `ModifiedWeaponUnits` remains only as the one-word weapon projection of the admission matcher | A snapshot the container cannot represent (more than 39 units, an index or origin that does not fit a unit) fails the corpse through `FailAndCompensate` before anything is loaded or cleared |
| Extraction commit, State Authority publish and Input Authority commit (`ExtractionPayloadBuilder`, `PlayerExtractionLootSaver`) | **Built (T6a-5, extended to 9th slot in US-95 T4).** Two RPCs paired on the result sequence: a unit stage (every equipment unit and the nine slot records, two words each) and a commit (non-equipment aggregates, slot indices, count and digest); see `ExtractionArchitecture.md`, "T6a-5 as built" | Any unit that cannot be decoded, a count mismatch, or a stage and commit that disagree |
| Dungeon variants and drops (`WeaponInstanceGenerator`) | Unchanged for weapons: the same seeds yield the same logical variant (0-2 sockets). Non-weapon pieces are generated as plain units (zero record), one unit per piece; probabilities of pre-unlocked sockets are a Loot Tables parameter | None new |
| Presentation (`DragPayload`, `RaidInventoryPresenter`, `RaidInventorySlotData`, `RaidLootPanelPresenter`, `RaidLootTakeAllState`) | **Backpack cells built (T6a-2):** `RaidLootPanelPresenter` and `RaidInventorySlotData.CreateInventorySlot` read the record, and a backpack drag keeps it because it is addressed by slot and revision. **Container cells built (T6a-3):** every equipment unit is its own cell with its record (`SourceUnitRecord`), `DragPayload` and `RaidLootTakeAllState` carry it, and Take All is one transfer per unit. Showing Raid sockets in tooltips and the socketing action are T6b | None new |

#### Admission rules

- The backend already validates schema 5 pieces (section 4.8) and the reservation is built from validated documents; the Raid
  never receives a shape the backend would reject. These rules are defense in depth against a forged or stale ticket.
- Weapon and shield blocks are both `{ gemSocketCount, gems }`, and an unscaled weapon is indistinguishable from a shield without
  the template. Today `RaidAdmissionSnapshotMapper.TryProject` takes an optional catalog and both production call sites omit it
  (`AuthoritativeRaidAdmissionTicketCodec`, `RaidAdmissionVerifier`). They stay catalog-free (they only parse the
  JSON and keep the raw socket list) and moves the kind and maximum check to the first catalog-aware step: the host loadout
  validation (`RaidAdmissionData.TryProjectLoadout`, which calls `RaidLoadoutRules.TryValidate`, at the `NetworkSpawnManager`
  sites; then `PlayerLootReceiver.TrySetLoadout` and `PlayerWeaponEquipmentNetworkController.TryInitializePreparedEquipment`).
  `EquipmentInstance.TryValidateRaidTransport` stops rejecting by count and keeps only the representability checks.
- Admission checks, in this order: known template; equipment template for any socket block; shape matches the kind (armor shape
  `{ upgradeLevel, gemSocketCount?, gems? }` with `upgradeLevel` 0..3 carried into the record, shield `{ gemSocketCount, gems }`
  with no `upgradeLevel`, weapon shape);
  canonical form of section 4.8 (a Helmet, Armor, Gloves or Boots piece with no sockets omits both fields and an explicit count 0
  is invalid there; a weapon keeps `gemSocketCount: 0` as today and a shield with no sockets has no block); count at most the kind
  maximum; each gem socketable and encodable. No gem
  compatibility check.
- The loadout matcher (`RaidAdmissionLoadoutMatcher`) compares the full record for every unit and every slot, so a spawned
  loadout that lost a socket fails the match instead of passing.
- Where the player sees a rejection: unchanged from today. The ticket is decoded and the loadout validated after the reservation
  exists, so a rejection is late and follows the existing admission failure and reservation rollback path
  (`RaidAdmissionDiagnostics`, `RaidAdmissionAbortPolicy`). T6a adds no earlier check; because the Raid cap now equals the
  persisted maximum, the only expected rejections are forged or corrupt data.
- Ticket size: sockets add about 35 bytes per gem to the JSON. My estimate for the worst loadout (38 units, four to five gems on
  the largest pieces) is about 10 KB of JSON and about 13 KB after base64, against `RaidAdmissionPayloadChunking.MaxPayloadBytes`
  16384. **Measured (T6a-4):** the worst loadout (38 units, weapons with four sockets and scaling, chests with five sockets and a
  level, shields and armor slots full, the longest gem id) is a ticket of 13,931 bytes and an admission token of 9,077 bytes, both
  under 16,384 (`WorstCaseLoadout_OfThirtyEightFullySocketedUnits_FitsTheTicketAndTheTokenBounds`). A ticket over the limit is
  rejected (`TrySplit` and the decoder already refuse it); it is never truncated.

#### Gem identity and origin

The Raid keeps its identity model: gems are catalog indices, not instances; extraction issues new ids and origins (section 7).
What this means for a gem socketed in the Dungeon:

- A socket holds no Raid provenance. Its gem leaves its Raid origin bucket when socketed (T6b) and travels inside the piece's
  record; the piece's bucket covers the unit. Raid origin accounting does not read sockets today either (no gem handling in
  `PlayerExpeditionLootSnapshot` or the extraction origin code, checked by search), so weapon gems are already outside Raid XP
  eligibility; T6a does not change that. Decided 2026-12-02 ("No cuenta, como hoy"): a socketed gem is not Raid XP eligible,
  and the record carries no per-socket origin bit.
- On extraction every gem unit, loose or socketed, takes the Origin of section 7: the Origin of a reserved gem of the same
  `lootId` that the player brought in, consumed one to one with cross-class fallback (`gemOriginResolver`: own pool first, then
  the other pool, then `"dungeon"`), otherwise `"dungeon"`. A Town gem brought loose and socketed in the Dungeon therefore
  returns with the Town Origin by the cross-class rule; a gem found in the Dungeon returns with `"dungeon"`. The reservation
  pools already read `instance.modifiers.gems`, which has the same shape on every piece.
- Known limitation, extended: two gems of the same `lootId` and different Origin may swap Origin when they return, now also
  inside non-weapon pieces. Counts of each Origin per `lootId` are preserved.
- Game Design Doc 25, section 3: "Todo ítem generado en Dungeon conserva Origin del mapa original; los creados originalmente en
  Pueblo tienen Origin=Pueblo" and "Cambiar de dueño, transferir, engarzar, equipar, saquear cadáveres o mover entre contenedores
  no modifica Origin." Section 3 also says "luego se registra su primera extracción exitosa sin modificar Origin", while section
  16 says "La extracción convierte todos los ítems recuperados en Origin=Pueblo después del cálculo de XP." and "Una gema puede
  ser obtenida, almacenada, transferida, engarzada y extraída sin perder InstanceID ni duplicarse." Those statements conflict with
  each other and with the as-built model (new ids on commit, Origin by equivalence). They are flagged for Game Design and do not
  change this contract; see "Open decision".

#### Network cost

A word is 4 bytes. Sockets change only on loot, equip and socketing events, which already change aggregates and slots.

| Prefab | Before T6a (words) | As built (words) | Delta | Derivation |
| --- | --- | --- | --- | --- |
| `NetworkPlayer` | 1997 (ceiling 2048) | 2085 (T6a-3) -> **2130 (US-95 T3)** | +88 (T6a) + 45 (US-95) | T6a: receiver/hands/armor/corpse container; US-95: ninth equipment slot + 39th corpse container unit (`RaidLootOriginWordCountTests` pinned at 2130; T11 Raid sort adds 0 words) |
| `LootContainer` | 1436 (pinned equal) | 1482 (T6a-3) -> **1508 (US-95 T3)** | +46 (T6a) + 26 (US-95) | 34x2 -> 38x3 (T6a-3) -> 39x3 units (`MaxWeaponUnits = 30 + SlotCount`) |
| `NetworkEnemy` | 1538 (pinned equal) | 1584 (T6a-3) -> **1611 (US-95 T3)** | +46 (T6a) + 27 (US-95) | composes the same container component |
| `LootPickup` | 27 (ceiling 192) | 28 measured | +1 (+4 B) | modifiers one word becomes two (unchanged in US-95) |
| `NetworkRaidParticipant` | — | **576 measured (US-95 T3)** | — | `ResultsLootAmounts` capacity widened to 39 |

- Re-checked under the no-stacking rule and US-95 (every equipment piece is a unit with a record): the sizing covers the worst case in which every unit carries a record: 30 receiver records, 9 slot records, 39 container units (30 backpack
  plus 9 equipment slots) and one pickup record. Making plain units records adds no capacity; it only means the arrays are
  used more often. The cost of the rule is behavioral (entries, pickups), not network words.
- The 2048 maximum of the player prefab was a test ceiling (`RaidLootOriginWordCountTests`), not a Fusion limit;
  `NetworkProjectConfig.fusion` declares no state size limit. The forecast of 2039 left 9 words of headroom but did not count the
  player's own corpse container: the measured total after T6a-3 is 2085, 37 words above that ceiling, so the T6a-3 re-pin sets the
  player ceiling to the measured 2085 on purpose. Checked in T6a-3: the Fusion 2.1.1 documentation and the vendored runtime state no
  per-object size limit (see "Fusion size limit" in "T6a-3 as built"), so the pin stays at 2085; array overhead and snapshot
  compression remain *unverified*.
- Container and enemy ceilings are equality pins; the re-pin is a deliberate result of this contract, set to the measured values
  after implementation.
- Alternatives measured on paper. A separate two-word socket struct next to the old weapon word: three words per record, player
  about +80 (about 2077), over the ceiling. One word with a 6-bit gem ordinal (39 socketable gems, five sockets in 30 bits)
  carries sockets but not the scaling, so it still needs a second word and gives the same two words with an extra catalog
  mapping layer: no saving.
- *Unverified*: Fusion's delta replication and snapshot compression (assumed to send only changed words), and the number of
  containers and corpses in one Raid. The full state cost at join is about 168 B per player and 184 B per container in range.

#### Backward compatibility

- A weapon with at most two sockets keeps its logical variants for the same seed and its extraction result. A non-weapon piece
  with no sockets and level 0 keeps its behavior except one deliberate, user-decided change: it no longer stacks or aggregates
  (see "No equipment stacking in the Raid": its container entries, pickups and payload entries). The on-wire Fusion layout changes
  (gem fields move, count grows to three bits), which is internal: no packed Raid word is persisted. Verified: the pending extraction commit stores `ItemData`
  and `PreparedEquipmentData` (ID-free instances), not packed ints, so no versioned decode of old words is needed.
- Tests that assert `PackedValue` or exact word counts are updated deliberately; behavior tests are not weakened.
- Armor `upgradeLevel` (in scope of T6a, decided 2026-12-02: "Arreglarlo en T6a"). As built, the Raid does not carry it:
  `RaidAdmission_AcceptsUpgradedArmor_WithoutCarryingTheLevel` pins that the level is validated and dropped (TASK-303 follow-up,
  section 1), and `ExtractionPayloadBuilder` rebuilds armor as plain, a silent loss of a paid upgrade. T6a carries the level
  (0..3) in word 1 bits 24-25 of the record, so a paid upgrade survives admission, every Raid move, extraction and Host
  Migration. That test is changed deliberately in the implementation: it must now assert that the level reaches the prepared
  equipment and the backpack unit; `RaidAdmission_RejectsInvalidArmorLevel` (level 7) stays. Like every equipment piece, an
  upgraded armor piece is a unit with a record. The extraction body sends the carried level in `upgradeLevel` (an armor level with no sockets is the section 4.4
  form `{ upgradeLevel }`, valid for owners below schema 5).

#### Host Migration restore and final pins (T6a-6 as built)

- *Rule.* Every networked field of the record owners is restored by `CopyStateFrom` and never re-initialized by `Spawned()`:
  `PlayerLootReceiver.LootModifiers` (30 records), the nine slot records of `PlayerWeaponEquipmentNetworkController` (four hands, four armor pieces, Necklace),
  `NetworkLootContainer.EquipmentUnits` (39 units) and `NetworkLootPickup.Modifiers`. The detail per owner is in
  `HostMigrationRecoveryArchitecture.md`, "Equipment unit records and gem sockets".
- *State-copy tests (PlayMode).* `EquipmentUnitStateCopyPlayModeTests`: the full 30-unit backpack with template, origin and record
  across the copy and two `Spawned()` replays of the receiver, the nine slots with template, origin and record of every kind (including Necklace), and
  the 39 units of a corpse container (`CorpseContainer_ThirtyDistinctBackpackTemplatesPlusNineDistinctEquipped_GeneratesTheCorpse`). They add to the container test with six units of every kind and the pickup test of every
  kind in `LootContainerSocketedUnitsPlayModeTests`, to `EquipmentCopyStateFrom_PreservesTheRecordOfAllEightSlots` and to
  `ReceiverCopyStateFrom_PreservesTheRecordOfEveryKindAcrossSpawnedReplay` in `PlayerLootReceiverWeaponModifiersPlayModeTests`.
  Each of the new tests first asserts that its comparison fails on the object that has not been copied yet.
- *Final pins (`RaidLootOriginWordCountTests`).* Historical T6a-6 words: `NetworkPlayer` 2085, `LootContainer` 1482, `NetworkEnemy` 1584, `LootPickup` 28; current US-95 measured words: `NetworkPlayer` **2130**, `LootContainer` **1508**, `NetworkEnemy` **1611**, `LootPickup` **28**, `NetworkRaidParticipant` **576** (`EquipmentUnitNetworkData` 2 words, `ContainerWeaponUnit` 3 words). The
  four prefab totals are equality pins; the test comments cite the source of each value.
- *Corpse `EquipmentSlot` attribution (as built, 0 extra Fusion words).* `ContainerWeaponUnit` bit-packs `EquippedSlot` (`EquipmentSlotRules.IsValidSlotValue`, 4 bits, bits `14..17`) into `_catalogIndexPlusOneAndOrigin` alongside the 5-bit origin (`0..31`) and 9-bit `catalogIndex + 1` (`1..256`), leaving all prefab word counts unchanged (`2130/1508/1611/28`). `ExpeditionEquipmentUnit` and `PlayerExpeditionLootSnapshot` preserve each equipped slot on defeat, while backpack units and player deposits into a corpse always carry `EquipmentSlot.None`.
- *Worst-case admission ticket (US-95 T3).* Thirty backpack units plus nine equipped pieces: 14,084 bytes ticket / 9,163 bytes token against the 16,384 `MaxPayloadBytes` limit (40 entries still refused).

#### Dungeon socketing from the backpack (TASK-344 T6b as built)

Doc 25 section 6: "El engarce se realiza desde Inventario, tanto en Pueblo como en Dungeon, sin costo adicional y de forma inmediata
una vez validada la acción. El jugador debe estar inmóvil y fuera de combate (al menos 5 s desde daño recibido o acción ofensiva); el
daño cancela una acción pendiente." Scope decided by the orchestrator: in the Raid a gem in a backpack slot goes into an equipment
piece in a backpack slot; equipped pieces are out of scope (as in Town) and are a follow-up.

- *Pending action.* By user decision ("La confirmación abierta") the pending action is the open preview and confirm window
  (`RaidGemSocketSession`, drag a gem onto a compatible backpack piece). Damage received while it is open closes it and sends nothing;
  cancelling changes nothing. On confirm one request goes to State Authority (`PlayerLootReceiver.TryRequestSocketGem`, an Input to State
  RPC with a sequence and one request in flight), which validates on a simulation tick and installs immediately.
- *Every accepted request is answered exactly once, even after a reconnect.* The sequence fields are plain C#. On a reconnect into
  the same Raid the host keeps its avatar (only Input Authority is reassigned) and remembers the last sequence it processed, while the
  client gets a fresh receiver whose counter restarts, so its first request used to be dropped silently as a replay and the client
  stayed "pending" with the whole inventory locked. Design: the host never drops a request without an answer. The same request
  delivered twice (equal to the queued one) is ignored because the first copy is answered; a sequence at or below the last processed one
  is rejected as `StaleRequest` (never installed, so replay protection is kept) and answered; a request that finds another one queued is
  answered `Unavailable`. Every answer carries the host's last processed sequence and the client resumes its counter above it, so the
  retry after a reconnect goes through. The client also marks the request in flight before the send, because on the host that is also
  the client the answer can arrive inside the call itself.
- *Damage cancel on every peer.* `CharacterBase.ApplyDamage` runs on State Authority only, so the cancel travels as state: the new
  `[Networked] PlayerCharacter.LastDamageTickPlusOne` (zero means never damaged, so `Spawned()` initializes nothing and `CopyStateFrom`
  restores it in a Host Migration) is written in `PlayerCharacter.OnDamageApplied`, next to the consumption and lockpicking cancels. The
  session records it when the window opens and closes when it changes. The same hook also drops a request that is queued on State
  Authority and not yet processed (answered as `InterruptedByDamage`, never left unanswered). A request already in flight when the damage
  lands is rejected by the host's own 5 s rule.
- *Host validation* (`RaidGemSocketRules.TryApply`, pure; nothing changes on a rejection). Order: the player can act (alive, not Downed,
  stunned, consuming, falling or lockpicking, no active ability, no weapon attack executing or pending, not `Extracted`, match in
  progress); immobile (`PlayerMovementNetworkController.IsMoving` or a non-zero input move direction, read in `FixedUpdateNetwork`); out of
  combat; the two slots still hold the previewed templates and the full target record (the stale guard of the T6a-3 transfer, no
  inventory revision, so an unrelated pickup does not invalidate a preview); the gem is socketable; the piece kind accepts the gem
  (`GemSocketCompatibilityRules`); the record decodes; a socket is free. The commit takes one gem out of its slot
  (`LootInventoryRules.TryExtract`) and sets the record (decode, `TryInstall` in the lowest empty socket, re-encode with the
  `EquipmentUnitNetworkData` encoders, weapon scaling and armor level preserved) in one `WriteSlots`. No cost.
- *Five seconds.* `5 * Runner.TickRate` ticks since the most recent of the last damage received and the last offensive action;
  `elapsed >= required` is out of combat (exactly 5 s is allowed). The rate is the runner's, never hard-coded. Offensive action, by user
  decision ("Habilidades y arrojables (Recomendado)"): a weapon attack release, any accepted ability use, and any accepted thrown
  consumable (dagger, bomb, smoke bomb). `PlayerCombatNetworkController.LastOffensiveActionTick` is the single read point: the later of
  `LastAttackReleaseTick` and the new `[Networked] LastUtilityOffensiveTickPlusOne` (zero means none, so a fresh spawn initializes nothing
  and `CopyStateFrom` restores it). State Authority writes the new tick through `RecordOffensiveAction()` at the two accepted-action points
  only: `PlayerAbilityRuntimeNetworkController.TryStartExecution` right after the execution is written, and
  `PlayerConsumableNetworkController` right after a throw's unit is paid. A rejected request writes nothing. Both read as -1 for "never"
  (a never-written networked int reads 0, which is also treated as none).
- *Network cost.* Two new networked ints on the player, `PlayerCharacter.LastDamageTickPlusOne` and
  `PlayerCombatNetworkController.LastUtilityOffensiveTickPlusOne`: `NetworkPlayer.prefab` 2085 to 2087 words (+8 B), pinned in
  `RaidLootOriginWordCountTests`. The container, enemy and pickup do not hold these components and are unchanged. The RPCs add no state
  and no prefab edit was needed.
- *Accepted choices.* Extraction is locked only once `Extracted` (the unit staging happens after it). A hit that is fully mitigated or
  blocked never reaches `OnDamageApplied` and does not count as damage received. Reviving another avatar is not gated. The ability and
  thrown-consumable scope of "acción ofensiva" is the user decision above; Game Design may still refine which abilities count.
- *Tests.* EditMode `RaidGemSocketRulesTests` (27): moving, cannot act, the 5 s boundary for damage and for attacks, the most recent of
  both, the never-sentinels, lowest empty socket, stack consumption, weapon scaling kept, incompatible, elemental, no free socket, not
  representable, stale and malformed requests, and that every rejection leaves the backpack unchanged. PlayMode
  `RaidGemSocketingPlayModeTests` (13): host install, moving, recent damage, damage closing an open window with zero requests sent, cancel,
  confirm, a reconnect with a fresh client sequence (answered, then the retry installs), damage before the next forward tick
  (`InterruptedByDamage`, backpack unchanged), `CopyStateFrom` of the last damage tick and of the last offensive tick, and the nested
  `OffensiveActions` fixture (real ability use and real dagger throw each reject with `InCombat`, and a control with no action
  installs); all pass. The real multi-process path (a remote client's window closing on the replicated damage tick) is not covered by a
  single-runner test and stays on the manual checklist of T7.

#### Imbuing in the record (TASK-348 T3, as built)

The imbuing of section 4.9 travels in the same two-word record: no new networked field for equipment and no size change (the bits were
reserved by TASK-344), so every owner of section 6.4 carries it with no further change. Layout above (word 1 bits 26 to 31).

- *Lossless or rejected.* Encode and decode reject an invalid imbuing (element bits set with the imbued flag clear, or the reserved bits 27-28 set) and a piece that cannot carry it (a training weapon, as for the backend); nothing is
  stripped silently. Gem to piece and imbuing compatibility are unrelated: the imbuing never takes a socket.
- *The one-word weapon carrier cannot hold it.* An imbued weapon is unrepresentable in `WeaponInstanceModifiersNetworkData`, like a weapon
  with three or four sockets, and travels only through the record paths; `TryFromUnit` rejects it explicitly.
- *Admission.* The token version **14** is written only when a unit carries an imbuing; versions 11 to 13 keep their bytes and reject the
  `imbue` key. The imbue block is `{ element }` (TASK-363): the strict reader refuses a version 14 token that still carries `level`, and the version is not bumped (a private, short-lived value). The loadout matcher compares the full record, so an imbuing lost between ticket and spawn fails the match. A worst-case
  loadout of imbued units is a ticket of about 16,065 bytes against the 16,384 limit (`MaxPayloadBytes`); a ticket over the limit
  is rejected, never truncated.
- *Three silent drops fixed.* The imbuing was lost without an error in: `ProfileInventoryRules.TryAggregate` (shields and armor aggregated into the reservation without it); `TryEncodeModifiers` and `TryEncodeEntryModifiers`, which treated an imbue-only unit as plain;
  and `RaidGemSocketRules`, which re-encoded a socketed unit without it.
- *Loot carriers.* `LootEntry` gained `PieceImbue`, `Imbue`, `HasImbue`, `CarriesUnitData`, `ForInstance` and a `PieceShape` that tells a
  shield shape from an armor shape without a catalog. The reservation aggregate, the receiver and equipment encoders and Raid socketing carry the
  imbuing.
- *Extraction.* The extraction payload requires owner schema 6 for an imbued unit (`ExtractionArchitecture.md`) and the ID-free result
  modifiers JSON writes `imbue` last in the canonical shapes of section 4.9.
- *Host Migration.* No new `[Networked]` field: the records are restored by `CopyStateFrom` as in the previous subsections.

#### Not verified

Left open by T6a, to be checked by hand (the checklist is in the T7 row of `odd/tasks/task-344-gem-sockets.md`) or measured:

- The real multi-process Host Migration (a Host plus two Clients, a migration in the middle of a Raid). No single-peer runner is
  `IsResume`, so `HostMigrationRestoreUtility.IsRestoreSpawn` is never true in the tests: the `Spawned()` of the equipment
  controller, the container and the pickup skip their fresh-spawn initialization only behind that guard, and the tests replay
  only the receiver's `Spawned()`, which has no such guard. The state-copy tests do not claim the migration.
- The transfer RPC and the extraction RPCs (unit stage and commit) over the wire between two peers: the argument shapes, the
  pairing on `resultSequence` and the Fusion 512-byte RPC limit are asserted by size bounds and by single-runner tests only.
- Delta replication cost: the assumption that only changed words are sent (collection elements generate traffic only when they
  change) and the snapshot cost at join, about 168 B per player and 184 B per container in range, are not measured on a real
  session. The 2085-word player is a test pin, not a Fusion limit.
- The mutation checks owed for T6a-5 (the extraction builder) and T6a-5b (Results presentation): the Editor was blocked by a modal
  dialog during them, so those units have their GREEN evidence but not their mutation evidence.

#### Decisions and open decisions

Decided on 2026-12-02 (user): armor `upgradeLevel` carried in the record (above); socketed gems are not Raid XP eligible and have
no per-socket origin bit (Gem identity and origin); a socketed non-weapon piece takes its own world-container entry ("Sí, un
espacio cada una"), and by the later correction "ningun tipo de equipamiento tiene que apilarse" no equipment of any kind stacks
or aggregates in the Raid, plain pieces included (No equipment stacking in the Raid). Decided by the orchestrator: the extraction commit splits into a unit-staging
RPC plus a commit RPC paired on `resultSequence` (`ExtractionArchitecture.md`), and the network cost above and the deliberate
re-pin of the container and enemy word-count equality pins are accepted.

Also decided on 2026-12-02: the Results loot grid lists equipment piece by piece ("Sí, pieza por pieza", user), and "no
aggregates" means no stacking in storage, capacity, transport and presentation while the derived per-template counters stay as
internal accounting for origin and XP (orchestrator technical decision).

Open decision, for Game Design: resolve the Doc 25 contradictions on Origin after extraction (section 3 against section 16) and
on `InstanceID` across the Raid ("sin perder InstanceID"), quoted above. This contract keeps the as-built model until they answer.

### 6.5 Conventional gem effects (TASK-345, as built)

Source: Game Design Doc 25 §8 (effect per gem and size) and §14 (the numbers are playtest baselines, not structural rules).
This section covers the nine conventional gems; the three special gems are §6.6 and elemental gems change nothing.

**Values and caps.** `GemEffectTable` (pure, immutable) holds one value per conventional type and size plus the caps
(`GemEffectCaps`); `GemEffectTable.Default` is the Doc 25 §8 table. `GemEffectConfig` (ScriptableObject,
`Assets/Scriptable Objects/GemEffectConfig.asset`) is the designer-facing source: `TryBuildTable` validates it and
`GemEffectConfig.TryResolveTable` returns the table. Fortaleza, Energía and Maná are flat amounts (HP, Stamina, Mana); every
other gem is a fraction. Caps by gems: Rapidez +40%, Agilidad +20%, Guardián 40%, Concentración 40%; Protección Física,
Protección Mágica and the flat resources have none. Runtime owners hold a serialized `GemEffectConfig` reference
(`NetworkPlayer.prefab`, and the Town and Raid presenters).

**Aggregation.** `GemEffectAggregator.Aggregate(equipped, activeSet, resolveLoot, table)` returns `GemEffectTotals`
(`MaxHealthBonus`, `MaxStaminaBonus`, `MaxManaBonus`, `AttackSpeedBonus`, `SprintSpeedBonus`, `PhysicalProtection`,
`MagicProtection`, `GuardianReduction`, `FocusReduction`):

- Flat and percentage bonuses add up across gems (Fortaleza, Energía, Maná, Rapidez, Agilidad).
- Reductions compose multiplicatively, `1 - product(1 - p)` (the two protections, Guardián, Concentración), then the cap applies.
- A gem unknown to the catalog or not conventional contributes nothing here (special gems: §6.6); no base attribute points are granted.
- **Active pieces** (`GemEffectRules.IsSlotActive`): helmet, chest, gloves and boots count while equipped; weapon and shield
  sockets count only for the active Weapon Set (Doc 09 §11). Unequipping a piece or switching the set removes its effect.

**Runtime source.** `PlayerWeaponEquipmentNetworkController.TryGetGemEffects(out GemEffectTotals)` is the one runtime read.
It decodes the replicated `EquipmentUnitNetworkData` records of the active slots (§6.4) through `EquippedGemEffectProjection`,
so there is **no new networked state**: Input and State Authority, every proxy and a Host Migration successor derive the same
totals from the same records. The projection caches by equipment revision, active Weapon Set and loot catalog (three
comparisons per steady-state read). No equipment is `GemEffectTotals.None`.

**Where each effect applies.**

| Effect | Consumer | Rule |
| --- | --- | --- |
| Fortaleza, Energía, Maná | `CharacterDerivedStatisticsCalculator.TryCalculate` (gem overload), read by `PlayerCharacter.TryGetRuntimeStatistics` and `TownCharacterStatisticsBuilder` | Maximum = floor(base derived + armor flat + gem flat); the avatar statistics cache is also keyed by the active set. The Chaos Coin multiplier is applied afterwards by `CharacterDerivedStatisticsCalculator.ApplyMaximumMultiplier` to that floored maximum and floored again (08 §5-§7: flat, then percentage, floor last). Current Health and Stamina clamp to the new maximum without a free refill |
| Rapidez | `PlayerWeaponEquipmentNetworkController.CreateExecutionParameters` → melee/ranged executor `CooldownSeconds` | `GemEffectRules.AttackInterval`: `T_base / (1 + Rapidez)`. Consumers: the hand's Attack Interval and the HUD cooldown. **Not** affected: damage, range, knockback, release delay, execution window, reload, ability cooldowns and the weapon tooltip interval. A change of the bonus re-resolves the prepared executor |
| Protección Física / Mágica | `PlayerCharacter.CalculateMitigatedDamage` via `GemProtectionMitigation.Apply` | Independent and multiplicative per damage type. Order: equipment defense (floored) → gem protection (unrounded) → shield absorption → `DamageTakenMultiplier`. True Damage bypasses it; elemental resistance is a separate layer |
| Agilidad | `PlayerMovementNetworkController.ResolveSprintMultiplier`, read only while sprinting | Sprint multiplier = base × treasure passive × (1 + Agilidad); the sprint sound logic is untouched |
| Concentración | `AbilityCostRules.ResolveCost`, used by `PlayerAbilityRuntimeNetworkController` for `CanSpend` and `TrySpend` | Mana costs only: `cost × (1 - Concentración)`, **not rounded** (Mana is a float; a ceil would void a 3% Fragmento on costs up to 33). Stamina costs and ability cooldowns are unchanged |
| Guardián | `GemEffectRules.GuardianBlockCost` | Pure, tested function of Doc 18 §4.4: `ceil(incoming × coefficient × (1 - guard stability) × (1 - Guardián))`, Guardián before the single ceil. **Combat does not charge it**: block Stamina cost is not implemented (follow-up, §9) |

**Failure behavior.** A missing or invalid `GemEffectConfig`, or a record that cannot be decoded, makes `TryGetGemEffects`
return false and logs one error; no `GemEffectTable.Default` is substituted. Consumers then refuse rather than guess: attacks
and equip validation fail, ability starts with a Mana cost are rejected (`ResourceUnavailable`), and the sprint and protection
layers add no bonus. The controller also resolves the configuration lazily, because another avatar component can read the
totals in its own `Spawned` before the controller's.

**Presentation.** `EquipmentTooltipPresentationBuilder` appends the effect line of each conventional gem (`GemEffectText`,
values from the same `GemEffectTable`). The Town character sheet (`TownCharacterStatisticsBuilder`) aggregates the prepared
loadout for `PreparedEquipmentLoadout.StartingWeaponSet`, the set a Raid starts in, so its maxima match the Raid, and adds a
row for each non-zero protection, Guardián block-cost reduction, attack speed, sprint speed and Mana cost reduction. Presenters
read the table through a `GemEffectTableCache` instance (serialized `GemEffectConfig`, one error, no default).

### 6.6 Special gem effects (TASK-346, as built)

Source: Game Design Doc 25 §9 (special gems), §2 and §5 (sizes and Perfect gems) and §14 (baselines, not structural rules).
Estabilidad, Sanación and Recuperación reuse the §6.5 pipeline: same `GemEffectConfig` asset, `GemEffectTable`,
`GemEffectAggregator`, `TryGetGemEffects` and failure behavior. No new networked state and no new owner.

**Totals.** `GemEffectTotals` gains `StabilityReduction`, `HealingBonus` and `RecoveryBonus` (fractions, already capped; zero
without the gem). The nine-argument constructor stays and sets them to zero.

**Config and defaults.** `GemEffectConfig` serializes `_stabilityPerGem`, `_healingPerGem`, `_recoveryPerGem` (0.25 each) and
`_stabilityCap` (0.75), `_healingCap` (0.5), `_recoveryCap` (0.5), all `[Range(0, 1)]`. `GemEffectTable.SpecialValues`
(`GemSpecialEffectValues`, one value per special type because special gems exist only as size Gem) and `GemEffectCaps`
(`Stability`, `Healing`, `Recovery`) carry them; `GemEffectTable.Default` is the Doc 25 §9 baseline and `TryCreate` rejects a
value or cap that is not a finite fraction between 0 and 1.

**Aggregation and rules.**

| Gem | Total | Rule (`GemEffectRules`) |
| --- | --- | --- |
| Estabilidad | Composes multiplicatively, `1 - product(1 - p)`, capped: `min(0.75, 1 - 0.75^n)` with the default | `KnockbackDisplacementFactor(reduction) = 1 - min(0.75, 1 - 0.75^n)`: 1, 0.75, 0.5625, 0.421875 for 0 to 3 gems, never below 0.25 |
| Sanación | Sums, capped: `min(0.5, 0.25 n)` | `ReceivedHealingMultiplier(bonus) = 1 + min(0.5, 0.25 n)`: 1, 1.25, 1.5, 1.5 |
| Recuperación | Sums, capped: `min(0.5, 0.25 n)` | `ConsumableStaminaMultiplier(bonus) = 1 + min(0.5, 0.25 n)` |

The same active-piece rule as §6.5 applies (`GemEffectRules.IsSlotActive`). A special gem counts only as a valid catalog gem (size
Gem). A special gem socketed as the **secondary effect of a Perfect gem** counts at 100% as one more special gem of its type,
because Doc 25 §5 gives a special secondary 100%; it is read from the socket instance, so a secondary on a non-Perfect gem is ignored.
A special gem is never the primary effect of a Perfect: special gems exist only as size Gem (Doc 25 §2), a special type with
any other size is invalid in the catalog, `GemDefinition` and persistence, and gem fusion (section 5.3) rejects it and never creates one.

**Runtime hooks.**

| Effect | Consumer | Rule |
| --- | --- | --- |
| Estabilidad | `PlayerMovementNetworkController` knockback start (`TryApplyKnockback`) | The stored `KnockbackDistance` is the distance resolved from the effective PE multiplied by `KnockbackDisplacementFactor`. PE, RE, the effective-PE replacement comparison, `KnockbackSequence`, the ability interruption and the duration (`KnockbackDurationTicks`) are untouched, so the avatar travels the same time over a shorter distance. Derived from the replicated equipment, so resimulation repeats it. No gem, or configuration that cannot be resolved (already reported once), leaves the displacement unchanged |
| Estabilidad (climbing) | `KnockbackFallRules.ShouldDetachFromClimb` | **Not scaled**: it compares the post-RE PE against a threshold and the avatar falls to a fixed anchor, with no horizontal displacement to reduce |
| Sanación | `CharacterBase.ResolveReceivedHealing(requested)`, called by `ApplyHealing` after validating the request and **before** the maximum Health clamp; `PlayerCharacter` overrides it with `requested × ReceivedHealingMultiplier(HealingBonus)` | Applies to every healing that goes through `ApplyHealing` (`HealthConsumableEffect`, Restauración, the Vital Drain self-heal), still bounded by maximum Health. The revive from Downed (`TryRestoreFromDowned`) restores its own value and is **not** scaled (decision of 2026-12-03); conventional healing stays rejected while Downed. Enemies and any other `CharacterBase` use the base implementation (unchanged amount) |
| Recuperación | none | Rule, totals and tooltip only; see §9 |

**Presentation.** `GemEffectText.TryDescribe` also describes special gems, from `GemEffectTable.SpecialValues`, and the equipment
tooltip lists them per socketed gem like the conventional ones: `−25% desplazamiento de knockback` (Estabilidad),
`+25% curación recibida` (Sanación) and `+25% Stamina de consumibles` (Recuperación). Without a table the line is omitted.
The Town character sheet adds no row for them.

### 6.7 Dungeon socket Altar (TASK-349, as built)

**Status: as built — TASK-349.** Doc 25 section 7: the Dungeon Altar is the second way to unlock sockets, for the sockets above what the
Blacksmith unlocks (section 5.1). It happens inside the Raid, on the unit records of section 6.4, and it adds no field,
schema or backend operation. This subsection owns the unlock rule, its cost and the two writes; the ritual, its reservation and its
interruptions are in [Player Interaction, TASK-349](PlayerInteractionArchitecture.md#task-349-dungeon-socket-altar), the spawn roll is in
[Raid Generation Lifecycle](RaidGenerationLifecycleArchitecture.md#dungeon-socket-altar-spawn-task-349), the Host Migration behavior is in
[Host Migration recovery](HostMigrationRecoveryArchitecture.md#dungeon-socket-altar-task-349) and the extraction of its outcome is in
[Extraction](ExtractionArchitecture.md#dungeon-socket-altar-outcomes-in-the-extraction-commit-task-349). The EditMode, PlayMode and backend
tests named below were observed failing (RED) and then passing (GREEN) on 2026-12-05 (`odd/tasks/task-349-socket-altar.md`); what remains
manual is a real multi-process Host Migration, a real disconnect, the in-game appearance rate and a real backend extraction round trip.

**One pure rule.** `SocketAltarRules` (`Assets/Scripts/Player/Equipment/`) validates and commits the whole unlock. `Evaluate` reads the
backpack slots, their records and the request and returns either a failure or the cost row and the record the target would hold; it
writes nothing. `TryApply` runs `Evaluate` and only then commits, on the spans it was given, so a rejection leaves the slots, the records
and the output untouched. A caller that must write elsewhere in the same step passes copies (below).

**Cost.** The row is chosen by the ordinal of the socket being unlocked, which is the current socket count plus one, never by the piece
kind. Doc 25 section 7:

| Ordinal | Rune Fragments (`RES_RUNE_FRAGMENT`) | Attunement Gems (`RES_ATTUNEMENT_GEM`) | Alternative: sacrificed piece, minimum ObjectValue |
| --- | --- | --- | --- |
| 1st | 2 | 1 | 200 |
| 2nd | 3 | 1 | 300 |
| 3rd | 5 | 1 | 500 |
| 4th | 10 | 2 | 1,000 |
| 5th | 15 | 3 | 1,500 |

- *Maximum.* The piece never exceeds `GemSocketRules.MaxSockets(kind)` (Weapon 4, Shield 4, Chest 5, Gloves 2, Boots 2, Helmet 1, the table
  of section 4.8). A piece at its maximum is rejected (`MaximumReached`) before any cost is read. The NPC count of section 5.1 does not
  limit the Altar: it unlocks the ordinals the NPC does not, the 3rd and 4th of a weapon or shield, the 3rd to 5th of a chest piece, the
  2nd of gloves and boots and the 1st of a helmet, and it also accepts a piece that has fewer sockets than its NPC count.
- *Materials.* Both materials are counted across every backpack stack, whatever its loot origin, and removed from the lowest slots
  first. The Stash, the equipment and containers are never read. Fewer than the row asks for is `InsufficientMaterials`.
- *Sacrifice.* One backpack slot holding exactly one equipment piece, never the target when the target is also in the backpack
  (`SacrificeIsTarget`). Its value is `NpcUpgradeRules.TryGetInstanceObjectValue`, the one public function: the same arithmetic as the
  projected value of the Town upgrade preview and the backend `objectValue(lootId, instance)`, with no new formula. A weapon is valued
  by its template value, its scaling grade and the flat first-socket bonus when it has any socket; a Helmet, Armor, Gloves or Boots
  piece by its template value and upgrade level; a shield by its template value alone (it has no level); every kind adds the value of its
  imbuing **and, since TASK-350, every installed gem at 100% of its ObjectValue** (section 4.10), so socketing a gem does make a piece a
  better sacrifice. (TASK-349 first shipped this rule with installed gems excluded; TASK-350 corrected it. A Raid record stores a gem only as a
  catalog index, so a Perfect with a secondary counts by size here, section 2.2.) A piece that
  is not equipment or whose record does not decode is `InvalidSacrifice`; a value under the row is `InsufficientSacrificeValue`. The
  sacrifice destroys the whole unit with its gems, sockets, scaling, armor level and imbuing: the slot and its record are cleared
  (`LootInventoryRules.TryExtract`).
- *Target.* A backpack slot with one valid equipment piece, or an equipped slot. An equipped target is read from the equipped record
  and returned grown in `equippedRecord`; the rule never writes equipment.
- *Growth.* The target record is decoded with the existing record rules and re-encoded with one more empty socket in the last position:
  every installed gem stays where it is, and the weapon scaling, armor level and imbuing are kept. A record that does not decode (a
  reserved bit set, a gem that no longer fits) is `NotRepresentable` and is never truncated or repaired, as in Raid socketing. The
  socket count lives in word 0 bits 12-14 of the record (section 6.4), so **the Altar needs no new record field**: it rewrites the same
  two words, and the Raid word-count pins do not move.

Failures, in `SocketAltarFailure`: `InvalidRequest`, `InvalidTarget`, `NotRepresentable`, `MaximumReached`, `InsufficientMaterials`,
`InvalidSacrifice`, `SacrificeIsTarget` and `InsufficientSacrificeValue`.

**The two writes.**

- *Backpack.* `PlayerLootReceiver.TryApplySocketAltar(request, commit, out equippedRecord)` is State Authority only. It reads the
  backpack state, runs `SocketAltarRules.TryApply` on copies and, when `commit` is true and the rule passed, writes the slots and
  records in one `WriteSlots`, the same path as Raid gem socketing (section 6.4, "Dungeon socketing from the backpack"), so the per-slot Raid
  loot origin ledger stays consistent and no tick shows the cost gone with the socket missing. With `commit` false it only validates.
  It refuses while the player is extracted. The materials and the sacrificed piece leave through that path; there is no second removal
  route.
- *Equipped record.* `PlayerWeaponEquipmentNetworkController.TryRewriteSlotRecord(slot, expectedCatalogIndex, expectedRecord,
  newRecord, commit)` is State Authority only and a compare-and-set of one slot: the slot must still hold the expected template and the
  expected record, and the new record must validate for that template, otherwise nothing changes. It writes the record with
  `SetSlotModifiers` and bumps `EquipmentRevision`, so the derived totals and the active weapon rebuild from the new record; the
  item and its Raid origin are untouched. `commit` false only reports whether the rewrite would be accepted, so the one method serves
  the validation and the write. The one-word weapon carrier limit of section 6.4 does not apply: the nine equipped properties already
  hold the full two-word record.
- *Completion order.* At the end of the ritual `NetworkSocketAltar` resolves the request against the AUTHORITATIVE backpack and equipment
  (the request names slots, never a record; `ExpectedInventoryRevision` guards against concurrent backpack reorders such as Raid Sort), then validates the backpack and the equipped rewrite without writing, then commits the
  backpack and the equipped record, all in one synchronous call. A piece or sacrifice that is no longer the one the player accepted at
  the start (its template or its record changed during the ritual) is never consumed: the completion is refused and nothing is written.

**Tests (observed RED, then GREEN).** EditMode `SocketAltarRulesTests` (the pure rule, with a synthetic catalog) and `EquipmentInstanceValueTests` (the public
instance value pinned against `NpcUpgradeRules.Preview` on the real catalog); PlayMode
`SocketAltarPlayModeTests` (materials, sacrifice, equipped target, maximum, completion failure with nothing consumed).

**Scope notes (updated US-95).**

- **Collar piece implemented (US-95 T6):** `GemSocketPieceKind.Necklace = 6` supports max 1 Altar-only socket (`NPC = 0`, +60 ObjectValue for the unlocked socket, compatible with offensive, defensive, and utility gems), and Altar rituals unlock that socket using the existing cost table (`FirstSocket`).
- Loot generated with sockets already unlocked is unrelated: it is a Loot Tables parameter (section 6.4, "Dungeon variants and drops"),
  and a piece that arrives with its sockets unlocked simply starts at a higher ordinal here.
- The Altar unlocks one socket per use and is spent for the Raid after one successful ritual; the use rules are in Player Interaction.

## 7. Extraction and reservation

- The host publishes items as `{ lootId, amount, modifiers? }`; equipment entries have
  `amount = 1`, and each gem unit is `{ lootId, amount: 1 }`. Sockets stay `[lootId | null]`. The
  backend validates modifiers against the Template rules (§2) and the socketable gem set; it
  rejects elemental gems, materials in sockets, instances or extra socket fields
  (`400 INVALID_INVENTORY`) before claiming the result. It does not regenerate seeds. This keeps
  today's trust model: the host is trusted, and signed results remain future work. Admission signs
  reserved gems the same ID-free way.
- On commit, every equipment entry and every gem unit (loose or installed, including equipment
  derived from the reservation) receives a **new** instance ID. Defeat keeps today's loss clear.
- **Gem Origin on commit** (*provisional* until the Docs 07/05 Origin contract): each extracted gem
  takes the Origin of a reserved gem instance of the same `lootId` that the player brought into the
  Raid, consumed one to one (a loose unit consumes reserved loose gems first and an installed one
  reserved installed gems first, then the other class); without an equivalent reserved gem the Origin
  is `"dungeon"`.
- **Known limitation:** because the Raid carries no gem identity, two gems of the same `lootId` with
  different Origin may swap Origin when they return. Identity across the Raid is a follow-up (§9).
- Dungeon variants (Template + `WeaponInstanceGenerator` roll on the host, *provisional* rules)
  travel by the same path.

## 8. Superseded statements (applied on approval)

- `PlayerCombatArchitecture.md` §3: instances "are not stored in LootEntry, Equipment or persistence
  until unique item identity is integrated end to end" becomes a reference to this document.
- `LocalPlayerPersistenceArchitecture.md`: item shape, schema v11/v3, migration.
- `CommerceArchitecture.md`: buy-back eligibility (disabled for equipment), instance sell price.
- `ExtractionArchitecture.md` / `LootInteractionArchitecture.md`: modifiers in the result payload,
  ID re-issue on commit, modifiers in pickups/containers/corpses.
- TASK-343 (gem contract): statements elsewhere that gem instances carry no provenance, that gems add
  flat weapon damage, or that the Raid catalog index is seven bits / 128 entries are superseded by
  §2, §6.2 and §6.3.
- `RaidInventoryUIArchitecture.md` (Town gem incrustation): confirmation, schema gate and refusal
  table follow §5 (gem instance ID, schema 3 or 4, `GEM_NOT_SOCKETABLE`).
- TASK-350 (gem economy): the statements that installed gems add their sell value on top of the equipment price, that installed gems add
  nothing to the ObjectValue or to the Altar sacrifice value, that gems are not sold by merchants, that loose gems are not buy-back eligible and
  that the Attunement Gem sells at 70 are superseded by sections 2.2, 4.3, 4.6, 4.10 and 6.7.

## 9. Open points (to confirm during implementation)

- **v10 local cache:** confirm in F2 whether any local-first Town path can mutate equipment before
  backend hydration; if so, v10 equipment must not be usable until hydrated.
- **Gem sell values on the backend:** the backend gem set and gem sell values come from
  `shopCatalog` (`GEM_CATALOG`); `item.instances.parity.test.js` keeps them aligned with the Unity gem
  assets.
- **Origin contract (Docs 07/05):** `town | dungeon` is *provisional*; the final Origin values (e.g.
  a map id) and how Origin feeds XP are defined by Game Design Docs 07/05. Changing them touches §2,
  §4.5 and §7.
- **FIX-157 (resolved):** Game Design Doc 25 section 2 decided deletion without compensation of the placeholder gems (section 4.7). The v3 read tolerance (`LEGACY_V3_GEM_IDS`, flat value 70) stays until the migration has run on the deployed database; removing it is a follow-up.
- **Gem identity across the Raid:** the Raid carries catalog indices only, so Origin can swap between
  same-`lootId` gems on extraction (§7). Carrying identity through Fusion state is a follow-up.
  TASK-344 T6a keeps this model; section 6.4 records the origin rule for socketed gems and the Game Design contradictions.
- **Attunement sell value (resolved by TASK-350):** `RES_ATTUNEMENT_GEM` now sells at 75 and the Rune Fragment at 12, from
  `config/gemEconomy.js` (section 2.2). The Attunement Gem is still a weekly demand candidate (a sell bonus), which is a Game Design
  decision. The Rune Fragment is a permanent, unlimited offer of the General Merchant at 40 Gold (user decision), through the existing
  non-gem purchase route.
- **Loot secondary of a Perfect taken into a Raid:** a conventional Perfect carried into a Raid returns without its secondary effect,
  because no secondary crosses the Raid (the unit record and the result body carry gems by catalog index). Carrying it needs the identity
  follow-up above.
- **Loot secondary of a Raid Perfect, scope:** only a conventional Perfect rolls it, following the fusion precedent (assumption, to be
  confirmed by Game Design); elemental Perfects never do.
- **Host/Client Raid check:** the 8-bit catalog index (§6.3) must be verified in a Host/Client session
  before `INVENTORY_GEM_PROTOCOL_GATE` is enabled; the Unity v4 Town protocol and install by instance
  are implemented (§5).
- **Collar piece (TASK-345 — resolved by US-95):** US-95 added `EquipmentSlot.Necklace = 9`, `GemSocketPieceKind.Necklace = 6` (max 1 Altar-only socket, compatible with offensive/defensive/utility gems, `GemEffectRules.IsSlotActive` active regardless of Weapon Set, +60 socket ObjectValue, and defensive elemental imbuing at +180 ObjectValue / 15% resistance with 75% multiplicative cap).
- **Guardián is not charged (TASK-345, S7):** block Stamina cost and Guard Break (Doc 18 §4.4) are not implemented. Guardián is
  computed, capped, shown and covered by the pure `GemEffectRules.GuardianBlockCost`; charging it in combat is a follow-up.
- **Recuperación has no consumer (TASK-346):** no Stamina-restoring consumable exists in code or in Doc 14, so
  `GemEffectRules.ConsumableStaminaMultiplier` and `GemEffectTotals.RecoveryBonus` are computed, capped and shown in the tooltip but
  nothing applies them (decision of 2026-12-03: "Regla + tooltip, enganche pendiente"). Hooking it up, never to passive
  regeneration, waits for such a consumable.
- **Conventional secondary effects are not aggregated (outside TASK-346):** the TASK-345 aggregator ignores the secondary effect
  of a Perfect gem when it is conventional, while Doc 25 §5 gives it 75% of its magnitude. Only a special secondary counts today
  (§6.6). A follow-up must define the 75% rule and the table entry it reads.
- **Raid tooltips without gem effects:** Raid-mode equipment and loot tooltips pass no instance for equipped slots, so they show
  no gem effect lines (the §6.5 presentation covers Town).
- **`StartingWeaponSet` rule duplicated:** `PreparedEquipmentLoadout.StartingWeaponSet` repeats the inline starting-set order of
  `RaidAdmissionData` and `AuthoritativeRaidAdmissionTicket`; unify them so Town and Raid cannot diverge.
- **Container representation (F5):** weapon units stored individually may change the container
  network budget; measured before choosing array sizes.

## 10. Delivery order

F1 backend v3 + migration + incrustation endpoint → F2 Unity codec v11 → F3 Town runtime and damage
→ F4 incrustation UI → F5 Raid transport and extraction → F6 Dungeon variants → Game Design
corrections. Work stays on `feat/equipment-item-instances` until F1-F5 are verified.

TASK-343 (branch `feat/task-343-gem-instances`): 8-bit Raid catalog index → Unity gem catalog →
backend catalog, v4 schema and install → v3 → v4 migration script → Unity codec (T6a) → Unity v4 Town
protocol (T6b) → install by instance (T6c) → this document → independent
verification → enable `INVENTORY_GEM_PROTOCOL_GATE` after running the migration.

TASK-344 (branch `feat/task-344-gem-sockets`): socket rules → compatibility rules → persisted sockets on every piece and the v4 → v5
migration (section 4.8; deploy readers, migrate, then enable `INVENTORY_SOCKETS_PROTOCOL_GATE`) → NPC unlock → Town socketing → Dungeon
socketing.

TASK-348 (branch `feat/task-348-elemental-imbuing`): schema v6, imbuing config and migration (section 4.9; deploy readers, migrate with
`--apply`, then enable `INVENTORY_IMBUE_PROTOCOL_GATE`) → Blacksmith operation (section 5.4) → Raid record, admission and extraction
(section 6.4) → combat (`PlayerCombatArchitecture.md`) → Town UI.

TASK-349 (branch `feat/task-349-socket-altar`): pure Altar rules and the public instance value → networked Altar and ritual → spawn roll,
prefab and Catacombs markers → presentation → this section 6.7 and the backend extraction pin. No backend change, schema or migration.

TASK-350 (branch `feat/task-350-gem-economy`): backend value tables and the instance value (section 2.2) → equipment ObjectValue with installed
gems (section 4.10) → gem loot profiles and materials (`LootInteractionArchitecture.md`) → backend catalog, stock, purchase, buyback, reward
rule and the loot secondary at extraction (`CommerceArchitecture.md`, `ExtractionArchitecture.md`, section 4.11) → Unity value mirror → Arcanist
shop. No inventory schema change and no migration: the new wire fields are additive and the telemetry `offerType` enum only gains `gem`.

US-102 / TASK-383 (branch `feat/us-102-loot-traceability`, inventory schema **8**, protocol **9**): adds immutable per-unit `traceability` on
`EquipmentInstance` and `GemInstance`/`WeaponGemSocket` (plus ordered `lots[]` on stackables) while preserving independent host-piece vs.
installed-gem traceability across Town upgrades, imbuing, gem install/extraction, fusion, shop buy/sell/buyback, and Raid transfers/extraction.
Because Fusion `[Networked]` unit records (`EquipmentUnitNetworkData`) remain fixed at two words and the two extraction RPCs remain bounded
under 480 bytes, Raid State Authority tracks equipment, installed-gem, and loose-gem traceabilities in the runner-scoped host ledger
(`RaidLootTraceabilityLedger`) and attaches them on admission (`RaidAdmissionSnapshotMapper`) and extraction publication
(`PlayerExtractionLootSaver` → `RemoteInventoryService`).
