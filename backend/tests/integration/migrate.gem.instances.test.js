'use strict';
// TASK-343 S4/S5 against a real Mongo: the CLI migrates a legacy v3 character without load errors and is idempotent.
const test = require('node:test');
const assert = require('node:assert/strict');
const mongoose = require('mongoose');
const request = require('supertest');
const jwt = require('jsonwebtoken');
const { spawn } = require('node:child_process');
const path = require('node:path');
const db = require('./testDb');
const app = require('../../src/app');
const env = require('../../src/config/env');
const Character = require('../../src/models/Character');
const Inventory = require('../../src/services/InventoryService');
const { EQUIPMENT_SLOTS } = require('../../src/config/equipmentSlots');

const id = n => n.toString(16).padStart(24, '0');
const emptyEquipment = () => Object.fromEntries(EQUIPMENT_SLOTS.map(slot => [slot, null]));
const sword = (slot, n, gems) => ({ slot, amount: 1, lootId: 'arming_sword', instance: { instanceId: id(n), modifiers: { gemSocketCount: gems.length, gems } } });

function cli(uri, args = []) {
  const source = `require('dotenv').config = () => ({}); require('./scripts/migrate_gem_instances').main(${JSON.stringify(args)}).then(code => { process.exitCode = code; });`;
  return new Promise((resolve, reject) => {
    const child = spawn(process.execPath, ['-e', source], { cwd: path.resolve(__dirname, '../..'), env: { ...process.env, MONGODB_URI: uri }, windowsHide: true });
    let stdout = ''; let stderr = '';
    child.stdout.on('data', data => { stdout += data; }); child.stderr.on('data', data => { stderr += data; });
    child.on('error', reject); child.on('close', code => resolve({ code, stdout, stderr }));
  });
}

test('v3 -> v4 gem migration CLI: dry-run, conversion, load without errors, results, idempotence and usage', async t => {
  await db.connect();
  t.after(async () => { process.env.INVENTORY_GEM_PROTOCOL_GATE = 'false'; await db.closeDatabase(); });
  const characters = mongoose.connection.db.collection('characters'); const results = mongoose.connection.db.collection('authoritativeextractionresults');
  const accountId = new mongoose.Types.ObjectId();
  const loadout = Array.from({ length: 30 }, (_, slot) => slot === 0 ? { slot, lootId: 'RES_ATTUNEMENT_GEM', amount: 3 } : { slot, lootId: 'RES_WITHERED_BONE', amount: 1 });
  const legacy = { _id: new mongoose.Types.ObjectId(), accountId, name: 'Legacy', revision: 7, level: 1, experience: 0,
    inventory: { inventorySchemaVersion: 3, currency: 123, weeklyStock: {}, appliedExtractionReceipts: [],
      stash: [{ slot: 5, lootId: 'RES_RUBY_GEM', amount: 3 }, { slot: 6, lootId: 'RES_SAPPHIRE_GEM', amount: 1 }, sword(1, 1, ['RES_RUBY_GEM', 'RES_ATTUNEMENT_GEM'])], loadout,
      preparedEquipment: { ...emptyEquipment(), weaponSlot1: { lootId: 'arming_sword', instance: sword(0, 2, ['RES_SAPPHIRE_GEM', null]).instance } },
      pendingReservation: null,
      buyback: { sessionEpoch: 'town', entries: [{ entryId: 'sold', lootId: 'arming_sword', amount: 1, unitPrice: 300, instance: sword(0, 9, ['RES_RUBY_GEM', 'RES_ATTUNEMENT_GEM']).instance }] } } };
  const stored = { _id: new mongoose.Types.ObjectId(), resultId: 'legacy-raid:1', raidId: 'legacy-raid', accountId: String(accountId), consumed: false,
    items: [{ lootId: 'RES_RUBY_GEM', amount: 2 }, { lootId: 'arming_sword', amount: 1, modifiers: { gemSocketCount: 1, gems: ['RES_ATTUNEMENT_GEM'] } }], preparedEquipment: {} };
  const plain = { _id: new mongoose.Types.ObjectId(), resultId: 'other:1', raidId: 'other', accountId: String(accountId), consumed: false, items: [{ lootId: 'RES_WITHERED_BONE', amount: 1 }], preparedEquipment: {} };
  await characters.insertOne(legacy); await results.insertMany([stored, plain]);
  const uri = `mongodb://${mongoose.connection.host}:${mongoose.connection.port}/${mongoose.connection.name}`;
  const last = output => JSON.parse(output.trim().split('\n').at(-1));
  const first = output => JSON.parse(output.trim().split('\n')[0]);

  const dry = await cli(uri, ['--dry-run']);
  assert.equal(dry.code, 0, dry.stderr); assert.equal(dry.stderr, '');
  assert.deepEqual(await characters.findOne({ _id: legacy._id }), legacy); assert.deepEqual(await results.findOne({ _id: stored._id }), stored);
  assert.deepEqual([last(dry.stdout).planned, last(dry.stdout).migrated, last(dry.stdout).dryRun], [1, 0, true]);
  assert.equal(first(dry.stdout).droppedBuybackMaterials, 1);

  const migrated = await cli(uri);
  assert.equal(migrated.code, 0, migrated.stderr); assert.equal(migrated.stderr, ''); assert.equal(last(migrated.stdout).migrated, 1);
  const after = await characters.findOne({ _id: legacy._id });
  assert.equal(after.revision, 8); assert.equal(after.inventory.inventorySchemaVersion, 4); assert.equal(after.inventory.currency, 123);
  const rubies = after.inventory.stash.filter(item => item.lootId === 'GEM_FORTITUDE_FRAGMENT');
  assert.deepEqual(rubies.map(item => [item.slot, item.amount, item.instance.origin]), [[5, 1, 'town'], [0, 1, 'town'], [2, 1, 'town']]);
  const stashSword = after.inventory.stash.find(item => item.lootId === 'arming_sword');
  assert.equal(stashSword.instance.instanceId, id(1));
  assert.deepEqual(stashSword.instance.modifiers.gems.map(gem => gem && [gem.lootId, gem.origin]), [['GEM_FORTITUDE_FRAGMENT', 'town'], null]);
  assert.deepEqual(after.inventory.preparedEquipment.weaponSlot1.instance.modifiers.gems.map(gem => gem && gem.lootId), ['GEM_MANA_FRAGMENT', null]);
  // The 30-slot Inventory is full: the returned Attunement Gem takes an overflow address and the stack keeps its 3 units.
  assert.deepEqual(after.inventory.loadout.filter(item => item.lootId === 'RES_ATTUNEMENT_GEM').map(item => [item.slot, item.amount]), [[0, 3], [30, 1]]);
  // The sold weapon keeps its instance and frozen price; its Attunement leaves the socket and is NOT returned (already paid by the sale).
  const sold = after.inventory.buyback.entries[0];
  assert.equal(sold.unitPrice, 300); assert.equal(sold.instance.instanceId, id(9));
  assert.deepEqual(sold.instance.modifiers.gems.map(gem => gem && [gem.lootId, gem.origin]), [['GEM_FORTITUDE_FRAGMENT', 'town'], null]);
  assert.equal(first(migrated.stdout).droppedBuybackMaterials, 1);
  const resultAfter = await results.findOne({ _id: stored._id });
  assert.deepEqual(resultAfter.items, [{ lootId: 'GEM_FORTITUDE_FRAGMENT', amount: 2 }, { lootId: 'arming_sword', amount: 1, modifiers: { gemSocketCount: 1, gems: [null] } },
    { lootId: 'RES_ATTUNEMENT_GEM', amount: 1 }]);
  assert.deepEqual(await results.findOne({ _id: plain._id }), plain, 'results without legacy gems are untouched');

  // Loads without errors: the model validates and the HTTP read answers under the v4 gate; the migrated weapon then takes the
  // migrated Sapphire (utility) and rejects the migrated Ruby (defensive).
  const hydrated = await Character.findOne({ _id: legacy._id }); assert.equal(hydrated.validateSync(), undefined);
  process.env.INVENTORY_GEM_PROTOCOL_GATE = 'true';
  const token = jwt.sign({ sub: accountId.toString() }, env.jwtSecret);
  const read = await request(app).get('/character/me/inventory').set('Authorization', `Bearer ${token}`).set('X-Grimhold-Inventory-Protocol', '4');
  assert.equal(read.status, 200, JSON.stringify(read.body)); assert.equal(read.body.inventorySchemaVersion, 4); assert.equal(read.body.revision, 8);
  const gem = after.inventory.stash.find(item => item.slot === 5);
  // TASK-344 T5 compatibility (Doc 25 secciones 6 and 8): the migrated Ruby is a Fortaleza (defensive) gem by design, and a
  // defensive gem no longer installs into a weapon. The rejection changes neither the revision nor the gem entry; the Ruby
  // that was already installed in the weapon before the migration stays untouched (stored documents are not re-checked).
  const beforeInstall = await characters.findOne({ _id: legacy._id });
  await assert.rejects(() => Inventory.installGem(accountId, { transactionId: 'after-migration', weaponList: 'stash', weaponSlot: 1, instanceId: id(1),
    gemList: 'stash', gemSlot: 5, gemLootId: gem.lootId, gemInstanceId: gem.instance.instanceId, expectedRevision: 8 }),
  { statusCode: 409, errorCode: 'GEM_INCOMPATIBLE' });
  const afterInstall = await characters.findOne({ _id: legacy._id });
  assert.deepEqual(afterInstall, beforeInstall, 'the rejected install changes nothing'); assert.equal(afterInstall.revision, 8);
  const keptGem = afterInstall.inventory.stash.find(item => item.slot === 5);
  assert.equal(keptGem.lootId, gem.lootId); assert.equal(keptGem.instance.instanceId, gem.instance.instanceId);

  // The loose legacy Sapphire (added to the fixture at stash slot 6) migrates to GEM_MANA_FRAGMENT, a utility gem that fits a weapon:
  // it fills the lowest empty socket, keeps the instanceId the migration gave it, and the revision bumps once.
  const mana = after.inventory.stash.find(item => item.slot === 6);
  assert.equal(mana.lootId, 'GEM_MANA_FRAGMENT'); assert.equal(mana.instance.origin, 'town');
  const installed = await Inventory.installGem(accountId, { transactionId: 'after-migration-mana', weaponList: 'stash', weaponSlot: 1, instanceId: id(1),
    gemList: 'stash', gemSlot: 6, gemLootId: mana.lootId, gemInstanceId: mana.instance.instanceId, expectedRevision: 8 });
  assert.equal(installed.revision, 9);
  assert.deepEqual(installed.stash.find(item => item.lootId === 'arming_sword').instance.modifiers.gems.map(entry => entry && entry.instanceId),
    [stashSword.instance.modifiers.gems[0].instanceId, mana.instance.instanceId]);
  assert.ok(!installed.stash.some(item => item.slot === 6), 'the installed gem leaves its stash slot');
  assert.equal((await characters.findOne({ _id: legacy._id })).revision, 9);
  process.env.INVENTORY_GEM_PROTOCOL_GATE = 'false';

  const settled = await characters.findOne({ _id: legacy._id }); const settledResult = await results.findOne({ _id: stored._id });
  const rerun = await cli(uri);
  assert.equal(rerun.code, 0); assert.equal(rerun.stderr, ''); assert.deepEqual([last(rerun.stdout).skipped, last(rerun.stdout).migrated], [1, 0]);
  assert.deepEqual(await characters.findOne({ _id: legacy._id }), settled); assert.deepEqual(await results.findOne({ _id: stored._id }), settledResult);

  const usage = await cli(uri, ['--invalid']);
  assert.deepEqual(usage, { code: 2, stdout: '', stderr: 'Usage: node scripts/migrate_gem_instances.js [--dry-run] [--help]\n' });
  assert.deepEqual(await characters.findOne({ _id: legacy._id }), settled);
});
