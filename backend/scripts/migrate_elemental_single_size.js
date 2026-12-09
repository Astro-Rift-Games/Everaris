'use strict';

/**
 * Elemental gem single-size migration (TASK-362 S5, Doc 25 sections 2 and 13; explicit and manual, never invoked by a request or a read).
 * From backend/: node scripts/migrate_elemental_single_size.js [--apply] [--dry-run] [--help]
 * MONGODB_URI is read from the environment / backend/.env, like the other scripts.
 *
 * The elemental gems (Fire, Ice, Lightning, Toxic) have one size. The definitions GEM_<TYPE>_FRAGMENT, _SHARD and _PERFECT no longer exist,
 * so every stored instance of those twelve ids is DELETED without compensation (user decision of 2026-12-09: the accounts are test accounts and
 * the profiles only have to stay valid and error free). GEM_<TYPE>_GEM is the surviving definition: its instances need no conversion and are
 * never touched. Dry-run is the DEFAULT: nothing is written unless --apply is passed.
 *
 * Why it must run: a stored entry of a removed id is no equipment and no gem, so the inventory validator rejects the whole document
 * (every later write of the profile fails) and a buy-back or sale line of it cannot be priced. Deleting the entries is what makes the profile
 * valid again; the inventory schema version does not change (no field changes shape), and no other field is rewritten.
 *
 * Back up BOTH collections (characters and authoritativeextractionresults) first, drain writers/hosts, run the dry-run against a copy, then
 * apply with the backend that no longer lists the ids deployed. The order against the other migrations does not matter (the deletion works on
 * any inventory schema version, aggregate legacy stacks included); the Unity clients that no longer know the ids ship together with it,
 * because a stale Host would otherwise submit Raid results the backend rejects with UNKNOWN_LOOT_ID.
 *
 * Covered fields: characters.inventory.stash, inventory.loadout, inventory.pendingReservation.items and inventory.buyback.entries, plus the
 * `items` of every stored authoritative extraction result (consumed or not: an unconsumed one would otherwise credit a removed id to the Stash
 * on commit). Slots are freed, never compacted. Left untouched on purpose: appliedShopReceipts (idempotency history, not inventory), prepared
 * equipment, economy telemetry events (analytics log), the inventory schema version and every other field.
 *
 * Elemental gems are not socketable, so none can be installed. A removed id found inside a socket anyway (a prepared piece, a sold piece of
 * the buy-back, a result item) is NOT deleted: that character or result is reported `aborted` with reason INSTALLED_REMOVED_GEM for manual review.
 *
 * Idempotent: a character or result without a removed id is `unchanged`; a second --apply writes nothing. Each character write is one atomic
 * $set + $inc revision, guarded by the read revision; conflicts re-read and re-plan, at most three retries. Results are written first, guarded
 * by the exact `items` array that was read. Output: JSON lines (one record per character and per changed result, then a summary) with counts
 * only (per list and per loot id), never item payloads or driver errors.
 * Exit: 0 = no aborted records, 1 = abort/database failure, 2 = invalid usage.
 *
 * Exports accept plain stored documents / MongoDB collections; importing this module does not connect, load .env or run the migration.
 */
const { EQUIPMENT_SLOTS } = require('../src/config/equipmentSlots');

// The one place that names the removed ids (a literal list, not derived from the catalog: the catalog no longer knows them).
const REMOVED_ELEMENTAL_GEM_IDS = Object.freeze(['FIRE', 'ICE', 'LIGHTNING', 'TOXIC']
  .flatMap(type => ['FRAGMENT', 'SHARD', 'PERFECT'].map(size => `GEM_${type}_${size}`)));

const isRemoved = lootId => REMOVED_ELEMENTAL_GEM_IDS.includes(lootId);
const validEntry = item => item && typeof item === 'object' && typeof item.lootId === 'string' && item.lootId !== '' &&
  Number.isSafeInteger(item.amount) && item.amount >= 1;
const bump = (counts, lootId, amount) => { counts[lootId] = (counts[lootId] ?? 0) + amount; };
const sorted = counts => Object.fromEntries(Object.entries(counts).sort(([a], [b]) => (a < b ? -1 : 1)));
const addCounts = (total, counts) => { for (const [lootId, units] of Object.entries(counts)) bump(total, lootId, units); };

function planList(items) {
  if (!Array.isArray(items)) return { error: 'INVALID_LIST' };
  if (!items.every(validEntry)) return { error: 'INVALID_ENTRY' };
  const removed = items.filter(item => isRemoved(item.lootId));
  if (!removed.length) return { removed: { stacks: 0, units: 0 }, removedByLootId: {} };
  const units = removed.reduce((sum, item) => sum + item.amount, 0);
  if (!Number.isSafeInteger(units)) return { error: 'UNSAFE_AMOUNT' };
  const removedByLootId = {};
  for (const item of removed) bump(removedByLootId, item.lootId, item.amount);
  return { entries: items.filter(item => !isRemoved(item.lootId)), removed: { stacks: removed.length, units }, removedByLootId: sorted(removedByLootId) };
}

// Gems installed in the sockets of one piece: stored sockets are objects with a lootId, legacy (schema 3) ones are plain id strings.
const socketIds = gems => (Array.isArray(gems) ? gems : []).map(gem => (typeof gem === 'string' ? gem : gem?.lootId));
const hasRemovedSocket = modifiers => socketIds(modifiers?.gems).some(isRemoved);
const pieceHasRemovedSocket = piece => hasRemovedSocket(piece?.instance?.modifiers);
const equipmentHasRemovedSocket = equipment => EQUIPMENT_SLOTS.some(slot => pieceHasRemovedSocket(equipment?.[slot]));

function planElementalSingleSize(character) {
  const inventory = character?.inventory || {};
  const reservation = inventory.pendingReservation;
  const sources = [
    ['stash', inventory.stash, 'inventory.stash'],
    ['loadout', inventory.loadout, 'inventory.loadout']
  ];
  if (reservation != null) sources.push(['pendingReservation.items', reservation.items, 'inventory.pendingReservation.items']);
  if (inventory.buyback != null) sources.push(['buyback.entries', inventory.buyback.entries, 'inventory.buyback.entries']);
  const set = {}; const removed = {}; const removedByLootId = {};
  for (const [field, items, path] of sources) {
    if (items === undefined) continue;
    const planned = planList(items);
    if (planned.error) return { status: 'aborted', reason: planned.error, field };
    if (items.some(pieceHasRemovedSocket)) return { status: 'aborted', reason: 'INSTALLED_REMOVED_GEM', field };
    if (!planned.entries) continue;
    set[path] = planned.entries; removed[field] = planned.removed; addCounts(removedByLootId, planned.removedByLootId);
  }
  if (equipmentHasRemovedSocket(inventory.preparedEquipment)) return { status: 'aborted', reason: 'INSTALLED_REMOVED_GEM', field: 'preparedEquipment' };
  if (reservation != null && equipmentHasRemovedSocket(reservation.preparedEquipment)) {
    return { status: 'aborted', reason: 'INSTALLED_REMOVED_GEM', field: 'pendingReservation.preparedEquipment' };
  }
  return Object.keys(set).length ? { status: 'planned', set, removed, removedByLootId: sorted(removedByLootId) }
    : { status: 'unchanged', removed: {}, removedByLootId: {} };
}

function planStoredResult(result) {
  const planned = planList(result?.items);
  if (planned.error) return { status: 'aborted', reason: 'INVALID_RESULT' };
  const socketed = item => hasRemovedSocket(item?.modifiers);
  // A result slot is { lootId, modifiers }: its sockets are plain loot id strings (the Raid DTO carries no instance ids).
  if (result.items.some(socketed) || EQUIPMENT_SLOTS.some(slot => hasRemovedSocket(result.preparedEquipment?.[slot]?.modifiers))) {
    return { status: 'aborted', reason: 'INSTALLED_REMOVED_GEM' };
  }
  if (!planned.entries) return { status: 'unchanged', removed: planned.removed, removedByLootId: {} };
  return { status: 'planned', set: { items: planned.entries }, removed: planned.removed, removedByLootId: planned.removedByLootId };
}

const addRemoved = (total, removed) => {
  total.stacks += removed.stacks; total.units += removed.units;
};
const sumRemoved = removed => Object.values(removed).reduce((sum, part) => ({ stacks: sum.stacks + part.stacks, units: sum.units + part.units }),
  { stacks: 0, units: 0 });

async function migrateResults(results, summary, { apply, report }) {
  const removed = { $in: [...REMOVED_ELEMENTAL_GEM_IDS] };
  const query = { $or: [{ 'items.lootId': removed }, { 'items.modifiers.gems': removed },
    ...EQUIPMENT_SLOTS.map(slot => ({ [`preparedEquipment.${slot}.modifiers.gems`]: removed }))] };
  for await (const result of results.find(query)) {
    summary.resultsScanned++;
    const plan = planStoredResult(result);
    const record = { type: 'result', resultId: String(result._id), status: plan.status,
      ...(plan.reason && { reason: plan.reason }), ...(plan.status === 'planned' && { removed: plan.removed }) };
    if (plan.status === 'planned') {
      summary.resultsPlanned++;
      if (apply) {
        let updated;
        try {
          updated = await results.updateOne({ _id: result._id, items: result.items }, { $set: plan.set });
        } catch {
          updated = { matchedCount: 0, failed: true };
        }
        if (updated.matchedCount === 1) { record.status = 'migrated'; summary.resultsMigrated++; }
        else { record.status = 'aborted'; record.reason = updated.failed ? 'RESULT_ERROR' : 'RESULT_CONFLICT'; }
      }
    }
    if (record.status === 'aborted') summary.resultsAborted++;
    if (record.status === 'planned' || record.status === 'migrated') {
      addRemoved(summary.removed.results, plan.removed); addCounts(summary.removedByLootId, plan.removedByLootId);
    }
    if (record.status !== 'unchanged') report(record);
  }
}

async function migrateCharacter(collection, initial, { apply, maxRetries }) {
  let character = initial;
  let conflicts = 0;
  for (let attempt = 0; attempt <= maxRetries; attempt++) {
    const plan = planElementalSingleSize(character);
    const record = { type: 'character', characterId: String(character._id), status: plan.status,
      ...(plan.reason && { reason: plan.reason, field: plan.field }), ...(plan.status === 'planned' && { removed: plan.removed }) };
    if (plan.status !== 'planned') return { record, conflicts };
    if (character.revision !== undefined &&
        (!Number.isSafeInteger(character.revision) || character.revision < 0 ||
         character.revision === Number.MAX_SAFE_INTEGER)) {
      return { record: { ...record, status: 'aborted', reason: 'INVALID_REVISION' }, conflicts };
    }
    if (!apply) return { record, plan, conflicts };
    const result = await collection.updateOne({
      _id: character._id,
      revision: character.revision === undefined ? { $exists: false } : character.revision
    }, { $set: plan.set, $inc: { revision: 1 } });
    if (result.matchedCount === 1) return { record: { ...record, status: 'migrated' }, plan, conflicts };
    conflicts++;
    if (attempt === maxRetries) {
      return { record: { ...record, status: 'aborted', reason: 'REVISION_CONFLICT' }, conflicts };
    }
    character = await collection.findOne({ _id: initial._id });
    if (!character) {
      return { record: { type: 'character', characterId: String(initial._id), status: 'skipped', reason: 'CHARACTER_REMOVED' }, conflicts };
    }
  }
}

async function migrateElementalSingleSize(collection, results = null, {
  apply = false, maxRetries = 3, report = record => console.log(JSON.stringify(record))
} = {}) {
  if (!Number.isSafeInteger(maxRetries) || maxRetries < 0) throw new RangeError('Invalid maxRetries.');
  const summary = { type: 'summary', dryRun: !apply, removedIds: [...REMOVED_ELEMENTAL_GEM_IDS],
    scanned: 0, planned: 0, migrated: 0, unchanged: 0, skipped: 0, aborted: 0, conflicts: 0,
    resultsScanned: 0, resultsPlanned: 0, resultsMigrated: 0, resultsAborted: 0,
    removed: { characters: { stacks: 0, units: 0 }, results: { stacks: 0, units: 0 } }, removedByLootId: {}, exitCode: 0 };
  // Results first, like the other migrations: their conversion is independently idempotent.
  if (results) {
    try {
      await migrateResults(results, summary, { apply, report });
    } catch {
      // Do not print driver errors: they can contain connection credentials/data.
      summary.resultsAborted++;
      report({ type: 'result', status: 'aborted', reason: 'RESULTS_ERROR' });
    }
  }
  for await (const character of collection.find({})) {
    summary.scanned++;
    let outcome;
    try {
      outcome = await migrateCharacter(collection, character, { apply, maxRetries });
    } catch {
      outcome = { record: { type: 'character', characterId: String(character._id), status: 'aborted', reason: 'CHARACTER_ERROR' }, conflicts: 0 };
    }
    const { status } = outcome.record;
    if (status === 'migrated') { summary.planned++; summary.migrated++; }
    else if (status === 'planned') summary.planned++;
    else summary[status]++;
    if (status === 'planned' || status === 'migrated') {
      addRemoved(summary.removed.characters, sumRemoved(outcome.record.removed)); addCounts(summary.removedByLootId, outcome.plan.removedByLootId);
    }
    summary.conflicts += outcome.conflicts;
    if (status !== 'unchanged') report(outcome.record);
  }
  summary.removedByLootId = sorted(summary.removedByLootId);
  summary.exitCode = summary.aborted || summary.resultsAborted ? 1 : 0;
  report(summary);
  return summary;
}

const USAGE = 'Usage: node scripts/migrate_elemental_single_size.js [--apply | --dry-run] [--help]';

async function main(args = process.argv.slice(2)) {
  if (args.some(arg => arg !== '--apply' && arg !== '--help' && arg !== '--dry-run') ||
      (args.includes('--apply') && args.includes('--dry-run'))) {
    console.error(USAGE);
    return 2;
  }
  if (args.includes('--help')) {
    console.log(`${USAGE}\nMONGODB_URI via environment or .env. Dry-run is the default: --apply is required to write.\n` +
      'Back up the characters and authoritativeextractionresults collections first. See the script header.');
    return 0;
  }
  require('dotenv').config({ quiet: true });
  if (!process.env.MONGODB_URI) {
    console.error('Elemental single-size migration failed: MONGODB_URI is required.');
    return 1;
  }
  const mongoose = require('mongoose');
  try {
    await mongoose.connect(process.env.MONGODB_URI);
    const db = mongoose.connection.db;
    const summary = await migrateElementalSingleSize(db.collection('characters'), db.collection('authoritativeextractionresults'), {
      apply: args.includes('--apply')
    });
    return summary.exitCode;
  } catch {
    console.error('Elemental single-size migration failed. Check database availability and permissions.');
    return 1;
  } finally {
    await mongoose.disconnect();
  }
}

module.exports = { REMOVED_ELEMENTAL_GEM_IDS, planElementalSingleSize, planStoredResult, migrateElementalSingleSize, main };

if (require.main === module) {
  main().then(code => { process.exitCode = code; }).catch(() => {
    console.error('Elemental single-size migration failed.');
    process.exitCode = 1;
  });
}
