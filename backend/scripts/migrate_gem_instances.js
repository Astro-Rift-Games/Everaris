'use strict';

/**
 * Explicit v3 -> v4 migration of placeholder gems into gem instances (TASK-343 S4/S5). From backend/:
 * node scripts/migrate_gem_instances.js [--dry-run] [--help]
 *
 * Importing does not load environment files or connect. During maintenance, back up BOTH collections
 * (characters and authoritativeextractionresults), drain writers/hosts, deploy a v4-capable backend,
 * clients and hosts, dry-run against a database copy, then migrate and enable INVENTORY_GEM_PROTOCOL_GATE.
 * V2 characters must first run migrate_item_instances.js. No read performs migration.
 *
 * The mapping of the retired placeholder gems lives in src/config/gemMigrationMap.js (FIX-157 pending);
 * changing that table before the run is the only edit needed once the decision lands.
 *
 * Per character: every gem unit of a stack becomes its own instance (origin "town"; the first keeps the slot,
 * the rest the lowest free slots, then overflow addresses), installed gems become socket instances on the same
 * weapon, and a gem whose target is not socketable (the Attunement Gem material) leaves its socket and returns
 * as a plain unit to the Inventory list (to the reservation when it was installed in a reserved weapon). In a weapon
 * sitting in a buy-back entry it is only removed from the socket (the sale already paid for it, so returning it would
 * duplicate value; the frozen buy-back price is untouched) and counted in the per-character `droppedBuybackMaterials`.
 * Stash, loadout, prepared equipment, the pending reservation, buy-back entries and the account's stored results
 * are covered. Owned unit counts per target lootId are verified before and after (buy-back entries are not owned units; the
 * ledger may only lose the dropped materials, counted explicitly); nothing owned is discarded or duplicated.
 *
 * Results migrate first and stay ID-free. Their conversion is independently idempotent, so an interrupted run can
 * resume before the character cutover. Character ownership changes in one revision-guarded update (`revision + 1`);
 * conflicts re-read and re-plan (three retries). JSON lines hold per-character status, then a summary; never
 * inventory data or driver errors. Exit 0 success, 1 aborted/database failure, 2 usage error. Dry-run never writes.
 */
const { EQUIPMENT_SLOTS } = require('../src/config/equipmentSlots');
const { LEGACY_GEM_MIGRATION_MAP, LEGACY_V3_GEM_IDS } = require('../src/config/gemMigrationMap');
const { isGemLootId, isSocketableGem, getEquipmentTemplate } = require('../src/config/shopCatalog');
const { isKnownLootId } = require('../src/config/itemCatalog');
const { restoreEntries } = require('../src/services/InventoryEntries');
const { createGem, validInventory, validateResultItems, validateResultEquipment } = require('../src/services/ItemInstances');

const ORIGIN = 'town';
const isEmptyEquipment = value => value === undefined || value === null || value === '' || value === 'null';

/** The table must map every legacy placeholder id to a lootId the game knows. */
function validateMigrationMap(map) {
  if (!map || typeof map !== 'object' || Array.isArray(map)) throw new RangeError('The gem migration map must be an object.');
  for (const legacyId of LEGACY_V3_GEM_IDS) {
    if (typeof map[legacyId] !== 'string' || !isKnownLootId(map[legacyId])) {
      throw new RangeError(`The gem migration map must map ${legacyId} to a known lootId.`);
    }
  }
  return true;
}

const resolve = (map, lootId) => (Object.hasOwn(map, lootId) ? map[lootId] : lootId);
const socketOf = lootId => { const { instance } = createGem(lootId, ORIGIN); return { instanceId: instance.instanceId, lootId, origin: instance.origin }; };
// A unit leaving its socket (or an extra unit of a stack) as a new list entry: a gem instance or a plain item.
const unitEntry = lootId => (isGemLootId(lootId) ? { amount: 1, ...createGem(lootId, ORIGIN) } : { lootId, amount: 1 });

/**
 * Installed gems of one instance: sockets that keep a socketable target become socket instances; others leave the
 * socket and are `returned` as owned units, or only counted in `dropped` for sold items (buy-back entries).
 */
function migrateSockets(instance, map, returned, dropped = null) {
  const gems = instance?.modifiers?.gems;
  if (!Array.isArray(gems)) return structuredClone(instance);
  const next = structuredClone(instance);
  next.modifiers.gems = gems.map(gem => {
    if (gem === null) return null;
    if (typeof gem !== 'string') throw new Error('INVALID_SOCKET');
    const target = resolve(map, gem);
    if (isSocketableGem(target)) return socketOf(target);
    (dropped ?? returned).push(target);
    return null;
  });
  return next;
}

/** Converts one list: stacks of gems expand into instances (`extras` take free slots later); weapons keep identity. */
function migrateEntries(items, map, returned) {
  const extras = [];
  const first = items.map(item => {
    if (getEquipmentTemplate(item.lootId)) return { ...structuredClone(item), instance: migrateSockets(item.instance, map, returned) };
    const target = resolve(map, item.lootId);
    if (!isGemLootId(target)) return target === item.lootId ? structuredClone(item) : { ...structuredClone(item), lootId: target };
    for (let unit = 1; unit < item.amount; unit++) extras.push(unitEntry(target));
    return { ...structuredClone(item), ...unitEntry(target), slot: item.slot };
  });
  return { first, extras };
}
function migrateEquipment(equipment, map, returned) {
  return Object.fromEntries(EQUIPMENT_SLOTS.map(slot => {
    const value = equipment?.[slot];
    if (isEmptyEquipment(value)) return [slot, null];
    if (typeof value !== 'object' || !getEquipmentTemplate(value.lootId)) throw new Error('INVALID_EQUIPMENT');
    return [slot, { ...structuredClone(value), instance: migrateSockets(value.instance, map, returned) }];
  }));
}

// Units per target lootId, as a comparable string. `owned` covers stacks, equipment and installed gems of every location the
// player owns; buy-back entries are sold items, not owned units, so they are tallied separately (`buyback`).
function tally(entries, equipment, map) {
  const counts = new Map();
  const add = (lootId, amount = 1) => counts.set(resolve(map, lootId), (counts.get(resolve(map, lootId)) ?? 0) + amount);
  const entry = item => {
    if (!item) return;
    add(item.lootId, item.amount ?? 1);
    for (const gem of item.instance?.modifiers?.gems ?? []) if (gem) add(typeof gem === 'string' ? gem : gem.lootId);
  };
  [...entries, ...equipment].forEach(entry);
  return counts;
}
const stringify = counts => JSON.stringify([...counts].filter(([, amount]) => amount !== 0).sort(([a], [b]) => (a < b ? -1 : 1)));
function countUnits(inventory, map) {
  const equipment = EQUIPMENT_SLOTS.flatMap(slot => [inventory.preparedEquipment?.[slot], inventory.pendingReservation?.preparedEquipment?.[slot]]);
  return {
    owned: stringify(tally([...(inventory.stash ?? []), ...(inventory.loadout ?? []), ...(inventory.pendingReservation?.items ?? [])], equipment, map)),
    buyback: tally(inventory.buyback?.entries ?? [], [], map)
  };
}

function planGemInstances(character, { map = LEGACY_GEM_MIGRATION_MAP } = {}) {
  const inventory = character.inventory || {};
  if (inventory.inventorySchemaVersion !== 3) return { status: 'skipped', reason: inventory.inventorySchemaVersion === 4 ? 'ALREADY_V4' : 'UNSUPPORTED_VERSION' };
  try {
    // The source must be a valid v3 inventory: invalid data is reported, never repaired.
    if (!validInventory(inventory)) throw new Error('INVALID_SOURCE');
    const inventoryReturned = []; const reservationReturned = []; const droppedBuyback = [];
    const stash = migrateEntries(inventory.stash || [], map, inventoryReturned);
    const loadout = migrateEntries(inventory.loadout || [], map, inventoryReturned);
    const preparedEquipment = migrateEquipment(inventory.preparedEquipment, map, inventoryReturned);
    const set = { 'inventory.inventorySchemaVersion': 4 };
    const reservation = inventory.pendingReservation;
    let reserved = null;
    if (reservation) {
      reserved = migrateEntries(reservation.items || [], map, reservationReturned);
      set['inventory.pendingReservation'] = { ...structuredClone(reservation), preparedEquipment: migrateEquipment(reservation.preparedEquipment, map, reservationReturned) };
    }
    const entries = inventory.buyback?.entries;
    if (Array.isArray(entries)) {
      set['inventory.buyback.entries'] = entries.map(entry => {
        if (!entry || typeof entry.lootId !== 'string' || (!getEquipmentTemplate(entry.lootId) && resolve(map, entry.lootId) !== entry.lootId)) throw new Error('INVALID_BUYBACK');
        return getEquipmentTemplate(entry.lootId) && entry.instance
          ? { ...structuredClone(entry), instance: migrateSockets(entry.instance, map, null, droppedBuyback) } : structuredClone(entry);
      });
    }
    // Reuse lossless restoration: original positions are reserved first; extras take the lowest holes, then overflow.
    set['inventory.stash'] = restoreEntries(stash.first, stash.extras, 'stash');
    set['inventory.loadout'] = restoreEntries(loadout.first, [...loadout.extras, ...inventoryReturned.map(unitEntry)], 'loadout');
    set['inventory.preparedEquipment'] = preparedEquipment;
    if (reservation) set['inventory.pendingReservation'].items = restoreEntries(reserved.first, [...reserved.extras, ...reservationReturned.map(unitEntry)], 'loadout');
    const candidate = { ...inventory, inventorySchemaVersion: 4, stash: set['inventory.stash'], loadout: set['inventory.loadout'], preparedEquipment,
      pendingReservation: set['inventory.pendingReservation'] || null, ...(set['inventory.buyback.entries'] ? { buyback: { ...inventory.buyback, entries: set['inventory.buyback.entries'] } } : {}) };
    if (!validInventory(candidate)) throw new Error('INVALID_INVENTORY');
    // Owned units must be identical. The sale ledger may only lose the Attunements dropped from sold weapons, explicitly.
    const before = countUnits(inventory, map); const after = countUnits(candidate, map);
    if (before.owned !== after.owned) throw new Error('COUNT_MISMATCH');
    for (const lootId of droppedBuyback) after.buyback.set(resolve(map, lootId), (after.buyback.get(resolve(map, lootId)) ?? 0) + 1);
    if (stringify(before.buyback) !== stringify(after.buyback)) throw new Error('COUNT_MISMATCH');
    return { status: 'planned', set, droppedBuybackMaterials: droppedBuyback.length };
  } catch {
    return { status: 'aborted', reason: 'INVALID_INVENTORY' };
  }
}

// Stored results are ID-free (lootIds only): stacks and sockets map in place; a returned material becomes an item.
function migrateResultModifiers(modifiers, map, returned, touched) {
  if (modifiers?.gems === undefined) return structuredClone(modifiers);
  return { ...structuredClone(modifiers), gems: modifiers.gems.map(gem => {
    if (gem === null) return null;
    if (typeof gem !== 'string') throw new Error('INVALID_SOCKET');
    const target = resolve(map, gem);
    if (target !== gem) touched.value = true;
    if (isSocketableGem(target)) return target;
    returned.push(target); touched.value = true;
    return null;
  }) };
}
// `changed` is true only when a legacy gem was mapped: results without legacy gems are never rewritten.
function convertStoredResult(result, map) {
  if (!Array.isArray(result.items)) throw new Error('INVALID_RESULT');
  const returned = []; const touched = { value: false };
  const items = result.items.map(item => {
    if (!item || typeof item.lootId !== 'string' || !Number.isSafeInteger(item.amount) || item.amount < 1) throw new Error('INVALID_RESULT');
    if (getEquipmentTemplate(item.lootId)) {
      return { ...structuredClone(item), ...(item.modifiers === undefined ? {} : { modifiers: migrateResultModifiers(item.modifiers, map, returned, touched) }) };
    }
    if (resolve(map, item.lootId) !== item.lootId) touched.value = true;
    return { ...structuredClone(item), lootId: resolve(map, item.lootId) };
  });
  const equipment = result.preparedEquipment;
  let preparedEquipment;
  if (equipment !== undefined && equipment !== null) {
    preparedEquipment = Object.fromEntries(Object.entries(equipment).map(([slot, value]) => {
      if (isEmptyEquipment(value)) return [slot, null];
      if (typeof value !== 'object') throw new Error('INVALID_EQUIPMENT');
      return [slot, { ...structuredClone(value), ...(value.modifiers === undefined ? {} : { modifiers: migrateResultModifiers(value.modifiers, map, returned, touched) }) }];
    }));
    validateResultEquipment(preparedEquipment);
  }
  for (const lootId of [...new Set(returned)]) items.push({ lootId, amount: returned.filter(unit => unit === lootId).length });
  return { set: { items: validateResultItems(items), ...(preparedEquipment === undefined ? {} : { preparedEquipment }) }, changed: touched.value };
}
function planStoredResult(result, { map = LEGACY_GEM_MIGRATION_MAP } = {}) {
  return convertStoredResult(result, map).set;
}

async function migrateCharacter(collection, results, initial, { dryRun, maxRetries, map }) {
  let character = initial; let conflicts = 0;
  for (let attempt = 0; attempt <= maxRetries; attempt++) {
    const plan = planGemInstances(character, { map });
    const record = { characterId: String(character._id), status: plan.status, ...(plan.reason ? { reason: plan.reason } : {}) };
    if (plan.status !== 'planned') return { record, conflicts };
    if (character.revision !== undefined && (!Number.isSafeInteger(character.revision) || character.revision < 0 || character.revision === Number.MAX_SAFE_INTEGER)) {
      return { record: { ...record, status: 'aborted', reason: 'INVALID_REVISION' }, conflicts };
    }
    const resultPlans = [];
    if (results) {
      for await (const result of results.find({ accountId: String(character.accountId) })) {
        const { set, changed } = convertStoredResult(result, map);
        if (changed) resultPlans.push({ before: result, set });
      }
    }
    record.results = resultPlans.length; record.droppedBuybackMaterials = plan.droppedBuybackMaterials;
    if (dryRun) return { record, conflicts };
    for (const { before, set } of resultPlans) {
      const filter = { _id: before._id, items: before.items,
        preparedEquipment: before.preparedEquipment === undefined ? { $exists: false } : before.preparedEquipment };
      const updated = await results.updateOne(filter, { $set: set });
      if (updated.matchedCount !== 1) return { record: { ...record, status: 'aborted', reason: 'RESULT_CONFLICT' }, conflicts: conflicts + 1 };
    }
    const updated = await collection.updateOne({ _id: character._id, 'inventory.inventorySchemaVersion': 3,
      revision: character.revision === undefined ? { $exists: false } : character.revision }, { $set: plan.set, $inc: { revision: 1 } });
    if (updated.matchedCount === 1) return { record: { ...record, status: 'migrated' }, conflicts };
    conflicts++;
    if (attempt === maxRetries) return { record: { ...record, status: 'aborted', reason: 'REVISION_CONFLICT' }, conflicts };
    character = await collection.findOne({ _id: initial._id });
    if (!character) return { record: { characterId: String(initial._id), status: 'skipped', reason: 'CHARACTER_REMOVED' }, conflicts };
  }
}
async function migrateGemInstances(collection, results = null, { dryRun = false, maxRetries = 3, map = LEGACY_GEM_MIGRATION_MAP, report = record => console.log(JSON.stringify(record)) } = {}) {
  if (!Number.isSafeInteger(maxRetries) || maxRetries < 0) throw new RangeError('Invalid maxRetries.');
  validateMigrationMap(map);
  const summary = { type: 'summary', dryRun, scanned: 0, planned: 0, migrated: 0, skipped: 0, aborted: 0, conflicts: 0, exitCode: 0 };
  for await (const character of collection.find({})) {
    summary.scanned++;
    let outcome;
    try { outcome = await migrateCharacter(collection, results, character, { dryRun, maxRetries, map }); }
    catch { outcome = { record: { characterId: String(character._id), status: 'aborted', reason: 'CHARACTER_ERROR' }, conflicts: 0 }; }
    summary[outcome.record.status]++; summary.conflicts += outcome.conflicts; report(outcome.record);
  }
  summary.exitCode = summary.aborted ? 1 : 0; report(summary); return summary;
}
async function main(args = process.argv.slice(2)) {
  const usage = 'Usage: node scripts/migrate_gem_instances.js [--dry-run] [--help]';
  if (args.some(arg => arg !== '--dry-run' && arg !== '--help')) { console.error(usage); return 2; }
  if (args.includes('--help')) {
    console.log(`${usage}\nMONGODB_URI via environment or .env. Back up both collections during maintenance.\n--dry-run reports plans without writing. The legacy gem mapping is src/config/gemMigrationMap.js; see backend/README.md.`);
    return 0;
  }
  try { validateMigrationMap(LEGACY_GEM_MIGRATION_MAP); } catch (error) { console.error(`Gem instance migration failed: ${error.message}`); return 1; }
  require('dotenv').config({ quiet: true });
  if (!process.env.MONGODB_URI) { console.error('Gem instance migration failed: MONGODB_URI is required.'); return 1; }
  const mongoose = require('mongoose');
  try {
    await mongoose.connect(process.env.MONGODB_URI);
    const summary = await migrateGemInstances(mongoose.connection.db.collection('characters'),
      mongoose.connection.db.collection('authoritativeextractionresults'), { dryRun: args.includes('--dry-run') });
    return summary.exitCode;
  } catch { console.error('Gem instance migration failed. Check database availability and permissions.'); return 1; }
  finally { await mongoose.disconnect(); }
}
module.exports = { planGemInstances, planStoredResult, validateMigrationMap, migrateGemInstances, main };
if (require.main === module) main().then(code => { process.exitCode = code; }).catch(() => { console.error('Gem instance migration failed.'); process.exitCode = 1; });
