'use strict';

/**
 * Imbuing level removal (TASK-363 S7, decision D1 "Conservar elemento", Doc 25 sections 10 and 13; explicit and manual, never invoked by a request
 * or a read). From backend/: node scripts/migrate_imbue_levels.js [--apply] [--dry-run] [--help]
 * MONGODB_URI is read from the environment / backend/.env, like the other scripts.
 *
 * The imbuing has no levels: the persisted shape is `modifiers.imbue = { element }`. Every stored `{ element, level }` is rewritten to
 * `{ element }`: the piece keeps its element (15% resistance for a defensive piece, 180 ObjectValue), nothing is refunded and nothing else is
 * touched. Dry-run is the DEFAULT: nothing is written unless --apply is passed.
 *
 * Why it must run: the inventory validators accept exactly `{ element }` from schema 6 on, so a stored `{ element, level }` makes the whole
 * inventory document invalid (every later write of the profile fails and the Raid result that carries it is refused). The inventory schema
 * version does NOT change (schemas 6 and 7 both carry the level-less shape); the scripts that raise the version are unaffected. Deploy the backend
 * and the Unity clients/hosts that no longer know the level together with it, in one maintenance window: back up BOTH collections (characters and
 * authoritativeextractionresults), drain writers/hosts, run the dry-run against a copy, then apply. Receipts of past imbuing operations
 * (`appliedShopReceipts`) keep their historical outcome text and are not rewritten.
 *
 * Covered fields: characters.inventory.stash, inventory.loadout, inventory.pendingReservation.items, inventory.buyback.entries (the `instance`
 * of each entry), inventory.preparedEquipment and inventory.pendingReservation.preparedEquipment; and authoritativeextractionresults items and
 * preparedEquipment (the ID-free Raid shape, `modifiers.imbue` without `instance`).
 *
 * Idempotent: a document with only level-less imbuings is `unchanged`; a second --apply writes nothing. A character is written with one atomic
 * $set + $inc revision guarded by the read revision (conflicts re-read and re-plan, at most three retries); a result is written with one $set
 * guarded by the exact imbuings that were read. An imbuing that is not exactly `{ element, level }` with a catalog element and a level 1 to 4, or
 * a document that would still be invalid after the strip, is ABORTED and never repaired. Output: JSON lines (one record per changed or aborted
 * character and result, then a summary) with counts only, never item payloads or driver errors.
 * Exit: 0 = no aborted records, 1 = abort/database failure, 2 = invalid usage.
 *
 * Exports accept plain stored documents / MongoDB collections; importing this module does not connect, load .env or run the migration.
 */
const { EQUIPMENT_SLOTS } = require('../src/config/equipmentSlots');
const { isImbueElement } = require('../src/config/gemImbuing');
const { validInventory, validModifiers, IMBUE_SCHEMA } = require('../src/services/ItemInstances');

const plain = value => value !== null && typeof value === 'object' && !Array.isArray(value);
const sameKeys = (object, keys) => Object.keys(object).length === keys.length && keys.every(key => Object.hasOwn(object, key));
// The level range of the removed model (1 to 4): anything else was never a valid stored imbuing.
const isLegacyLevel = level => Number.isInteger(level) && level >= 1 && level <= 4;

/** 'current' ({ element }), 'legacy' ({ element, level } of the removed model) or 'invalid'. */
function classify(imbue) {
  if (!plain(imbue) || !isImbueElement(imbue.element)) return 'invalid';
  if (sameKeys(imbue, ['element'])) return 'current';
  return sameKeys(imbue, ['element', 'level']) && isLegacyLevel(imbue.level) ? 'legacy' : 'invalid';
}

// Walks one place that may hold `modifiers.imbue`; returns an error reason or null and appends the legacy ones to `found`.
function inspect(modifiers, path, found) {
  if (!plain(modifiers) || !Object.hasOwn(modifiers, 'imbue')) return null;
  const kind = classify(modifiers.imbue);
  if (kind === 'invalid') return 'INVALID_IMBUE';
  if (kind === 'legacy') found.push({ path: `${path}.imbue`, old: modifiers.imbue, element: modifiers.imbue.element });
  return null;
}

function setPath(object, path, value) {
  const keys = path.split('.');
  for (const key of keys.slice(0, -1)) object = object[key];
  object[keys.at(-1)] = value;
}

function planInventory(inventory) {
  const found = [];
  const abort = (reason, field) => ({ status: 'aborted', reason, field });
  const lists = [['stash', inventory.stash, 'inventory.stash', 'instance'], ['loadout', inventory.loadout, 'inventory.loadout', 'instance']];
  const reservation = inventory.pendingReservation;
  if (reservation != null) lists.push(['pendingReservation.items', reservation.items, 'inventory.pendingReservation.items', 'instance']);
  if (inventory.buyback != null) lists.push(['buyback.entries', inventory.buyback.entries, 'inventory.buyback.entries', 'instance']);
  for (const [field, items, path] of lists) {
    if (items === undefined) continue;
    if (!Array.isArray(items)) return abort('INVALID_LIST', field);
    for (const [index, item] of items.entries()) {
      if (!plain(item)) return abort('INVALID_ENTRY', field);
      const reason = inspect(item.instance?.modifiers, `${path}.${index}.instance.modifiers`, found);
      if (reason) return abort(reason, field);
    }
  }
  const equipments = [['preparedEquipment', inventory.preparedEquipment, 'inventory.preparedEquipment']];
  if (reservation != null) equipments.push(['pendingReservation.preparedEquipment', reservation.preparedEquipment, 'inventory.pendingReservation.preparedEquipment']);
  for (const [field, equipment, path] of equipments) {
    for (const slot of EQUIPMENT_SLOTS) {
      const reason = inspect(equipment?.[slot]?.instance?.modifiers, `${path}.${slot}.instance.modifiers`, found);
      if (reason) return abort(reason, field);
    }
  }
  return { found };
}

/**
 * Plan for one character document: `{ status: 'unchanged' | 'planned' | 'aborted', stripped, set?, reason?, field? }`. `set` maps dotted paths
 * (array indexes included) to the level-less imbuing. A planned inventory must validate after the strip.
 */
function planImbueLevels(character) {
  const inventory = character?.inventory || {};
  const walked = planInventory(inventory);
  if (walked.status) return walked;
  const { found } = walked;
  if (!found.length) return { status: 'unchanged', stripped: 0 };
  const set = {};
  const candidate = structuredClone(inventory);
  for (const { path, element } of found) {
    set[path] = { element };
    setPath({ inventory: candidate }, path, { element });
  }
  // A document that would still be invalid (any other reason) is reported, never written half repaired.
  if ((inventory.inventorySchemaVersion ?? 0) < IMBUE_SCHEMA || !validInventory(candidate)) return { status: 'aborted', reason: 'INVALID_INVENTORY' };
  return { status: 'planned', stripped: found.length, set };
}

/**
 * Plan for one stored extraction result (`items[].modifiers` and `preparedEquipment.<slot>.modifiers`, no instance level):
 * `{ status, stripped, set?, guard?, reason? }`. `guard` holds the exact imbuing read at every written path.
 */
function planStoredResult(result) {
  const found = [];
  const places = [];
  if (result?.items !== undefined) {
    if (!Array.isArray(result.items)) return { status: 'aborted', reason: 'INVALID_RESULT' };
    result.items.forEach((item, index) => places.push([item, `items.${index}`]));
  }
  for (const slot of EQUIPMENT_SLOTS) {
    if (plain(result?.preparedEquipment) && result.preparedEquipment[slot] != null) places.push([result.preparedEquipment[slot], `preparedEquipment.${slot}`]);
  }
  for (const [piece, path] of places) {
    if (!plain(piece)) return { status: 'aborted', reason: 'INVALID_RESULT' };
    if (inspect(piece.modifiers, `${path}.modifiers`, found)) return { status: 'aborted', reason: 'INVALID_IMBUE' };
  }
  if (!found.length) return { status: 'unchanged', stripped: 0 };
  const set = {}; const guard = {};
  for (const { path, old, element } of found) { set[path] = { element }; guard[path] = old; }
  // Every piece must be valid in the Raid result shape once the level is gone (a training weapon never carries an imbuing).
  const stripped = new Set(Object.keys(set));
  for (const [piece, path] of places) {
    if (!stripped.has(`${path}.modifiers.imbue`)) continue;
    const modifiers = { ...piece.modifiers, imbue: set[`${path}.modifiers.imbue`] };
    if (!validModifiers(piece.lootId, modifiers, 'result', IMBUE_SCHEMA)) return { status: 'aborted', reason: 'INVALID_RESULT' };
  }
  return { status: 'planned', stripped: found.length, set, guard };
}

const plannedOrMigrated = status => status === 'planned' || status === 'migrated';

async function migrateResults(results, summary, { apply, report }) {
  const query = { $or: [{ 'items.modifiers.imbue.level': { $exists: true } }, ...EQUIPMENT_SLOTS.map(slot => ({ [`preparedEquipment.${slot}.modifiers.imbue.level`]: { $exists: true } }))] };
  for await (const result of results.find(query)) {
    summary.resultsScanned++;
    const plan = planStoredResult(result);
    const record = { type: 'result', resultId: String(result._id), status: plan.status, ...(plan.reason && { reason: plan.reason }), ...(plan.status === 'planned' && { stripped: plan.stripped }) };
    if (plan.status === 'planned') {
      summary.resultsPlanned++;
      if (apply) {
        let updated;
        try {
          updated = await results.updateOne({ _id: result._id, ...plan.guard }, { $set: plan.set });
        } catch {
          updated = { matchedCount: 0, failed: true };
        }
        if (updated.matchedCount === 1) { record.status = 'migrated'; summary.resultsMigrated++; }
        else { record.status = 'aborted'; record.reason = updated.failed ? 'RESULT_ERROR' : 'RESULT_CONFLICT'; }
      }
    }
    if (record.status === 'aborted') summary.resultsAborted++;
    if (plannedOrMigrated(record.status)) summary.stripped.results += plan.stripped;
    if (record.status !== 'unchanged') report(record);
  }
}

async function migrateCharacter(collection, initial, { apply, maxRetries }) {
  let character = initial;
  let conflicts = 0;
  for (let attempt = 0; attempt <= maxRetries; attempt++) {
    const plan = planImbueLevels(character);
    const record = { type: 'character', characterId: String(character._id), status: plan.status,
      ...(plan.reason && { reason: plan.reason, field: plan.field }), ...(plan.status === 'planned' && { stripped: plan.stripped }) };
    if (plan.status !== 'planned') return { record, plan, conflicts };
    if (character.revision !== undefined &&
        (!Number.isSafeInteger(character.revision) || character.revision < 0 || character.revision === Number.MAX_SAFE_INTEGER)) {
      return { record: { ...record, status: 'aborted', reason: 'INVALID_REVISION' }, plan, conflicts };
    }
    if (!apply) return { record, plan, conflicts };
    const updated = await collection.updateOne({
      _id: character._id,
      revision: character.revision === undefined ? { $exists: false } : character.revision
    }, { $set: plan.set, $inc: { revision: 1 } });
    if (updated.matchedCount === 1) return { record: { ...record, status: 'migrated' }, plan, conflicts };
    conflicts++;
    if (attempt === maxRetries) return { record: { ...record, status: 'aborted', reason: 'REVISION_CONFLICT' }, plan, conflicts };
    character = await collection.findOne({ _id: initial._id });
    if (!character) return { record: { type: 'character', characterId: String(initial._id), status: 'skipped', reason: 'CHARACTER_REMOVED' }, plan, conflicts };
  }
}

async function migrateImbueLevels(collection, results = null, {
  apply = false, maxRetries = 3, report = record => console.log(JSON.stringify(record))
} = {}) {
  if (!Number.isSafeInteger(maxRetries) || maxRetries < 0) throw new RangeError('Invalid maxRetries.');
  const summary = { type: 'summary', dryRun: !apply, scanned: 0, planned: 0, migrated: 0, unchanged: 0, skipped: 0, aborted: 0, conflicts: 0,
    resultsScanned: 0, resultsPlanned: 0, resultsMigrated: 0, resultsAborted: 0, stripped: { characters: 0, results: 0 }, exitCode: 0 };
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
    if (plannedOrMigrated(status)) summary.stripped.characters += outcome.plan.stripped;
    summary.conflicts += outcome.conflicts;
    if (status !== 'unchanged') report(outcome.record);
  }
  summary.exitCode = summary.aborted || summary.resultsAborted ? 1 : 0;
  report(summary);
  return summary;
}

const USAGE = 'Usage: node scripts/migrate_imbue_levels.js [--apply | --dry-run] [--help]';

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
    console.error('Imbue level migration failed: MONGODB_URI is required.');
    return 1;
  }
  const mongoose = require('mongoose');
  try {
    await mongoose.connect(process.env.MONGODB_URI);
    const db = mongoose.connection.db;
    const summary = await migrateImbueLevels(db.collection('characters'), db.collection('authoritativeextractionresults'), {
      apply: args.includes('--apply')
    });
    return summary.exitCode;
  } catch {
    console.error('Imbue level migration failed. Check database availability and permissions.');
    return 1;
  } finally {
    await mongoose.disconnect();
  }
}

module.exports = { planImbueLevels, planStoredResult, migrateImbueLevels, main };

if (require.main === module) {
  main().then(code => { process.exitCode = code; }).catch(() => {
    console.error('Imbue level migration failed.');
    process.exitCode = 1;
  });
}
