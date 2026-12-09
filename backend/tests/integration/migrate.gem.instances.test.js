'use strict';
// TASK-343 S4/S5 as corrected by Game Design Doc 25 section 2 against a real Mongo: the CLI deletes the placeholder gems without
// compensation, keeps equipment, unlocked sockets and the loose Attunement material, loads without errors and is idempotent.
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

test('v3 -> v4 gem migration CLI: dry-run, deletion, load without errors, results, idempotence and usage', async t => {
  await db.connect();
  t.after(async () => { process.env.INVENTORY_GEM_PROTOCOL_GATE = 'false'; await db.closeDatabase(); });
  const characters = mongoose.connection.db.collection('characters'); const results = mongoose.connection.db.collection('authoritativeextractionresults');
  const accountId = new mongoose.Types.ObjectId();
  const loadout = [{ slot: 0, lootId: 'RES_ATTUNEMENT_GEM', amount: 3 }, { slot: 1, lootId: 'RES_RUBY_GEM', amount: 1 }, { slot: 2, lootId: 'RES_WITHERED_BONE', amount: 1 }];
  const soldAt = new Date('2026-11-01T00:00:00Z');
  const legacy = { _id: new mongoose.Types.ObjectId(), accountId, name: 'Legacy', revision: 7, level: 1, experience: 0,
    inventory: { inventorySchemaVersion: 3, currency: 123, weeklyStock: {}, appliedExtractionReceipts: [],
      stash: [{ slot: 5, lootId: 'RES_RUBY_GEM', amount: 3 }, { slot: 6, lootId: 'RES_SAPPHIRE_GEM', amount: 1 }, { slot: 7, lootId: 'RES_ATTUNEMENT_GEM', amount: 2 },
        { slot: 8, lootId: 'GEM_SWIFTNESS_FRAGMENT', amount: 1 }, sword(1, 1, ['RES_RUBY_GEM', 'RES_ATTUNEMENT_GEM'])], loadout,
      preparedEquipment: { ...emptyEquipment(), weaponSlot1: { lootId: 'arming_sword', instance: sword(0, 2, ['RES_SAPPHIRE_GEM', null]).instance } },
      pendingReservation: null,
      buyback: { sessionEpoch: 'town', entries: [
        { entryId: 'sold', lootId: 'arming_sword', amount: 1, unitPrice: 300, soldAt, instance: sword(0, 9, ['RES_RUBY_GEM', 'RES_ATTUNEMENT_GEM']).instance },
        { entryId: 'line', lootId: 'RES_SAPPHIRE_GEM', amount: 2, unitPrice: 40, soldAt },
        { entryId: 'other', lootId: 'RES_WITHERED_BONE', amount: 1, unitPrice: 5, soldAt }] } } };
  const stored = { _id: new mongoose.Types.ObjectId(), resultId: 'legacy-raid:1', raidId: 'legacy-raid', accountId: String(accountId), consumed: false,
    items: [{ lootId: 'RES_RUBY_GEM', amount: 2 }, { lootId: 'RES_ATTUNEMENT_GEM', amount: 1 }, { lootId: 'arming_sword', amount: 1, modifiers: { gemSocketCount: 1, gems: ['RES_ATTUNEMENT_GEM'] } }], preparedEquipment: {} };
  const plain = { _id: new mongoose.Types.ObjectId(), resultId: 'other:1', raidId: 'other', accountId: String(accountId), consumed: false, items: [{ lootId: 'RES_WITHERED_BONE', amount: 1 }, { lootId: 'RES_ATTUNEMENT_GEM', amount: 1 }], preparedEquipment: {} };
  await characters.insertOne(legacy); await results.insertMany([stored, plain]);
  const uri = `mongodb://${mongoose.connection.host}:${mongoose.connection.port}/${mongoose.connection.name}`;
  const last = output => JSON.parse(output.trim().split('\n').at(-1));
  const first = output => JSON.parse(output.trim().split('\n')[0]);
  // Independent expectation: 3 + 1 rubies and 1 sapphire loose, rubies/sapphire/attunement installed (stash weapon: ruby + attunement,
  // equipped weapon: sapphire); the sold weapon (ruby + attunement) and the sold sapphire line are buy-back; the stored result drops 2 rubies
  // and one installed attunement (the loose Attunement item stays).
  const deleted = { owned: { RES_RUBY_GEM: 5, RES_SAPPHIRE_GEM: 2, RES_ATTUNEMENT_GEM: 1 }, buyback: { RES_RUBY_GEM: 1, RES_SAPPHIRE_GEM: 2, RES_ATTUNEMENT_GEM: 1 },
    results: { RES_RUBY_GEM: 2, RES_ATTUNEMENT_GEM: 1 } };

  const dry = await cli(uri, ['--dry-run']);
  assert.equal(dry.code, 0, dry.stderr); assert.equal(dry.stderr, '');
  assert.deepEqual(await characters.findOne({ _id: legacy._id }), legacy); assert.deepEqual(await results.findOne({ _id: stored._id }), stored);
  assert.deepEqual([last(dry.stdout).planned, last(dry.stdout).migrated, last(dry.stdout).dryRun], [1, 0, true]);
  assert.deepEqual(first(dry.stdout).deletedPlaceholders, deleted, 'the dry-run reports the counts it would delete');
  assert.equal(first(dry.stdout).results, 1, 'one stored result document would be rewritten'); assert.equal(first(dry.stdout).droppedBuybackMaterials, undefined);

  const migrated = await cli(uri);
  assert.equal(migrated.code, 0, migrated.stderr); assert.equal(migrated.stderr, ''); assert.equal(last(migrated.stdout).migrated, 1);
  assert.deepEqual(first(migrated.stdout).deletedPlaceholders, deleted, 'the write reports the same counts as the dry-run');
  const after = await characters.findOne({ _id: legacy._id });
  assert.equal(after.revision, 8); assert.equal(after.inventory.inventorySchemaVersion, 4); assert.equal(after.inventory.currency, 123);
  // Placeholder stacks are gone; the loose Attunement stack (stash 2, loadout 3) is the definitive material and stays; nothing is returned.
  const swiftness = after.inventory.stash.find(item => item.slot === 8);
  assert.deepEqual(after.inventory.stash.map(item => [item.slot, item.lootId, item.amount]),
    [[7, 'RES_ATTUNEMENT_GEM', 2], [8, 'GEM_SWIFTNESS_FRAGMENT', 1], [1, 'arming_sword', 1]]);
  assert.equal(swiftness.instance.origin, 'town', 'a catalog gem keeps its former conversion to an instance');
  assert.deepEqual(after.inventory.loadout, [{ slot: 0, lootId: 'RES_ATTUNEMENT_GEM', amount: 3 }, { slot: 2, lootId: 'RES_WITHERED_BONE', amount: 1 }]);
  // The weapon, its id and its unlocked sockets stay; the installed placeholders left their sockets.
  const stashSword = after.inventory.stash.find(item => item.lootId === 'arming_sword');
  assert.equal(stashSword.instance.instanceId, id(1)); assert.equal(stashSword.instance.modifiers.gemSocketCount, 2);
  assert.deepEqual(stashSword.instance.modifiers.gems, [null, null]);
  const equippedSword = after.inventory.preparedEquipment.weaponSlot1;
  assert.deepEqual([equippedSword.instance.instanceId, equippedSword.instance.modifiers.gemSocketCount, equippedSword.instance.modifiers.gems], [id(2), 2, [null, null]]);
  // Buy-back: the placeholder line is removed, the unrelated line stays, the sold weapon keeps its instance and frozen price with empty sockets.
  assert.deepEqual(after.inventory.buyback.entries.map(entry => entry.entryId), ['sold', 'other']);
  const sold = after.inventory.buyback.entries[0];
  assert.equal(sold.unitPrice, 300); assert.equal(sold.instance.instanceId, id(9)); assert.deepEqual(sold.instance.modifiers.gems, [null, null]);
  assert.equal(JSON.stringify(after.inventory).includes('RES_RUBY_GEM') || JSON.stringify(after.inventory).includes('RES_SAPPHIRE_GEM'), false);
  // Stored results: placeholder items and sockets dropped, nothing appended, the loose Attunement item and untouched results stay.
  const resultAfter = await results.findOne({ _id: stored._id });
  assert.deepEqual(resultAfter.items, [{ lootId: 'RES_ATTUNEMENT_GEM', amount: 1 }, { lootId: 'arming_sword', amount: 1, modifiers: { gemSocketCount: 1, gems: [null] } }]);
  assert.deepEqual(await results.findOne({ _id: plain._id }), plain, 'results without placeholders are untouched');

  // Loads without errors: the model validates and the HTTP read answers under the v4 gate.
  const hydrated = await Character.findOne({ _id: legacy._id }); assert.equal(hydrated.validateSync(), undefined);
  process.env.INVENTORY_GEM_PROTOCOL_GATE = 'true';
  const token = jwt.sign({ sub: accountId.toString() }, env.jwtSecret);
  const read = await request(app).get('/character/me/inventory').set('Authorization', `Bearer ${token}`).set('X-Grimhold-Inventory-Protocol', '4');
  assert.equal(read.status, 200, JSON.stringify(read.body)); assert.equal(read.body.inventorySchemaVersion, 4); assert.equal(read.body.revision, 8);
  // The preserved, now empty socket takes a real catalog gem: the unlocked sockets survive end to end ("conservando las ranuras desbloqueadas").
  const installed = await Inventory.installGem(accountId, { transactionId: 'after-migration', weaponList: 'stash', weaponSlot: 1, instanceId: id(1),
    gemList: 'stash', gemSlot: 8, gemLootId: swiftness.lootId, gemInstanceId: swiftness.instance.instanceId, expectedRevision: 8 });
  assert.equal(installed.revision, 9);
  assert.deepEqual(installed.stash.find(item => item.lootId === 'arming_sword').instance.modifiers.gems.map(gem => gem && gem.instanceId), [swiftness.instance.instanceId, null]);
  assert.ok(!installed.stash.some(item => item.slot === 8), 'the installed gem leaves its stash slot');
  assert.equal((await characters.findOne({ _id: legacy._id })).revision, 9);
  process.env.INVENTORY_GEM_PROTOCOL_GATE = 'false';

  const settled = await characters.findOne({ _id: legacy._id }); const settledResult = await results.findOne({ _id: stored._id });
  const rerun = await cli(uri);
  assert.equal(rerun.code, 0); assert.equal(rerun.stderr, ''); assert.deepEqual([last(rerun.stdout).skipped, last(rerun.stdout).migrated], [1, 0]);
  assert.equal(first(rerun.stdout).reason, 'ALREADY_V4'); assert.equal(first(rerun.stdout).deletedPlaceholders, undefined);
  assert.deepEqual(await characters.findOne({ _id: legacy._id }), settled); assert.deepEqual(await results.findOne({ _id: stored._id }), settledResult);

  const usage = await cli(uri, ['--invalid']);
  assert.deepEqual(usage, { code: 2, stdout: '', stderr: 'Usage: node scripts/migrate_gem_instances.js [--dry-run] [--help]\n' });
  assert.deepEqual(await characters.findOne({ _id: legacy._id }), settled);
});
