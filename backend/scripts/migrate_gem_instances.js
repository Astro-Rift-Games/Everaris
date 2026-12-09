'use strict';

/**
 * Explicit v3 -> v4 migration of gems (TASK-343 S4/S5, corrected by Game Design Doc 25 section 2 / FIX-157 / GD-27). From backend/:
 * node scripts/migrate_gem_instances.js [--dry-run] [--help]
 *
 * Importing does not load environment files or connect. During maintenance, back up BOTH collections
 * (characters and authoritativeextractionresults), drain writers/hosts, deploy a v4-capable backend,
 * clients and hosts, dry-run against a database copy, then migrate and enable INVENTORY_GEM_PROTOCOL_GATE.
 * V2 characters must first run migrate_item_instances.js. No read performs migration.
 *
 * The provisional placeholder gems are DELETED without compensation (the rule lives in src/config/gemMigrationMap.js):
 * RES_RUBY_GEM and RES_SAPPHIRE_GEM everywhere (loose stacks and installed sockets) and RES_ATTUNEMENT_GEM only when installed in a
 * socket. A loose RES_ATTUNEMENT_GEM stack is the definitive Gema de Afinacion material and stays. Equipment, its instance ids and
 * its unlocked sockets are kept: a deleted gem leaves its socket null and `gemSocketCount` does not change. Instances hold no cached
 * derived value, so the affected equipment values (ObjectValue, sell price) are recomputed on read without the deleted gem.
 *
 * Per character, every other gem unit (a catalog gem of GEM_CATALOG that a v3 document may hold) keeps its former conversion: each
 * unit of a stack becomes its own instance (origin "town"; the first keeps the slot, the rest the lowest free slots, then overflow
 * addresses) and installed catalog gems become socket instances on the same weapon.
 * Covered: stash, loadout, prepared equipment, the pending reservation (items and equipment), buy-back entries and the account's
 * stored results. In buy-back, a RUBY/SAPPHIRE line is removed and the placeholder sockets of a sold weapon are emptied (its frozen
 * `unitPrice` is untouched). A stored result drops placeholder items and empties placeholder sockets; nothing is ever appended.
 * Owned unit counts per lootId are verified before and after: after = before - deleted, exactly, and the same for buy-back.
 *
 * Each character record reports `deletedPlaceholders: { owned, buyback, results }`, each a { lootId: units } object (empty when
 * nothing was deleted; dry-run included). `results` there counts deleted UNITS in stored results, while the record's own `results`
 * counts the stored result documents that are rewritten.
 *
 * Results migrate first and stay ID-free. Their conversion is independently idempotent, so an interrupted run can
 * resume before the character cutover. Character ownership changes in one revision-guarded update (`revision + 1`);
 * conflicts re-read and re-plan (three retries). A migrated character is v4, so a rerun reports ALREADY_V4 and writes nothing.
 * JSON lines hold per-character status, then a summary; never inventory data or driver errors. Exit 0 success, 1 aborted/database
 * failure, 2 usage error. Dry-run never writes.
 */
const { EQUIPMENT_SLOTS } = require('../src/config/equipmentSlots');
const { isDeletedPlaceholderStack, isDeletedPlaceholderSocket } = require('../src/config/gemMigrationMap');
const { isGemLootId, isSocketableGem, getEquipmentTemplate } = require('../src/config/shopCatalog');
const { restoreEntries } = require('../src/services/InventoryEntries');
const { createGem, validInventory, validateResultItems, validateResultEquipment } = require('../src/services/ItemInstances');

const ORIGIN = 'town';
const isEmptyEquipment = value => value === undefined || value === null || value === '' || value === 'null';

// Deleted units per lootId. A Map while planning; a plain sorted object in reports.
const bump = (counts, lootId, amount = 1) => counts.set(lootId, (counts.get(lootId) ?? 0) + amount);
const report = counts => Object.fromEntries([...counts].sort(([a], [b]) => (a < b ? -1 : 1)));
const socketOf = lootId => { const { instance } = createGem(lootId, ORIGIN); return { instanceId: instance.instanceId, lootId, origin: instance.origin }; };

/**
 * Installed gems of one instance: placeholder sockets are emptied (counted in `deleted`), catalog gems become socket instances.
 * The socket itself stays: `gemSocketCount` and the weapon identity are untouched.
 */
function migrateSockets(instance, deleted) {
  const gems = instance?.modifiers?.gems;
  if (!Array.isArray(gems)) return structuredClone(instance);
  const next = structuredClone(instance);
  next.modifiers.gems = gems.map(gem => {
    if (gem === null) return null;
    if (typeof gem !== 'string') throw new Error('INVALID_SOCKET');
    if (isDeletedPlaceholderSocket(gem)) { bump(deleted, gem); return null; }
    if (!isSocketableGem(gem)) throw new Error('INVALID_SOCKET');
    return socketOf(gem);
  });
  return next;
}

/** Converts one list: placeholder stacks are deleted, stacks of catalog gems expand into instances (`extras` take free slots later), weapons keep identity. */
function migrateEntries(items, deleted) {
  const extras = [];
  const first = items.flatMap(item => {
    if (getEquipmentTemplate(item.lootId)) return [{ ...structuredClone(item), instance: migrateSockets(item.instance, deleted) }];
    if (isDeletedPlaceholderStack(item.lootId)) { bump(deleted, item.lootId, item.amount); return []; }
    if (!isGemLootId(item.lootId)) return [structuredClone(item)];
    for (let unit = 1; unit < item.amount; unit++) extras.push({ amount: 1, ...createGem(item.lootId, ORIGIN) });
    return [{ ...structuredClone(item), amount: 1, ...createGem(item.lootId, ORIGIN), slot: item.slot }];
  });
  return { first, extras };
}
function migrateEquipment(equipment, deleted) {
  return Object.fromEntries(EQUIPMENT_SLOTS.map(slot => {
    const value = equipment?.[slot];
    if (isEmptyEquipment(value)) return [slot, null];
    if (typeof value !== 'object' || !getEquipmentTemplate(value.lootId)) throw new Error('INVALID_EQUIPMENT');
    return [slot, { ...structuredClone(value), instance: migrateSockets(value.instance, deleted) }];
  }));
}
/** Buy-back lines: a placeholder line is removed (counted), a sold weapon only loses its placeholder sockets. */
function migrateBuyback(entries, deleted) {
  return entries.flatMap(entry => {
    if (!entry || typeof entry.lootId !== 'string') throw new Error('INVALID_BUYBACK');
    if (getEquipmentTemplate(entry.lootId)) return [entry.instance ? { ...structuredClone(entry), instance: migrateSockets(entry.instance, deleted) } : structuredClone(entry)];
    if (isDeletedPlaceholderStack(entry.lootId)) { bump(deleted, entry.lootId, entry.amount); return []; }
    return [structuredClone(entry)];
  });
}

// Units per lootId: `owned` covers stacks, equipment and installed gems of every location the player owns; buy-back entries are
// sold items, not owned units, so they are tallied separately (`buyback`).
function tally(entries, equipment) {
  const counts = new Map();
  const entry = item => {
    if (!item) return;
    bump(counts, item.lootId, item.amount ?? 1);
    for (const gem of item.instance?.modifiers?.gems ?? []) if (gem) bump(counts, typeof gem === 'string' ? gem : gem.lootId);
  };
  [...entries, ...equipment].forEach(entry);
  return counts;
}
const stringify = counts => JSON.stringify([...counts].filter(([, amount]) => amount !== 0).sort(([a], [b]) => (a < b ? -1 : 1)));
function countUnits(inventory) {
  const equipment = EQUIPMENT_SLOTS.flatMap(slot => [inventory.preparedEquipment?.[slot], inventory.pendingReservation?.preparedEquipment?.[slot]]);
  return {
    owned: tally([...(inventory.stash ?? []), ...(inventory.loadout ?? []), ...(inventory.pendingReservation?.items ?? [])], equipment),
    buyback: tally(inventory.buyback?.entries ?? [], [])
  };
}
const withDeleted = (after, deleted) => { const sum = new Map(after); for (const [lootId, amount] of deleted) bump(sum, lootId, amount); return sum; };

function planGemInstances(character) {
  const inventory = character.inventory || {};
  if (inventory.inventorySchemaVersion !== 3) return { status: 'skipped', reason: inventory.inventorySchemaVersion === 4 ? 'ALREADY_V4' : 'UNSUPPORTED_VERSION' };
  try {
    // The source must be a valid v3 inventory: invalid data is reported, never repaired.
    if (!validInventory(inventory)) throw new Error('INVALID_SOURCE');
    const deletedOwned = new Map(); const deletedBuyback = new Map();
    const stash = migrateEntries(inventory.stash || [], deletedOwned);
    const loadout = migrateEntries(inventory.loadout || [], deletedOwned);
    const preparedEquipment = migrateEquipment(inventory.preparedEquipment, deletedOwned);
    const set = { 'inventory.inventorySchemaVersion': 4 };
    const reservation = inventory.pendingReservation;
    let reserved = null;
    if (reservation) {
      reserved = migrateEntries(reservation.items || [], deletedOwned);
      set['inventory.pendingReservation'] = { ...structuredClone(reservation), preparedEquipment: migrateEquipment(reservation.preparedEquipment, deletedOwned) };
    }
    const entries = inventory.buyback?.entries;
    if (Array.isArray(entries)) set['inventory.buyback.entries'] = migrateBuyback(entries, deletedBuyback);
    // Reuse lossless restoration: original positions are reserved first; extras take the lowest holes, then overflow.
    set['inventory.stash'] = restoreEntries(stash.first, stash.extras, 'stash');
    set['inventory.loadout'] = restoreEntries(loadout.first, loadout.extras, 'loadout');
    set['inventory.preparedEquipment'] = preparedEquipment;
    if (reservation) set['inventory.pendingReservation'].items = restoreEntries(reserved.first, reserved.extras, 'loadout');
    const candidate = { ...inventory, inventorySchemaVersion: 4, stash: set['inventory.stash'], loadout: set['inventory.loadout'], preparedEquipment,
      pendingReservation: set['inventory.pendingReservation'] || null, ...(set['inventory.buyback.entries'] ? { buyback: { ...inventory.buyback, entries: set['inventory.buyback.entries'] } } : {}) };
    if (!validInventory(candidate)) throw new Error('INVALID_INVENTORY');
    // Exact invariant per lootId: units after = units before - deleted placeholders, for owned units and for the buy-back ledger.
    const before = countUnits(inventory); const after = countUnits(candidate);
    if (stringify(before.owned) !== stringify(withDeleted(after.owned, deletedOwned))) throw new Error('COUNT_MISMATCH');
    if (stringify(before.buyback) !== stringify(withDeleted(after.buyback, deletedBuyback))) throw new Error('COUNT_MISMATCH');
    return { status: 'planned', set, deletedPlaceholders: { owned: report(deletedOwned), buyback: report(deletedBuyback), results: {} } };
  } catch {
    return { status: 'aborted', reason: 'INVALID_INVENTORY' };
  }
}

// Stored results are ID-free (lootIds only): placeholder items and sockets are deleted in place and nothing is returned.
function migrateResultModifiers(modifiers, deleted) {
  if (modifiers?.gems === undefined) return structuredClone(modifiers);
  return { ...structuredClone(modifiers), gems: modifiers.gems.map(gem => {
    if (gem === null) return null;
    if (typeof gem !== 'string') throw new Error('INVALID_SOCKET');
    if (isDeletedPlaceholderSocket(gem)) { bump(deleted, gem); return null; }
    return gem;
  }) };
}
// `changed` is true only when a placeholder was deleted: results without placeholders are never rewritten. A result whose items all
// were placeholders keeps an empty list, which validateResultItems and the extraction commit accept.
function convertStoredResult(result) {
  if (!Array.isArray(result.items)) throw new Error('INVALID_RESULT');
  const deleted = new Map();
  const items = result.items.flatMap(item => {
    if (!item || typeof item.lootId !== 'string' || !Number.isSafeInteger(item.amount) || item.amount < 1) throw new Error('INVALID_RESULT');
    if (getEquipmentTemplate(item.lootId)) {
      return [{ ...structuredClone(item), ...(item.modifiers === undefined ? {} : { modifiers: migrateResultModifiers(item.modifiers, deleted) }) }];
    }
    if (isDeletedPlaceholderStack(item.lootId)) { bump(deleted, item.lootId, item.amount); return []; }
    return [structuredClone(item)];
  });
  const equipment = result.preparedEquipment;
  let preparedEquipment;
  if (equipment !== undefined && equipment !== null) {
    preparedEquipment = Object.fromEntries(Object.entries(equipment).map(([slot, value]) => {
      if (isEmptyEquipment(value)) return [slot, null];
      if (typeof value !== 'object') throw new Error('INVALID_EQUIPMENT');
      return [slot, { ...structuredClone(value), ...(value.modifiers === undefined ? {} : { modifiers: migrateResultModifiers(value.modifiers, deleted) }) }];
    }));
    validateResultEquipment(preparedEquipment);
  }
  return { set: { items: validateResultItems(items), ...(preparedEquipment === undefined ? {} : { preparedEquipment }) }, changed: deleted.size > 0, deleted };
}
function planStoredResult(result) {
  return convertStoredResult(result).set;
}

async function migrateCharacter(collection, results, initial, { dryRun, maxRetries }) {
  let character = initial; let conflicts = 0;
  for (let attempt = 0; attempt <= maxRetries; attempt++) {
    const plan = planGemInstances(character);
    const record = { characterId: String(character._id), status: plan.status, ...(plan.reason ? { reason: plan.reason } : {}) };
    if (plan.status !== 'planned') return { record, conflicts };
    if (character.revision !== undefined && (!Number.isSafeInteger(character.revision) || character.revision < 0 || character.revision === Number.MAX_SAFE_INTEGER)) {
      return { record: { ...record, status: 'aborted', reason: 'INVALID_REVISION' }, conflicts };
    }
    const resultPlans = []; const deletedFromResults = new Map();
    if (results) {
      for await (const result of results.find({ accountId: String(character.accountId) })) {
        const { set, changed, deleted } = convertStoredResult(result);
        if (!changed) continue;
        resultPlans.push({ before: result, set });
        for (const [lootId, amount] of deleted) bump(deletedFromResults, lootId, amount);
      }
    }
    record.results = resultPlans.length; record.deletedPlaceholders = { ...plan.deletedPlaceholders, results: report(deletedFromResults) };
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
async function migrateGemInstances(collection, results = null, { dryRun = false, maxRetries = 3, report: emit = record => console.log(JSON.stringify(record)) } = {}) {
  if (!Number.isSafeInteger(maxRetries) || maxRetries < 0) throw new RangeError('Invalid maxRetries.');
  const summary = { type: 'summary', dryRun, scanned: 0, planned: 0, migrated: 0, skipped: 0, aborted: 0, conflicts: 0, exitCode: 0 };
  for await (const character of collection.find({})) {
    summary.scanned++;
    let outcome;
    try { outcome = await migrateCharacter(collection, results, character, { dryRun, maxRetries }); }
    catch { outcome = { record: { characterId: String(character._id), status: 'aborted', reason: 'CHARACTER_ERROR' }, conflicts: 0 }; }
    summary[outcome.record.status]++; summary.conflicts += outcome.conflicts; emit(outcome.record);
  }
  summary.exitCode = summary.aborted ? 1 : 0; emit(summary); return summary;
}
async function main(args = process.argv.slice(2)) {
  const usage = 'Usage: node scripts/migrate_gem_instances.js [--dry-run] [--help]';
  if (args.some(arg => arg !== '--dry-run' && arg !== '--help')) { console.error(usage); return 2; }
  if (args.includes('--help')) {
    console.log(`${usage}
MONGODB_URI via environment or .env. Back up both collections during maintenance.
--dry-run reports plans without writing.
Placeholder gems are deleted without compensation: RES_RUBY_GEM, RES_SAPPHIRE_GEM and an installed RES_ATTUNEMENT_GEM
(stacks, sockets, buy-back and stored results). Equipment, unlocked sockets and the loose RES_ATTUNEMENT_GEM material are kept.
Each character line reports deletedPlaceholders { owned, buyback, results }. See backend/README.md.`);
    return 0;
  }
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
module.exports = { planGemInstances, planStoredResult, migrateGemInstances, main };
if (require.main === module) main().then(code => { process.exitCode = code; }).catch(() => { console.error('Gem instance migration failed.'); process.exitCode = 1; });
