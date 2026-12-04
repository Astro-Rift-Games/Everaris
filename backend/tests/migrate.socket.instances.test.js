'use strict';
// TASK-344 T3a: explicit, idempotent v4 -> v5 cutover. A valid v4 document is already a valid v5 document, so the
// script only raises the version (and the revision) after validating both ends; it never rewrites inventory data.
const test = require('node:test');
const assert = require('node:assert/strict');
const { EQUIPMENT_SLOTS } = require('../src/config/equipmentSlots');
const { validInventory } = require('../src/services/ItemInstances');
const { planSocketSchema, migrateSocketInstances, main } = require('../scripts/migrate_socket_instances');

const id = n => n.toString(16).padStart(24, '0');
const FORT = 'GEM_FORTITUDE_FRAGMENT';
const empty = () => Object.fromEntries(EQUIPMENT_SLOTS.map(slot => [slot, null]));
const sword = (slot, n, gems = [null, null]) => ({ slot, amount: 1, lootId: 'arming_sword', instance: { instanceId: id(n), modifiers: { gemSocketCount: gems.length, gems } } });
const armor = (slot, n, level) => ({ slot, amount: 1, lootId: 'placeholder_armor', instance: { instanceId: id(n), modifiers: { upgradeLevel: level } } });
const looseGem = (slot, n) => ({ slot, amount: 1, lootId: FORT, instance: { instanceId: id(n), origin: 'dungeon' } });
const socketed = n => ({ instanceId: id(n), lootId: FORT, origin: 'town' });
const character = (inventory = {}, extra = {}) => ({ _id: 'character', revision: 7, accountId: 'account',
  inventory: { inventorySchemaVersion: 4, currency: 321, stash: [sword(0, 1, [socketed(2), null]), armor(1, 3, 2), looseGem(2, 4)], loadout: [],
    preparedEquipment: { ...empty(), weaponSlot1: { lootId: 'arming_sword', instance: sword(0, 5).instance } },
    pendingReservation: null, buyback: { sessionEpoch: 'town', entries: [{ entryId: 'b1', lootId: 'RES_WITHERED_BONE', amount: 1, unitPrice: 3 }] }, ...inventory }, ...extra });

// Driver: one revision-guarded character update, like the Mongo collection the script receives.
function fakeStore(initial) {
  const state = { character: structuredClone(initial), writes: 0, filters: [] };
  const characters = { async *find() { yield structuredClone(state.character); }, async findOne() { return structuredClone(state.character); },
    async updateOne(filter, update) {
      state.filters.push(structuredClone(filter));
      const absent = state.character.revision === undefined && filter.revision?.$exists === false;
      if (filter['inventory.inventorySchemaVersion'] !== state.character.inventory.inventorySchemaVersion || (!absent && filter.revision !== state.character.revision)) return { matchedCount: 0 };
      state.writes++;
      for (const [path, value] of Object.entries(update.$set)) {
        const keys = path.split('.'); let object = state.character;
        for (const key of keys.slice(0, -1)) object = object[key];
        object[keys.at(-1)] = structuredClone(value);
      }
      state.character.revision = (state.character.revision ?? 0) + update.$inc.revision; return { matchedCount: 1 };
    } };
  return { state, characters };
}
const run = (store, options = {}) => { const records = []; return migrateSocketInstances(store.characters, { report: record => records.push(record), ...options }).then(summary => ({ summary, records })); };

test('a valid v4 inventory plans only the version bump', () => {
  const input = character();
  const plan = planSocketSchema(input);
  assert.deepEqual(plan, { status: 'planned', set: { 'inventory.inventorySchemaVersion': 5 } });
  assert.deepEqual(input, character(), 'planning never mutates the document');
});

test('migrating writes v5 with revision + 1, leaves every other field untouched, and a dry-run writes nothing', async () => {
  const input = character();
  const store = fakeStore(input);
  const dry = await run(store, { dryRun: true });
  assert.deepEqual([dry.summary.scanned, dry.summary.planned, dry.summary.migrated, dry.summary.exitCode], [1, 1, 0, 0]);
  assert.deepEqual(store.state.character, input); assert.equal(store.state.writes, 0);
  const first = await run(store);
  assert.deepEqual([first.summary.scanned, first.summary.migrated, first.summary.skipped, first.summary.aborted, first.summary.exitCode], [1, 1, 0, 0, 0]);
  const expected = structuredClone(input); expected.inventory.inventorySchemaVersion = 5; expected.revision = 8;
  assert.deepEqual(store.state.character, expected, 'only the version and the revision change');
  assert.equal(validInventory(store.state.character.inventory), true);
  assert.deepEqual(store.state.filters.at(-1), { _id: 'character', 'inventory.inventorySchemaVersion': 4, revision: 7 }, 'the write is guarded by version and revision');
  assert.equal(JSON.stringify(first.records).includes('instanceId'), false, 'reports never print inventory data');
});

test('rerunning is idempotent: the second run skips ALREADY_V5 and changes neither the document nor the revision', async () => {
  const store = fakeStore(character());
  await run(store);
  const snapshot = structuredClone(store.state.character);
  const second = await run(store);
  assert.deepEqual([second.summary.migrated, second.summary.skipped, second.summary.aborted, second.summary.exitCode], [0, 1, 0, 0]);
  assert.equal(second.records[0].reason, 'ALREADY_V5');
  assert.deepEqual(store.state.character, snapshot); assert.equal(store.state.writes, 1);
});

test('only v4 documents migrate: v1, v2 and v3 are refused as UNSUPPORTED_VERSION and nothing is written', async () => {
  for (const version of [undefined, 1, 2, 3, 6]) {
    const input = character({ inventorySchemaVersion: version });
    const store = fakeStore(input);
    const outcome = await run(store);
    assert.deepEqual([outcome.summary.skipped, outcome.summary.migrated, outcome.summary.exitCode], [1, 0, 0], String(version));
    assert.equal(outcome.records[0].reason, 'UNSUPPORTED_VERSION', String(version));
    assert.deepEqual(store.state.character, input); assert.equal(store.state.writes, 0);
  }
});

test('an invalid v4 inventory is reported and never repaired: it aborts that character with exit code 1', async () => {
  const invalid = [
    { stash: [sword(0, 1, [null, null, null])] },
    { stash: [{ slot: 0, amount: 1, lootId: 'placeholder_armor', instance: { instanceId: id(1), modifiers: { upgradeLevel: 1, gemSocketCount: 1, gems: [null] } } }] },
    { stash: [sword(0, 1), sword(1, 1)] },
    { stash: [{ slot: 0, amount: 1, lootId: 'shield', instance: { instanceId: id(1), modifiers: { gemSocketCount: 1, gems: [null] } } }] }
  ];
  for (const inventory of invalid) {
    const input = character(inventory);
    const store = fakeStore(input);
    const outcome = await run(store);
    assert.deepEqual([outcome.summary.aborted, outcome.summary.migrated, outcome.summary.exitCode], [1, 0, 1], JSON.stringify(inventory));
    assert.equal(outcome.records[0].reason, 'INVALID_INVENTORY');
    assert.deepEqual(store.state.character, input); assert.equal(store.state.writes, 0);
  }
});

test('a revision conflict re-reads and re-plans (three retries), then aborts; invalid revisions abort without writing', async () => {
  const input = character(); const store = fakeStore(input); let attempts = 0; const updateOne = store.characters.updateOne;
  store.characters.updateOne = async (filter, update) => {
    if (attempts++ < 2) { store.state.character.revision++; return { matchedCount: 0 }; }
    return updateOne(filter, update);
  };
  const retried = await run(store);
  assert.deepEqual([retried.summary.migrated, retried.summary.conflicts, retried.summary.exitCode], [1, 2, 0]);
  assert.equal(store.state.character.inventory.inventorySchemaVersion, 5); assert.equal(store.state.character.revision, 10);
  const stuck = fakeStore(input); stuck.characters.updateOne = async () => ({ matchedCount: 0 });
  const aborted = await run(stuck);
  assert.deepEqual([aborted.summary.aborted, aborted.summary.migrated, aborted.summary.exitCode], [1, 0, 1]);
  assert.equal(aborted.records[0].reason, 'REVISION_CONFLICT');
  for (const revision of [-1, 1.5, Number.MAX_SAFE_INTEGER, '7']) {
    const bad = fakeStore({ ...input, revision }); const outcome = await run(bad);
    assert.equal(outcome.records[0].reason, 'INVALID_REVISION', String(revision)); assert.equal(bad.state.writes, 0);
  }
  const missing = fakeStore((({ revision, ...rest }) => rest)(input));
  assert.equal((await run(missing)).summary.migrated, 1, 'a document without revision still migrates, guarded by $exists');
  assert.deepEqual(missing.state.filters[0].revision, { $exists: false });
});

test('a character removed between the scan and the write is skipped as CHARACTER_REMOVED', async () => {
  const store = fakeStore(character());
  store.characters.updateOne = async () => ({ matchedCount: 0 });
  store.characters.findOne = async () => null;
  const outcome = await run(store);
  assert.deepEqual([outcome.summary.skipped, outcome.summary.aborted], [1, 0]);
  assert.equal(outcome.records[0].reason, 'CHARACTER_REMOVED');
});

test('the CLI validates its usage before touching the environment or the database', async () => {
  const uri = process.env.MONGODB_URI;
  assert.equal(await main(['--nope']), 2);
  assert.equal(await main(['--dry-run', '--help']), 0);
  await assert.rejects(() => migrateSocketInstances(fakeStore(character()).characters, { maxRetries: -1 }), RangeError);
  delete process.env.MONGODB_URI;
  try { assert.equal(await main([]), 1, 'MONGODB_URI is required'); } finally { process.env.MONGODB_URI = uri; }
});
