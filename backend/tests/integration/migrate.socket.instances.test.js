'use strict';
// TASK-344 T3a against a real Mongo: the CLI raises a valid v4 character to v5 without load errors, touches nothing else,
// refuses other versions, aborts invalid data unrepaired and is idempotent.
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
const SWIFT = 'GEM_SWIFTNESS_FRAGMENT';
const emptyEquipment = () => Object.fromEntries(EQUIPMENT_SLOTS.map(slot => [slot, null]));
const sword = (slot, n, gems) => ({ slot, amount: 1, lootId: 'arming_sword', instance: { instanceId: id(n), modifiers: { gemSocketCount: gems.length, gems } } });
const armor = (slot, n, level) => ({ slot, amount: 1, lootId: 'placeholder_armor', instance: { instanceId: id(n), modifiers: { upgradeLevel: level } } });
const looseGem = (slot, n) => ({ slot, amount: 1, lootId: SWIFT, instance: { instanceId: id(n), origin: 'dungeon' } });
const character = (accountId, name, inventory) => ({ _id: new mongoose.Types.ObjectId(), accountId, name, revision: 7, level: 1, experience: 0,
  inventory: { currency: 123, weeklyStock: {}, appliedExtractionReceipts: [], stash: [], loadout: [], preparedEquipment: emptyEquipment(), pendingReservation: null,
    buyback: { sessionEpoch: 'town', entries: [] }, ...inventory } });

function cli(uri, args = []) {
  const source = `require('dotenv').config = () => ({}); require('./scripts/migrate_socket_instances').main(${JSON.stringify(args)}).then(code => { process.exitCode = code; });`;
  return new Promise((resolve, reject) => {
    const child = spawn(process.execPath, ['-e', source], { cwd: path.resolve(__dirname, '../..'), env: { ...process.env, MONGODB_URI: uri }, windowsHide: true });
    let stdout = ''; let stderr = '';
    child.stdout.on('data', data => { stdout += data; }); child.stderr.on('data', data => { stderr += data; });
    child.on('error', reject); child.on('close', code => resolve({ code, stdout, stderr }));
  });
}

test('v4 -> v5 socket migration CLI: dry-run, version bump only, load without errors, weapon install, refusals, idempotence and usage', async t => {
  await db.connect();
  const gates = ['INVENTORY_GEM_PROTOCOL_GATE', 'INVENTORY_SOCKETS_PROTOCOL_GATE'];
  t.after(async () => { for (const key of gates) process.env[key] = 'false'; await db.closeDatabase(); });
  const characters = mongoose.connection.db.collection('characters');
  const accountId = new mongoose.Types.ObjectId();
  const v4 = character(accountId, 'Valid', { inventorySchemaVersion: 4,
    stash: [sword(1, 1, [{ instanceId: id(2), lootId: SWIFT, origin: 'town' }, null]), armor(2, 3, 2), looseGem(5, 4)],
    preparedEquipment: { ...emptyEquipment(), armor: { lootId: 'placeholder_armor', instance: armor(0, 5, 1).instance } } });
  const v3 = character(new mongoose.Types.ObjectId(), 'Old', { inventorySchemaVersion: 3, stash: [sword(0, 6, [null, null])] });
  const v5 = character(new mongoose.Types.ObjectId(), 'Done', { inventorySchemaVersion: 5, stash: [sword(0, 7, [null, null, null, null])] });
  await characters.insertMany([v4, v3, v5]);
  const uri = `mongodb://${mongoose.connection.host}:${mongoose.connection.port}/${mongoose.connection.name}`;
  const last = output => JSON.parse(output.trim().split('\n').at(-1));
  const records = output => output.trim().split('\n').map(line => JSON.parse(line)).filter(line => line.type !== 'summary');
  const snapshot = async () => Object.fromEntries((await characters.find({}).toArray()).map(doc => [String(doc._id), doc]));

  const before = await snapshot();
  const dry = await cli(uri, ['--dry-run']);
  assert.equal(dry.code, 0, dry.stderr); assert.equal(dry.stderr, '');
  assert.deepEqual([last(dry.stdout).scanned, last(dry.stdout).planned, last(dry.stdout).skipped, last(dry.stdout).migrated, last(dry.stdout).dryRun], [3, 1, 2, 0, true]);
  assert.deepEqual(await snapshot(), before, 'a dry-run writes nothing');

  const migrated = await cli(uri);
  assert.equal(migrated.code, 0, migrated.stderr); assert.equal(migrated.stderr, '');
  assert.deepEqual([last(migrated.stdout).migrated, last(migrated.stdout).skipped, last(migrated.stdout).aborted], [1, 2, 0]);
  assert.deepEqual(records(migrated.stdout).filter(record => record.status === 'skipped').map(record => record.reason).sort(), ['ALREADY_V5', 'UNSUPPORTED_VERSION']);
  assert.equal(migrated.stdout.includes('instanceId'), false, 'reports never print inventory data');
  const after = await snapshot();
  const original = before[String(v4._id)];
  const expected = { ...original, revision: 8, inventory: { ...original.inventory, inventorySchemaVersion: 5 } };
  assert.deepEqual(after[String(v4._id)], expected, 'only the version and the revision change');
  assert.deepEqual(after[String(v3._id)], before[String(v3._id)]); assert.deepEqual(after[String(v5._id)], before[String(v5._id)]);

  // The migrated character loads, answers under the sockets gate (protocol 5) and still installs a gem in its weapon (S5).
  const hydrated = await Character.findOne({ _id: v4._id }); assert.equal(hydrated.validateSync(), undefined);
  for (const key of gates) process.env[key] = 'true';
  assert.equal(env.newInventorySchemaVersion, 5);
  const token = jwt.sign({ sub: accountId.toString() }, env.jwtSecret);
  const read = await request(app).get('/character/me/inventory').set('Authorization', `Bearer ${token}`).set('X-Grimhold-Inventory-Protocol', '5');
  assert.equal(read.status, 200, JSON.stringify(read.body)); assert.equal(read.body.inventorySchemaVersion, 5); assert.equal(read.body.revision, 8);
  const old = await request(app).get('/character/me/inventory').set('Authorization', `Bearer ${token}`).set('X-Grimhold-Inventory-Protocol', '4');
  assert.equal(old.status, 426);
  const installed = await Inventory.installGem(accountId, { transactionId: 'after-v5', weaponList: 'stash', weaponSlot: 1, instanceId: id(1),
    gemList: 'stash', gemSlot: 5, gemLootId: SWIFT, gemInstanceId: id(4), expectedRevision: 8 });
  assert.deepEqual(installed.stash.find(item => item.lootId === 'arming_sword').instance.modifiers.gems.map(entry => entry && entry.instanceId), [id(2), id(4)]);
  for (const key of gates) process.env[key] = 'false';

  const settled = await snapshot();
  const rerun = await cli(uri);
  assert.equal(rerun.code, 0); assert.equal(rerun.stderr, ''); assert.deepEqual([last(rerun.stdout).skipped, last(rerun.stdout).migrated], [3, 0]);
  assert.deepEqual(await snapshot(), settled, 'a rerun changes neither data nor revision');

  // Invalid v4 data (a shield cannot hold sockets before v5) aborts that character unrepaired and the run exits 1.
  const invalid = character(new mongoose.Types.ObjectId(), 'Broken', { inventorySchemaVersion: 4,
    stash: [{ slot: 0, amount: 1, lootId: 'shield', instance: { instanceId: id(8), modifiers: { gemSocketCount: 1, gems: [null] } } }] });
  await characters.insertOne(invalid);
  const aborted = await cli(uri);
  assert.equal(aborted.code, 1); assert.equal(last(aborted.stdout).aborted, 1);
  assert.equal(records(aborted.stdout).find(record => record.status === 'aborted').reason, 'INVALID_INVENTORY');
  assert.deepEqual(await characters.findOne({ _id: invalid._id }), invalid);

  const usage = await cli(uri, ['--invalid']);
  assert.deepEqual(usage, { code: 2, stdout: '', stderr: 'Usage: node scripts/migrate_socket_instances.js [--dry-run] [--help]\n' });
});
