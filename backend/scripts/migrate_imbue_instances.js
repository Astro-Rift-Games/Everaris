'use strict';

/**
 * Explicit v5 -> v6 cutover for the elemental imbuing (TASK-348). From backend/:
 * node scripts/migrate_imbue_instances.js [--dry-run | --apply] [--help]
 *
 * Unlike the earlier migrations this one DRY-RUNS BY DEFAULT: nothing is written unless --apply is given
 * (--dry-run is accepted as the explicit default; both together are a usage error).
 *
 * Importing does not load environment files or connect. During maintenance, back up the characters collection,
 * drain writers/hosts, deploy a backend, clients and hosts able to read v6, dry-run against a database copy,
 * then migrate with --apply and enable INVENTORY_IMBUE_PROTOCOL_GATE (which requires INVENTORY_SOCKETS_PROTOCOL_GATE
 * and, through it, INVENTORY_GEM_PROTOCOL_GATE). v4 characters must first run migrate_socket_instances.js.
 * No read performs migration.
 *
 * A valid v5 document is already a valid v6 document (schema 6 only adds the optional `modifiers.imbue`), so this
 * script does not rewrite inventory data: per character it validates the source as v5 and the candidate as v6, then
 * raises `inventory.inventorySchemaVersion` to 6 in one revision-guarded update (`revision + 1`; conflicts re-read and
 * re-plan, three retries). Stored extraction results are ID-free and need no change. Invalid v5 data is reported and
 * never repaired. JSON lines hold per-character status, then a summary; never inventory data or driver errors.
 * Exit 0 success, 1 aborted/database failure, 2 usage error. Without --apply nothing is written. Re-running changes nothing.
 */
const { validInventory, SOCKETS_SCHEMA, IMBUE_SCHEMA } = require('../src/services/ItemInstances');

function planImbueSchema(character) {
  const inventory = character.inventory || {};
  const version = inventory.inventorySchemaVersion;
  if (version !== SOCKETS_SCHEMA) return { status: 'skipped', reason: version === IMBUE_SCHEMA ? 'ALREADY_V6' : 'UNSUPPORTED_VERSION' };
  // The source must be a valid v5 inventory and the candidate a valid v6 one: invalid data is reported, never repaired.
  if (!validInventory(inventory) || !validInventory({ ...inventory, inventorySchemaVersion: IMBUE_SCHEMA })) {
    return { status: 'aborted', reason: 'INVALID_INVENTORY' };
  }
  return { status: 'planned', set: { 'inventory.inventorySchemaVersion': IMBUE_SCHEMA } };
}

async function migrateCharacter(collection, initial, { apply, maxRetries }) {
  let character = initial; let conflicts = 0;
  for (let attempt = 0; attempt <= maxRetries; attempt++) {
    const plan = planImbueSchema(character);
    const record = { characterId: String(character._id), status: plan.status, ...(plan.reason ? { reason: plan.reason } : {}) };
    if (plan.status !== 'planned') return { record, conflicts };
    if (character.revision !== undefined && (!Number.isSafeInteger(character.revision) || character.revision < 0 || character.revision === Number.MAX_SAFE_INTEGER)) {
      return { record: { ...record, status: 'aborted', reason: 'INVALID_REVISION' }, conflicts };
    }
    if (!apply) return { record, conflicts };
    const updated = await collection.updateOne({ _id: character._id, 'inventory.inventorySchemaVersion': SOCKETS_SCHEMA,
      revision: character.revision === undefined ? { $exists: false } : character.revision }, { $set: plan.set, $inc: { revision: 1 } });
    if (updated.matchedCount === 1) return { record: { ...record, status: 'migrated' }, conflicts };
    conflicts++;
    if (attempt === maxRetries) return { record: { ...record, status: 'aborted', reason: 'REVISION_CONFLICT' }, conflicts };
    character = await collection.findOne({ _id: initial._id });
    if (!character) return { record: { characterId: String(initial._id), status: 'skipped', reason: 'CHARACTER_REMOVED' }, conflicts };
  }
}

async function migrateImbueInstances(collection, { apply = false, maxRetries = 3, report = record => console.log(JSON.stringify(record)) } = {}) {
  if (!Number.isSafeInteger(maxRetries) || maxRetries < 0) throw new RangeError('Invalid maxRetries.');
  const summary = { type: 'summary', dryRun: !apply, scanned: 0, planned: 0, migrated: 0, skipped: 0, aborted: 0, conflicts: 0, exitCode: 0 };
  for await (const character of collection.find({})) {
    summary.scanned++;
    let outcome;
    try { outcome = await migrateCharacter(collection, character, { apply, maxRetries }); }
    catch { outcome = { record: { characterId: String(character._id), status: 'aborted', reason: 'CHARACTER_ERROR' }, conflicts: 0 }; }
    summary[outcome.record.status]++; summary.conflicts += outcome.conflicts; report(outcome.record);
  }
  summary.exitCode = summary.aborted ? 1 : 0; report(summary); return summary;
}

async function main(args = process.argv.slice(2)) {
  const usage = 'Usage: node scripts/migrate_imbue_instances.js [--dry-run | --apply] [--help]';
  if (args.some(arg => arg !== '--dry-run' && arg !== '--apply' && arg !== '--help') || (args.includes('--dry-run') && args.includes('--apply'))) { console.error(usage); return 2; }
  if (args.includes('--help')) {
    console.log(`${usage}\nMONGODB_URI via environment or .env. Back up the characters collection during maintenance.\nDry-runs by default: without --apply nothing is written. Only v5 documents migrate; see backend/README.md.`);
    return 0;
  }
  require('dotenv').config({ quiet: true });
  if (!process.env.MONGODB_URI) { console.error('Imbue schema migration failed: MONGODB_URI is required.'); return 1; }
  const mongoose = require('mongoose');
  try {
    await mongoose.connect(process.env.MONGODB_URI);
    const summary = await migrateImbueInstances(mongoose.connection.db.collection('characters'), { apply: args.includes('--apply') });
    return summary.exitCode;
  } catch { console.error('Imbue schema migration failed. Check database availability and permissions.'); return 1; }
  finally { await mongoose.disconnect(); }
}

module.exports = { planImbueSchema, migrateImbueInstances, main };
if (require.main === module) main().then(code => { process.exitCode = code; }).catch(() => { console.error('Imbue schema migration failed.'); process.exitCode = 1; });
