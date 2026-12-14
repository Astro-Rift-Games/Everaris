'use strict';
// Dev grant script (odd/tasks/dev-grant-tools.md S2-S10): writes test items/gold to a local Mongo character.
// Run: node --test tools/dev-grant/grant.test.js
const test = require('node:test');
const assert = require('node:assert/strict');
const path = require('node:path');

const backendDir = path.resolve(__dirname, '../../backend');
// Synthetic env so backend modules load without reading any real env file.
Object.assign(process.env, { NODE_ENV: 'test', PORT: '3999', MONGODB_URI: 'mongodb://127.0.0.1:27017/unused',
  JWT_SECRET: 'dev-grant-test-secret-not-used-anywhere-0123456789' });

const mongoose = require(require.resolve('mongoose', { paths: [backendDir] }));
const { startMemoryMongo } = require(path.join(backendDir, 'tests/support/memoryMongo'));
const Character = require(path.join(backendDir, 'src/models/Character'));
const Account = require(path.join(backendDir, 'src/models/Account'));
const { validInventory } = require(path.join(backendDir, 'src/services/ItemInstances'));
const { planUpgrade } = require(path.join(backendDir, 'src/services/ItemUpgrades'));
const { planFusion } = require(path.join(backendDir, 'src/services/GemOperations'));
const { GEM_CATALOG, GEM_FAMILIES } = require(path.join(backendDir, 'src/config/shopCatalog'));
const { EQUIPMENT_SLOTS } = require(path.join(backendDir, 'src/config/equipmentSlots'));
const { isLocalMongoUri, parseArgs, grant } = require('./grant');

const MATERIALS = ['RES_RUNE_FRAGMENT', 'RES_ETHER_DUST', 'RES_ATTUNEMENT_GEM', 'RES_BLACK_IRON', 'RES_TANNED_LEATHER', 'RES_ANCIENT_ARMOR'];
const stack = (slot, lootId, amount) => ({ slot, lootId, amount });

test('S7: only local MongoDB URIs are accepted', () => {
  for (const uri of ['mongodb://localhost:27017/grimhold', 'mongodb://127.0.0.1/grimhold', 'mongodb://[::1]:27017/x',
    'mongodb://user:pass@localhost:27017/x?authSource=admin']) assert.equal(isLocalMongoUri(uri), true, uri);
  for (const uri of ['mongodb+srv://cluster.mongodb.net/x', 'mongodb://db.example.com:27017/x', 'mongodb://localhost.evil.com/x',
    'mongodb://localhost:27017,remote:27017/x', '', undefined, 'not a uri']) assert.equal(isLocalMongoUri(uri), false, String(uri));
});

test('parseArgs reads user, preset, repeated items, gold and target', () => {
  assert.deepEqual(parseArgs(['--user', 'tester_a', '--preset', 'upgrade-gear', '--item', 'RES_RUNE_FRAGMENT:5', '--item', 'rapier:2', '--gold', '500']),
    { username: 'tester_a', preset: 'upgrade-gear', items: [{ lootId: 'RES_RUNE_FRAGMENT', amount: 5 }, { lootId: 'rapier', amount: 2 }], gold: 500, target: 'loadout' });
  assert.deepEqual(parseArgs(['--user', 'tester_a', '--preset', 'gems-all', '--target', 'stash']),
    { username: 'tester_a', preset: 'gems-all', items: [], gold: 0, target: 'stash' });
  assert.deepEqual(parseArgs(['--user', 'tester_a', '--preset', 'gems-elemental', '--target', 'loadout']),
    { username: 'tester_a', preset: 'gems-elemental', items: [], gold: 0, target: 'loadout' });
  assert.throws(() => parseArgs(['--user', 'tester_a', '--preset', 'gems-all', '--target', 'bank']),
    error => error.code === 'VALIDATION_FAILED');
  assert.throws(() => parseArgs(['--preset', 'upgrade-gear']), /--user/);
  assert.deepEqual(parseArgs(['--character', 'abcdefabcdefabcdefabcdef', '--gold', '1']),
    { characterId: 'abcdefabcdefabcdefabcdef', username: undefined, preset: undefined, items: [], gold: 1, target: 'loadout' });
  assert.throws(() => parseArgs(['--character', 'not-an-id', '--gold', '1']), /--character/);
  assert.throws(() => parseArgs(['--user', 'a', '--character', 'abcdefabcdefabcdefabcdef', '--gold', '1']), /either/);
  assert.throws(() => parseArgs(['--user', 'a', '--item', 'RES_RUNE_FRAGMENT']), /lootId:amount/);
  assert.throws(() => parseArgs(['--user', 'a', '--colour', 'red']), /Unknown option/);
});

test('grant against a real (in-memory) Mongo', async t => {
  const server = await startMemoryMongo();
  await mongoose.connect(server.getUri());
  t.after(async () => { await mongoose.connection.dropDatabase(); await mongoose.disconnect(); await server.stop(); });
  const account = await Account.create({ username: 'tester_a', passwordHash: 'x' });
  await Character.create({ accountId: account._id, name: 'Alpha' });
  const reset = async (loadout = [], version = 3) => Character.updateOne({ accountId: account._id }, { $set: {
    revision: 4, 'inventory.inventorySchemaVersion': version, 'inventory.currency': 100, 'inventory.pendingReservation': null,
    'inventory.loadout': loadout, 'inventory.stash': [],
    'inventory.preparedEquipment': Object.fromEntries(EQUIPMENT_SLOTS.map(slot => [slot, null])) } });
  const stored = async () => Character.findOne({ accountId: account._id }).lean();
  const unchanged = async (request, code) => {
    const before = await stored();
    await assert.rejects(grant(request), error => error.code === code);
    assert.deepEqual(await stored(), before);
  };

  await t.test('S3: upgrade-materials puts 20 of each material in the Inventory and bumps the revision', async () => {
    await reset();
    const result = await grant({ username: 'tester_a', preset: 'upgrade-materials' });
    assert.equal(result.revision, 5);
    const doc = await stored();
    for (const lootId of MATERIALS) assert.equal(doc.inventory.loadout.find(item => item.lootId === lootId)?.amount, 20, lootId);
    assert.equal(doc.inventory.stash.length, 0);
  });

  await t.test('S4: upgrade-gear issues instances in the requested states, usable by the upgrade rules', async () => {
    await reset([], 8);
    await grant({ username: 'tester_a', preset: 'upgrade-gear' });
    const doc = await stored();
    const loadout = doc.inventory.loadout;
    assert.equal(loadout.length, 13);
    for (const item of loadout) assert.match(item.instance.instanceId, /^[0-9a-f]{24}$/);
    const rapiers = loadout.filter(item => item.lootId === 'rapier').map(item => item.instance.modifiers);
    assert.ok(rapiers.some(m => !m.primary && m.gemSocketCount === 0), 'rapier without scaling');
    assert.ok(rapiers.some(m => m.primary?.grade === 'C'), 'rapier at C');
    assert.ok(rapiers.some(m => m.gemSocketCount === 1 && m.gems[0] === null), 'rapier with one empty socket');
    assert.ok(loadout.some(item => item.lootId === 'magic_wand'));
    const armor = loadout.filter(item => item.lootId === 'heavy_armor_breastplate');
    assert.deepEqual(armor.map(item => item.instance.modifiers?.upgradeLevel ?? 0).sort(), [0, 3]);
    const plusThree = armor.find(item => item.instance.modifiers?.upgradeLevel === 3);
    assert.throws(() => planUpgrade({ merchant: 'blacksmith', operation: 'armor_level', lootId: plusThree.lootId, instance: plusThree.instance }),
      error => error.errorCode === 'UPGRADE_LIMIT_REACHED');
    for (const expectedId of ['shield', 'heavy_armor_helmet', 'vitality_necklace', 'heavy_armor_gauntlets',
      'heavy_armor_leg_plate', 'army_ranger_armor', 'fire_mage_garb']) {
      assert.ok(loadout.some(item => item.lootId === expectedId), expectedId);
    }
    assert.ok(validInventory(doc.inventory), 'expanded upgrade-gear inventory is valid for v8');
  });

  await t.test('S8: the Editor can target the character of the running session by id', async () => {
    await reset();
    const { _id } = await Character.findOne({ accountId: account._id });
    const result = await grant({ characterId: _id.toString(), gold: 7 });
    assert.equal(result.currency, 107);
    await unchanged({ characterId: 'ffffffffffffffffffffffff', gold: 1 }, 'CHARACTER_NOT_FOUND');
  });

  await t.test('S5/S6: gold and free items (stacking, alias, one instance per equipment unit)', async () => {
    await reset([stack(0, 'RES_RUNE_FRAGMENT', 3)]);
    const result = await grant({ username: 'tester_a', items: [{ lootId: 'RES_RUNE_FRAGMENT', amount: 7 }, { lootId: 'wand', amount: 2 }], gold: 5000 });
    assert.equal(result.currency, 5100);
    const loadout = (await stored()).inventory.loadout;
    assert.equal(loadout.find(item => item.lootId === 'RES_RUNE_FRAGMENT').amount, 10);
    assert.equal(loadout.filter(item => item.lootId === 'magic_wand').length, 2);
  });

  await t.test('S6/S10: invalid requests change nothing', async () => {
    await reset();
    await unchanged({ username: 'tester_a' }, 'VALIDATION_FAILED');
    await unchanged({ username: 'tester_a', preset: '__proto__' }, 'VALIDATION_FAILED');
    await unchanged({ username: 'tester_a', items: [{ lootId: 'NOT_A_REAL_ITEM', amount: 1 }] }, 'VALIDATION_FAILED');
    await unchanged({ username: 'tester_a', items: [{ lootId: 'RES_RUNE_FRAGMENT', amount: 1000 }] }, 'VALIDATION_FAILED');
    await unchanged({ username: 'tester_a', items: [{ lootId: 'RES_RUNE_FRAGMENT', amount: 0 }] }, 'VALIDATION_FAILED');
    await unchanged({ username: 'tester_a', gold: 100001 }, 'VALIDATION_FAILED');
    await unchanged({ username: 'tester_a', items: Array.from({ length: 51 }, () => ({ lootId: 'RES_ETHER_DUST', amount: 1 })) }, 'VALIDATION_FAILED');
    await unchanged({ username: 'nobody', gold: 1 }, 'ACCOUNT_NOT_FOUND');
  });

  await t.test('S9: a grant that does not fit fails whole with INVENTORY_FULL', async () => {
    // 27 of 30 slots used; the 6 gear instances need 6 free slots.
    await reset(Array.from({ length: 27 }, (_, slot) => stack(slot, ['RES_BLACK_IRON', 'RES_TANNED_LEATHER', 'RES_ANCIENT_ARMOR'][slot % 3], 1)));
    await unchanged({ username: 'tester_a', preset: 'upgrade-gear' }, 'INVENTORY_FULL');
  });

  for (const version of [4, 5, 6, 7, 8]) {
    await t.test(`schema v${version}: equipment and gems are granted as instances of that schema`, async () => {
      await reset([], version);
      const result = await grant({ username: 'tester_a', preset: 'upgrade-gear',
        items: [{ lootId: 'GEM_FIRE_GEM', amount: 2 }, { lootId: 'RES_RUNE_FRAGMENT', amount: 3 }], gold: 10 });
      assert.equal(result.revision, 5);
      const doc = await stored();
      assert.equal(doc.inventory.inventorySchemaVersion, version);
      const gems = doc.inventory.loadout.filter(item => item.lootId === 'GEM_FIRE_GEM');
      assert.equal(gems.length, 2, 'each gem is its own entry');
      for (const gem of gems) {
        assert.equal(gem.amount, 1);
        assert.match(gem.instance.instanceId, /^[0-9a-f]{24}$/);
        assert.equal(gem.instance.origin, 'town');
        if (version >= 8) assert.equal(gem.instance.traceability?.origin, 'town');
      }
      assert.notEqual(gems[0].instance.instanceId, gems[1].instance.instanceId);
      const runeFragment = doc.inventory.loadout.find(item => item.lootId === 'RES_RUNE_FRAGMENT');
      assert.equal(runeFragment.amount, 3);
      if (version === 7) assert.equal(runeFragment.origin, 'town');
      if (version >= 8) assert.equal(runeFragment.lots?.[0]?.amount, 3);
      const rapiers = doc.inventory.loadout.filter(item => item.lootId === 'rapier');
      assert.equal(rapiers.length, 3);
      for (const rapier of rapiers) assert.match(rapier.instance.instanceId, /^[0-9a-f]{24}$/);
      assert.ok(rapiers.some(item => item.instance.modifiers.gemSocketCount === 1 && item.instance.modifiers.gems[0] === null));
      assert.ok(validInventory(doc.inventory), 'the written inventory is valid for its schema');
    });
  }

  await t.test('stash target: grants all 43 gems to stash, rejects loadout overflow and invalid target', async () => {
    await reset([], 8);
    await grant({ username: 'tester_a', preset: 'gems-all', target: 'stash' });
    const doc = await stored();
    assert.equal(doc.inventory.loadout.length, 0);
    assert.equal(doc.inventory.stash.length, Object.keys(GEM_CATALOG).length);
    for (const lootId of Object.keys(GEM_CATALOG)) {
      assert.ok(doc.inventory.stash.some(item => item.lootId === lootId), lootId);
    }
    assert.ok(validInventory(doc.inventory), 'stash gems inventory is valid for v8');

    await reset([], 8);
    await unchanged({ username: 'tester_a', preset: 'gems-all', target: 'loadout' }, 'INVENTORY_FULL');
    await unchanged({ username: 'tester_a', preset: 'gems-elemental', target: 'bank' }, 'VALIDATION_FAILED');
  });

  await t.test('gem presets grant elemental, special, conventional by size and fusion packs on v8', async () => {
    await reset([], 8);
    await grant({ username: 'tester_a', preset: 'gems-elemental' });
    let doc = await stored();
    assert.deepEqual(doc.inventory.loadout.map(i => i.lootId).sort(),
      ['GEM_FIRE_GEM', 'GEM_ICE_GEM', 'GEM_LIGHTNING_GEM', 'GEM_TOXIC_GEM'].sort());
    assert.ok(validInventory(doc.inventory));

    await reset([], 8);
    await grant({ username: 'tester_a', preset: 'gems-special' });
    doc = await stored();
    assert.deepEqual(doc.inventory.loadout.map(i => i.lootId).sort(),
      ['GEM_STABILITY_GEM', 'GEM_HEALING_GEM', 'GEM_RECOVERY_GEM'].sort());
    assert.ok(validInventory(doc.inventory));

    for (const [preset, size] of [
      ['gems-conventional-fragment', 'FRAGMENT'],
      ['gems-conventional-shard', 'SHARD'],
      ['gems-conventional-gem', 'GEM'],
      ['gems-conventional-perfect', 'PERFECT']
    ]) {
      await reset([], 8);
      await grant({ username: 'tester_a', preset });
      doc = await stored();
      const expected = GEM_FAMILIES.conventional.map(type => `GEM_${type}_${size}`).sort();
      assert.deepEqual(doc.inventory.loadout.map(i => i.lootId).sort(), expected, preset);
      assert.ok(validInventory(doc.inventory), preset);
    }

    await reset([], 8);
    await grant({ username: 'tester_a', preset: 'gems-fusion' });
    doc = await stored();
    assert.equal(doc.inventory.loadout.length, 9);
    const fragments = doc.inventory.loadout.filter(item => item.lootId === 'GEM_SWIFTNESS_FRAGMENT');
    const shards = doc.inventory.loadout.filter(item => item.lootId === 'GEM_SWIFTNESS_SHARD');
    const gems = doc.inventory.loadout.filter(item => item.lootId === 'GEM_SWIFTNESS_GEM');
    assert.equal(fragments.length, 3);
    assert.equal(shards.length, 3);
    assert.equal(gems.length, 3);
    const fusionPlan = planFusion(fragments, () => 0.5, { version: 8 });
    assert.equal(fusionPlan.output.lootId, 'GEM_SWIFTNESS_SHARD');
    assert.ok(validInventory(doc.inventory));
  });

  await t.test('schema v3: a gem is still a stackable entry without an instance (regression)', async () => {
    await reset([], 3);
    await grant({ username: 'tester_a', items: [{ lootId: 'GEM_FIRE_GEM', amount: 2 }] });
    const loadout = (await stored()).inventory.loadout;
    assert.equal(loadout.length, 1);
    assert.equal(loadout[0].amount, 2);
    assert.equal(loadout[0].instance, undefined);
  });

  await t.test('unmigrated (1, 2) and unknown (9) schemas are refused without mutation', async () => {
    for (const version of [1, 2, 9]) {
      await reset([], version);
      await unchanged({ username: 'tester_a', gold: 1 }, 'INVENTORY_MIGRATION_REQUIRED');
    }
  });

  await t.test('pending reservation, v2 inventory and gold overflow are refused without mutation', async () => {
    await reset();
    await Character.updateOne({ accountId: account._id }, { $set: { 'inventory.pendingReservation': { items: [], reservationId: 'r' } } });
    await unchanged({ username: 'tester_a', gold: 1 }, 'RESERVATION_PENDING');
    await reset();
    await Character.updateOne({ accountId: account._id }, { $set: { 'inventory.inventorySchemaVersion': 2 } });
    await unchanged({ username: 'tester_a', gold: 1 }, 'INVENTORY_MIGRATION_REQUIRED');
    await reset();
    await Character.updateOne({ accountId: account._id }, { $set: { 'inventory.currency': Number.MAX_SAFE_INTEGER } });
    await unchanged({ username: 'tester_a', gold: 1 }, 'INTEGER_OVERFLOW');
  });
});
