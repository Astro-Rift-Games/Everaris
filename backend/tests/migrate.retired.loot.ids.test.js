'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');

const character = (inventory = {}, extra = {}) => ({
  _id: 'c1', accountId: 'a1', revision: 4,
  inventory: { inventorySchemaVersion: 3, stash: [], loadout: [], ...inventory }, ...extra
});
const freeze = value => {
  if (value && typeof value === 'object') { Object.freeze(value); Object.values(value).forEach(freeze); }
  return value;
};
const silent = () => {};

// Fake driver collection: applies $set paths and $inc revision, honouring the revision guard.
function fakeCollection(documents) {
  const calls = { updates: [] };
  return {
    calls,
    async *find() { for (const doc of documents) yield structuredClone(doc); },
    async findOne({ _id }) { const doc = documents.find(d => d._id === _id); return doc && structuredClone(doc); },
    async updateOne(filter, update) {
      calls.updates.push({ filter, update });
      const doc = documents.find(d => d._id === filter._id);
      if (!doc || doc.revision !== filter.revision) return { matchedCount: 0 };
      for (const [path, value] of Object.entries(update.$set)) {
        const keys = path.split('.'); let at = doc;
        for (const key of keys.slice(0, -1)) at = at[key];
        at[keys.at(-1)] = structuredClone(value);
      }
      doc.revision += update.$inc.revision;
      return { matchedCount: 1 };
    }
  };
}

// Stored results have no revision: the write is guarded by the items array read by the planner.
function fakeResults(documents) {
  const calls = { updates: [] };
  return {
    calls,
    async *find() { for (const doc of documents) yield structuredClone(doc); },
    async updateOne(filter, update) {
      calls.updates.push({ filter, update });
      const doc = documents.find(d => d._id === filter._id);
      if (!doc || JSON.stringify(doc.items) !== JSON.stringify(filter.items)) return { matchedCount: 0 };
      Object.assign(doc, structuredClone(update.$set));
      return { matchedCount: 1 };
    }
  };
}

const withBone = () => character({
  stash: [{ slot: 0, lootId: 'bone', amount: 7 }, { slot: 1, lootId: 'RES_WITHERED_BONE', amount: 2, note: 'kept' }, { slot: 5, lootId: 'bone', amount: 3 }],
  loadout: [{ slot: 2, lootId: 'bone', amount: 1 }, { slot: 3, lootId: 'CON_HEALTH_POTION', amount: 4 }],
  pendingReservation: { reservationId: 'r1', items: [{ slot: 0, lootId: 'bone', amount: 2 }, { slot: 1, lootId: 'arming_sword', amount: 1, instance: { instanceId: 'a'.repeat(24) } }] },
  buyback: { sessionEpoch: 'e', entries: [{ entryId: 'b1', lootId: 'bone', amount: 4, unitPrice: 2 }, { entryId: 'b2', lootId: 'RES_SLIME_GEL', amount: 1, unitPrice: 4 }] },
  preparedEquipment: { weaponSlot1: null },
  currency: 99
}, { appliedShopReceipts: [{ transactionId: 't1', type: 'sell', lootId: 'bone', amount: 1 }] });

test('the retired id list names exactly "bone", with no alias', () => {
  const { RETIRED_LOOT_IDS } = require('../scripts/migrate_retired_loot_ids');
  assert.deepEqual([...RETIRED_LOOT_IDS], ['bone']);
  assert.throws(() => RETIRED_LOOT_IDS.push('x'), TypeError, 'the list is frozen');
});

test('planner deletes bone stacks from stash, loadout, reservation and buy-back without compacting or touching anything else', () => {
  const { planRetiredLootIds } = require('../scripts/migrate_retired_loot_ids');
  const input = freeze(withBone());
  const plan = planRetiredLootIds(input);
  assert.equal(plan.status, 'planned');
  assert.deepEqual(plan.set, {
    'inventory.stash': [{ slot: 1, lootId: 'RES_WITHERED_BONE', amount: 2, note: 'kept' }],
    'inventory.loadout': [{ slot: 3, lootId: 'CON_HEALTH_POTION', amount: 4 }],
    'inventory.pendingReservation.items': [{ slot: 1, lootId: 'arming_sword', amount: 1, instance: { instanceId: 'a'.repeat(24) } }],
    'inventory.buyback.entries': [{ entryId: 'b2', lootId: 'RES_SLIME_GEL', amount: 1, unitPrice: 4 }]
  });
  assert.deepEqual(plan.removed, {
    stash: { stacks: 2, units: 10 }, loadout: { stacks: 1, units: 1 },
    'pendingReservation.items': { stacks: 1, units: 2 }, 'buyback.entries': { stacks: 1, units: 4 }
  });
  assert.equal(Object.keys(plan.set).some(path => /appliedShopReceipts|currency|preparedEquipment|SchemaVersion/.test(path)), false);
});

test('planner matches only the exact stored id and never converts it', () => {
  const { planRetiredLootIds } = require('../scripts/migrate_retired_loot_ids');
  const input = freeze(character({ stash: [{ slot: 0, lootId: 'Bone', amount: 1 }, { slot: 1, lootId: ' bone ', amount: 1 }, { slot: 2, lootId: 'withered_bone', amount: 1 }] }));
  assert.deepEqual(planRetiredLootIds(input), { status: 'unchanged', removed: {} });
});

test('planner reports unchanged without a set for a character with no retired id, including absent lists and a null reservation', () => {
  const { planRetiredLootIds } = require('../scripts/migrate_retired_loot_ids');
  assert.equal(planRetiredLootIds(freeze(character({ stash: [{ slot: 0, lootId: 'arming_sword', amount: 1 }], pendingReservation: null }))).status, 'unchanged');
  assert.equal(planRetiredLootIds({ _id: 'x', inventory: {} }).status, 'unchanged');
  assert.equal(planRetiredLootIds({ _id: 'x' }).status, 'unchanged');
});

test('planner aborts without a plan on a malformed list or entry', () => {
  const { planRetiredLootIds } = require('../scripts/migrate_retired_loot_ids');
  assert.deepEqual(planRetiredLootIds(character({ stash: 'nope' })), { status: 'aborted', reason: 'INVALID_LIST', field: 'stash' });
  assert.deepEqual(planRetiredLootIds(character({ loadout: [{ slot: 0, lootId: 'bone', amount: 0 }] })), { status: 'aborted', reason: 'INVALID_ENTRY', field: 'loadout' });
  assert.deepEqual(planRetiredLootIds(character({ stash: [null] })), { status: 'aborted', reason: 'INVALID_ENTRY', field: 'stash' });
});

test('stored results lose their bone items and keep everything else', () => {
  const { planStoredResult } = require('../scripts/migrate_retired_loot_ids');
  const result = freeze({ _id: 'r1', accountId: 'a1', consumed: false, experienceGranted: 30, hostSignature: 's',
    items: [{ lootId: 'bone', amount: 5 }, { lootId: 'arming_sword', amount: 1, modifiers: { bonus: 1 } }] });
  assert.deepEqual(planStoredResult(result), { status: 'planned', set: { items: [{ lootId: 'arming_sword', amount: 1, modifiers: { bonus: 1 } }] }, removed: { stacks: 1, units: 5 } });
  assert.deepEqual(planStoredResult(freeze({ _id: 'r2', items: [{ lootId: 'arming_sword', amount: 1 }] })), { status: 'unchanged', removed: { stacks: 0, units: 0 } });
  assert.deepEqual(planStoredResult(freeze({ _id: 'r3', items: [{ lootId: 'bone', amount: 2 }] })).set, { items: [] });
  assert.equal(planStoredResult(freeze({ _id: 'r4', items: 'x' })).status, 'aborted');
});

test('dry-run is the default: it reports the plan with counts and never writes', async () => {
  const { migrateRetiredLootIds } = require('../scripts/migrate_retired_loot_ids');
  const characters = fakeCollection([withBone()]);
  const results = fakeResults([{ _id: 'r1', items: [{ lootId: 'bone', amount: 5 }, { lootId: 'arming_sword', amount: 1 }] }]);
  const reports = [];
  const summary = await migrateRetiredLootIds(characters, results, { report: record => reports.push(record) });
  assert.equal(summary.dryRun, true);
  assert.equal(characters.calls.updates.length + results.calls.updates.length, 0);
  assert.equal(summary.scanned, 1); assert.equal(summary.planned, 1); assert.equal(summary.migrated, 0);
  assert.equal(summary.resultsPlanned, 1); assert.equal(summary.resultsMigrated, 0);
  assert.deepEqual(summary.removed, { characters: { stacks: 5, units: 17 }, results: { stacks: 1, units: 5 } });
  assert.equal(summary.exitCode, 0);
  assert.equal(reports.at(-1), summary);
  assert.equal(JSON.stringify(reports).includes('"instanceId"'), false, 'reports never carry item payloads');
});

test('apply deletes the stacks in one revision-guarded write per character and is idempotent', async () => {
  const { migrateRetiredLootIds } = require('../scripts/migrate_retired_loot_ids');
  const documents = [withBone(), character({ stash: [{ slot: 0, lootId: 'arming_sword', amount: 1 }] }, { _id: 'c2' })];
  const stored = [{ _id: 'r1', items: [{ lootId: 'bone', amount: 5 }, { lootId: 'arming_sword', amount: 1 }] }, { _id: 'r2', items: [{ lootId: 'arming_sword', amount: 1 }] }];
  const characters = fakeCollection(documents); const results = fakeResults(stored);
  const first = await migrateRetiredLootIds(characters, results, { apply: true, report: silent });
  assert.equal(first.dryRun, false); assert.equal(first.migrated, 1); assert.equal(first.unchanged, 1); assert.equal(first.resultsMigrated, 1);
  assert.equal(characters.calls.updates.length, 1);
  assert.deepEqual(characters.calls.updates[0].filter, { _id: 'c1', revision: 4 });
  assert.deepEqual(characters.calls.updates[0].update.$inc, { revision: 1 });
  const [migrated] = documents;
  assert.equal(migrated.revision, 5);
  assert.deepEqual(migrated.inventory.stash, [{ slot: 1, lootId: 'RES_WITHERED_BONE', amount: 2, note: 'kept' }]);
  assert.deepEqual(migrated.inventory.buyback.entries.map(e => e.entryId), ['b2']);
  assert.equal(migrated.inventory.currency, 99);
  assert.equal(migrated.appliedShopReceipts.length, 1, 'idempotency receipts are history, not inventory');
  assert.deepEqual(stored[0].items, [{ lootId: 'arming_sword', amount: 1 }]);

  const snapshot = structuredClone({ documents, stored });
  const second = await migrateRetiredLootIds(characters, results, { apply: true, report: silent });
  assert.equal(second.migrated, 0); assert.equal(second.planned, 0); assert.equal(second.unchanged, 2);
  assert.equal(second.resultsMigrated, 0); assert.equal(second.exitCode, 0);
  assert.equal(characters.calls.updates.length, 1, 'a second run writes nothing');
  assert.equal(results.calls.updates.length, 1);
  assert.deepEqual({ documents, stored }, snapshot);
});

test('a revision conflict re-reads and re-plans, then aborts after the retry budget with no further write', async () => {
  const { migrateRetiredLootIds } = require('../scripts/migrate_retired_loot_ids');
  const documents = [withBone()];
  const characters = fakeCollection(documents);
  const realUpdate = characters.updateOne;
  let bumps = 0;
  characters.updateOne = async (filter, update) => {
    if (bumps++ === 0) documents[0].revision++; // a concurrent writer wins the first attempt
    return realUpdate(filter, update);
  };
  const retried = await migrateRetiredLootIds(characters, null, { apply: true, report: silent });
  assert.equal(retried.migrated, 1); assert.equal(retried.conflicts, 1);

  const stuck = [withBone()];
  const always = fakeCollection(stuck);
  always.updateOne = async () => ({ matchedCount: 0 });
  const aborted = await migrateRetiredLootIds(always, null, { apply: true, maxRetries: 2, report: silent });
  assert.equal(aborted.aborted, 1); assert.equal(aborted.conflicts, 3); assert.equal(aborted.exitCode, 1);
});

test('a malformed character aborts that character only and the run reports exit code 1', async () => {
  const { migrateRetiredLootIds } = require('../scripts/migrate_retired_loot_ids');
  const documents = [character({ stash: 'nope' }, { _id: 'bad' }), withBone()];
  const characters = fakeCollection(documents);
  const reports = [];
  const summary = await migrateRetiredLootIds(characters, null, { apply: true, report: record => reports.push(record) });
  assert.equal(summary.aborted, 1); assert.equal(summary.migrated, 1); assert.equal(summary.exitCode, 1);
  assert.deepEqual(reports.find(r => r.characterId === 'bad'), { type: 'character', characterId: 'bad', status: 'aborted', reason: 'INVALID_LIST', field: 'stash' });
});

test('command line: unknown flags exit 2, --help exits 0, and importing never connects', async () => {
  const { main } = require('../scripts/migrate_retired_loot_ids');
  const errors = []; const logs = [];
  const { error, log } = console;
  console.error = message => errors.push(message); console.log = message => logs.push(message);
  try {
    assert.equal(await main(['--wat']), 2);
    assert.equal(await main(['--apply', '--dry-run']), 2);
    assert.equal(await main(['--help']), 0);
  } finally { console.error = error; console.log = log; }
  assert.match(errors[0], /Usage: node scripts\/migrate_retired_loot_ids\.js/);
  assert.match(logs[0], /Dry-run is the default/);
});

// The Unity local-profile step drops the same ids as the backend migrations that delete retired ids (this one and the TASK-362 elemental
// single-size migration): the lists must not drift apart.
test('the retired id lists mirror Unity RetiredLootIds', t => {
  const fs = require('node:fs');
  const path = require('node:path');
  const { RETIRED_LOOT_IDS } = require('../scripts/migrate_retired_loot_ids');
  const { REMOVED_ELEMENTAL_GEM_IDS } = require('../scripts/migrate_elemental_single_size');
  const file = path.resolve(__dirname, '../../Project Grimhold/Assets/Scripts/Loot/RetiredLootIds.cs');
  if (!fs.existsSync(file)) { t.skip('Unity sources are absent (backend deployed alone).'); return; }
  const source = fs.readFileSync(file, 'utf8');
  const declared = source.match(/RetiredIds\s*=\s*\{([^}]*)\}/)?.[1];
  assert.ok(declared, 'RetiredIds initializer not found');
  const unity = [...declared.matchAll(/"([^"]+)"/g)].map(match => match[1]);
  assert.deepEqual([...unity].sort(), [...RETIRED_LOOT_IDS, ...REMOVED_ELEMENTAL_GEM_IDS].sort());
});
