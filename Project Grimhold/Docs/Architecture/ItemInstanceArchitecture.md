# Equipment Item Instance Architecture

**Status:** Approved (TASK-283, 2026-11-04); extended by TASK-343 (gems are instances, inventory schema v4) and
TASK-344 (gem sockets on every equipment piece, inventory schema v5, section 4.8).
**Owns:** equipment and gem instance identity, instance data, instance persistence/transport rules, the
gem catalog contract, gem Origin and Town gem incrustation. Values marked *provisional* follow the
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
| Town-only gem incrustation ("Incrustar gema") | Gem removal/extraction, artisan NPCs (GD-25) |
| NPC equipment upgrades: backend (§5.1, TASK-302) and Unity flow (§5.2, TASK-303) | B/A/S NPC upgrades; armor level carried through the Raid (follow-up) |
| Raid transport of modifiers, extraction re-issue | Server-side Raid registry, signed host results |
| Equipment buy-back keeps the instance (§4.3) | Buy-back redesign (Game Design follow-up) |
| Gems are non-stackable instances with `instanceId` and Origin: 55-definition catalog, identity (loose and installed), Origin, schema v4 and the v3 → v4 migration (TASK-343, sections 2.1 and 4.5 to 4.7) | NPC socket unlock, install into non-weapon pieces and gem compatibility by effect type (TASK-344, later deliveries) |
| Gem sockets on every equipment piece: maximum per piece, persisted shapes, schema v5 and the v4 → v5 migration (TASK-344, section 4.8) | |
| Gem install by instance (§5) | Gem effects, secondary-effect behavior (TASK-345/346) |
| Gem Origin assigned on extraction commit (§7) | Gem fusion and extraction/removal (TASK-347); gem obtention and buy prices (TASK-350) |
| | Gem identity carried across the Raid (follow-up, §9) |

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
  bridge is the commit-time assignment of §7. The two values `town | dungeon` are *provisional*
  until the Origin/XP contract of Game Design Docs 07/05 defines the final set (e.g. a map id).
- The instance ID exists only in Town and backend storage. Raid state carries modifiers and catalog
  indices, not IDs (§6), because extraction re-issues IDs (§7). Gem identity across the Raid is a
  follow-up (§9).

### 2.1 Gem catalog

55 `LootDefinition`s `GEM_<TYPE>_<SIZE>`, each referencing one `GemDefinition` (type, size; family is
derived from the type). Gems are non-stackable (`Stackable = false`, `StackMax = 1`; Doc 14, Doc 25 §3).
Display names are Spanish ("Fragmento de Rapidez", "Gema Perfecta de Rapidez").

| Family | Types | Sizes | Socketable |
| --- | --- | --- | --- |
| Conventional (9) | `SWIFTNESS FORTITUDE PHYSICAL_PROTECTION MAGIC_PROTECTION GUARDIAN ENERGY MANA AGILITY FOCUS` | `FRAGMENT SHARD GEM PERFECT` | Yes |
| Elemental (4) | `FIRE ICE LIGHTNING TOXIC` | `FRAGMENT SHARD GEM PERFECT` | **No**: consumed for imbuement |
| Special (3) | `STABILITY HEALING RECOVERY` | `GEM` only | Yes |

9×4 + 4×4 + 3 = 55. Rules:

- Only conventional and special gems are socketable. Elemental gems and the materials
  `RES_RUNE_FRAGMENT` (StackMax 10) and `RES_ATTUNEMENT_GEM` (StackMax 3) are rejected by every install
  path (backend `409 GEM_NOT_SOCKETABLE`, §5; Unity install validation). The materials are plain
  stackable items, not gems.
- `secondaryEffect` exists only on `PERFECT` size and names a conventional or special type different
  from the primary type.
- `RES_RUBY_GEM` and `RES_SAPPHIRE_GEM` are retired from the Unity and backend catalogs; only the
  v3 → v4 migration knows them (§4.7).
- Values follow Doc 25 §13 and are **placeholders** tunable in the Inspector (*provisional*); buy prices
  and listing are TASK-350:

| Size | Sell value | ObjectValue |
| --- | --- | --- |
| Fragment | 15 | 20 |
| Shard | 60 | 60 |
| Gem | 225 | 180 |
| Perfect | 825 | 540 |
| Special (Gem only) | 450 | 300 |

- Authoring: the editor menu `Grimhold/Loot/Generate Gem Catalog` creates the missing gem assets and
  catalog entries idempotently and never overwrites values edited by designers. The backend keeps the
  same 55 ids and values in `GEM_CATALOG` (`{ type, size, family, socketable, sellValue, objectValue }`);
  `item.instances.parity.test.js` keeps both sides aligned.
- Gems have no effect yet: installed gems do not change any stat until TASK-345/346 (§6.2).

## 3. Ownership

| Concern | Owner |
| --- | --- |
| Issuing instance IDs (equipment and gems) | Backend only: purchase, migration, fallback, extraction commit |
| Durable instance data | Backend `Character.inventory` (stash, loadout, preparedEquipment, pendingReservation) |
| Local cache of the aggregate | `LocalProfileStore` / save codec (never an ID issuer) |
| Raid modifiers | Fusion state owned by the existing Raid owners (`PlayerLootReceiver`, equipment controller, pickups, containers, corpses) |
| Gem catalog values (type, size, sell/object value) | Unity `GemDefinition` / `LootDefinition` (Inspector-tunable placeholders); backend `GEM_CATALOG` mirrors them (parity test) |
| Gem effect values | None yet: the flat `DamageBonus` was removed; effects arrive with TASK-345/346 |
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
| Sell | Every equipment instance is sellable, even for 0; unit price = ObjectValue of the instance + sell value of each installed gem (v4: its catalog `sellValue`; see "Equipment price" below). Implemented in TASK-302 (`applyShopSale`). Loose gems: §4.6. |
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

The sale unit price adds the sell value of each installed gem (v4: the gem's `GEM_CATALOG.sellValue`;
a v3 document that was never migrated keeps the legacy 70 per gem). Example: a MagicSword with base 125,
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
| Sell | A loose gem sells per unit and per line (`sourceSlot`) at its catalog `sellValue`; a weapon adds the `sellValue` of each installed gem (§4.3) |
| Buy-back | A sold weapon returns the same instance with its gems (ids and Origin). Loose gems are not buy-back eligible by classification |
| Buy | Gems are not sold by merchants (TASK-350) |
| Install | §5 |

### 4.7 Migration v3 → v4

An explicit, idempotent one-time script (`backend/scripts/migrate_gem_instances.js`, supports
`--help` and `--dry-run`), following §4.2. Run it **without active traffic**, after backing up
`characters` and `authoritativeextractionresults`, and after v2 → v3; then enable
`INVENTORY_GEM_PROTOCOL_GATE`. It saves with `revision + 1`.

| Rule | Detail |
| --- | --- |
| Mapping table | Configurable in `src/config/gemMigrationMap.js` (`LEGACY_GEM_MIGRATION_MAP`); defaults are *provisional* placeholders until FIX-157: `RES_RUBY_GEM → GEM_FORTITUDE_FRAGMENT`, `RES_SAPPHIRE_GEM → GEM_MANA_FRAGMENT`, `RES_ATTUNEMENT_GEM → RES_ATTUNEMENT_GEM` (material). Editing the table before running is the only change FIX-157 needs; unknown targets abort before any write |
| Stacks | A gem stack of N becomes N instances with `origin: "town"`: the first keeps the slot, the rest the lowest free slots, then overflow addresses. Nothing is discarded |
| Installed gems | Become socket instances of the same weapon (weapon id and `gemSocketCount` intact) |
| Attunement | A loose stack stays a material stack. An installed one leaves the socket and returns to the Inventory list as material units (lowest free slot, then overflow); on a reserved weapon it returns to the reservation items; in a stored result it becomes a result item |
| Buy-back exception | An Attunement installed in a weapon held in a buy-back entry is **removed, not returned**: the sale already paid its value. The frozen `unitPrice` does not change and the per-character report counts it as `droppedBuybackMaterials` |
| Coverage | `stash`, `loadout`, `preparedEquipment`, `pendingReservation`, `buyback.entries` and stored results (which stay ID-free, §7) |
| Count checks | Owned units per target lootId before and after must match (buy-back entries are sold items, not owned units); buy-back units after plus `droppedBuybackMaterials` must equal those before; the result must pass full v4 validation including id uniqueness. Any mismatch or invalid v3 data aborts that character without writing and without repair |
| Idempotence | Re-running changes neither ids nor `revision` |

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

## 5. Town gem incrustation

Player-facing name: **"Incrustar gema"**; context action **"Incrustar"**. Code uses *InstallGem*.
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
it remote-first: the UI asks for confirmation ("¿Incrustar {gema} en {arma}? Es permanente."), shows
pending state, and applies the returned snapshot; it never mutates locally first. Unity's pure
`WeaponInstanceModifiers.TryInstallGem` mirrors the rules for previews and tests.

**Unity.** The Unity codec, hydration and local save carry gem instances, Town sends protocol header
5 and accepts schema 3 to 5 (`ApplicationStashServiceBootstrapper.IsInstanceSchema`). Installing a
gem selects the exact unit: `TownGemInstallSession` captures its `GemInstance`, `InstallGemRequest.gemInstanceId`
is sent on schema 4 or 5 (omitted on schema 3), the `WeaponInstanceModifiers.TryInstallGem` overload taking a
`GemInstance` keeps id, Origin and secondary effect in the preview socket, and the confirmed snapshot
shows the same instance in the socket. `409 GEM_NOT_SOCKETABLE` shows "Esta gema no se puede incrustar";
the context action is never offered for elemental gems or materials. The Raid boundary stays id-free (§7).

### 5.1 NPC equipment upgrades (TASK-302)

Backend contract for the Town NPC upgrade services of Doc 23 section 9 (weapon primary scaling, armor +0 → +3)
and Doc 25 section 6 (gem socket unlock, TASK-344). The Unity flow is section 5.2.

`POST /character/me/inventory/upgrades` (schema v3, v4 and v5)

```text
{ transactionId, expectedRevision, merchant, operation, instanceId, location, slot }
```

- `merchant`: `blacksmith` (physical weapons, all armor and shields) or `arcanist` (magical weapons). Physical
  weapons are the rotation pool plus `zweihander` and `long_bow`, which are upgradable but never offered in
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
| Weapon | 2 (100 / 250) | `arcanist` for magical weapons, otherwise `blacksmith` | 4 |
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
  maximum is higher.
- Pieces other than weapons only store sockets from schema 5; a weapon unlocks at schema 3, 4 or 5.
- `first_socket` stays as a backward-compatible alias: it is `unlock_socket` only for a weapon with 0 sockets (100 Gold, no
  materials; the former 180 Gold plus Attunement Gem and Rune Fragments are gone) and otherwise gives `UPGRADE_SOCKET_EXISTS`;
  on other pieces it is `UPGRADE_NOT_ELIGIBLE`.
- `ObjectValue` keeps the flat rule (weapon +60 with any socket, armor and shield ignore sockets): Doc 25 section 14 leaves the
  socket weights open. Telemetry books the Gold in `weapon_upgrade` for weapons and `armor_upgrade` for every other piece,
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
`WeaponGemDamageBonusResolver`), so installed gems change no stat until their effects land with
TASK-345/346, which will add their own terms here.

### 6.3 Raid transport

Raid state carries `WeaponInstanceModifiersNetworkData` per weapon unit, never instance IDs:

- `PlayerLootReceiver`: a modifiers array parallel to `LootInventorySlot`, kept in lockstep by
  `LootInventoryRules`; empty for non-weapon slots.
- Equipment controller: modifiers per weapon hand slot next to the catalog index.
- `NetworkLootPickup`, `NetworkLootContainer` and corpses keep the modifiers of every weapon unit
  they hold. Containers store weapon units individually, not in the catalog-index aggregate.
- Host Migration restores these networked fields with the existing `CopyStateFrom` path.
- Modifiers travel packed in one 32-bit word per weapon unit: primary attribute and grade (6 bits),
  secondary attribute and grade (6 bits), socket count (2 bits) and two gem catalog indices + 1
  (8 bits each): **30 bits total**, with the upper two bits (30-31) reserved and required to be zero.
  The packed order, from least significant bit, is primary attribute (0–2), primary grade (3–5),
  secondary attribute (6–8), secondary grade (9–11), socket count (12–13), first gem (14–21),
  second gem (22–29), reserved (30–31). An absent scaling slot is canonical zero; gem zero means an
  empty socket. The catalog must stay under 256 entries (`RaidLootOriginPackedBuffer.MaximumCatalogEntries`,
  widened from 128 by TASK-343 because the 55 gems raised the catalog to 140 entries), so the highest
  supported gem index is 254 (encoded as 255). Encoding and decoding reject unsupported
  attributes/grades, invalid socket combinations, reserved bits, and missing/non-gem catalog
  references. A gem in the word is a catalog index only: no `instanceId`, `origin` or
  `secondaryEffect` crosses the Raid.
- Container presentation: every weapon unit in a container, enemy drop or corpse is its own cell
  with its own tooltip, and the player takes exactly the selected unit (addressed by its unit
  position, like Inventory slots).
- Container capacity: world and enemy containers keep their limit of 6 distinct entries, and each
  weapon unit counts as one entry. Player corpses use their own capacity for every weapon the
  player carried (30 inventory slots + 4 hand slots).

As built (TASK-283 T7):

- `NetworkLootContainer.WeaponUnits` is a `NetworkArray<ContainerWeaponUnit>` of 34 units. Each unit
  packs catalog index and origin in one word and the modifiers in a second. The aggregate and the
  origin state stay in sync with it. A transfer of one unit carries its modifiers; several weapon
  units move only as plain units, one by one.
- A unit is addressed by `LootTransferRequest.SourceUnitIndex` plus the observed
  `SourceUnitModifiers`; the guard is the unit's modifiers, not the container revision, so an
  unrelated change never stales the request and a replaced unit never substitutes another.
- `NetworkLootPickup.Modifiers` is validated at spawn (amount 1, weapon, decodable) and returned
  through the origin transfer so the interaction delivers it to the receiver.
- Corpses: `PlayerExpeditionLootSnapshot.ModifiedWeaponUnits` lists the units that carry modifiers
  (Inventory slots first, then the four hands). `NetworkLootContainer.TryLoadExactContent`,
  `HasExactContent` and `TryClearExactContent` take that list; the rest of each provenance bucket is
  created plain and a modified unit must belong to an existing bucket.
- Dungeon variants (T8): a table-rolled chest resolved on first interaction
  (`NetworkLootContainer.TryResolveRandomContent`) rolls one deterministic variant per weapon unit with
  `WeaponInstanceGenerator`, seeded from the chest seed, the template and the unit position
  (`WeaponInstanceGenerationDefaults.UnitSeed`). Provisional Balance values live in
  `WeaponInstanceGenerationDefaults`: primary scaling 40%, secondary 10%, grade weights E-S
  40/30/18/8/3/1, socket counts 0/1/2 at 80/17/3, 25% per socket to hold a gem from the three
  catalog gems. Explicit initial content stays plain, and a catalog without the whole gem pool
  generates plain units. (TASK-343: the gem pool is now the nine conventional `GEM_<TYPE>_FRAGMENT` definitions; the old three-gem pool was retired with the placeholder gems.) Table-rolled enemy drops roll the same per-unit variants when the container commits its pre-spawn content (the roll seed is the variant seed). Breakable drops roll a variant only for single-unit weapon pickups (amount 1), indexed by drop position; exact drops and stacks stay plain.
- Measured Fusion word counts with modifiers (ceilings in `RaidLootOriginWordCountTests`), re-measured
  by TASK-343 with the 8-bit catalog index: container 1436, enemy 1538, player 1997, pickup 27
  (before the 8-bit change: 1416 / 1518 / 1977 / 27; the older pins of 1230 / 1291 / 24 were
  already stale).
- Measured network budgets (`RaidLootOriginWordCountTests`) are re-measured after implementation
  and the test ceilings are set to the measured values.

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

## 9. Open points (to confirm during implementation)

- **v10 local cache:** confirm in F2 whether any local-first Town path can mutate equipment before
  backend hydration; if so, v10 equipment must not be usable until hydrated.
- **Gem sell values on the backend:** the backend gem set and gem sell values come from
  `shopCatalog` (`GEM_CATALOG`); `item.instances.parity.test.js` keeps them aligned with the Unity gem
  assets.
- **Origin contract (Docs 07/05):** `town | dungeon` is *provisional*; the final Origin values (e.g.
  a map id) and how Origin feeds XP are defined by Game Design Docs 07/05. Changing them touches §2,
  §4.5 and §7.
- **FIX-157 mapping:** the v3 → v4 mapping table (§4.7) is a placeholder; FIX-157 decides the final
  targets, and only the table needs editing before the script runs.
- **Gem identity across the Raid:** the Raid carries catalog indices only, so Origin can swap between
  same-`lootId` gems on extraction (§7). Carrying identity through Fusion state is a follow-up.
- **Attunement sell value:** the backend keeps `RES_ATTUNEMENT_GEM` at 70 while Doc 25 §13 lists
  Venta 75; prices belong to TASK-350.
- **Host/Client Raid check:** the 8-bit catalog index (§6.3) must be verified in a Host/Client session
  before `INVENTORY_GEM_PROTOCOL_GATE` is enabled; the Unity v4 Town protocol and install by instance
  are implemented (§5).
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
