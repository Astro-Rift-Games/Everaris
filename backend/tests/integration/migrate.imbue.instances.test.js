'use strict';
// TASK-348 against a real Mongo: the CLI raises a valid v5 character to v6 without load errors, dry-runs by default, touches
// nothing else, refuses other versions, aborts invalid data unrepaired and is idempotent.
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
const sword = (slot, n, gems, imbue) => ({ slot, amount: 1, lootId: 'arming_sword',
  instance: { instanceId: id(n), modifiers: { gemSocketCount: gems.length, gems, ...(imbue ? { imbue } : {}) } } });
const armor = (slot, n, level) => ({ slot, amount: 1, lootId: 'placeholder_armor', instance: { instanceId: id(n), modifiers: { upgradeLevel: level } } });
const looseGem = (slot, n, lootId = SWIFT) => ({ slot, amount: 1, lootId, instance: { instanceId: id(n), origin: 'dungeon' } });
const character = (accountId, name, inventory) => ({ _id: new mongoose.Types.ObjectId(), accountId, name, revision: 7, level: 1, experience: 0,
  inventory: { currency: 500, weeklyStock: {}, appliedExtractionReceipts: [], stash: [], loadout: [], preparedEquipment: emptyEquipment(), pendingReservation: null,
    buyback: { sessionEpoch: 'town', entries: [] }, ...inventory } });

function cli(uri, args = []) {
  const source = `require('dotenv').config = () => ({}); require('./scripts/migrate_imbue_instances').main(${JSON.stringify(args)}).then(code => { process.exitCode = code; });`;
  return new Promise((resolve, reject) => {
    const child = spawn(process.execPath, ['-e', source], { cwd: path.resolve(__dirname, '../..'), env: { ...process.env, MONGODB_URI: uri }, windowsHide: true });
    let stdout = ''; let stderr = '';
    child.stdout.on('data', data => { stdout += data; }); child.stderr.on('data', data => { stderr += data; });
    child.on('error', reject); child.on('close', code => resolve({ code, stdout, stderr }));
  });
}

test('v5 -> v6 imbue migration CLI: dry-run by default, apply, version bump only, load without errors, imbuing, refusals, idempotence and usage', async t => {
  await db.connect();
  const gates = ['INVENTORY_GEM_PROTOCOL_GATE', 'INVENTORY_SOCKETS_PROTOCOL_GATE', 'INVENTORY_IMBUE_PROTOCOL_GATE'];
  const previous = gates.map(key => process.env[key]);
  t.after(async () => {
    gates.forEach((key, index) => { if (previous[index] === undefined) delete process.env[key]; else process.env[key] = previous[index]; });
    await db.closeDatabase();
  });
  const characters = mongoose.connection.db.collection('characters');
  const accountId = new mongoose.Types.ObjectId();
  const v5 = character(accountId, 'Valid', { inventorySchemaVersion: 5,
    stash: [sword(1, 1, [{ instanceId: id(2), lootId: SWIFT, origin: 'town' }, null]), armor(2, 3, 2), looseGem(5, 4), looseGem(6, 9, 'GEM_FIRE_SHARD')],
    preparedEquipment: { ...emptyEquipment(), armor: { lootId: 'placeholder_armor', instance: armor(0, 5, 1).instance } } });
  const v4 = character(new mongoose.Types.ObjectId(), 'Old', { inventorySchemaVersion: 4, stash: [sword(0, 6, [null, null])] });
  const v6 = character(new mongoose.Types.ObjectId(), 'Done', { inventorySchemaVersion: 6, stash: [sword(0, 7, [null, null, null, null], { element: 'ICE', level: 3 })] });
  await characters.insertMany([v5, v4, v6]);
  const uri = `mongodb://${mongoose.connection.host}:${mongoose.connection.port}/${mongoose.connection.name}`;
  const last = output => JSON.parse(output.trim().split('\n').at(-1));
  const records = output => output.trim().split('\n').map(line => JSON.parse(line)).filter(line => line.type !== 'summary');
  const snapshot = async () => Object.fromEntries((await characters.find({}).toArray()).map(doc => [String(doc._id), doc]));

  // Without --apply nothing is written: the bare command and --dry-run are the same dry run.
  const before = await snapshot();
  for (const args of [[], ['--dry-run']]) {
    const dry = await cli(uri, args);
    assert.equal(dry.code, 0, dry.stderr); assert.equal(dry.stderr, '');
    assert.deepEqual([last(dry.stdout).scanned, last(dry.stdout).planned, last(dry.stdout).skipped, last(dry.stdout).migrated, last(dry.stdout).dryRun], [3, 1, 2, 0, true], args.join(' '));
    assert.deepEqual(await snapshot(), before, `a dry-run (${args.join(' ') || 'default'}) writes nothing`);
  }

  const migrated = await cli(uri, ['--apply']);
  assert.equal(migrated.code, 0, migrated.stderr); assert.equal(migrated.stderr, '');
  assert.deepEqual([last(migrated.stdout).migrated, last(migrated.stdout).skipped, last(migrated.stdout).aborted, last(migrated.stdout).dryRun], [1, 2, 0, false]);
  assert.deepEqual(records(migrated.stdout).filter(record => record.status === 'skipped').map(record => record.reason).sort(), ['ALREADY_V6', 'UNSUPPORTED_VERSION']);
  assert.equal(migrated.stdout.includes('instanceId'), false, 'reports never print inventory data');
  const after = await snapshot();
  const original = before[String(v5._id)];
  const expected = { ...original, revision: 8, inventory: { ...original.inventory, inventorySchemaVersion: 6 } };
  assert.deepEqual(after[String(v5._id)], expected, 'only the version and the revision change');
  assert.deepEqual(after[String(v4._id)], before[String(v4._id)]); assert.deepEqual(after[String(v6._id)], before[String(v6._id)]);

  // The migrated character loads, answers under the imbue gate (protocol 6) and imbues a piece (S1).
  const hydrated = await Character.findOne({ _id: v5._id }); assert.equal(hydrated.validateSync(), undefined);
  for (const key of gates) process.env[key] = 'true';
  assert.equal(env.newInventorySchemaVersion, 6);
  const token = jwt.sign({ sub: accountId.toString() }, env.jwtSecret);
  const read = await request(app).get('/character/me/inventory').set('Authorization', `Bearer ${token}`).set('X-Grimhold-Inventory-Protocol', '6');
  assert.equal(read.status, 200, JSON.stringify(read.body)); assert.equal(read.body.inventorySchemaVersion, 6); assert.equal(read.body.revision, 8);
  const old = await request(app).get('/character/me/inventory').set('Authorization', `Bearer ${token}`).set('X-Grimhold-Inventory-Protocol', '5');
  assert.equal(old.status, 426);
  const imbued = await Inventory.imbueGem(accountId, { transactionId: 'after-v6', expectedRevision: 8, pieceList: 'stash', pieceSlot: 1, instanceId: id(1),
    gem: { list: 'stash', slot: 6, lootId: 'GEM_FIRE_SHARD', instanceId: id(9) } });
  assert.deepEqual(imbued.imbue, { element: 'FIRE', level: 2 }); assert.equal(imbued.currency, 350); assert.equal(imbued.revision, 9);
  const stored = await characters.findOne({ _id: v5._id });
  assert.deepEqual(stored.inventory.stash.find(item => item.slot === 1).instance.modifiers, { gemSocketCount: 2, gems: [{ instanceId: id(2), lootId: SWIFT, origin: 'town' }, null], imbue: { element: 'FIRE', level: 2 } });
  assert.equal(stored.inventory.stash.some(item => item.lootId === 'GEM_FIRE_SHARD'), false, 'the gem is consumed');
  for (const key of gates) process.env[key] = 'false';

  const settled = await snapshot();
  const rerun = await cli(uri, ['--apply']);
  assert.equal(rerun.code, 0); assert.equal(rerun.stderr, ''); assert.deepEqual([last(rerun.stdout).skipped, last(rerun.stdout).migrated], [3, 0]);
  assert.deepEqual(await snapshot(), settled, 'a rerun changes neither data nor revision');

  // Invalid v5 data (an imbuing does not exist before v6) aborts that character unrepaired and the run exits 1, dry or applied.
  const invalid = character(new mongoose.Types.ObjectId(), 'Broken', { inventorySchemaVersion: 5, stash: [sword(0, 8, [null], { element: 'FIRE', level: 1 })] });
  await characters.insertOne(invalid);
  for (const args of [[], ['--apply']]) {
    const aborted = await cli(uri, args);
    assert.equal(aborted.code, 1); assert.equal(last(aborted.stdout).aborted, 1);
    assert.equal(records(aborted.stdout).find(record => record.status === 'aborted').reason, 'INVALID_INVENTORY');
    assert.deepEqual(await characters.findOne({ _id: invalid._id }), invalid);
  }

  const usage = 'Usage: node scripts/migrate_imbue_instances.js [--dry-run | --apply] [--help]\n';
  assert.deepEqual(await cli(uri, ['--invalid']), { code: 2, stdout: '', stderr: usage });
  assert.deepEqual(await cli(uri, ['--dry-run', '--apply']), { code: 2, stdout: '', stderr: usage }, 'the two modes are exclusive');
  const help = await cli(uri, ['--help']);
  assert.equal(help.code, 0); assert.match(help.stdout, /Dry-runs by default/);
});
