'use strict';

/**
 * Retired loot id migration (explicit, manual; never invoked by a request or a read).
 * From backend/: node scripts/migrate_retired_loot_ids.js [--apply] [--dry-run] [--help]
 * MONGODB_URI is read from the environment / backend/.env, like the other scripts.
 *
 * Deletes every stored stack of a RETIRED id (currently only "bone", retired in favour of RES_WITHERED_BONE by
 * product decision: stored copies are deleted, NOT converted, and no alias exists). Dry-run is the DEFAULT:
 * nothing is written unless --apply is passed. Back up BOTH collections (characters and
 * authoritativeextractionresults) first, drain writers/hosts, run the dry-run against a copy, then apply with the
 * backend that no longer lists the id deployed. Run this BEFORE the clients that no longer know the item are
 * released: an un-updated Host would otherwise submit Raid results the backend rejects with UNKNOWN_LOOT_ID.
 *
 * Covered fields: characters.inventory.stash, inventory.loadout, inventory.pendingReservation.items and
 * inventory.buyback.entries, plus the `items` of every stored authoritative extraction result (consumed or not: an
 * unconsumed one would otherwise credit the retired id to the Stash on commit). Slots are freed, never compacted.
 * Left untouched on purpose: appliedShopReceipts (idempotency history, not inventory), prepared equipment (it only
 * holds equipment templates), economy telemetry events (analytics log), the inventory schema version and every
 * other field.
 *
 * Idempotent: a character or result without a retired id is `unchanged`; a second --apply writes nothing.
 * Each character write is one atomic $set + $inc revision, guarded by the read revision; conflicts re-read and
 * re-plan, at most three retries. Results are written first, guarded by the exact `items` array that was read.
 * Output: JSON lines (one record per character and per changed result, then a summary) with counts only, never
 * item payloads or driver errors.
 * Exit: 0 = no aborted records, 1 = abort/database failure, 2 = invalid usage.
 *
 * Exports accept plain stored documents / MongoDB collections; importing this module does not connect, load
 * .env or run the migration.
 */

// The one place that names the retired ids. Adding an id here is the only edit a future retirement needs.
const RETIRED_LOOT_IDS = Object.freeze(['bone']);

const isRetired = lootId => RETIRED_LOOT_IDS.includes(lootId);
const validEntry = item => item && typeof item === 'object' && typeof item.lootId === 'string' && item.lootId !== '' &&
  Number.isSafeInteger(item.amount) && item.amount >= 1;

function planList(items) {
  if (!Array.isArray(items)) return { error: 'INVALID_LIST' };
  if (!items.every(validEntry)) return { error: 'INVALID_ENTRY' };
  const removed = items.filter(item => isRetired(item.lootId));
  if (!removed.length) return { removed: { stacks: 0, units: 0 } };
  const units = removed.reduce((sum, item) => sum + item.amount, 0);
  if (!Number.isSafeInteger(units)) return { error: 'UNSAFE_AMOUNT' };
  return { entries: items.filter(item => !isRetired(item.lootId)), removed: { stacks: removed.length, units } };
}

function planRetiredLootIds(character) {
  const inventory = character?.inventory || {};
  const reservation = inventory.pendingReservation;
  const sources = [
    ['stash', inventory.stash, 'inventory.stash'],
    ['loadout', inventory.loadout, 'inventory.loadout']
  ];
  if (reservation != null) sources.push(['pendingReservation.items', reservation.items, 'inventory.pendingReservation.items']);
  if (inventory.buyback != null) sources.push(['buyback.entries', inventory.buyback.entries, 'inventory.buyback.entries']);
  const set = {}; const removed = {};
  for (const [field, items, path] of sources) {
    if (items === undefined) continue;
    const planned = planList(items);
    if (planned.error) return { status: 'aborted', reason: planned.error, field };
    if (!planned.entries) continue;
    set[path] = planned.entries; removed[field] = planned.removed;
  }
  return Object.keys(set).length ? { status: 'planned', set, removed } : { status: 'unchanged', removed: {} };
}

function planStoredResult(result) {
  const planned = planList(result?.items);
  if (planned.error) return { status: 'aborted', reason: 'INVALID_RESULT' };
  if (!planned.entries) return { status: 'unchanged', removed: planned.removed };
  return { status: 'planned', set: { items: planned.entries }, removed: planned.removed };
}

const addRemoved = (total, removed) => {
  total.stacks += removed.stacks; total.units += removed.units;
};
const sumRemoved = removed => Object.values(removed).reduce((sum, part) => ({ stacks: sum.stacks + part.stacks, units: sum.units + part.units }),
  { stacks: 0, units: 0 });

async function migrateResults(results, summary, { apply, report }) {
  const query = { 'items.lootId': { $in: [...RETIRED_LOOT_IDS] } };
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
    if (record.status === 'planned' || record.status === 'migrated') addRemoved(summary.removed.results, plan.removed);
    if (record.status !== 'unchanged') report(record);
  }
}

async function migrateCharacter(collection, initial, { apply, maxRetries }) {
  let character = initial;
  let conflicts = 0;
  for (let attempt = 0; attempt <= maxRetries; attempt++) {
    const plan = planRetiredLootIds(character);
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

async function migrateRetiredLootIds(collection, results = null, {
  apply = false, maxRetries = 3, report = record => console.log(JSON.stringify(record))
} = {}) {
  if (!Number.isSafeInteger(maxRetries) || maxRetries < 0) throw new RangeError('Invalid maxRetries.');
  const summary = { type: 'summary', dryRun: !apply, retiredIds: [...RETIRED_LOOT_IDS],
    scanned: 0, planned: 0, migrated: 0, unchanged: 0, skipped: 0, aborted: 0, conflicts: 0,
    resultsScanned: 0, resultsPlanned: 0, resultsMigrated: 0, resultsAborted: 0,
    removed: { characters: { stacks: 0, units: 0 }, results: { stacks: 0, units: 0 } }, exitCode: 0 };
  // Results first, like the gem migration: their conversion is independently idempotent.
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
    if (status === 'planned' || status === 'migrated') addRemoved(summary.removed.characters, sumRemoved(outcome.record.removed));
    summary.conflicts += outcome.conflicts;
    if (status !== 'unchanged') report(outcome.record);
  }
  summary.exitCode = summary.aborted || summary.resultsAborted ? 1 : 0;
  report(summary);
  return summary;
}

const USAGE = 'Usage: node scripts/migrate_retired_loot_ids.js [--apply | --dry-run] [--help]';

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
    console.error('Retired loot id migration failed: MONGODB_URI is required.');
    return 1;
  }
  const mongoose = require('mongoose');
  try {
    await mongoose.connect(process.env.MONGODB_URI);
    const db = mongoose.connection.db;
    const summary = await migrateRetiredLootIds(db.collection('characters'), db.collection('authoritativeextractionresults'), {
      apply: args.includes('--apply')
    });
    return summary.exitCode;
  } catch {
    console.error('Retired loot id migration failed. Check database availability and permissions.');
    return 1;
  } finally {
    await mongoose.disconnect();
  }
}

module.exports = { RETIRED_LOOT_IDS, planRetiredLootIds, planStoredResult, migrateRetiredLootIds, main };

if (require.main === module) {
  main().then(code => { process.exitCode = code; }).catch(() => {
    console.error('Retired loot id migration failed.');
    process.exitCode = 1;
  });
}
