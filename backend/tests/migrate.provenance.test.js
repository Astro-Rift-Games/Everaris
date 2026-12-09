'use strict';

// Sprint 21 T3: the explicit v6 -> v7 cutover (loot provenance). It runs only against an in-memory Mongo here; the real
// databases are migrated by operations, never by tests or by this change.
const test = require('node:test');
const assert = require('node:assert/strict');
const mongoose = require('mongoose');
const { spawn } = require('node:child_process');
const path = require('node:path');
const { startMemoryMongo } = require('./support/memoryMongo');
const { planProvenanceSchema, migrateItemProvenance } = require('../scripts/migrate_item_provenance');
const { validInventory, createEquipment, createGem } = require('../src/services/ItemInstances');
const Character = require('../src/models/Character');

const BONE = 'RES_WITHERED_BONE';
const RUNE = 'RES_RUNE_FRAGMENT';
const id = n => n.toString(16).padStart(24, '0');
const emptyEquipment = () => ({ weaponSlot1: null, weaponSlot2: null, offHand1: null, offHand2: null, helmet: null, armor: null, gloves: null, boots: null });
const sword = slot => ({ slot, amount: 1, ...createEquipment('arming_sword', undefined, { schema: 6 }) });
const gem = (slot, n) => ({ slot, amount: 1, lootId: 'GEM_SWIFTNESS_FRAGMENT', instance: { instanceId: id(n), origin: 'dungeon' } });
const stack = (slot, lootId, amount) => ({ slot, lootId, amount });
const character = (name, inventory, revision = 7) => ({ _id: new mongoose.Types.ObjectId(), accountId: new mongoose.Types.ObjectId(), name, revision, level: 1, experience: 0,
  inventory: { currency: 500, weeklyStock: {}, appliedExtractionReceipts: [], stash: [], loadout: [], preparedEquipment: emptyEquipment(), pendingReservation: null,
    buyback: { sessionEpoch: 'town', entries: [] }, ...inventory } });
const sumByLoot = list => list.reduce((acc, item) => ({ ...acc, [item.lootId]: (acc[item.lootId] ?? 0) + item.amount }), {});

function v6() {
  return character('Six', { inventorySchemaVersion: 6,
    stash: [stack(0, BONE, 4), sword(1), stack(2, RUNE, 9), gem(3, 2)],
    loadout: [stack(0, BONE, 2), stack(5, 'CON_HEALTH_POTION', 3)],
    pendingReservation: { reservationId: 'res', raidId: 'raid-1', admittedAt: new Date('2026-12-01T10:00:00Z'), startedAt: null, items: [stack(0, BONE, 7), sword(1)],
      preparedEquipment: { ...emptyEquipment(), weaponSlot1: createEquipment('arming_sword', undefined, { schema: 6 }) } },
    buyback: { sessionEpoch: 'epoch', entries: [{ entryId: 'e1', lootId: RUNE, amount: 2, unitPrice: 6, soldAt: new Date('2026-12-02T10:00:00Z') },
      { entryId: 'e2', lootId: 'arming_sword', amount: 1, unitPrice: 9, instance: sword(0).instance, soldAt: new Date('2026-12-02T10:00:00Z') }] } });
}

test('planProvenanceSchema stamps every stackable stack town, leaves instances alone and keeps every count', () => {
  const source = v6();
  const plan = planProvenanceSchema(source);
  assert.equal(plan.status, 'planned');
  const set = plan.set;
  assert.equal(set['inventory.inventorySchemaVersion'], 7);
  const town = { origin: 'town', expeditionId: '' };
  assert.deepEqual(set['inventory.stash'], [{ ...stack(0, BONE, 4), ...town }, source.inventory.stash[1], { ...stack(2, RUNE, 9), ...town }, source.inventory.stash[3]]);
  assert.deepEqual(set['inventory.loadout'], [{ ...stack(0, BONE, 2), ...town }, { ...stack(5, 'CON_HEALTH_POTION', 3), ...town }]);
  assert.deepEqual(set['inventory.pendingReservation.items'], [{ ...stack(0, BONE, 7), ...town }, source.inventory.pendingReservation.items[1]]);
  assert.deepEqual(set['inventory.buyback.entries'].map(({ entryId, origin, expeditionId }) => [entryId, origin, expeditionId]), [['e1', 'town', ''], ['e2', undefined, undefined]]);
  const candidate = { ...source.inventory, inventorySchemaVersion: 7, stash: set['inventory.stash'], loadout: set['inventory.loadout'],
    pendingReservation: { ...source.inventory.pendingReservation, items: set['inventory.pendingReservation.items'] } };
  assert.equal(validInventory(candidate), true);
  for (const [key, before] of [['stash', source.inventory.stash], ['loadout', source.inventory.loadout]]) {
    assert.equal(set[`inventory.${key}`].length, before.length);
    assert.deepEqual(sumByLoot(set[`inventory.${key}`]), sumByLoot(before));
  }
  assert.deepEqual(sumByLoot(set['inventory.pendingReservation.items']), sumByLoot(source.inventory.pendingReservation.items));
  assert.equal(Object.hasOwn(source.inventory.stash[0], 'origin'), false, 'the source document is not mutated');
});

test('planProvenanceSchema skips other versions and aborts invalid sources without repairing them', () => {
  assert.deepEqual(planProvenanceSchema(character('Seven', { inventorySchemaVersion: 7 })), { status: 'skipped', reason: 'ALREADY_V7' });
  for (const version of [undefined, 1, 5]) assert.deepEqual(planProvenanceSchema(character('Old', { inventorySchemaVersion: version })), { status: 'skipped', reason: 'UNSUPPORTED_VERSION' });
  const broken = character('Broken', { inventorySchemaVersion: 6, stash: [stack(0, BONE, 1), stack(0, RUNE, 1)] });
  assert.deepEqual(planProvenanceSchema(broken), { status: 'aborted', reason: 'INVALID_INVENTORY' });
  const alreadyStamped = character('Stamped', { inventorySchemaVersion: 6, stash: [{ ...stack(0, BONE, 1), origin: 'dungeon', expeditionId: 'raid-1' }] });
  assert.equal(planProvenanceSchema(alreadyStamped).status, 'aborted', 'a v6 document never carries provenance');
});

test('planProvenanceSchema handles a character with no reservation and no buy-back ledger', () => {
  const plan = planProvenanceSchema(character('Bare', { inventorySchemaVersion: 6, stash: [stack(0, BONE, 1)], buyback: undefined }));
  assert.equal(plan.status, 'planned');
  assert.equal(Object.hasOwn(plan.set, 'inventory.pendingReservation.items'), false);
  assert.equal(Object.hasOwn(plan.set, 'inventory.buyback.entries'), false);
});

test('migration against a real Mongo: dry run by default, apply, idempotence, revision guard and loading', async t => {
  const server = await startMemoryMongo();
  await mongoose.connect(server.getUri());
  t.after(async () => { await mongoose.disconnect(); await server.stop(); });
  const collection = mongoose.connection.db.collection('characters');
  const six = v6();
  const seven = character('Seven', { inventorySchemaVersion: 7, stash: [{ ...stack(0, BONE, 1), origin: 'dungeon', expeditionId: 'raid-9' }] });
  const five = character('Five', { inventorySchemaVersion: 5, stash: [stack(0, BONE, 1)] });
  const broken = character('Broken', { inventorySchemaVersion: 6, stash: [stack(0, BONE, 1), stack(0, RUNE, 1)] });
  await collection.insertMany([six, seven, five, broken]);
  const snapshot = async () => Object.fromEntries((await collection.find({}).toArray()).map(doc => [String(doc._id), doc]));
  const records = []; const report = record => records.push(record);

  const before = await snapshot();
  const dry = await migrateItemProvenance(collection, { report });
  assert.deepEqual([dry.dryRun, dry.scanned, dry.planned, dry.migrated, dry.skipped, dry.aborted, dry.exitCode], [true, 4, 1, 0, 2, 1, 1]);
  assert.deepEqual(await snapshot(), before, 'a dry run writes nothing');

  records.length = 0;
  const applied = await migrateItemProvenance(collection, { apply: true, report });
  assert.deepEqual([applied.dryRun, applied.migrated, applied.skipped, applied.aborted], [false, 1, 2, 1]);
  assert.equal(JSON.stringify(records).includes('instanceId'), false, 'reports never print inventory data');
  const after = await snapshot();
  const migrated = after[String(six._id)];
  assert.equal(migrated.inventory.inventorySchemaVersion, 7);
  assert.equal(migrated.revision, 8);
  assert.deepEqual(migrated.inventory.stash.filter(item => !item.instance).map(item => [item.lootId, item.amount, item.origin, item.expeditionId]),
    [[BONE, 4, 'town', ''], [RUNE, 9, 'town', '']]);
  assert.deepEqual(migrated.inventory.pendingReservation.items.filter(item => !item.instance).map(item => item.origin), ['town']);
  assert.equal(migrated.inventory.pendingReservation.raidId, 'raid-1', 'the reservation keeps every other field');
  assert.deepEqual(migrated.inventory.buyback.entries.map(entry => entry.origin), ['town', undefined]);
  assert.equal(migrated.inventory.currency, 500);
  for (const untouched of [seven, five, broken]) assert.deepEqual(after[String(untouched._id)], before[String(untouched._id)]);
  assert.equal(validInventory(migrated.inventory), true);
  const hydrated = await Character.findById(six._id);
  assert.equal(hydrated.validateSync(), undefined);
  assert.equal(hydrated.inventory.stash[0].origin, 'town');

  const settled = await snapshot();
  const rerun = await migrateItemProvenance(collection, { apply: true, report });
  assert.deepEqual([rerun.migrated, rerun.skipped], [0, 3]);
  assert.deepEqual(await snapshot(), settled, 'a rerun changes neither data nor revision');
});

test('a concurrent writer is re-read and re-planned; exhausted retries abort without writing', async t => {
  const server = await startMemoryMongo();
  await mongoose.connect(server.getUri());
  t.after(async () => { await mongoose.disconnect(); await server.stop(); });
  const collection = mongoose.connection.db.collection('characters');
  const racing = v6();
  await collection.insertOne(racing);
  let raced = 0;
  const flaky = new Proxy(collection, { get(target, prop) {
    if (prop === 'updateOne') return async (filter, update, options) => {
      if (raced++ < 1) await target.updateOne({ _id: racing._id }, { $inc: { revision: 1 }, $set: { 'inventory.currency': 900 } });
      return target.updateOne(filter, update, options);
    };
    const value = target[prop];
    return typeof value === 'function' ? value.bind(target) : value;
  } });
  const summary = await migrateItemProvenance(flaky, { apply: true, report: () => {} });
  assert.deepEqual([summary.migrated, summary.conflicts], [1, 1]);
  const migrated = await collection.findOne({ _id: racing._id });
  assert.equal(migrated.inventory.currency, 900, 'the concurrent write survives');
  assert.equal(migrated.inventory.inventorySchemaVersion, 7);
  assert.equal(migrated.revision, 9);
});

test('CLI: dry run by default, --apply migrates, usage errors exit 2', async t => {
  const server = await startMemoryMongo();
  await mongoose.connect(server.getUri());
  t.after(async () => { await mongoose.disconnect(); await server.stop(); });
  const collection = mongoose.connection.db.collection('characters');
  const six = v6();
  await collection.insertOne(six);
  const uri = `mongodb://${mongoose.connection.host}:${mongoose.connection.port}/${mongoose.connection.name}`;
  const cli = (args = []) => new Promise((resolve, reject) => {
    const source = `require('dotenv').config = () => ({}); require('./scripts/migrate_item_provenance').main(${JSON.stringify(args)}).then(code => { process.exitCode = code; });`;
    const child = spawn(process.execPath, ['-e', source], { cwd: path.resolve(__dirname, '..'), env: { ...process.env, MONGODB_URI: uri }, windowsHide: true });
    let stdout = ''; let stderr = '';
    child.stdout.on('data', data => { stdout += data; }); child.stderr.on('data', data => { stderr += data; });
    child.on('error', reject); child.on('close', code => resolve({ code, stdout, stderr }));
  });
  const last = output => JSON.parse(output.trim().split('\n').at(-1));
  for (const args of [[], ['--dry-run']]) {
    const dry = await cli(args);
    assert.equal(dry.code, 0, dry.stderr);
    assert.deepEqual([last(dry.stdout).dryRun, last(dry.stdout).planned, last(dry.stdout).migrated], [true, 1, 0]);
    assert.equal((await collection.findOne({ _id: six._id })).inventory.inventorySchemaVersion, 6);
  }
  const applied = await cli(['--apply']);
  assert.equal(applied.code, 0, applied.stderr);
  assert.deepEqual([last(applied.stdout).dryRun, last(applied.stdout).migrated], [false, 1]);
  assert.equal((await collection.findOne({ _id: six._id })).inventory.inventorySchemaVersion, 7);
  const usage = 'Usage: node scripts/migrate_item_provenance.js [--dry-run | --apply] [--help]\n';
  assert.deepEqual(await cli(['--bogus']), { code: 2, stdout: '', stderr: usage });
  assert.deepEqual(await cli(['--dry-run', '--apply']), { code: 2, stdout: '', stderr: usage });
  const help = await cli(['--help']);
  assert.equal(help.code, 0); assert.match(help.stdout, /Dry-runs by default/);
});

test('createEquipment and createGem fixtures stay valid at schema 7 (guards the test data itself)', () => {
  assert.equal(validInventory({ inventorySchemaVersion: 7, stash: [{ slot: 0, amount: 1, ...createEquipment('arming_sword', undefined, { schema: 7 }) }, { slot: 1, amount: 1, ...createGem('GEM_SWIFTNESS_FRAGMENT', 'town') }],
    loadout: [], preparedEquipment: {}, pendingReservation: null }), true);
});
