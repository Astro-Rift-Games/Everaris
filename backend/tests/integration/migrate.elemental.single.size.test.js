'use strict';
// TASK-362 S5 against a real Mongo: the CLI deletes every stored elemental gem of the removed sizes (Inventory, Stash, reservation, buy-back
// ledger and stored extraction results) in revision-guarded writes, dry-runs by default, touches nothing else, leaves the profiles valid and
// operating through the real services, and is idempotent. Before the migration a profile holding a removed id is blocked (the characterization
// below is the reason the migration exists).
const test = require('node:test');
const assert = require('node:assert/strict');
const mongoose = require('mongoose');
const { spawn } = require('node:child_process');
const path = require('node:path');
const db = require('./testDb');
const Character = require('../../src/models/Character');
const Inventory = require('../../src/services/InventoryService');
const { EQUIPMENT_SLOTS } = require('../../src/config/equipmentSlots');
const { validInventory } = require('../../src/services/ItemInstances');

const id = n => n.toString(16).padStart(24, '0');
const emptyEquipment = () => Object.fromEntries(EQUIPMENT_SLOTS.map(slot => [slot, null]));
const gem = (slot, n, lootId, origin = 'dungeon') => ({ slot, amount: 1, lootId, instance: { instanceId: id(n), origin } });
const sword = (slot, n) => ({ slot, amount: 1, lootId: 'arming_sword', instance: { instanceId: id(n), modifiers: { gemSocketCount: 1, gems: [null] } } });
const character = (accountId, name, inventory) => ({ _id: new mongoose.Types.ObjectId(), accountId, name, revision: 7, level: 1, experience: 0,
  inventory: { inventorySchemaVersion: 6, currency: 1000, weeklyStock: {}, appliedExtractionReceipts: [], stash: [], loadout: [], preparedEquipment: emptyEquipment(),
    pendingReservation: null, buyback: { sessionEpoch: 'town', entries: [] }, ...inventory } });

function cli(uri, args = []) {
  const source = `require('dotenv').config = () => ({}); require('./scripts/migrate_elemental_single_size').main(${JSON.stringify(args)}).then(code => { process.exitCode = code; });`;
  return new Promise((resolve, reject) => {
    const child = spawn(process.execPath, ['-e', source], { cwd: path.resolve(__dirname, '../..'), env: { ...process.env, MONGODB_URI: uri }, windowsHide: true });
    let stdout = ''; let stderr = '';
    child.stdout.on('data', data => { stdout += data; }); child.stderr.on('data', data => { stderr += data; });
    child.on('error', reject); child.on('close', code => resolve({ code, stdout, stderr }));
  });
}

test('elemental single-size migration CLI: dry-run by default, deletes every removed gem, profiles load and operate afterwards, results are cleaned, rerun writes nothing', async t => {
  await db.connect();
  t.after(() => db.closeDatabase());
  const characters = mongoose.connection.db.collection('characters');
  const results = mongoose.connection.db.collection('authoritativeextractionresults');
  const staleAccount = new mongoose.Types.ObjectId();
  const cleanAccount = new mongoose.Types.ObjectId();
  const ledgerOnlyAccount = new mongoose.Types.ObjectId();
  const reservedAccount = new mongoose.Types.ObjectId();
  const buybackEntry = (entryId, lootId, n) => ({ entryId, lootId, amount: 1, unitPrice: 1238, instance: { instanceId: id(n), origin: 'town' }, soldAt: new Date() });
  // Removed gems in the Stash, the loadout and the buy-back ledger, next to a surviving single-size elemental gem and a conventional one.
  const stale = character(staleAccount, 'Stale', {
    stash: [gem(0, 1, 'GEM_FIRE_SHARD'), gem(1, 2, 'GEM_SWIFTNESS_GEM'), gem(2, 3, 'GEM_ICE_GEM'), sword(3, 4)],
    loadout: [gem(0, 5, 'GEM_LIGHTNING_FRAGMENT'), gem(1, 6, 'GEM_TOXIC_GEM'), { slot: 2, lootId: 'RES_WITHERED_BONE', amount: 2 }],
    buyback: { sessionEpoch: 'town', entries: [buybackEntry('b1', 'GEM_TOXIC_PERFECT', 7), buybackEntry('b2', 'GEM_MANA_SHARD', 8)] } });
  // A raid reservation that carries a removed gem in its items.
  const reserved = character(reservedAccount, 'Reserved', {
    stash: [gem(0, 30, 'GEM_FOCUS_GEM')],
    pendingReservation: { reservationId: 'res-1', raidId: null, admittedAt: null, startedAt: null, items: [gem(0, 31, 'GEM_FIRE_PERFECT'), gem(1, 32, 'GEM_ICE_GEM')],
      preparedEquipment: emptyEquipment(), preparedAbilities: { slot1: '', slot2: '' } } });
  // The ledger alone holds a removed line: such a profile still loads today, the line cannot be bought back.
  const ledgerOnly = character(ledgerOnlyAccount, 'Ledger', { stash: [gem(0, 9, 'GEM_FIRE_GEM')], buyback: { sessionEpoch: 'town', entries: [buybackEntry('b1', 'GEM_ICE_SHARD', 10)] } });
  const clean = character(cleanAccount, 'Clean', { stash: [gem(0, 11, 'GEM_FIRE_GEM'), sword(1, 12)] });
  await characters.insertMany([stale, reserved, ledgerOnly, clean]);
  const staleResult = { _id: new mongoose.Types.ObjectId(), resultId: 'res-stale', raidId: 'raid-1', accountId: String(staleAccount), consumed: false, experienceGranted: 5,
    items: [{ lootId: 'GEM_FIRE_PERFECT', amount: 2 }, { lootId: 'GEM_FIRE_GEM', amount: 1 }, { lootId: 'RES_WITHERED_BONE', amount: 4 }] };
  const cleanResult = { _id: new mongoose.Types.ObjectId(), resultId: 'res-clean', raidId: 'raid-2', accountId: String(cleanAccount), consumed: false, experienceGranted: 5,
    items: [{ lootId: 'GEM_ICE_GEM', amount: 1 }] };
  await results.insertMany([staleResult, cleanResult]);
  const uri = `mongodb://${mongoose.connection.host}:${mongoose.connection.port}/${mongoose.connection.name}`;
  const last = output => JSON.parse(output.trim().split('\n').at(-1));
  const records = output => output.trim().split('\n').map(line => JSON.parse(line)).filter(line => line.type !== 'summary');
  const snapshot = async () => ({
    characters: Object.fromEntries((await characters.find({}).toArray()).map(doc => [String(doc._id), doc])),
    results: Object.fromEntries((await results.find({}).toArray()).map(doc => [String(doc._id), doc]))
  });
  const attempt = async operation => { try { return { ok: await operation() }; } catch (error) { return { error: error.errorCode ?? error.name }; } };

  // Characterization: a stored removed id in the Stash, the loadout or a reservation blocks the whole profile with a clean 400; nothing crashes.
  for (const accountId of [staleAccount, reservedAccount]) {
    assert.equal((await attempt(() => Inventory.getInventory(accountId))).error, 'INVALID_INVENTORY');
    assert.equal((await attempt(() => Inventory.getCommercialState(accountId, 'arcanist'))).error, 'INVALID_INVENTORY');
  }
  assert.equal(validInventory((await characters.findOne({ _id: stale._id })).inventory), false);
  // A removed line in the buy-back ledger alone leaves the profile loading and is refused as not eligible.
  assert.ok((await attempt(() => Inventory.getInventory(ledgerOnlyAccount))).ok);
  assert.equal((await attempt(() => Inventory.shopBuyback(ledgerOnlyAccount, 'b1', 1, 7, 'bb-before'))).error, 'BUYBACK_NOT_ELIGIBLE');

  // Without --apply nothing is written: the bare command and --dry-run are the same dry run.
  const before = await snapshot();
  for (const args of [[], ['--dry-run']]) {
    const dry = await cli(uri, args);
    assert.equal(dry.code, 0, dry.stderr); assert.equal(dry.stderr, '');
    const summary = last(dry.stdout);
    assert.deepEqual([summary.scanned, summary.planned, summary.unchanged, summary.migrated, summary.dryRun, summary.resultsPlanned], [4, 3, 1, 0, true, 1], args.join(' '));
    assert.deepEqual(await snapshot(), before, `a dry-run (${args.join(' ') || 'default'}) writes nothing`);
  }

  const applied = await cli(uri, ['--apply']);
  assert.equal(applied.code, 0, applied.stderr); assert.equal(applied.stderr, '');
  const summary = last(applied.stdout);
  assert.deepEqual([summary.migrated, summary.unchanged, summary.aborted, summary.resultsMigrated, summary.dryRun, summary.exitCode], [3, 1, 0, 1, false, 0]);
  assert.deepEqual(summary.removedByLootId, { GEM_FIRE_PERFECT: 3, GEM_FIRE_SHARD: 1, GEM_ICE_SHARD: 1, GEM_LIGHTNING_FRAGMENT: 1, GEM_TOXIC_PERFECT: 1 });
  assert.equal(applied.stdout.includes('instanceId'), false, 'reports never print inventory data');
  assert.deepEqual(records(applied.stdout).filter(record => record.type === 'result').map(record => [record.resultId, record.status]), [[String(staleResult._id), 'migrated']]);

  const after = await snapshot();
  const was = before.characters[String(stale._id)];
  assert.deepEqual(after.characters[String(stale._id)], { ...was, revision: 8, inventory: { ...was.inventory,
    stash: [gem(1, 2, 'GEM_SWIFTNESS_GEM'), gem(2, 3, 'GEM_ICE_GEM'), sword(3, 4)],
    loadout: [gem(1, 6, 'GEM_TOXIC_GEM'), { slot: 2, lootId: 'RES_WITHERED_BONE', amount: 2 }],
    buyback: { sessionEpoch: 'town', entries: [{ ...buybackEntry('b2', 'GEM_MANA_SHARD', 8), soldAt: was.inventory.buyback.entries[1].soldAt }] } } },
  'only the removed gems go: slots are not compacted, the surviving elemental and conventional gems stay, and only the revision changes');
  assert.deepEqual((await characters.findOne({ _id: reserved._id })).inventory.pendingReservation.items, [gem(1, 32, 'GEM_ICE_GEM')]);
  assert.deepEqual(after.characters[String(clean._id)], before.characters[String(clean._id)], 'a profile with no removed gem is not even revised');
  assert.deepEqual(after.results[String(staleResult._id)].items, [{ lootId: 'GEM_FIRE_GEM', amount: 1 }, { lootId: 'RES_WITHERED_BONE', amount: 4 }]);
  assert.deepEqual(after.results[String(cleanResult._id)], before.results[String(cleanResult._id)]);

  // The migrated profiles hydrate without validation errors and operate through the real services.
  for (const doc of [stale, reserved, ledgerOnly]) {
    const hydrated = await Character.findOne({ _id: doc._id });
    assert.equal(hydrated.validateSync(), undefined, doc.name);
    assert.equal(validInventory((await characters.findOne({ _id: doc._id })).inventory), true, doc.name);
  }
  const inventory = await Inventory.getInventory(staleAccount);
  assert.equal(inventory.revision, 8); assert.deepEqual(inventory.stash.map(item => item.lootId), ['GEM_SWIFTNESS_GEM', 'GEM_ICE_GEM', 'arming_sword']);
  const state = await Inventory.getCommercialState(staleAccount, 'arcanist');
  assert.deepEqual(state.buyback.entries.map(entry => entry.lootId), ['GEM_MANA_SHARD'], 'the buy-back list shows no removed line');
  const moved = await Inventory.moveToLoadout(staleAccount, 'GEM_ICE_GEM', 1, 8, 2);
  assert.deepEqual(moved.loadout.map(item => item.lootId).sort(), ['GEM_ICE_GEM', 'GEM_TOXIC_GEM', 'RES_WITHERED_BONE']);
  const sold = await Inventory.shopSell(staleAccount, 'GEM_TOXIC_GEM', 1, 225, 9, 'sell-after', 1);
  assert.equal(sold.currency, 1000 + 225, 'the surviving elemental gem sells for its one size value');
  assert.equal(sold.revision, 10);
  const ledger = await Inventory.getCommercialState(ledgerOnlyAccount, 'arcanist');
  assert.deepEqual(ledger.buyback.entries, [], 'the ledger line of a removed id is gone from the list');
  const reservedState = await Inventory.getInventory(reservedAccount);
  assert.deepEqual(reservedState.pendingReservation.items.map(item => item.lootId), ['GEM_ICE_GEM']);

  // A rerun finds nothing to do: no data and no revision changes, whatever the mode.
  const settled = await snapshot();
  for (const args of [['--apply'], []]) {
    const rerun = await cli(uri, args);
    assert.equal(rerun.code, 0); assert.equal(rerun.stderr, '');
    assert.deepEqual([last(rerun.stdout).planned, last(rerun.stdout).migrated, last(rerun.stdout).unchanged, last(rerun.stdout).resultsPlanned], [0, 0, 4, 0], args.join(' '));
    assert.deepEqual(await snapshot(), settled, `a rerun (${args.join(' ') || 'dry-run'}) changes neither data nor revision`);
  }

  // A removed gem found in a socket is never deleted: that profile aborts for manual review, the run exits 1, and nothing of it is written.
  const socketed = character(new mongoose.Types.ObjectId(), 'Socketed', { stash: [{ slot: 0, amount: 1, lootId: 'arming_sword',
    instance: { instanceId: id(50), modifiers: { gemSocketCount: 1, gems: [{ instanceId: id(51), lootId: 'GEM_FIRE_SHARD', origin: 'town' }] } } }, gem(1, 52, 'GEM_ICE_FRAGMENT')] });
  await characters.insertOne(socketed);
  for (const args of [[], ['--apply']]) {
    const aborted = await cli(uri, args);
    assert.equal(aborted.code, 1); assert.equal(last(aborted.stdout).aborted, 1);
    assert.equal(records(aborted.stdout).find(record => record.status === 'aborted').reason, 'INSTALLED_REMOVED_GEM');
    assert.deepEqual(await characters.findOne({ _id: socketed._id }), socketed);
  }

  const usage = 'Usage: node scripts/migrate_elemental_single_size.js [--apply | --dry-run] [--help]\n';
  assert.deepEqual(await cli(uri, ['--invalid']), { code: 2, stdout: '', stderr: usage });
  assert.deepEqual(await cli(uri, ['--dry-run', '--apply']), { code: 2, stdout: '', stderr: usage }, 'the two modes are exclusive');
  const help = await cli(uri, ['--help']);
  assert.equal(help.code, 0); assert.match(help.stdout, /Dry-run is the default/);
});
