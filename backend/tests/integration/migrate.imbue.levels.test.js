'use strict';
// TASK-363 S7 against a real Mongo: the CLI rewrites every stored imbuing { element, level } to { element } (Inventory, Stash, reservation, buy-back
// ledger, equipped pieces and stored extraction results) in revision-guarded writes, dry-runs by default, touches nothing else, keeps the schema
// version, leaves the profiles valid and operating through the real services, aborts what it cannot read unrepaired and is idempotent. Before the
// migration a profile holding a level is invalid (the characterization below is the reason the migration exists).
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
const { objectValue } = require('../../src/services/ItemUpgrades');

const id = n => n.toString(16).padStart(24, '0');
const emptyEquipment = () => Object.fromEntries(EQUIPMENT_SLOTS.map(slot => [slot, null]));
const gem = (slot, n, lootId, origin = 'dungeon') => ({ slot, amount: 1, lootId, instance: { instanceId: id(n), origin } });
const sword = (slot, n, imbue) => ({ slot, amount: 1, lootId: 'arming_sword',
  instance: { instanceId: id(n), modifiers: { gemSocketCount: 1, gems: [null], ...(imbue ? { imbue } : {}) } } });
const armor = (slot, n, imbue) => ({ slot, amount: 1, lootId: 'placeholder_armor', instance: { instanceId: id(n), modifiers: { upgradeLevel: 1, ...(imbue ? { imbue } : {}) } } });
const character = (accountId, name, inventory, version = 6) => ({ _id: new mongoose.Types.ObjectId(), accountId, name, revision: 7, level: 1, experience: 0,
  inventory: { inventorySchemaVersion: version, currency: 1000, weeklyStock: {}, appliedExtractionReceipts: [], stash: [], loadout: [], preparedEquipment: emptyEquipment(),
    pendingReservation: null, buyback: { sessionEpoch: 'town', entries: [] }, ...inventory } });

function cli(uri, args = []) {
  const source = `require('dotenv').config = () => ({}); require('./scripts/migrate_imbue_levels').main(${JSON.stringify(args)}).then(code => { process.exitCode = code; });`;
  return new Promise((resolve, reject) => {
    const child = spawn(process.execPath, ['-e', source], { cwd: path.resolve(__dirname, '../..'), env: { ...process.env, MONGODB_URI: uri }, windowsHide: true });
    let stdout = ''; let stderr = '';
    child.stdout.on('data', data => { stdout += data; }); child.stderr.on('data', data => { stderr += data; });
    child.on('error', reject); child.on('close', code => resolve({ code, stdout, stderr }));
  });
}

test('imbue level migration CLI: dry-run by default, strips every level, profiles load and operate afterwards, results are cleaned, rerun writes nothing', async t => {
  await db.connect();
  t.after(() => db.closeDatabase());
  const characters = mongoose.connection.db.collection('characters');
  const results = mongoose.connection.db.collection('authoritativeextractionresults');
  const legacyAccount = new mongoose.Types.ObjectId();
  const v7Account = new mongoose.Types.ObjectId();
  const reservedAccount = new mongoose.Types.ObjectId();
  const cleanAccount = new mongoose.Types.ObjectId();
  const brokenAccount = new mongoose.Types.ObjectId();
  const buybackEntry = (entryId, instance) => ({ entryId, lootId: 'arming_sword', amount: 1, unitPrice: 40, instance, soldAt: new Date() });
  // Levels in the Stash, the loadout, the equipped pieces and the buy-back ledger, next to a piece that has none.
  const legacy = character(legacyAccount, 'Legacy', {
    stash: [sword(0, 1, { element: 'FIRE', level: 3 }), sword(1, 2), gem(2, 3, 'GEM_ICE_GEM')],
    loadout: [armor(0, 4, { element: 'TOXIC', level: 4 }), gem(1, 5, 'GEM_FIRE_GEM')],
    preparedEquipment: { ...emptyEquipment(), armor: { lootId: 'placeholder_armor', instance: armor(0, 6, { element: 'LIGHTNING', level: 1 }).instance } },
    buyback: { sessionEpoch: 'town', entries: [buybackEntry('b1', sword(0, 7, { element: 'ICE', level: 2 }).instance)] } });
  const v7 = character(v7Account, 'Seven', { stash: [{ slot: 0, lootId: 'shield', amount: 1, instance: { instanceId: id(20), modifiers: { imbue: { element: 'TOXIC', level: 3 } } } }] }, 7);
  const reserved = character(reservedAccount, 'Reserved', { stash: [sword(0, 30)],
    pendingReservation: { reservationId: 'res-1', raidId: null, admittedAt: null, startedAt: null, items: [armor(0, 31, { element: 'FIRE', level: 2 })],
      preparedEquipment: emptyEquipment(), preparedAbilities: { slot1: '', slot2: '' } } });
  const clean = character(cleanAccount, 'Clean', { stash: [sword(0, 40, { element: 'ICE' }), sword(1, 41)] });
  const broken = character(brokenAccount, 'Broken', { stash: [sword(0, 50, { element: 'WIND', level: 3 })] });
  await characters.insertMany([legacy, v7, reserved, clean, broken]);
  const legacyResult = { _id: new mongoose.Types.ObjectId(), resultId: 'res-legacy', raidId: 'raid-1', accountId: String(legacyAccount), consumed: false, experienceGranted: 5,
    items: [{ lootId: 'arming_sword', amount: 1, modifiers: { gemSocketCount: 0, gems: [], imbue: { element: 'FIRE', level: 3 } } }, { lootId: 'RES_WITHERED_BONE', amount: 4 }],
    preparedEquipment: { ...emptyEquipment(), armor: { lootId: 'placeholder_armor', modifiers: { upgradeLevel: 0, imbue: { element: 'TOXIC', level: 2 } } } } };
  const cleanResult = { _id: new mongoose.Types.ObjectId(), resultId: 'res-clean', raidId: 'raid-2', accountId: String(cleanAccount), consumed: false, experienceGranted: 0,
    items: [{ lootId: 'arming_sword', amount: 1, modifiers: { gemSocketCount: 0, gems: [], imbue: { element: 'ICE' } } }], preparedEquipment: emptyEquipment() };
  await results.insertMany([legacyResult, cleanResult]);
  const uri = `mongodb://${mongoose.connection.host}:${mongoose.connection.port}/${mongoose.connection.name}`;
  const last = output => JSON.parse(output.trim().split('\n').at(-1));
  const records = output => output.trim().split('\n').map(line => JSON.parse(line)).filter(line => line.type !== 'summary');
  const snapshot = async () => ({
    characters: Object.fromEntries((await characters.find({}).toArray()).map(doc => [String(doc._id), doc])),
    results: Object.fromEntries((await results.find({}).toArray()).map(doc => [String(doc._id), doc]))
  });

  // Characterization: the stored level makes the profile invalid today (a Mongoose hydrate fails validation), the very reason for the migration.
  assert.ok((await Character.findOne({ _id: legacy._id })).validateSync(), 'a profile holding an imbuing level is invalid before the migration');
  assert.equal(validInventory((await characters.findOne({ _id: legacy._id })).inventory), false);

  // Without --apply nothing is written: the bare command and --dry-run are the same dry run.
  const before = await snapshot();
  for (const args of [[], ['--dry-run']]) {
    const dry = await cli(uri, args);
    assert.equal(dry.code, 1, 'the broken profile aborts the run, dry or applied'); assert.equal(dry.stderr, '');
    const summary = last(dry.stdout);
    assert.deepEqual([summary.dryRun, summary.scanned, summary.planned, summary.migrated, summary.unchanged, summary.aborted], [true, 5, 3, 0, 1, 1], args.join(' '));
    assert.deepEqual([summary.resultsPlanned, summary.resultsMigrated, summary.stripped], [1, 0, { characters: 6, results: 2 }], 'counts only');
    assert.deepEqual(await snapshot(), before, `a dry-run (${args.join(' ') || 'default'}) writes nothing`);
  }

  const applied = await cli(uri, ['--apply']);
  assert.equal(applied.code, 1, applied.stderr); assert.equal(applied.stderr, '');
  const summary = last(applied.stdout);
  assert.deepEqual([summary.dryRun, summary.scanned, summary.migrated, summary.unchanged, summary.aborted, summary.conflicts], [false, 5, 3, 1, 1, 0]);
  assert.deepEqual([summary.resultsMigrated, summary.resultsAborted, summary.stripped], [1, 0, { characters: 6, results: 2 }]);
  assert.equal(applied.stdout.includes('instanceId'), false, 'reports never print inventory data');
  assert.deepEqual(records(applied.stdout).filter(record => record.status === 'aborted').map(record => [record.characterId, record.reason, record.field]),
    [[String(broken._id), 'INVALID_IMBUE', 'stash']]);
  const after = await snapshot();
  // The expected document: a copy where every `imbue` lost its level (non-plain values such as ObjectId and Date are kept as they are).
  const stripped = value => {
    if (Array.isArray(value)) return value.map(stripped);
    if (value === null || typeof value !== 'object' || Object.getPrototypeOf(value) !== Object.prototype) return value;
    return Object.fromEntries(Object.entries(value).map(([key, inner]) => [key, key === 'imbue' ? { element: inner.element } : stripped(inner)]));
  };
  for (const doc of [legacy, v7, reserved]) {
    const original = before.characters[String(doc._id)];
    assert.deepEqual(after.characters[String(doc._id)], { ...stripped(original), revision: 8 }, 'only the imbuings and the revision change');
    assert.equal(after.characters[String(doc._id)].inventory.inventorySchemaVersion, original.inventory.inventorySchemaVersion, 'the schema version is untouched');
    assert.equal(validInventory(after.characters[String(doc._id)].inventory), true, `${doc.name} is valid again`);
    assert.equal((await Character.findOne({ _id: doc._id })).validateSync(), undefined, `${doc.name} loads without validation errors`);
    assert.equal(after.characters[String(doc._id)].inventory.currency, 1000, 'no refund');
  }
  assert.deepEqual(after.characters[String(legacy._id)].inventory.stash[0].instance.modifiers.imbue, { element: 'FIRE' });
  assert.deepEqual(after.characters[String(legacy._id)].inventory.preparedEquipment.armor.instance.modifiers.imbue, { element: 'LIGHTNING' });
  assert.deepEqual(after.characters[String(legacy._id)].inventory.buyback.entries[0].instance.modifiers.imbue, { element: 'ICE' });
  assert.deepEqual(after.characters[String(reserved._id)].inventory.pendingReservation.items[0].instance.modifiers.imbue, { element: 'FIRE' });
  assert.deepEqual(after.characters[String(clean._id)], before.characters[String(clean._id)], 'a profile without levels is not touched, not even its revision');
  assert.deepEqual(after.characters[String(broken._id)], before.characters[String(broken._id)], 'an unreadable imbuing is reported and never repaired');
  assert.deepEqual(after.results[String(legacyResult._id)].items[0].modifiers.imbue, { element: 'FIRE' });
  assert.deepEqual(after.results[String(legacyResult._id)].preparedEquipment.armor.modifiers.imbue, { element: 'TOXIC' });
  assert.deepEqual({ ...after.results[String(legacyResult._id)], items: undefined, preparedEquipment: undefined }, { ...before.results[String(legacyResult._id)], items: undefined, preparedEquipment: undefined },
    'nothing else of the result changes');
  assert.deepEqual(after.results[String(cleanResult._id)], before.results[String(cleanResult._id)]);

  // S7: the migrated profile keeps working through the real services. The piece keeps its element and its 180 ObjectValue, and replacing it
  // charges the fixed 350 Gold and a gem of the new element, leaving only the new element.
  const migratedSword = after.characters[String(legacy._id)].inventory.stash[0].instance;
  assert.equal(objectValue('arming_sword', migratedSword), 60 + 60 + 180, 'the migrated imbuing is worth the fixed 180');
  const replaced = await Inventory.imbueGem(legacyAccount, { transactionId: 'after-levels', expectedRevision: 8, pieceList: 'stash', pieceSlot: 0, instanceId: id(1),
    gem: { list: 'stash', slot: 2, lootId: 'GEM_ICE_GEM', instanceId: id(3) } });
  assert.deepEqual(replaced.imbue, { element: 'ICE' }); assert.deepEqual(replaced.replacedImbue, { element: 'FIRE' });
  assert.equal(replaced.currency, 650); assert.equal(replaced.revision, 9);
  const stored = await characters.findOne({ _id: legacy._id });
  assert.deepEqual(stored.inventory.stash.find(item => item.slot === 0).instance.modifiers, { gemSocketCount: 1, gems: [null], imbue: { element: 'ICE' } });
  assert.equal(stored.inventory.stash.some(item => item.lootId === 'GEM_ICE_GEM'), false, 'the gem is consumed');

  // A rerun writes nothing: the legacy ones are gone, the replaced piece is already level-less and the broken one stays aborted.
  const settled = await snapshot();
  const rerun = await cli(uri, ['--apply']);
  assert.equal(rerun.code, 1);
  const rerunSummary = last(rerun.stdout);
  assert.deepEqual([rerunSummary.migrated, rerunSummary.planned, rerunSummary.unchanged, rerunSummary.aborted, rerunSummary.resultsScanned, rerunSummary.resultsMigrated], [0, 0, 4, 1, 0, 0]);
  assert.deepEqual(await snapshot(), settled, 'a rerun changes neither data nor revision');

  // With the broken profile gone the run is clean and exits 0.
  await characters.deleteOne({ _id: broken._id });
  const clear = await cli(uri, ['--apply']);
  assert.equal(clear.code, 0); assert.equal(clear.stderr, '');

  const usage = 'Usage: node scripts/migrate_imbue_levels.js [--apply | --dry-run] [--help]\n';
  assert.deepEqual(await cli(uri, ['--invalid']), { code: 2, stdout: '', stderr: usage });
  assert.deepEqual(await cli(uri, ['--dry-run', '--apply']), { code: 2, stdout: '', stderr: usage }, 'the two modes are exclusive');
  const help = await cli(uri, ['--help']);
  assert.equal(help.code, 0); assert.match(help.stdout, /Dry-run is the default/);
});
