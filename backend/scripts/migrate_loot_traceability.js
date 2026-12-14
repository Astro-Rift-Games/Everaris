'use strict';

/**
 * Explicit v7 -> v8 cutover for per-unit loot traceability (US-102 / TASK-383, Option A). From backend/:
 * node scripts/migrate_loot_traceability.js [--dry-run | --apply] [--help]
 *
 * DRY-RUNS BY DEFAULT: nothing is written unless --apply is given (--dry-run is accepted as the explicit default; both together are a
 * usage error). It must NOT be run against a deployed database as part of development: operations run it during a maintenance window.
 *
 * Option A (owner-approved fail-closed migration):
 *   - Pre-existing equipment instances without traceability -> origin: 'town', hasBeenExtracted: true, all 4 IDs ''.
 *   - Pre-existing loose & installed gems -> preserve origin ('town' | 'dungeon'), hasBeenExtracted: true, all 4 IDs ''.
 *   - Pre-existing v7 stackables with origin: 'dungeon' + expeditionId -> lots: [{ amount, origin: 'dungeon',
 *     acquisitionRunId: expeditionId, acquiredByPlayerId: '', hasBeenExtracted: true, firstExtractionRunId: expeditionId,
 *     firstExtractedByPlayerId: '' }].
 *   - Pre-existing v7 stackables with origin: 'town' (or absent) -> lots: [{ amount, origin: 'town', acquisitionRunId: '',
 *     acquiredByPlayerId: '', hasBeenExtracted: true, firstExtractionRunId: '', firstExtractedByPlayerId: '' }].
 *
 * Validates source as v7 and candidate as v8 plus strict per-list count invariants before one revision-guarded update
 * (`revision + 1`, 3 retries on conflict). Exit 0 success, 1 aborted/database failure, 2 usage error.
 */
const { EQUIPMENT_SLOTS } = require('../src/config/equipmentSlots');
const { getEquipmentTemplate, isGemLootId } = require('../src/config/shopCatalog');
const { validInventory } = require('../src/services/ItemInstances');
const {
  TRACEABILITY_SCHEMA,
  legacyFromV7Provenance,
  legacyGemTraceability,
  legacyEquipmentTraceability
} = require('../src/services/LootTraceability');

const PREVIOUS_SCHEMA = 7;

const sumByLoot = list => list.reduce((sums, entry) => sums.set(entry.lootId, (sums.get(entry.lootId) ?? 0) + entry.amount), new Map());

function migrateEquipmentEntry(entry) {
  if (!entry || typeof entry !== 'object') return entry;
  const copy = structuredClone(entry);
  if (!copy.instance) return copy;
  copy.instance.traceability = legacyEquipmentTraceability();
  if (Array.isArray(copy.instance.modifiers?.gems)) {
    copy.instance.modifiers.gems = copy.instance.modifiers.gems.map(gem => {
      if (!gem || typeof gem !== 'object') return gem;
      return { ...gem, traceability: legacyGemTraceability(gem.origin) };
    });
  }
  return copy;
}

function migrateEntry(entry) {
  if (!entry || typeof entry !== 'object') return entry;
  if (getEquipmentTemplate(entry.lootId)) {
    return migrateEquipmentEntry(entry);
  }
  if (isGemLootId(entry.lootId)) {
    const copy = structuredClone(entry);
    if (copy.instance) {
      copy.instance.traceability = legacyGemTraceability(copy.instance.origin);
    }
    return copy;
  }
  const { origin, expeditionId, ...rest } = structuredClone(entry);
  return {
    ...rest,
    lots: legacyFromV7Provenance({ origin, expeditionId, amount: entry.amount })
  };
}

function migratePreparedEquipment(eq = {}) {
  return Object.fromEntries(EQUIPMENT_SLOTS.map(slot => {
    const val = eq?.[slot] ?? null;
    return [slot, val ? migrateEquipmentEntry(val) : null];
  }));
}

function sameInventoryContent(before, after) {
  if (before.length !== after.length) return false;
  const a = sumByLoot(before);
  const b = sumByLoot(after);
  if (a.size !== b.size || [...a].some(([lootId, amount]) => b.get(lootId) !== amount)) return false;
  return before.every((entry, idx) => {
    const next = after[idx];
    if (entry.lootId !== next.lootId || entry.amount !== next.amount || entry.slot !== next.slot) return false;
    if (entry.instance) {
      return entry.instance.instanceId === next.instance?.instanceId;
    }
    return true;
  });
}

function planTraceabilitySchema(character) {
  const inventory = character.inventory || {};
  const version = inventory.inventorySchemaVersion;
  if (version !== PREVIOUS_SCHEMA) {
    return { status: 'skipped', reason: version === TRACEABILITY_SCHEMA ? 'ALREADY_V8' : 'UNSUPPORTED_VERSION' };
  }
  if (!validInventory(inventory)) {
    return { status: 'aborted', reason: 'INVALID_INVENTORY' };
  }

  const set = {
    'inventory.inventorySchemaVersion': TRACEABILITY_SCHEMA,
    'inventory.stash': (inventory.stash || []).map(migrateEntry),
    'inventory.loadout': (inventory.loadout || []).map(migrateEntry),
    'inventory.preparedEquipment': migratePreparedEquipment(inventory.preparedEquipment)
  };

  if (!sameInventoryContent(inventory.stash || [], set['inventory.stash']) ||
      !sameInventoryContent(inventory.loadout || [], set['inventory.loadout'])) {
    return { status: 'aborted', reason: 'INVARIANT_VIOLATION' };
  }

  if (inventory.pendingReservation) {
    const resItems = (inventory.pendingReservation.items || []).map(migrateEntry);
    if (!sameInventoryContent(inventory.pendingReservation.items || [], resItems)) {
      return { status: 'aborted', reason: 'INVARIANT_VIOLATION' };
    }
    set['inventory.pendingReservation.items'] = resItems;
    set['inventory.pendingReservation.preparedEquipment'] = migratePreparedEquipment(inventory.pendingReservation.preparedEquipment);
  }

  if (Array.isArray(inventory.buyback?.entries)) {
    const bbEntries = inventory.buyback.entries.map(migrateEntry);
    if (!sameInventoryContent(inventory.buyback.entries, bbEntries)) {
      return { status: 'aborted', reason: 'INVARIANT_VIOLATION' };
    }
    set['inventory.buyback.entries'] = bbEntries;
  }

  const candidate = {
    ...inventory,
    inventorySchemaVersion: TRACEABILITY_SCHEMA,
    stash: set['inventory.stash'],
    loadout: set['inventory.loadout'],
    preparedEquipment: set['inventory.preparedEquipment'],
    ...(inventory.pendingReservation ? {
      pendingReservation: {
        ...inventory.pendingReservation,
        items: set['inventory.pendingReservation.items'],
        preparedEquipment: set['inventory.pendingReservation.preparedEquipment']
      }
    } : {})
  };
  if (!validInventory(candidate)) {
    return { status: 'aborted', reason: 'INVALID_INVENTORY' };
  }
  return { status: 'planned', set };
}

async function migrateCharacter(collection, initial, { apply, maxRetries }) {
  let character = initial;
  let conflicts = 0;
  for (let attempt = 0; attempt <= maxRetries; attempt++) {
    const plan = planTraceabilitySchema(character);
    const record = { characterId: String(character._id), status: plan.status, ...(plan.reason ? { reason: plan.reason } : {}) };
    if (plan.status !== 'planned') return { record, conflicts };
    if (character.revision !== undefined && (!Number.isSafeInteger(character.revision) || character.revision < 0 || character.revision === Number.MAX_SAFE_INTEGER)) {
      return { record: { ...record, status: 'aborted', reason: 'INVALID_REVISION' }, conflicts };
    }
    if (!apply) return { record, conflicts };
    const updated = await collection.updateOne(
      {
        _id: character._id,
        'inventory.inventorySchemaVersion': PREVIOUS_SCHEMA,
        revision: character.revision === undefined ? { $exists: false } : character.revision
      },
      { $set: plan.set, $inc: { revision: 1 } }
    );
    if (updated.matchedCount === 1) return { record: { ...record, status: 'migrated' }, conflicts };
    conflicts++;
    if (attempt === maxRetries) return { record: { ...record, status: 'aborted', reason: 'REVISION_CONFLICT' }, conflicts };
    character = await collection.findOne({ _id: initial._id });
    if (!character) return { record: { characterId: String(initial._id), status: 'skipped', reason: 'CHARACTER_REMOVED' }, conflicts };
  }
}

async function migrateLootTraceability(collection, { apply = false, maxRetries = 3, report = record => console.log(JSON.stringify(record)) } = {}) {
  if (!Number.isSafeInteger(maxRetries) || maxRetries < 0) throw new RangeError('Invalid maxRetries.');
  const summary = { type: 'summary', dryRun: !apply, scanned: 0, planned: 0, migrated: 0, skipped: 0, aborted: 0, conflicts: 0, exitCode: 0 };
  for await (const character of collection.find({})) {
    summary.scanned++;
    let outcome;
    try { outcome = await migrateCharacter(collection, character, { apply, maxRetries }); }
    catch { outcome = { record: { characterId: String(character._id), status: 'aborted', reason: 'CHARACTER_ERROR' }, conflicts: 0 }; }
    summary[outcome.record.status]++;
    summary.conflicts += outcome.conflicts;
    report(outcome.record);
  }
  summary.exitCode = summary.aborted ? 1 : 0;
  report(summary);
  return summary;
}

async function main(args = process.argv.slice(2)) {
  const usage = 'Usage: node scripts/migrate_loot_traceability.js [--dry-run | --apply] [--help]';
  if (args.some(arg => arg !== '--dry-run' && arg !== '--apply' && arg !== '--help') || (args.includes('--dry-run') && args.includes('--apply'))) {
    console.error(usage);
    return 2;
  }
  if (args.includes('--help')) {
    console.log(`${usage}\nMONGODB_URI via environment or .env. Back up the characters collection during maintenance.\nDry-runs by default: without --apply nothing is written. Only v7 documents migrate to v8 (Option A fail-closed).`);
    return 0;
  }
  require('dotenv').config({ quiet: true });
  if (!process.env.MONGODB_URI) {
    console.error('Traceability schema migration failed: MONGODB_URI is required.');
    return 1;
  }
  const mongoose = require('mongoose');
  try {
    await mongoose.connect(process.env.MONGODB_URI);
    const summary = await migrateLootTraceability(mongoose.connection.db.collection('characters'), { apply: args.includes('--apply') });
    return summary.exitCode;
  } catch {
    console.error('Traceability schema migration failed. Check database availability and permissions.');
    return 1;
  } finally {
    await mongoose.disconnect();
  }
}

module.exports = { planTraceabilitySchema, migrateLootTraceability, main };
if (require.main === module) {
  main().then(code => { process.exitCode = code; }).catch(() => {
    console.error('Traceability schema migration failed.');
    process.exitCode = 1;
  });
}
