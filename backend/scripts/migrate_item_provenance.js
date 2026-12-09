'use strict';

/**
 * Explicit v6 -> v7 cutover for loot provenance (Sprint 21 T3, FIX-104). From backend/:
 * node scripts/migrate_item_provenance.js [--dry-run | --apply] [--help]
 *
 * DRY-RUNS BY DEFAULT: nothing is written unless --apply is given (--dry-run is accepted as the explicit default; both together are a
 * usage error). It must NOT be run against a deployed database as part of development: operations run it during the maintenance window.
 *
 * Importing does not load environment files or connect. During maintenance: back up the characters collection, drain writers/hosts, deploy a
 * backend, clients and hosts able to read v7, dry-run against a database copy, then migrate with --apply and enable
 * INVENTORY_PROVENANCE_PROTOCOL_GATE (which requires INVENTORY_IMBUE_PROTOCOL_GATE and, through it, the sockets and gem gates). Characters
 * below v6 must first run the earlier migrations. No read performs migration.
 *
 * Schema 7 adds `origin` and `expeditionId` to every stackable entry (equipment and gems are instances and carry none). Existing units have
 * no provenance, so every stackable stack of stash, loadout, pendingReservation.items and buyback.entries becomes `origin: 'town'`,
 * `expeditionId: ''`: units a player already holds lose any Dungeon eligibility they would have had (owner decision, S16). Per character the
 * script validates the source as v6 and the candidate as v7 and checks the count invariants (same entries per list and the same units per
 * lootId in every list it rewrites, instance entries byte-identical) before one revision-guarded update that raises
 * `inventory.inventorySchemaVersion` to 7 (`revision + 1`; conflicts re-read and re-plan, three retries). Unconsumed stored extraction
 * results need no rewrite: a result without provenance resolves to town at commit. Invalid v6 data is reported and never repaired. JSON
 * lines hold per-character status, then a summary; never inventory data or driver errors.
 * Exit 0 success, 1 aborted/database failure, 2 usage error. Without --apply nothing is written. Re-running changes nothing.
 */
const { validInventory, PROVENANCE_SCHEMA } = require('../src/services/ItemInstances');
const { isProvenanceStackable, withProvenance, TOWN } = require('../src/services/ItemProvenance');

const PREVIOUS_SCHEMA = 6;
const sumByLoot = list => list.reduce((sums, entry) => sums.set(entry.lootId, (sums.get(entry.lootId) ?? 0) + entry.amount), new Map());

// Stackable entries become town; every other entry is returned as it is.
const stampTown = entries => entries.map(entry => isProvenanceStackable(PROVENANCE_SCHEMA, entry.lootId) ? withProvenance(entry, TOWN) : entry);

// Same number of entries, same units per lootId, and every entry that is not stackable identical.
function sameInventoryContent(before, after) {
  if (before.length !== after.length) return false;
  const a = sumByLoot(before); const b = sumByLoot(after);
  if (a.size !== b.size || [...a].some(([lootId, amount]) => b.get(lootId) !== amount)) return false;
  return before.every((entry, index) => isProvenanceStackable(PROVENANCE_SCHEMA, entry.lootId) || JSON.stringify(entry) === JSON.stringify(after[index]));
}

function planProvenanceSchema(character) {
  const inventory = character.inventory || {};
  const version = inventory.inventorySchemaVersion;
  if (version !== PREVIOUS_SCHEMA) return { status: 'skipped', reason: version === PROVENANCE_SCHEMA ? 'ALREADY_V7' : 'UNSUPPORTED_VERSION' };
  // The source must be a valid v6 inventory (which never carries provenance): invalid data is reported, never repaired.
  if (!validInventory(inventory)) return { status: 'aborted', reason: 'INVALID_INVENTORY' };
  const set = { 'inventory.inventorySchemaVersion': PROVENANCE_SCHEMA };
  const lists = {
    'inventory.stash': inventory.stash || [],
    'inventory.loadout': inventory.loadout || [],
    ...(inventory.pendingReservation ? { 'inventory.pendingReservation.items': inventory.pendingReservation.items || [] } : {}),
    ...(Array.isArray(inventory.buyback?.entries) ? { 'inventory.buyback.entries': inventory.buyback.entries } : {})
  };
  for (const [path, entries] of Object.entries(lists)) {
    set[path] = stampTown(entries);
    if (!sameInventoryContent(entries, set[path])) return { status: 'aborted', reason: 'INVARIANT_VIOLATION' };
  }
  const candidate = { ...inventory, inventorySchemaVersion: PROVENANCE_SCHEMA, stash: set['inventory.stash'], loadout: set['inventory.loadout'],
    ...(inventory.pendingReservation ? { pendingReservation: { ...inventory.pendingReservation, items: set['inventory.pendingReservation.items'] } } : {}) };
  if (!validInventory(candidate)) return { status: 'aborted', reason: 'INVALID_INVENTORY' };
  return { status: 'planned', set };
}

async function migrateCharacter(collection, initial, { apply, maxRetries }) {
  let character = initial; let conflicts = 0;
  for (let attempt = 0; attempt <= maxRetries; attempt++) {
    const plan = planProvenanceSchema(character);
    const record = { characterId: String(character._id), status: plan.status, ...(plan.reason ? { reason: plan.reason } : {}) };
    if (plan.status !== 'planned') return { record, conflicts };
    if (character.revision !== undefined && (!Number.isSafeInteger(character.revision) || character.revision < 0 || character.revision === Number.MAX_SAFE_INTEGER)) {
      return { record: { ...record, status: 'aborted', reason: 'INVALID_REVISION' }, conflicts };
    }
    if (!apply) return { record, conflicts };
    const updated = await collection.updateOne({ _id: character._id, 'inventory.inventorySchemaVersion': PREVIOUS_SCHEMA,
      revision: character.revision === undefined ? { $exists: false } : character.revision }, { $set: plan.set, $inc: { revision: 1 } });
    if (updated.matchedCount === 1) return { record: { ...record, status: 'migrated' }, conflicts };
    conflicts++;
    if (attempt === maxRetries) return { record: { ...record, status: 'aborted', reason: 'REVISION_CONFLICT' }, conflicts };
    character = await collection.findOne({ _id: initial._id });
    if (!character) return { record: { characterId: String(initial._id), status: 'skipped', reason: 'CHARACTER_REMOVED' }, conflicts };
  }
}

async function migrateItemProvenance(collection, { apply = false, maxRetries = 3, report = record => console.log(JSON.stringify(record)) } = {}) {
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
  const usage = 'Usage: node scripts/migrate_item_provenance.js [--dry-run | --apply] [--help]';
  if (args.some(arg => arg !== '--dry-run' && arg !== '--apply' && arg !== '--help') || (args.includes('--dry-run') && args.includes('--apply'))) { console.error(usage); return 2; }
  if (args.includes('--help')) {
    console.log(`${usage}\nMONGODB_URI via environment or .env. Back up the characters collection during maintenance.\nDry-runs by default: without --apply nothing is written. Only v6 documents migrate; see Docs/Architecture/ItemInstanceArchitecture.md (loot provenance).`);
    return 0;
  }
  require('dotenv').config({ quiet: true });
  if (!process.env.MONGODB_URI) { console.error('Provenance schema migration failed: MONGODB_URI is required.'); return 1; }
  const mongoose = require('mongoose');
  try {
    await mongoose.connect(process.env.MONGODB_URI);
    const summary = await migrateItemProvenance(mongoose.connection.db.collection('characters'), { apply: args.includes('--apply') });
    return summary.exitCode;
  } catch { console.error('Provenance schema migration failed. Check database availability and permissions.'); return 1; }
  finally { await mongoose.disconnect(); }
}

module.exports = { planProvenanceSchema, migrateItemProvenance, main };
if (require.main === module) main().then(code => { process.exitCode = code; }).catch(() => { console.error('Provenance schema migration failed.'); process.exitCode = 1; });
