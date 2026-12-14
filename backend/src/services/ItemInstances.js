'use strict';

const { Types } = require('mongoose');
const { EQUIPMENT_SLOTS } = require('../config/equipmentSlots');
const { getEquipmentTemplate, GEM_CATALOG, GEM_FAMILIES, isGemLootId, isSocketableGem } = require('../config/shopCatalog');
const { LEGACY_V3_GEM_IDS, LEGACY_GEM_SELL_VALUE } = require('../config/gemMigrationMap');
const { pieceKindOfCategory, maxSockets } = require('../config/gemSockets');
const { gemValues } = require('../config/gemEconomy');
const { IMBUE_SCHEMA, isImbueElement } = require('../config/gemImbuing');
const { normalizeLootId } = require('./InventoryLootIdNormalizer');
const { isTrainingWeapon } = require('./TrainingWeapons');
const { PROVENANCE_SCHEMA, MAX_EXPEDITION_ID_LENGTH, isProvenanceStackable, hasProvenanceFields, validStoredProvenance } = require('./ItemProvenance');
const {
  TRACEABILITY_SCHEMA,
  isTraceabilityStackable,
  createTownTraceability,
  createDungeonTraceability,
  pickTraceability,
  validTraceability,
  validLots
} = require('./LootTraceability');

const ATTRIBUTES = Object.freeze(['vitality', 'resistance', 'strength', 'dexterity', 'intelligence', 'luck']);
const GRADE_COEFFICIENTS = Object.freeze({ E: 0.25, D: 0.40, C: 0.55, B: 0.70, A: 0.85, S: 1 });
const INSTANCE_ID = /^[a-f0-9]{24}$/;
// Wearable armor pieces (Doc 23 section 6.2); shields are not armor. Before schema 5 shields carry no modifiers.
const ARMOR_CATEGORIES = Object.freeze(['Helmet', 'Armor', 'Gloves', 'Boots']);
const ARMOR_MAX_UPGRADE_LEVEL = 3;
// Schema v4 (TASK-343): gems are non-stackable instances. Origin is provisional until the Docs 07/05 contract.
const GEM_INSTANCE_SCHEMA = 4;
// Schema v5 (TASK-344): every equipment piece may carry gem sockets up to its Doc 25 maximum (config/gemSockets.js).
// A valid v4 document is already a valid v5 document. Before v5 only weapons carry sockets, at most two.
const SOCKETS_SCHEMA = 5;
// Schema v6 (TASK-348, level-less since TASK-363): weapons (not training ones), shields and armor pieces may carry one elemental `modifiers.imbue`
// ({ element }, config/gemImbuing.js). A valid v5 document is already a valid v6 document. INSTANCE_SCHEMA is the
// schema callers get when they name none: it stays at 5, so a caller that does not know the owner's schema never
// accepts an imbuing; every stored and Raid-result path passes the owner's schema explicitly.
const INSTANCE_SCHEMA = SOCKETS_SCHEMA;
// Schema v7 (Sprint 21 T3): stackable entries carry `origin` + `expeditionId` (services/ItemProvenance.js). A valid v6 document is not a valid
// v7 document only through those fields, which scripts/migrate_item_provenance.js stamps.
const PRE_SOCKETS_WEAPON_MAX_SOCKETS = 2;
const GEM_ORIGINS = Object.freeze(['town', 'dungeon']);
const SECONDARY_EFFECT_TYPES = Object.freeze([...GEM_FAMILIES.conventional, ...GEM_FAMILIES.special]);
const plainObject = value => value !== null && typeof value === 'object' && !Array.isArray(value);
const onlyKeys = (value, keys) => plainObject(value) && Object.keys(value).every(key => keys.includes(key));
const plain = value => typeof value?.toObject === 'function' ? value.toObject() : value;
const validId = value => typeof value === 'string' && INSTANCE_ID.test(value);

function invalidInventory() {
  throw { statusCode: 400, errorCode: 'INVALID_INVENTORY', message: 'Invalid equipment instance or inventory shape.' };
}

function validScaling(value) {
  return onlyKeys(value, ['attribute', 'grade']) && ATTRIBUTES.includes(value.attribute) &&
    typeof value.grade === 'string' && Object.hasOwn(GRADE_COEFFICIENTS, value.grade);
}

function validSecondaryEffect(gem, secondaryEffect) {
  return secondaryEffect === undefined ||
    (gem.size === 'PERFECT' && SECONDARY_EFFECT_TYPES.includes(secondaryEffect) && secondaryEffect !== gem.type);
}

// Gem unit stored as a loose entry instance: { instanceId, origin, secondaryEffect?, traceability? }.
function validGemInstance(lootId, instance, schema = INSTANCE_SCHEMA) {
  const keys = schema >= TRACEABILITY_SCHEMA
    ? ['instanceId', 'origin', 'secondaryEffect', 'traceability']
    : ['instanceId', 'origin', 'secondaryEffect'];
  if (!isGemLootId(lootId) || !onlyKeys(instance, keys) ||
      !validId(instance.instanceId) || !GEM_ORIGINS.includes(instance.origin) ||
      !validSecondaryEffect(GEM_CATALOG[lootId], instance.secondaryEffect)) {
    return false;
  }
  if (schema >= TRACEABILITY_SCHEMA) {
    return validTraceability(instance.traceability) && instance.traceability.origin === instance.origin;
  }
  return true;
}

// Gem installed in a weapon/piece socket (v4+): the same identity plus its lootId.
function validSocket(gem, schema = INSTANCE_SCHEMA) {
  const keys = schema >= TRACEABILITY_SCHEMA
    ? ['instanceId', 'lootId', 'origin', 'secondaryEffect', 'traceability']
    : ['instanceId', 'lootId', 'origin', 'secondaryEffect'];
  if (!onlyKeys(gem, keys) || !isSocketableGem(gem.lootId)) return false;
  const { lootId, ...instance } = gem;
  return validGemInstance(lootId, instance, schema);
}

// One socket validator per modifiers shape: `result` is the ID-free Raid DTO (socketable lootId), `legacy` the
// v3 stored string (also tolerating the retired placeholder gems until migration) and `instance` the v4+ identity.
const SOCKET_VALIDATORS = Object.freeze({
  result: gem => isSocketableGem(gem),
  legacy: gem => typeof gem === 'string' && (LEGACY_V3_GEM_IDS.includes(gem) || isSocketableGem(gem)),
  instance: (gem, schema) => validSocket(gem, schema)
});
const storedShape = schema => schema >= GEM_INSTANCE_SCHEMA ? 'instance' : 'legacy';

// `gemSocketCount` sockets in `gems` (null = empty), `min..max` of them, each valid for the modifiers shape.
function validSocketList(modifiers, shape, max, min = 0, schema = GEM_INSTANCE_SCHEMA) {
  const count = modifiers.gemSocketCount;
  return Number.isInteger(count) && count >= min && count <= max && Array.isArray(modifiers.gems) &&
    modifiers.gems.length === count && modifiers.gems.every(gem => gem === null || SOCKET_VALIDATORS[shape](gem, schema));
}
const hasSocketFields = modifiers => Object.hasOwn(modifiers, 'gemSocketCount') || Object.hasOwn(modifiers, 'gems');

/**
 * Pieces that can carry an imbuing (Doc 25 section 10, Doc 23 section 9, TASK-363 S6, TASK-369): physical and magic weapons, shields,
 * the four armor pieces and the necklace. Training weapons (fixed damage, returned to the Trainer) are not imbued.
 */
function isImbuablePiece(lootId) {
  const template = getEquipmentTemplate(lootId);
  if (!template) return false;
  if (template.category !== 'Weapon') return pieceKindOfCategory(template.category) !== null;
  const id = normalizeLootId(lootId);
  return !isTrainingWeapon(id);
}

// `modifiers.imbue` is exactly { element } (TASK-363: no levels; a stored { element, level } is invalid until migrate_imbue_levels.js strips
// the level); a piece that cannot be imbued never carries it. Callers run it after `onlyKeys`, which admits the key only from schema 6.
const validImbue = imbue => onlyKeys(imbue, ['element']) && isImbueElement(imbue.element);
const validImbueField = (lootId, modifiers) => !Object.hasOwn(modifiers, 'imbue') || (validImbue(modifiers.imbue) && isImbuablePiece(lootId));

// `schema` selects the socket contract: below 5 only weapons carry sockets (at most two); from 5 every piece may,
// up to its maximum; from 6 an imbuable piece may also carry `imbue`. Callers that do not know the schema get the strict
// pre-5 contract.
function validModifiers(lootId, modifiers, shape = 'result', schema = GEM_INSTANCE_SCHEMA) {
  const template = getEquipmentTemplate(lootId);
  if (modifiers === undefined) return true;
  const sockets = schema >= SOCKETS_SCHEMA;
  const imbueKeys = schema >= IMBUE_SCHEMA ? ['imbue'] : [];
  const max = sockets ? maxSockets(pieceKindOfCategory(template?.category) ?? 'weapon') : PRE_SOCKETS_WEAPON_MAX_SOCKETS;
  // Doc 23 section 9.2: armor carries its +0..+3 upgrade level; from schema 5 also sockets in one canonical form: both fields
  // with 1..max sockets, or neither (a piece with no sockets omits them, so an explicit count 0 is invalid).
  if (ARMOR_CATEGORIES.includes(template?.category)) {
    return onlyKeys(modifiers, [...(sockets ? ['upgradeLevel', 'gemSocketCount', 'gems'] : ['upgradeLevel']), ...imbueKeys]) && Number.isInteger(modifiers.upgradeLevel) &&
      modifiers.upgradeLevel >= 0 && modifiers.upgradeLevel <= ARMOR_MAX_UPGRADE_LEVEL &&
      (!hasSocketFields(modifiers) || validSocketList(modifiers, shape, max, 1, schema)) && validImbueField(lootId, modifiers);
  }
  // A shield has no modifiers until schema 5; then it carries exactly its sockets (1 or more) and, from schema 6, its imbuing:
  // a shield with an imbuing and no sockets carries only `imbue`, and none of them means no modifiers.
  // Doc 09 section 18.1 and Doc 25 section 10 (TASK-369): a necklace has no upgrade levels and no scaling, at most one socket (unlocked at the Altar) and, like a
  // shield, carries exactly its socket (1, never an explicit 0), its imbuing, both, or no modifiers at all. The imbuing is independent of the socket.
  if (template?.category === 'Shield' || template?.category === 'Necklace') {
    if (!sockets || !onlyKeys(modifiers, ['gemSocketCount', 'gems', ...imbueKeys])) return false;
    return (hasSocketFields(modifiers) ? validSocketList(modifiers, shape, max, 1, schema) : Object.hasOwn(modifiers, 'imbue')) && validImbueField(lootId, modifiers);
  }
  if (template?.category !== 'Weapon' || !onlyKeys(modifiers, ['primary', 'secondary', 'gemSocketCount', 'gems', ...imbueKeys])) return false;
  // Doc 09 §15: training weapons have fixed damage and never carry attribute scaling.
  if (isTrainingWeapon(lootId) && (modifiers.primary !== undefined || modifiers.secondary !== undefined)) return false;
  if (modifiers.primary !== undefined && (!validScaling(modifiers.primary) || modifiers.primary.attribute !== template.naturalAttribute)) return false;
  if (modifiers.secondary !== undefined && (!modifiers.primary || !validScaling(modifiers.secondary) || modifiers.secondary.attribute === modifiers.primary.attribute)) return false;
  return validSocketList(modifiers, shape, max, 0, schema) && validImbueField(lootId, modifiers);
}

function validInstance(lootId, instance, schema = INSTANCE_SCHEMA) {
  if (!getEquipmentTemplate(lootId)) return schema >= GEM_INSTANCE_SCHEMA && validGemInstance(lootId, instance, schema);
  const keys = schema >= TRACEABILITY_SCHEMA
    ? ['instanceId', 'modifiers', 'traceability']
    : ['instanceId', 'modifiers'];
  if (!onlyKeys(instance, keys) || !validId(instance.instanceId) ||
      !validModifiers(lootId, instance.modifiers, storedShape(schema), schema)) {
    return false;
  }
  if (schema >= TRACEABILITY_SCHEMA) {
    return validTraceability(instance.traceability);
  }
  return true;
}

// A stackable entry carries flat provenance at schema 7 and `lots` from schema 8; instances and earlier schemas carry neither.
function validItem(item, requireSlot = true, schema = INSTANCE_SCHEMA) {
  item = plain(item);
  if (!plainObject(item) || typeof item.lootId !== 'string' || item.lootId.length === 0 ||
      !Number.isSafeInteger(item.amount) || item.amount < 1 ||
      (requireSlot && (!Number.isSafeInteger(item.slot) || item.slot < 0))) {
    return false;
  }
  if (getEquipmentTemplate(item.lootId) || (schema >= GEM_INSTANCE_SCHEMA && isGemLootId(item.lootId))) {
    return item.amount === 1 && validInstance(item.lootId, item.instance, schema) &&
      !hasProvenanceFields(item) && !Object.hasOwn(item, 'lots');
  }
  if (item.instance !== undefined) return false;
  if (isTraceabilityStackable(schema, item.lootId)) {
    return !hasProvenanceFields(item) && validLots(item.lots, item.amount);
  }
  if (Object.hasOwn(item, 'lots')) return false;
  return isProvenanceStackable(schema, item.lootId) ? validStoredProvenance(item) : !hasProvenanceFields(item);
}

function validEquipment(value, schema = INSTANCE_SCHEMA) {
  value = plain(value);
  return value === null || (onlyKeys(value, ['lootId', 'instance']) && Boolean(getEquipmentTemplate(value.lootId)) &&
    validInstance(value.lootId, value.instance, schema));
}

// Every identity of an owned unit: the instance itself plus the gems installed in it.
function identitiesOf(instance) {
  return instance ? [instance.instanceId, ...(instance.modifiers?.gems ?? []).map(gem => gem?.instanceId)].filter(Boolean) : [];
}

function validInventory(inventory) {
  inventory = plain(inventory);
  const schema = inventory.inventorySchemaVersion ?? INSTANCE_SCHEMA;
  const ids = new Set();
  // One id space for equipment, loose gems and installed gems across every ownership location.
  const checkIdentity = instance => identitiesOf(instance).every(id => !ids.has(id) && ids.add(id));
  const checkList = items => Array.isArray(items) && new Set(items.map(item => item.slot)).size === items.length &&
    items.every(item => validItem(item, true, schema) && checkIdentity(plain(item).instance));
  const checkEquipment = eq => EQUIPMENT_SLOTS.every(slot => {
    const value = eq?.[slot] ?? null;
    return validEquipment(value, schema) && checkIdentity(plain(value)?.instance);
  });
  return checkList(inventory.stash || []) && checkList(inventory.loadout || []) && checkEquipment(inventory.preparedEquipment) &&
    (!inventory.pendingReservation || (checkList(inventory.pendingReservation.items || []) && checkEquipment(inventory.pendingReservation.preparedEquipment)));
}

// This is the only instance ID issuer. All creation paths use it, including migration.
const newInstanceId = () => new Types.ObjectId().toHexString();

// Result DTOs carry gems as lootIds; schema v4+ stores each as an instance with a fresh id and an Origin from
// `originFor` (Town sources default to `town`; extraction resolves it from the reservation, S3). `gemFor(lootId, 'installed')` is the richer form of
// `originFor` and takes precedence: it returns `{ origin, secondaryEffect? }` (the extraction commit rolls the loot secondary there, TASK-350 S1).
function createInstance(lootId, modifiers = plainModifiers(lootId), { schema = INSTANCE_SCHEMA, originFor = () => 'town', gemFor, traceability, traceabilityFor, gemTraceabilities } = {}) {
  if (!getEquipmentTemplate(lootId)) invalidInventory();
  const issueSocket = (gem, socketIndex) => {
    const resolved = gemFor ? gemFor(gem, 'installed', socketIndex) : { origin: originFor(gem, 'installed', socketIndex) };
    const providedTrace = gemTraceabilities?.[socketIndex] ?? resolved.traceability;
    const origin = providedTrace ? providedTrace.origin : resolved.origin;
    const { secondaryEffect } = resolved;
    const gemTrace = schema >= TRACEABILITY_SCHEMA
      ? (providedTrace ?? (traceabilityFor ? traceabilityFor(gem, 'installed', socketIndex) : { ...createTownTraceability(''), origin }))
      : undefined;
    return {
      instanceId: newInstanceId(),
      lootId: gem,
      origin,
      ...(secondaryEffect === undefined ? {} : { secondaryEffect }),
      ...(gemTrace === undefined ? {} : { traceability: structuredClone(gemTrace) })
    };
  };
  const issued = schema >= GEM_INSTANCE_SCHEMA && Array.isArray(modifiers?.gems)
    ? { ...modifiers, gems: modifiers.gems.map((gem, idx) => typeof gem === 'string' ? issueSocket(gem, idx) : gem) }
    : modifiers;
  const resolvedTrace = schema >= TRACEABILITY_SCHEMA
    ? (traceability ?? (traceabilityFor ? traceabilityFor(lootId, 'equipment') : createTownTraceability('')))
    : undefined;
  const instance = {
    instanceId: newInstanceId(),
    ...(issued === undefined ? {} : { modifiers: structuredClone(issued) }),
    ...(resolvedTrace === undefined ? {} : { traceability: structuredClone(resolvedTrace) })
  };
  if (!validInstance(lootId, instance, schema)) invalidInventory();
  return instance;
}
function createGem(lootId, origin = 'town', secondaryEffect, traceability) {
  const instance = {
    instanceId: newInstanceId(),
    origin,
    ...(secondaryEffect === undefined ? {} : { secondaryEffect }),
    ...(traceability === undefined ? {} : { traceability: structuredClone(traceability) })
  };
  if (!validGemInstance(lootId, instance, traceability === undefined ? INSTANCE_SCHEMA : TRACEABILITY_SCHEMA)) invalidInventory();
  return { lootId, instance };
}
function plainModifiers(lootId) {
  const template = getEquipmentTemplate(lootId);
  if (template?.category !== 'Weapon') return undefined;
  const grade = Object.keys(GRADE_COEFFICIENTS).find(grade => GRADE_COEFFICIENTS[grade] === template.legacyCoefficient);
  if (template.legacyCoefficient !== 0 && !grade) invalidInventory();
  return { ...(grade ? { primary: { attribute: template.naturalAttribute, grade } } : {}), gemSocketCount: 0, gems: [] };
}
function createEquipment(lootId, modifiers, options) {
  lootId = normalizeLootId(lootId);
  return { lootId, instance: createInstance(lootId, modifiers, options) };
}

// Extraction Origin (S3). The Raid never carries gem identity, so each extracted gem unit (loose or installed)
// takes the Origin of a reserved gem instance of the same lootId, consumed one-to-one, and is `dungeon` when none
// is left. Reserved gems form a `loose` pool (entries by slot) and an `installed` pool (loadout weapons by slot, then
// prepared equipment); a unit takes from its own kind first so gems that return in the same place keep their Origin.
function gemOriginResolver(reservation) {
  const pools = { loose: new Map(), installed: new Map() };
  const add = (kind, lootId, origin) => pools[kind].set(lootId, [...(pools[kind].get(lootId) ?? []), origin]);
  const collect = entry => {
    entry = plain(entry);
    if (!entry) return;
    if (isGemLootId(entry.lootId) && entry.instance?.origin) add('loose', entry.lootId, entry.instance.origin);
    for (const gem of entry.instance?.modifiers?.gems ?? []) if (gem && typeof gem === 'object') add('installed', gem.lootId, gem.origin);
  };
  const snapshot = plain(reservation);
  [...(snapshot?.items ?? [])].sort((a, b) => (a.slot ?? 0) - (b.slot ?? 0)).forEach(collect);
  for (const slot of EQUIPMENT_SLOTS) collect(snapshot?.preparedEquipment?.[slot]);
  // `take` also says whether the unit matched a reserved gem (one the player took into the Raid) or is new loot of the Raid.
  const take = (lootId, kind = 'loose') => {
    const own = pools[kind].get(lootId); const other = pools[kind === 'loose' ? 'installed' : 'loose'].get(lootId);
    const origin = own?.shift() ?? other?.shift();
    return origin === undefined ? { origin: 'dungeon', reserved: false } : { origin, reserved: true };
  };
  const originFor = (lootId, kind = 'loose') => take(lootId, kind).origin;
  originFor.take = take;
  return originFor;
}

// Category of the secondary effect of a Perfecta (Doc 25 section 13 prices them apart): conventional, special, or null when the
// instance has none (an unknown effect never inflates a value).
function secondaryCategory(secondaryEffect) {
  if (GEM_FAMILIES.special.includes(secondaryEffect)) return 'special';
  return GEM_FAMILIES.conventional.includes(secondaryEffect) ? 'conventional' : null;
}

// Instance-level value of a gem (TASK-350 S4): its row of config/gemEconomy.js by size and, for a Perfecta, the category of its
// secondary effect. `instance` is the gem instance, or any object that carries `secondaryEffect` (an installed gem does);
// without it the value is that of the gem without a secondary. A lootId that is not a gem is worth 0.
const gemValueRow = (lootId, instance) => isGemLootId(lootId)
  ? gemValues({ ...GEM_CATALOG[lootId], secondaryCategory: secondaryCategory(instance?.secondaryEffect) }) : null;
const gemSellValue = (lootId, instance) => gemValueRow(lootId, instance)?.sellValue ?? 0;
const gemObjectValue = (lootId, instance) => gemValueRow(lootId, instance)?.objectValue ?? 0;

// Value of one installed gem (v4 socket instances and v3 legacy strings). A legacy placeholder gem keeps the flat value the v3
// backend gave it; a v3 string that is a catalog id is valued like that gem without a secondary.
function socketedGemValue(gem, byInstance) {
  if (typeof gem === 'string') return LEGACY_V3_GEM_IDS.includes(gem) ? LEGACY_GEM_SELL_VALUE : byInstance(gem);
  return gem ? byInstance(gem.lootId, gem) : 0;
}
const socketedGemSellValue = gem => socketedGemValue(gem, gemSellValue);
// Contribution of one installed gem to the ObjectValue of its piece: 100% of its instance ObjectValue (Doc 25 section 13).
const socketedGemObjectValue = gem => socketedGemValue(gem, gemObjectValue);

// Raid DTOs are ID-free. Do not fold equipment variants into a lootId aggregate. `schema` is the owner's inventory
// schema; without it the strict pre-5 socket contract applies.
//
// From schema 7 a stackable result item names its provenance (`origin`, `expeditionId`) and comes back canonical: town ('' expedition) by
// default, `dungeon` with no expedition meaning acquired in the raid `raidId` (the server stamps the canonical id; without a raid id nothing
// can be acquired and the unit is town), and a dungeon expedition other than `raidId` meaning a carried-in claim, honored only by
// ItemProvenance.reconcileResultProvenance at commit. Origin tokens are trimmed and lowercased at this boundary; an unknown token or an
// inconsistent pair is rejected. Equipment and gems never carry provenance. Schemas before 7 ignore the fields (nothing stores them).
const RESULT_ITEM_KEYS = Object.freeze(['lootId', 'amount', 'modifiers']);
const present = value => value !== undefined && value !== null;
function resultProvenance(item, raidId) {
  const origin = present(item.origin) ? item.origin : '';
  if (typeof origin !== 'string' || (present(item.expeditionId) && typeof item.expeditionId !== 'string')) invalidInventory();
  const token = origin.trim().toLowerCase();
  const expeditionId = (item.expeditionId ?? '').trim();
  if (token === '' && expeditionId === '') return { origin: 'town', expeditionId: '' };
  if (token === 'town' && expeditionId === '') return { origin: 'town', expeditionId: '' };
  if (token !== 'dungeon' || expeditionId.length > MAX_EXPEDITION_ID_LENGTH) invalidInventory();
  if (expeditionId === '') return typeof raidId === 'string' && raidId ? { origin: 'dungeon', expeditionId: raidId } : { origin: 'town', expeditionId: '' };
  return { origin: 'dungeon', expeditionId };
}
function resultTraceability(rawTrace, raidId) {
  if (!validTraceability(rawTrace)) invalidInventory();
  if (rawTrace.origin === 'dungeon' && rawTrace.acquisitionRunId === '') {
    if (typeof raidId === 'string' && raidId) {
      return { ...pickTraceability(rawTrace), acquisitionRunId: raidId };
    }
    return createTownTraceability(rawTrace.acquiredByPlayerId);
  }
  return pickTraceability(rawTrace);
}
function resultGemTraceabilities(gemTraceabilities, modifiers, raidId) {
  if (gemTraceabilities === undefined) return undefined;
  const gems = modifiers?.gems;
  if (!Array.isArray(gems) || !Array.isArray(gemTraceabilities) || gemTraceabilities.length !== gems.length) invalidInventory();
  return gemTraceabilities.map((entry, idx) => {
    if (gems[idx] === null) {
      if (entry !== null) invalidInventory();
      return null;
    }
    return entry === null ? null : resultTraceability(entry, raidId);
  });
}
function validateResultItems(items, schema = GEM_INSTANCE_SCHEMA, { raidId } = {}) {
  if (!Array.isArray(items)) invalidInventory();
  const provenanced = schema === PROVENANCE_SCHEMA;
  const traced = schema >= TRACEABILITY_SCHEMA;
  return items.map(raw => {
    const item = plain(raw);
    if (!plainObject(item)) invalidInventory();
    const { origin, expeditionId, lots, traceability, gemTraceabilities, ...rest } = item;
    // The provenance/traceability fields are taken out before the shape check: below schema 7 they are dropped, at 7 provenance is validated, from 8 traceability is validated.
    if (!onlyKeys(rest, RESULT_ITEM_KEYS) || typeof item.lootId !== 'string' || !item.lootId ||
        !Number.isSafeInteger(item.amount) || item.amount < 1) invalidInventory();
    const lootId = normalizeLootId(item.lootId);
    if ((getEquipmentTemplate(lootId) && item.amount !== 1) || !validModifiers(lootId, item.modifiers, 'result', schema)) invalidInventory();
    const base = { lootId, amount: item.amount, ...(item.modifiers === undefined ? {} : { modifiers: structuredClone(item.modifiers) }) };
    // Equipment and gems never carry flat provenance or lots in a Raid DTO; from schema 8 they may carry unit traceability.
    if (getEquipmentTemplate(lootId) || isGemLootId(lootId)) {
      if (present(origin) || present(expeditionId) || present(lots)) invalidInventory();
      if (!traced) return base;
      const resolvedTrace = traceability !== undefined ? resultTraceability(traceability, raidId) : undefined;
      const resolvedGemTraces = getEquipmentTemplate(lootId) ? resultGemTraceabilities(gemTraceabilities, item.modifiers, raidId) : undefined;
      if (!getEquipmentTemplate(lootId) && gemTraceabilities !== undefined) invalidInventory();
      return {
        ...base,
        ...(resolvedTrace ? { traceability: resolvedTrace } : {}),
        ...(resolvedGemTraces ? { gemTraceabilities: resolvedGemTraces } : {})
      };
    }
    if (traced) {
      if (present(traceability) || present(gemTraceabilities)) invalidInventory();
      if (present(lots)) {
        if (present(origin) || present(expeditionId) || !Array.isArray(lots) || lots.length === 0) invalidInventory();
        let total = 0;
        const normalizedLots = lots.map(lot => {
          if (!plainObject(lot) || !Number.isSafeInteger(lot.amount) || lot.amount < 1) invalidInventory();
          const { amount, ...rawTrace } = lot;
          total += amount;
          return { amount, ...resultTraceability(rawTrace, raidId) };
        });
        if (total !== item.amount) invalidInventory();
        return { ...base, lots: normalizedLots };
      }
      const p = resultProvenance(item, raidId);
      const fallbackTrace = p.origin === 'dungeon' ? createDungeonTraceability(p.expeditionId, '') : createTownTraceability('');
      return { ...base, lots: [{ amount: item.amount, ...fallbackTrace }] };
    }
    if (present(lots)) invalidInventory();
    return provenanced ? { ...base, ...resultProvenance(item, raidId) } : base;
  });
}
function validateResultEquipment(equipment = {}, schema = GEM_INSTANCE_SCHEMA, { raidId } = {}) {
  equipment = plain(equipment);
  if (!onlyKeys(equipment, EQUIPMENT_SLOTS)) invalidInventory();
  const traced = schema >= TRACEABILITY_SCHEMA;
  const allowedKeys = traced ? ['lootId', 'modifiers', 'traceability', 'gemTraceabilities'] : ['lootId', 'modifiers'];
  return Object.fromEntries(EQUIPMENT_SLOTS.map(slot => {
    const value = plain(equipment[slot]) ?? null;
    if (value === null) return [slot, null];
    if (!onlyKeys(value, allowedKeys) || !getEquipmentTemplate(value.lootId) || !validModifiers(value.lootId, value.modifiers, 'result', schema)) invalidInventory();
    const resolvedTrace = traced && value.traceability !== undefined ? resultTraceability(value.traceability, raidId) : undefined;
    const resolvedGemTraces = traced ? resultGemTraceabilities(value.gemTraceabilities, value.modifiers, raidId) : undefined;
    return [slot, {
      lootId: normalizeLootId(value.lootId),
      ...(value.modifiers === undefined ? {} : { modifiers: structuredClone(value.modifiers) }),
      ...(resolvedTrace ? { traceability: resolvedTrace } : {}),
      ...(resolvedGemTraces ? { gemTraceabilities: resolvedGemTraces } : {})
    }];
  }));
}
function resultEquipmentToInstances(equipment, options) {
  return Object.fromEntries(Object.entries(validateResultEquipment(equipment, options?.schema, { raidId: options?.raidId })).map(([slot, value]) =>
    [slot, value ? createEquipment(value.lootId, value.modifiers, {
      ...options,
      ...(value.traceability ? { traceability: value.traceability } : {}),
      ...(value.gemTraceabilities ? { gemTraceabilities: value.gemTraceabilities } : {})
    }) : null]));
}
// Back to the ID-free Raid DTO: installed gems return to their lootId.
function resultModifiers(modifiers) {
  const copy = structuredClone(modifiers);
  if (Array.isArray(copy.gems)) copy.gems = copy.gems.map(gem => gem !== null && typeof gem === 'object' ? gem.lootId : gem);
  return copy;
}
function equipmentToResult(equipment) {
  return Object.fromEntries(EQUIPMENT_SLOTS.map(slot => {
    const value = plain(equipment?.[slot]);
    return [slot, value ? { lootId: value.lootId, ...(value.instance.modifiers === undefined ? {} : { modifiers: resultModifiers(value.instance.modifiers) }) } : null];
  }));
}

module.exports = { ATTRIBUTES, INSTANCE_ID, ARMOR_CATEGORIES, ARMOR_MAX_UPGRADE_LEVEL, INSTANCE_SCHEMA, GEM_INSTANCE_SCHEMA, SOCKETS_SCHEMA, IMBUE_SCHEMA, PROVENANCE_SCHEMA, TRACEABILITY_SCHEMA, GEM_ORIGINS, SECONDARY_EFFECT_TYPES,
  isImbuablePiece, validModifiers, validInstance, validGemInstance, validItem, validEquipment, validInventory,
  invalidInventory, createInstance, createEquipment, createGem, plainModifiers, validateResultItems, validateResultEquipment,
  resultEquipmentToInstances, equipmentToResult, gemOriginResolver, gemSellValue, gemObjectValue, socketedGemSellValue, socketedGemObjectValue };
