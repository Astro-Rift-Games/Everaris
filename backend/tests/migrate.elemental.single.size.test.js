'use strict';
// TASK-362 S5 (Doc 25 sections 2 and 13): the manual migration that deletes, without compensation, every stored elemental gem of the
// removed sizes (Fragmento, Esquirla, Perfecta of Fire, Ice, Lightning and Toxic). The user decision (tracker L3): the accounts are test
// accounts, so the instances are deleted and the profiles must load and operate without errors afterwards.
const test = require('node:test');
const assert = require('node:assert/strict');
const { GEM_CATALOG, isGemLootId } = require('../src/config/shopCatalog');
const { isKnownLootId } = require('../src/config/itemCatalog');
const { validInventory } = require('../src/services/ItemInstances');
const { EQUIPMENT_SLOTS } = require('../src/config/equipmentSlots');

const id = n => n.toString(16).padStart(24, '0');
const emptyEquipment = () => Object.fromEntries(EQUIPMENT_SLOTS.map(slot => [slot, null]));
const gem = (slot, n, lootId, origin = 'dungeon') => ({ slot, lootId, amount: 1, instance: { instanceId: id(n), origin } });
const sword = (slot, n, gems = [null, null]) => ({ slot, lootId: 'arming_sword', amount: 1, instance: { instanceId: id(n), modifiers: { gemSocketCount: gems.length, gems } } });
const character = (inventory = {}, extra = {}) => ({
  _id: 'c1', accountId: 'a1', revision: 4,
  inventory: { inventorySchemaVersion: 6, currency: 99, stash: [], loadout: [], preparedEquipment: emptyEquipment(), pendingReservation: null,
    buyback: { sessionEpoch: 'town', entries: [] }, ...inventory }, ...extra
});
const freeze = value => {
  if (value && typeof value === 'object') { Object.freeze(value); Object.values(value).forEach(freeze); }
  return value;
};
const silent = () => {};
const REMOVED = ['FIRE', 'ICE', 'LIGHTNING', 'TOXIC'].flatMap(type => ['FRAGMENT', 'SHARD', 'PERFECT'].map(size => `GEM_${type}_${size}`));

// A profile as it was stored before the cut: every location holds removed gems next to valid ones.
const stale = () => character({
  stash: [gem(0, 1, 'GEM_FIRE_FRAGMENT'), sword(1, 2), gem(4, 3, 'GEM_ICE_GEM'), gem(7, 4, 'GEM_TOXIC_PERFECT')],
  loadout: [gem(2, 5, 'GEM_LIGHTNING_SHARD'), gem(3, 6, 'GEM_SWIFTNESS_FRAGMENT'), { slot: 9, lootId: 'RES_WITHERED_BONE', amount: 3 }],
  pendingReservation: { reservationId: 'r1', items: [gem(0, 7, 'GEM_FIRE_PERFECT'), gem(1, 8, 'GEM_FOCUS_GEM')], preparedEquipment: emptyEquipment() },
  buyback: { sessionEpoch: 'town', entries: [
    { entryId: 'b1', lootId: 'GEM_ICE_SHARD', amount: 1, unitPrice: 90, instance: { instanceId: id(9), origin: 'town' } },
    { entryId: 'b2', lootId: 'GEM_MANA_SHARD', amount: 1, unitPrice: 90, instance: { instanceId: id(10), origin: 'town' } }] }
}, { appliedShopReceipts: [{ transactionId: 't1', type: 'sell', lootId: 'GEM_FIRE_FRAGMENT', amount: 1 }] });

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

test('the removed id list is exactly the twelve elemental FRAGMENT, SHARD and PERFECT ids, frozen, and none of them is a definition any more', () => {
  const { REMOVED_ELEMENTAL_GEM_IDS } = require('../scripts/migrate_elemental_single_size');
  assert.deepEqual([...REMOVED_ELEMENTAL_GEM_IDS], REMOVED);
  assert.equal(REMOVED_ELEMENTAL_GEM_IDS.length, 12);
  assert.throws(() => REMOVED_ELEMENTAL_GEM_IDS.push('x'), TypeError, 'the list is frozen');
  for (const lootId of REMOVED_ELEMENTAL_GEM_IDS) {
    assert.equal(Object.hasOwn(GEM_CATALOG, lootId), false, `${lootId} left the catalog`);
    assert.equal(isGemLootId(lootId), false, lootId);
    assert.equal(isKnownLootId(lootId), false, lootId);
  }
  // The surviving elemental definitions are never on the list: the single size keeps its instances (no conversion).
  for (const type of ['FIRE', 'ICE', 'LIGHTNING', 'TOXIC']) assert.equal(REMOVED_ELEMENTAL_GEM_IDS.includes(`GEM_${type}_GEM`), false);
});

test('before the migration a profile with a removed gem is invalid; the planner turns it into a valid one without touching anything else', () => {
  const { planElementalSingleSize } = require('../scripts/migrate_elemental_single_size');
  const input = freeze(stale());
  assert.equal(validInventory(input.inventory), false, 'the stored document is invalid as it stands: a removed id is no gem');
  const plan = planElementalSingleSize(input);
  assert.equal(plan.status, 'planned');
  assert.deepEqual(plan.set, {
    'inventory.stash': [sword(1, 2), gem(4, 3, 'GEM_ICE_GEM')],
    'inventory.loadout': [gem(3, 6, 'GEM_SWIFTNESS_FRAGMENT'), { slot: 9, lootId: 'RES_WITHERED_BONE', amount: 3 }],
    'inventory.pendingReservation.items': [gem(1, 8, 'GEM_FOCUS_GEM')],
    'inventory.buyback.entries': [{ entryId: 'b2', lootId: 'GEM_MANA_SHARD', amount: 1, unitPrice: 90, instance: { instanceId: id(10), origin: 'town' } }]
  }, 'slots are freed, never compacted, and the surviving single-size gem and the conventional gems stay');
  assert.deepEqual(plan.removed, {
    stash: { stacks: 2, units: 2 }, loadout: { stacks: 1, units: 1 },
    'pendingReservation.items': { stacks: 1, units: 1 }, 'buyback.entries': { stacks: 1, units: 1 }
  });
  assert.deepEqual(plan.removedByLootId, { GEM_FIRE_FRAGMENT: 1, GEM_FIRE_PERFECT: 1, GEM_ICE_SHARD: 1, GEM_LIGHTNING_SHARD: 1, GEM_TOXIC_PERFECT: 1 });
  assert.equal(Object.keys(plan.set).some(path => /appliedShopReceipts|currency|preparedEquipment|SchemaVersion|revision/.test(path)), false);
  // Applying the plan yields a document the production validator accepts.
  const migrated = structuredClone(input); migrated.inventory.stash = plan.set['inventory.stash']; migrated.inventory.loadout = plan.set['inventory.loadout'];
  migrated.inventory.pendingReservation.items = plan.set['inventory.pendingReservation.items'];
  migrated.inventory.buyback.entries = plan.set['inventory.buyback.entries'];
  assert.equal(validInventory(migrated.inventory), true);
});

test('every one of the twelve ids is deleted, from every location, whatever the schema version of the profile', () => {
  const { planElementalSingleSize } = require('../scripts/migrate_elemental_single_size');
  for (const lootId of REMOVED) {
    for (const schema of [3, 4, 6, 7]) {
      const plan = planElementalSingleSize(freeze(character({ inventorySchemaVersion: schema, stash: [gem(0, 1, lootId)], loadout: [{ slot: 1, lootId, amount: 4 }] })));
      assert.equal(plan.status, 'planned', `${lootId} v${schema}`);
      assert.deepEqual(plan.set, { 'inventory.stash': [], 'inventory.loadout': [] }, `${lootId} v${schema}`);
      assert.deepEqual(plan.removed, { stash: { stacks: 1, units: 1 }, loadout: { stacks: 1, units: 4 } }, `a legacy aggregate stack counts its units: ${lootId} v${schema}`);
    }
  }
});

test('planner matches only the exact stored ids and never converts a gem into another', () => {
  const { planElementalSingleSize } = require('../scripts/migrate_elemental_single_size');
  const lookalikes = ['GEM_FIRE_GEM', 'GEM_FIRE_HUGE', 'gem_fire_shard', ' GEM_FIRE_SHARD', 'GEM_SWIFTNESS_PERFECT', 'GEM_HEALING_GEM', 'RES_ATTUNEMENT_GEM'];
  const input = freeze(character({ stash: lookalikes.map((lootId, slot) => ({ slot, lootId, amount: 1 })) }));
  assert.deepEqual(planElementalSingleSize(input), { status: 'unchanged', removed: {}, removedByLootId: {} });
});

test('planner reports unchanged without a set for a character with none, including absent lists and a null reservation', () => {
  const { planElementalSingleSize } = require('../scripts/migrate_elemental_single_size');
  assert.equal(planElementalSingleSize(freeze(character({ stash: [gem(0, 1, 'GEM_FIRE_GEM')], pendingReservation: null }))).status, 'unchanged');
  assert.equal(planElementalSingleSize({ _id: 'x', inventory: {} }).status, 'unchanged');
  assert.equal(planElementalSingleSize({ _id: 'x' }).status, 'unchanged');
});

test('planner aborts without a plan on a malformed list or entry', () => {
  const { planElementalSingleSize } = require('../scripts/migrate_elemental_single_size');
  assert.deepEqual(planElementalSingleSize(character({ stash: 'nope' })), { status: 'aborted', reason: 'INVALID_LIST', field: 'stash' });
  assert.deepEqual(planElementalSingleSize(character({ loadout: [{ slot: 0, lootId: 'GEM_FIRE_SHARD', amount: 0 }] })), { status: 'aborted', reason: 'INVALID_ENTRY', field: 'loadout' });
  assert.deepEqual(planElementalSingleSize(character({ stash: [null] })), { status: 'aborted', reason: 'INVALID_ENTRY', field: 'stash' });
});

test('a removed gem found installed in a socket is reported for manual review, never silently deleted (elemental gems are not socketable, so none should exist)', () => {
  const { planElementalSingleSize } = require('../scripts/migrate_elemental_single_size');
  const installed = lootId => ({ instanceId: id(40), lootId, origin: 'town' });
  const cases = [
    ['stash', character({ stash: [sword(0, 1, [installed('GEM_FIRE_SHARD'), null])] })],
    ['loadout', character({ loadout: [sword(0, 1, ['GEM_ICE_FRAGMENT'])] })],
    ['preparedEquipment', character({ preparedEquipment: { ...emptyEquipment(), weaponSlot1: { lootId: 'arming_sword', instance: sword(0, 1, [installed('GEM_TOXIC_PERFECT')]).instance } } })],
    ['pendingReservation.items', character({ pendingReservation: { reservationId: 'r', items: [sword(0, 1, [installed('GEM_FIRE_PERFECT')])], preparedEquipment: emptyEquipment() } })],
    ['pendingReservation.preparedEquipment', character({ pendingReservation: { reservationId: 'r', items: [],
      preparedEquipment: { ...emptyEquipment(), armor: { lootId: 'placeholder_armor', instance: { instanceId: id(1), modifiers: { upgradeLevel: 0, gemSocketCount: 1, gems: [installed('GEM_ICE_SHARD')] } } } } } })],
    ['buyback.entries', character({ buyback: { sessionEpoch: 'town', entries: [{ entryId: 'b', lootId: 'arming_sword', amount: 1, unitPrice: 9, instance: sword(0, 1, [installed('GEM_LIGHTNING_SHARD')]).instance }] } })]
  ];
  for (const [field, input] of cases) {
    assert.deepEqual(planElementalSingleSize(freeze(input)), { status: 'aborted', reason: 'INSTALLED_REMOVED_GEM', field }, field);
  }
  // A socket that holds a surviving gem is not a finding.
  assert.equal(planElementalSingleSize(freeze(character({ stash: [sword(0, 1, [installed('GEM_SWIFTNESS_GEM'), null])] }))).status, 'unchanged');
});

test('stored results lose their removed gem items and keep everything else', () => {
  const { planStoredResult } = require('../scripts/migrate_elemental_single_size');
  const result = freeze({ _id: 'r1', accountId: 'a1', consumed: false, experienceGranted: 30, hostSignature: 's',
    items: [{ lootId: 'GEM_FIRE_SHARD', amount: 2 }, { lootId: 'GEM_FIRE_GEM', amount: 1 }, { lootId: 'arming_sword', amount: 1, modifiers: { gemSocketCount: 0, gems: [] } }] });
  assert.deepEqual(planStoredResult(result), { status: 'planned', set: { items: [{ lootId: 'GEM_FIRE_GEM', amount: 1 }, { lootId: 'arming_sword', amount: 1, modifiers: { gemSocketCount: 0, gems: [] } }] },
    removed: { stacks: 1, units: 2 }, removedByLootId: { GEM_FIRE_SHARD: 2 } });
  assert.deepEqual(planStoredResult(freeze({ _id: 'r2', items: [{ lootId: 'arming_sword', amount: 1 }] })), { status: 'unchanged', removed: { stacks: 0, units: 0 }, removedByLootId: {} });
  assert.deepEqual(planStoredResult(freeze({ _id: 'r3', items: [{ lootId: 'GEM_ICE_PERFECT', amount: 1 }] })).set, { items: [] });
  assert.equal(planStoredResult(freeze({ _id: 'r4', items: 'x' })).status, 'aborted');
  assert.deepEqual(planStoredResult(freeze({ _id: 'r5', items: [{ lootId: 'arming_sword', amount: 1, modifiers: { gemSocketCount: 1, gems: ['GEM_FIRE_SHARD'] } }] })),
    { status: 'aborted', reason: 'INSTALLED_REMOVED_GEM' });
  // The prepared equipment of a result carries { lootId, modifiers }: its sockets are read too.
  assert.deepEqual(planStoredResult(freeze({ _id: 'r6', items: [{ lootId: 'GEM_FIRE_SHARD', amount: 1 }],
    preparedEquipment: { weaponSlot1: { lootId: 'arming_sword', modifiers: { gemSocketCount: 1, gems: ['GEM_FIRE_SHARD'] } } } })), { status: 'aborted', reason: 'INSTALLED_REMOVED_GEM' });
  assert.equal(planStoredResult(freeze({ _id: 'r7', items: [{ lootId: 'arming_sword', amount: 1 }],
    preparedEquipment: { weaponSlot1: { lootId: 'arming_sword', modifiers: { gemSocketCount: 1, gems: ['GEM_SWIFTNESS_GEM'] } }, armor: null } })).status, 'unchanged');
});

test('the stored result query also finds a result whose only removed id is a socket of its prepared equipment', async () => {
  const { migrateElementalSingleSize, REMOVED_ELEMENTAL_GEM_IDS } = require('../scripts/migrate_elemental_single_size');
  const queries = [];
  const results = { async *find(query) { queries.push(query); } };
  await migrateElementalSingleSize(fakeCollection([]), results, { report: silent });
  const paths = queries[0].$or.map(clause => Object.keys(clause)[0]);
  assert.ok(paths.includes('items.lootId') && paths.includes('items.modifiers.gems'));
  for (const slot of EQUIPMENT_SLOTS) assert.ok(paths.includes(`preparedEquipment.${slot}.modifiers.gems`), slot);
  assert.ok(queries[0].$or.every(clause => Object.values(clause)[0].$in.length === REMOVED_ELEMENTAL_GEM_IDS.length));
});

test('dry-run is the default: it reports the plan with counts and never writes', async () => {
  const { migrateElementalSingleSize } = require('../scripts/migrate_elemental_single_size');
  const characters = fakeCollection([stale()]);
  const results = fakeResults([{ _id: 'r1', items: [{ lootId: 'GEM_TOXIC_SHARD', amount: 1 }, { lootId: 'arming_sword', amount: 1 }] }]);
  const reports = [];
  const summary = await migrateElementalSingleSize(characters, results, { report: record => reports.push(record) });
  assert.equal(summary.dryRun, true);
  assert.equal(characters.calls.updates.length + results.calls.updates.length, 0);
  assert.equal(summary.scanned, 1); assert.equal(summary.planned, 1); assert.equal(summary.migrated, 0);
  assert.equal(summary.resultsPlanned, 1); assert.equal(summary.resultsMigrated, 0);
  assert.deepEqual(summary.removed, { characters: { stacks: 5, units: 5 }, results: { stacks: 1, units: 1 } });
  assert.deepEqual(summary.removedByLootId, { GEM_FIRE_FRAGMENT: 1, GEM_FIRE_PERFECT: 1, GEM_ICE_SHARD: 1, GEM_LIGHTNING_SHARD: 1, GEM_TOXIC_PERFECT: 1, GEM_TOXIC_SHARD: 1 });
  assert.equal(summary.exitCode, 0);
  assert.equal(reports.at(-1), summary);
  assert.equal(JSON.stringify(reports).includes('"instanceId"'), false, 'reports never carry item payloads');
});

test('apply deletes the gems in one revision-guarded write per character, leaves a valid profile, and is idempotent', async () => {
  const { migrateElementalSingleSize } = require('../scripts/migrate_elemental_single_size');
  const documents = [stale(), character({ stash: [gem(0, 20, 'GEM_FIRE_GEM')] }, { _id: 'c2' })];
  const stored = [{ _id: 'r1', items: [{ lootId: 'GEM_TOXIC_SHARD', amount: 1 }, { lootId: 'arming_sword', amount: 1 }] }, { _id: 'r2', items: [{ lootId: 'arming_sword', amount: 1 }] }];
  const characters = fakeCollection(documents); const results = fakeResults(stored);
  const first = await migrateElementalSingleSize(characters, results, { apply: true, report: silent });
  assert.equal(first.dryRun, false); assert.equal(first.migrated, 1); assert.equal(first.unchanged, 1); assert.equal(first.resultsMigrated, 1);
  assert.equal(characters.calls.updates.length, 1);
  assert.deepEqual(characters.calls.updates[0].filter, { _id: 'c1', revision: 4 });
  assert.deepEqual(characters.calls.updates[0].update.$inc, { revision: 1 });
  const [migrated] = documents;
  assert.equal(migrated.revision, 5);
  assert.equal(migrated.inventory.inventorySchemaVersion, 6, 'no schema version bump: deleting the entries is what restores validity');
  assert.equal(validInventory(migrated.inventory), true, 'the migrated profile passes the production validator');
  assert.equal(migrated.inventory.currency, 99);
  assert.equal(migrated.appliedShopReceipts.length, 1, 'idempotency receipts are history, not inventory');
  assert.deepEqual(stored[0].items, [{ lootId: 'arming_sword', amount: 1 }]);

  const snapshot = structuredClone({ documents, stored });
  const second = await migrateElementalSingleSize(characters, results, { apply: true, report: silent });
  assert.equal(second.migrated, 0); assert.equal(second.planned, 0); assert.equal(second.unchanged, 2);
  assert.equal(second.resultsMigrated, 0); assert.equal(second.exitCode, 0);
  assert.equal(characters.calls.updates.length, 1, 'a second run writes nothing');
  assert.equal(results.calls.updates.length, 1);
  assert.deepEqual({ documents, stored }, snapshot);
});

test('a revision conflict re-reads and re-plans, then aborts after the retry budget with no further write', async () => {
  const { migrateElementalSingleSize } = require('../scripts/migrate_elemental_single_size');
  const documents = [stale()];
  const characters = fakeCollection(documents);
  const realUpdate = characters.updateOne;
  let bumps = 0;
  characters.updateOne = async (filter, update) => {
    if (bumps++ === 0) documents[0].revision++; // a concurrent writer wins the first attempt
    return realUpdate(filter, update);
  };
  const retried = await migrateElementalSingleSize(characters, null, { apply: true, report: silent });
  assert.equal(retried.migrated, 1); assert.equal(retried.conflicts, 1);

  const stuck = [stale()];
  const always = fakeCollection(stuck);
  always.updateOne = async () => ({ matchedCount: 0 });
  const aborted = await migrateElementalSingleSize(always, null, { apply: true, maxRetries: 2, report: silent });
  assert.equal(aborted.aborted, 1); assert.equal(aborted.conflicts, 3); assert.equal(aborted.exitCode, 1);
});

test('a malformed character or an installed removed gem aborts that character only and the run reports exit code 1', async () => {
  const { migrateElementalSingleSize } = require('../scripts/migrate_elemental_single_size');
  const documents = [character({ stash: 'nope' }, { _id: 'bad' }), character({ stash: [sword(0, 1, ['GEM_FIRE_SHARD'])] }, { _id: 'socketed' }), stale()];
  const characters = fakeCollection(documents);
  const reports = [];
  const summary = await migrateElementalSingleSize(characters, null, { apply: true, report: record => reports.push(record) });
  assert.equal(summary.aborted, 2); assert.equal(summary.migrated, 1); assert.equal(summary.exitCode, 1);
  assert.deepEqual(reports.find(r => r.characterId === 'bad'), { type: 'character', characterId: 'bad', status: 'aborted', reason: 'INVALID_LIST', field: 'stash' });
  assert.deepEqual(reports.find(r => r.characterId === 'socketed'), { type: 'character', characterId: 'socketed', status: 'aborted', reason: 'INSTALLED_REMOVED_GEM', field: 'stash' });
});

test('command line: unknown flags exit 2, --help exits 0, and importing never connects', async () => {
  const { main } = require('../scripts/migrate_elemental_single_size');
  const errors = []; const logs = [];
  const { error, log } = console;
  console.error = message => errors.push(message); console.log = message => logs.push(message);
  try {
    assert.equal(await main(['--wat']), 2);
    assert.equal(await main(['--apply', '--dry-run']), 2);
    assert.equal(await main(['--help']), 0);
  } finally { console.error = error; console.log = log; }
  assert.match(errors[0], /Usage: node scripts\/migrate_elemental_single_size\.js/);
  assert.match(logs[0], /Dry-run is the default/);
});
