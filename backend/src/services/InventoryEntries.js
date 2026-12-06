'use strict';

const { normalizeLootId } = require('./InventoryLootIdNormalizer');
const { EQUIPMENT_SLOTS } = require('../config/equipmentSlots');
const { getEquipmentTemplate, isGemLootId } = require('../config/shopCatalog');
const { validInventory, invalidInventory, createEquipment, createGem } = require('./ItemInstances');

function inventoryVersion(character) {
  return character.inventory?.inventorySchemaVersion ?? 1;
}

// Schema 3 adds equipment instances; schema 4 adds gem instances (TASK-343); schema 5 adds sockets on every piece
// (TASK-344); schema 6 adds the elemental imbuing (TASK-348). Newer schemas keep all of them.
const hasInstances = version => version >= 3;
function usesInstance(version, lootId) {
  return (hasInstances(version) && Boolean(getEquipmentTemplate(lootId))) || (version >= 4 && isGemLootId(lootId));
}

// Copy declared subdocument fields together; never reconstruct a stored entry
// from just lootId/amount. Future schema additions travel with the entry too.
function copyEntry(item) {
  return typeof item.toObject === 'function' ? item.toObject() : structuredClone(item);
}

function serializeItems(items, sorted = false) {
  const entries = (items || []).map(copyEntry);
  return sorted ? entries.sort((a, b) => a.slot - b.slot) : entries;
}

// Loadout/stash as plain entries, sorted by slot for slot-addressed inventories (version >= 2).
function inventoryItems(character, list) {
  return serializeItems(character.inventory[list], inventoryVersion(character) >= 2);
}

/**
 * Serializes the preparedEquipment subdocument to a plain object.
 * Iterates over EQUIPMENT_SLOTS so new slots are covered automatically.
 */
function serializePreparedEquipment(eq, version = 2) {
  const clean = (val) => (!val || val === 'null' ? (hasInstances(version) ? null : '') :
    typeof val === 'object' ? copyEntry(val) : val);
  const result = {};
  for (const slot of EQUIPMENT_SLOTS) {
    result[slot] = clean(eq ? eq[slot] : undefined);
  }
  return result;
}

function requireMigratedInventory(character) {
  const env = require('../config/env');
  const version = inventoryVersion(character);
  // Each cutover gate admits its own schema and every later one: imbue gate 6, sockets gate 5-6, gem gate 4-6, instance gate 3-6, v2 gate 2-6.
  const accepted = env.inventoryImbueProtocolGate ? [6] : env.inventorySocketsProtocolGate ? [5, 6] : env.inventoryGemProtocolGate ? [4, 5, 6] :
    env.inventoryInstanceProtocolGate ? [3, 4, 5, 6] : env.inventoryProtocolGate ? [2, 3, 4, 5, 6] : null;
  if (accepted && !accepted.includes(version)) {
    throw { statusCode: 409, errorCode: 'INVENTORY_MIGRATION_REQUIRED', message: 'Inventory migration is required.' };
  }
  if (hasInstances(version) && !validInventory(character.inventory)) invalidInventory();
}

const CAPACITIES = Object.freeze({ loadout: 30, stash: 60 });

function inventoryFull() {
  throw { statusCode: 409, errorCode: 'INVENTORY_FULL', message: 'Inventory has no available slot within capacity.' };
}

function requireSplitEnabled() {
  if (!require('../config/env').inventorySplitEnabled) {
    throw { statusCode: 403, errorCode: 'FEATURE_DISABLED', message: 'Inventory split is disabled.' };
  }
}

function requireSlotInventory(character) {
  requireMigratedInventory(character);
  if (inventoryVersion(character) < 2) {
    throw { statusCode: 409, errorCode: 'INVENTORY_MIGRATION_REQUIRED', message: 'Inventory migration is required.' };
  }
}

function requireSourceSlot(character, sourceSlot) {
  requireMigratedInventory(character);
  if (inventoryVersion(character) < 2) {
    if (sourceSlot !== undefined) requireSlotInventory(character);
    return;
  }
  if (sourceSlot === undefined) {
    throw { statusCode: 409, errorCode: 'INVENTORY_SLOT_ADDRESS_REQUIRED', message: 'A source slot is required for this inventory operation.' };
  }
  assertSlot(sourceSlot);
}

function assertSlot(slot) {
  if (!Number.isSafeInteger(slot) || slot < 0) {
    throw { statusCode: 400, errorCode: 'VALIDATION_FAILED', message: 'Slot must be a non-negative integer.' };
  }
}

function lowestFreeSlot(items, capacity) {
  const occupied = new Set(items.map(item => item.slot));
  for (let slot = 0; slot < capacity; slot++) if (!occupied.has(slot)) return slot;
  return -1;
}

function lowestItemIndex(items, lootId, capacity = Infinity) {
  let index = -1;
  for (let i = 0; i < items.length; i++) {
    if (matchesLootId(items[i], lootId) && items[i].slot < capacity &&
        (index === -1 || items[i].slot < items[index].slot)) index = i;
  }
  return index;
}

function addAmount(item, amount) {
  const total = item.amount + amount;
  if (!Number.isSafeInteger(total) || total < 1) {
    throw { statusCode: 400, errorCode: 'INTEGER_OVERFLOW', message: 'Item amount causes integer overflow.' };
  }
  item.amount = total;
}

// All receivers share this rule. Overflow entries are sources only, never targets.
// Copies travel whole when changing list; new aggregate rewards have no slot yet. Instance units (equipment
// from schema 3, gems from schema 4) are never merged: each new unit gets its own id from the central issuer.
// `originFor(lootId)` gives the Origin of newly issued gem units (extraction; Town sources default to town). `gemFor(lootId, kind)` is the richer
// form that also gives the secondary effect of the new unit, `{ origin, secondaryEffect? }`, and takes precedence (the extraction commit rolls the
// loot secondary of a Raid Perfect there, TASK-350 S1).
function receiveItem(items, list, item, version, { originFor, gemFor } = {}) {
  const capacity = CAPACITIES[list];
  const isInstance = usesInstance(version, item.lootId);
  if (isInstance && !item.instance) {
    for (let unit = 0; unit < item.amount; unit++) {
      let issued;
      if (isGemLootId(item.lootId)) {
        const { origin, secondaryEffect } = gemFor ? gemFor(item.lootId, 'loose') : { origin: originFor ? originFor(item.lootId, 'loose') : 'town' };
        issued = createGem(item.lootId, origin, secondaryEffect);
      } else {
        issued = createEquipment(item.lootId, item.modifiers, { schema: version, ...(originFor ? { originFor } : {}), ...(gemFor ? { gemFor } : {}) });
      }
      receiveItem(items, list, { amount: 1, ...issued }, version);
    }
    return;
  }
  const index = isInstance ? -1 : version >= 2 ? lowestItemIndex(items, item.lootId, capacity)
    : items.findIndex(existing => matchesLootId(existing, item.lootId));
  if (index !== -1) {
    if (version >= 2) addAmount(items[index], item.amount);
    else items[index].amount += item.amount;
    return;
  }
  if (version < 2) { items.push(copyEntry(item)); return; }
  const slot = lowestFreeSlot(items, capacity);
  if (items.length >= capacity || slot === -1) inventoryFull();
  items.push({ ...copyEntry(item), slot });
}

// Rollback is the sole restoration exception to normal receiving: no merging,
// no dropping, and overflow allowed. Reserve free original positions first so a
// collision fallback cannot steal another reserved entry's original position.
function restoreEntries(current, reserved, list) {
  const restored = serializeItems(current);
  const occupied = new Set(restored.map(item => item.slot));
  const collisions = [];
  for (const item of serializeItems(reserved, true)) {
    if (Number.isSafeInteger(item.slot) && !occupied.has(item.slot)) {
      restored.push(item); occupied.add(item.slot);
    } else collisions.push(item);
  }
  for (const item of collisions) {
    let slot = lowestFreeSlot(restored, CAPACITIES[list]);
    if (slot === -1) {
      slot = CAPACITIES[list];
      while (occupied.has(slot)) slot++;
    }
    restored.push({ ...item, slot }); occupied.add(slot);
  }
  return restored;
}

function assertUnambiguousItems(items, lootIds = null) {
  const addressed = lootIds && new Set(lootIds.map(normalizeLootId));
  const seen = new Set();
  for (const item of items || []) {
    const id = normalizeLootId(item.lootId);
    if (addressed && !addressed.has(id)) continue;
    if (seen.has(id)) {
      throw { statusCode: 409, errorCode: 'INVENTORY_MIGRATION_REQUIRED', message: 'Inventory migration is required.' };
    }
    seen.add(id);
  }
}

function matchesLootId(item, lootId) {
  return normalizeLootId(item.lootId) === normalizeLootId(lootId);
}

module.exports = { inventoryVersion, hasInstances, usesInstance, copyEntry, serializeItems, inventoryItems, serializePreparedEquipment, requireMigratedInventory, requireSplitEnabled,
  requireSlotInventory, requireSourceSlot, assertUnambiguousItems, matchesLootId,
  CAPACITIES, inventoryFull, assertSlot, lowestItemIndex, receiveItem, restoreEntries, addAmount };
