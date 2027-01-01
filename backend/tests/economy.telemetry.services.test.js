'use strict';

// TASK-305 T3: confirmed NPC upgrades and respec emit one telemetry event; replays and rejections emit none.
const test = require('node:test');
const assert = require('node:assert/strict');
const mongoose = require('mongoose');
const { MongoMemoryServer } = require('mongodb-memory-server');
const Character = require('../src/models/Character');
const Account = require('../src/models/Account');
const EconomyTelemetryEvent = require('../src/models/EconomyTelemetryEvent');
const EconomyTelemetry = require('../src/services/EconomyTelemetry');
const InventoryService = require('../src/services/InventoryService');
const ProgressionService = require('../src/services/ProgressionService');
const { RESPEC_GOLD_COST } = require('../src/config/respecConfig');

let mongod;

test.before(async () => {
  mongod = await MongoMemoryServer.create();
  await mongoose.connect(mongod.getUri());
});

test.after(async () => {
  await mongoose.disconnect();
  await mongod.stop();
});

test.beforeEach(async () => {
  await Promise.all([Character.deleteMany({}), Account.deleteMany({}), EconomyTelemetryEvent.deleteMany({})]);
});

const SWORD_ID = '111111111111111111111111';
const ARMOR_ID = '222222222222222222222222';
const SWORD = { slot: 0, lootId: 'arming_sword', amount: 1,
  instance: { instanceId: SWORD_ID, modifiers: { gemSocketCount: 0, gems: [] } } };
const BREASTPLATE = { slot: 1, lootId: 'heavy_armor_breastplate', amount: 1, instance: { instanceId: ARMOR_ID } };
const EMPTY_EQUIPMENT = Object.fromEntries(['helmet', 'chest', 'gloves', 'boots', 'weaponSlot1', 'weaponSlot2', 'shield'].map(s => [s, null]));
const DEFAULT_MATERIALS = { RES_RUNE_FRAGMENT: 5, RES_BLACK_IRON: 5, RES_ATTUNEMENT_GEM: 2 };

async function createCharacter({ currency = 1000, materials = DEFAULT_MATERIALS, attributes, schema = 3, pieces = [] } = {}) {
  const account = await Account.create({ username: `user_${Math.random().toString(36).slice(2, 10)}`, passwordHash: 'hash' });
  const materialItems = Object.entries(materials).map(([lootId, amount], index) => ({ slot: 2 + index, lootId, amount }));
  const character = await Character.create({
    accountId: account._id, name: 'Tabor', revision: 1,
    ...(attributes ? { characterAttributes: attributes } : {}),
    inventory: {
      inventorySchemaVersion: schema, currency, stash: [], preparedEquipment: EMPTY_EQUIPMENT,
      loadout: [SWORD, BREASTPLATE, ...materialItems, ...pieces]
    }
  });
  return { accountId: account._id, characterId: String(character._id) };
}

async function events() {
  await EconomyTelemetry.flush();
  return EconomyTelemetryEvent.find({}).sort({ occurredAt: 1 }).lean();
}

const goldOf = event => event.gold.map(({ direction, category, amount }) => ({ direction, category, amount }));
const weaponTicket = (overrides = {}) => ({ transactionId: 'tx-up', expectedRevision: 1, merchant: 'blacksmith',
  operation: 'primary_scaling', instanceId: SWORD_ID, location: 'loadout', slot: 0, ...overrides });
const armorTicket = (overrides = {}) => weaponTicket({ transactionId: 'tx-armor', operation: 'armor_level',
  instanceId: ARMOR_ID, slot: 1, ...overrides });

async function assertUnchanged(accountId, revision, currency) {
  const character = await Character.findOne({ accountId }).lean();
  assert.equal(character.revision, revision);
  assert.equal(character.inventory.currency, currency);
  assert.deepEqual(await events(), []);
}

test('a confirmed weapon upgrade emits one weapon_upgrade event with materials and level', async () => {
  const { accountId, characterId } = await createCharacter();
  await InventoryService.upgradeItem(accountId, weaponTicket());

  const [event, ...rest] = await events();
  assert.equal(rest.length, 0);
  assert.equal(event.characterId, characterId);
  assert.equal(event.operation, 'upgrade');
  assert.deepEqual(goldOf(event), [{ direction: 'spent', category: 'weapon_upgrade', amount: 60 }]);
  assert.equal(event.goldSpent, 60);
  assert.equal(event.balanceAfter, 940);
  const { objectValueAfter, ...details } = event.details;
  assert.deepEqual(details, { merchant: 'blacksmith', upgradeOperation: 'primary_scaling', lootId: 'arming_sword',
    levelAfter: 'E', materials: { RES_RUNE_FRAGMENT: 2 } });
  assert.equal(Number.isSafeInteger(objectValueAfter) && objectValueAfter > 0, true);
  assert.equal(JSON.stringify(event).includes(String(accountId)), false, 'account id must never be stored');
});

test('a first_socket alias upgrade records socket_unlock for 100 Gold with the socket count as level', async () => {
  const { accountId } = await createCharacter();
  await assert.rejects(InventoryService.upgradeItem(accountId, weaponTicket({ merchant: 'arcanist', operation: 'first_socket' })),
    { errorCode: 'UPGRADE_WRONG_MERCHANT' });
  assert.deepEqual(await events(), []);

  await InventoryService.upgradeItem(accountId, weaponTicket({ transactionId: 'tx-socket', operation: 'first_socket' }));
  const [event, ...rest] = await events();
  assert.equal(rest.length, 0);
  assert.equal(event.gold[0].category, 'socket_unlock');
  assert.equal(event.details.upgradeOperation, 'first_socket');
  assert.equal(event.details.levelAfter, 1);
  assert.deepEqual(goldOf(event), [{ direction: 'spent', category: 'socket_unlock', amount: 100 }]);
});

// TASK-402 (Doc 22 section 10): an unlocked socket has its own Gold sink on every piece, apart from scaling and armor;
// the level reached is the socket count.
test('an unlock_socket upgrade records the socket_unlock sink with the new socket count as level', async () => {
  const SHIELD_ID = '333333333333333333333333';
  const { accountId } = await createCharacter({ schema: 5, pieces: [{ slot: 10, lootId: 'shield', amount: 1, instance: { instanceId: SHIELD_ID } }] });
  const ticket = overrides => weaponTicket({ operation: 'unlock_socket', ...overrides });
  await InventoryService.upgradeItem(accountId, ticket({ transactionId: 'tx-1', expectedRevision: 1 }));
  await InventoryService.upgradeItem(accountId, ticket({ transactionId: 'tx-2', expectedRevision: 2 }));
  await InventoryService.upgradeItem(accountId, ticket({ transactionId: 'tx-3', expectedRevision: 3, instanceId: SHIELD_ID, slot: 10 }));
  await InventoryService.upgradeItem(accountId, ticket({ transactionId: 'tx-4', expectedRevision: 4, instanceId: ARMOR_ID, slot: 1 }));

  const recorded = (await events()).map(event => ({ category: event.gold[0].category, amount: event.gold[0].amount,
    lootId: event.details.lootId, upgradeOperation: event.details.upgradeOperation, levelAfter: event.details.levelAfter }));
  assert.deepEqual(recorded, [
    { category: 'socket_unlock', amount: 100, lootId: 'arming_sword', upgradeOperation: 'unlock_socket', levelAfter: 1 },
    { category: 'socket_unlock', amount: 250, lootId: 'arming_sword', upgradeOperation: 'unlock_socket', levelAfter: 2 },
    { category: 'socket_unlock', amount: 100, lootId: 'shield', upgradeOperation: 'unlock_socket', levelAfter: 1 },
    { category: 'socket_unlock', amount: 100, lootId: 'heavy_armor_breastplate', upgradeOperation: 'unlock_socket', levelAfter: 1 }
  ]);
});

test('a confirmed armor upgrade emits armor_upgrade with the new upgrade level', async () => {
  const { accountId } = await createCharacter();
  await InventoryService.upgradeItem(accountId, armorTicket());

  const [event, ...rest] = await events();
  assert.equal(rest.length, 0);
  assert.equal(event.operation, 'upgrade');
  assert.deepEqual(goldOf(event), [{ direction: 'spent', category: 'armor_upgrade', amount: 40 }]);
  assert.equal(event.balanceAfter, 960);
  assert.equal(event.details.upgradeOperation, 'armor_level');
  assert.equal(event.details.lootId, 'heavy_armor_breastplate');
  assert.equal(event.details.levelAfter, 1);
  assert.deepEqual(event.details.materials, { RES_BLACK_IRON: 2 });
});

test('replaying the same upgrade transactionId does not emit again', async () => {
  const { accountId } = await createCharacter();
  await InventoryService.upgradeItem(accountId, weaponTicket());
  const replay = await InventoryService.upgradeItem(accountId, weaponTicket());

  assert.equal(replay.alreadySecured, true);
  assert.equal((await events()).length, 1);
});

test('a concurrent duplicate upgrade request emits exactly one event', async () => {
  const { accountId } = await createCharacter();
  const results = await Promise.allSettled([
    InventoryService.upgradeItem(accountId, weaponTicket()),
    InventoryService.upgradeItem(accountId, weaponTicket())
  ]);

  assert.equal(results.every(result => result.status === 'fulfilled'), true);
  assert.equal((await events()).length, 1);
});

test('rejected upgrades emit nothing and leave currency and revision unchanged', async (t) => {
  await t.test('INSUFFICIENT_FUNDS', async () => {
    const { accountId } = await createCharacter({ currency: 10 });
    await assert.rejects(InventoryService.upgradeItem(accountId, weaponTicket()), { errorCode: 'INSUFFICIENT_FUNDS' });
    await assertUnchanged(accountId, 1, 10);
  });
  await t.test('INSUFFICIENT_MATERIALS', async () => {
    const { accountId } = await createCharacter({ materials: { RES_RUNE_FRAGMENT: 1 } });
    await assert.rejects(InventoryService.upgradeItem(accountId, weaponTicket()), { errorCode: 'INSUFFICIENT_MATERIALS' });
    await assertUnchanged(accountId, 1, 1000);
  });
  await t.test('REVISION_CONFLICT', async () => {
    const { accountId } = await createCharacter();
    await assert.rejects(InventoryService.upgradeItem(accountId, weaponTicket({ expectedRevision: 7 })), { errorCode: 'REVISION_CONFLICT' });
    await assertUnchanged(accountId, 1, 1000);
  });
});

test('a confirmed respec emits one respec event with the configured cost', async () => {
  const { accountId, characterId } = await createCharacter();
  await ProgressionService.respec(accountId, { transactionId: 'tx-respec', expectedRevision: 1 });

  const [event, ...rest] = await events();
  assert.equal(rest.length, 0);
  assert.equal(event.characterId, characterId);
  assert.equal(event.operation, 'respec');
  assert.deepEqual(goldOf(event), [{ direction: 'spent', category: 'respec', amount: RESPEC_GOLD_COST }]);
  assert.equal(event.balanceAfter, 1000 - RESPEC_GOLD_COST);
  assert.deepEqual(event.details, { pointsReturned: 30 });
});

test('replaying a respec transactionId does not emit again', async () => {
  const { accountId } = await createCharacter();
  await ProgressionService.respec(accountId, { transactionId: 'tx-respec', expectedRevision: 1 });
  const replay = await ProgressionService.respec(accountId, { transactionId: 'tx-respec', expectedRevision: 1 });

  assert.equal(replay.alreadySecured, true);
  assert.equal((await events()).length, 1);
});

// TASK-347: the Arcanist fusion Gold is a sink of its own, booked once per committed fusion.
const FUSE_IDS = ['1', '2', '3'].map(n => 'a'.repeat(23) + n);
const fusionGems = (lootId = 'GEM_SWIFTNESS_SHARD') => FUSE_IDS.map((instanceId, index) => ({ slot: 10 + index, lootId, amount: 1, instance: { instanceId, origin: 'dungeon' } }));
const fuseTicket = (lootId = 'GEM_SWIFTNESS_SHARD', overrides = {}) => ({ transactionId: 'tx-fuse', expectedRevision: 1,
  gems: fusionGems(lootId).map(({ slot, lootId: gemLootId, instance }) => ({ list: 'loadout', slot, lootId: gemLootId, instanceId: instance.instanceId })), ...overrides });
const fixedRoll = () => 0.5;

test('a confirmed gem fusion emits one gem_fusion event with the Gold spent and the sizes', async () => {
  const { accountId, characterId } = await createCharacter({ schema: 5, pieces: fusionGems() });
  const response = await InventoryService.fuseGems(accountId, fuseTicket(), { rng: fixedRoll });
  assert.equal(response.goldSpent, 150);

  const [event, ...rest] = await events();
  assert.equal(rest.length, 0);
  assert.equal(event.characterId, characterId);
  assert.equal(event.operation, 'gem_fusion');
  assert.deepEqual(goldOf(event), [{ direction: 'spent', category: 'gem_fusion', amount: 150 }]);
  assert.equal(event.goldSpent, 150); assert.equal(event.goldGenerated, 0); assert.equal(event.netGold, -150);
  assert.equal(event.balanceAfter, 850);
  assert.deepEqual(event.details, { merchant: 'arcanist', inputLootId: 'GEM_SWIFTNESS_SHARD', outputLootId: 'GEM_SWIFTNESS_GEM', gemsConsumed: 3 });
});

test('replaying the same fusion transactionId does not emit again', async () => {
  const { accountId } = await createCharacter({ schema: 5, pieces: fusionGems() });
  await InventoryService.fuseGems(accountId, fuseTicket(), { rng: fixedRoll });
  const replay = await InventoryService.fuseGems(accountId, fuseTicket(), { rng: fixedRoll });
  assert.equal(replay.alreadySecured, true);
  assert.equal((await events()).length, 1);
});

test('rejected fusions emit nothing and leave currency and revision unchanged', async (t) => {
  await t.test('INSUFFICIENT_FUNDS', async () => {
    const { accountId } = await createCharacter({ schema: 5, currency: 149, pieces: fusionGems() });
    await assert.rejects(InventoryService.fuseGems(accountId, fuseTicket()), { errorCode: 'INSUFFICIENT_FUNDS' });
    await assertUnchanged(accountId, 1, 149);
  });
  await t.test('GEM_FUSION_MAX_SIZE', async () => {
    const { accountId } = await createCharacter({ schema: 5, pieces: fusionGems('GEM_SWIFTNESS_PERFECT') });
    await assert.rejects(InventoryService.fuseGems(accountId, fuseTicket('GEM_SWIFTNESS_PERFECT')), { errorCode: 'GEM_FUSION_MAX_SIZE' });
    await assertUnchanged(accountId, 1, 1000);
  });
});

// TASK-348: the Blacksmith imbuing Gold is a sink of its own (append-only enums), booked once per committed imbuing.
const IMBUE_GEM_ID = 'a'.repeat(23) + '9';
const IMBUED_SWORD_ID = '333333333333333333333333';
const imbueGem = (lootId = 'GEM_ICE_GEM') => ({ slot: 10, lootId, amount: 1, instance: { instanceId: IMBUE_GEM_ID, origin: 'dungeon' } });
const imbueTicket = (overrides = {}) => ({ transactionId: 'tx-imbue', expectedRevision: 1, pieceList: 'loadout', pieceSlot: 0, instanceId: SWORD_ID,
  gem: { list: 'loadout', slot: 10, lootId: 'GEM_ICE_GEM', instanceId: IMBUE_GEM_ID }, ...overrides });

test('the gem gold sinks and operations are appended to the telemetry enums without changing the existing ones', () => {
  assert.deepEqual([...EconomyTelemetryEvent.GOLD_SINKS], ['purchase', 'buyback', 'weapon_upgrade', 'armor_upgrade', 'respec', 'gem_fusion', 'gem_imbue', 'socket_unlock']);
  assert.deepEqual([...EconomyTelemetryEvent.OPERATIONS], ['sell', 'buy', 'buyback', 'trade', 'upgrade', 'respec', 'mission_reward', 'raid_close', 'capacity_block',
    'transport_block', 'gem_fusion', 'gem_imbue', 'gem_extract', 'gem_remove', 'gem_install']);
});

test('a confirmed imbuing emits one gem_imbue event with the Gold spent and what was imbued', async () => {
  const { accountId, characterId } = await createCharacter({ schema: 6, pieces: [imbueGem()] });
  const response = await InventoryService.imbueGem(accountId, imbueTicket());
  assert.equal(response.goldSpent, 350);

  const [event, ...rest] = await events();
  assert.equal(rest.length, 0);
  assert.equal(event.characterId, characterId);
  assert.equal(event.operation, 'gem_imbue');
  assert.deepEqual(goldOf(event), [{ direction: 'spent', category: 'gem_imbue', amount: 350 }]);
  assert.equal(event.goldSpent, 350); assert.equal(event.goldGenerated, 0); assert.equal(event.netGold, -350);
  assert.equal(event.balanceAfter, 650);
  assert.deepEqual(event.details, { gemLootId: 'GEM_ICE_GEM', pieceLootId: 'arming_sword', element: 'ICE', replaced: false, merchant: 'blacksmith', gemsConsumed: 1 });
});

test('replacing an imbuing is booked as replaced, and replaying the same imbuing transactionId does not emit again', async () => {
  const imbued = { slot: 20, lootId: 'arming_sword', amount: 1,
    instance: { instanceId: IMBUED_SWORD_ID, modifiers: { gemSocketCount: 0, gems: [], imbue: { element: 'FIRE' } } } };
  const { accountId } = await createCharacter({ schema: 6, pieces: [imbueGem('GEM_TOXIC_GEM'), imbued] });
  const ticket = imbueTicket({ instanceId: IMBUED_SWORD_ID, pieceSlot: 20, gem: { list: 'loadout', slot: 10, lootId: 'GEM_TOXIC_GEM', instanceId: IMBUE_GEM_ID } });
  const first = await InventoryService.imbueGem(accountId, ticket);
  assert.deepEqual(first.replacedImbue, { element: 'FIRE' });
  const replay = await InventoryService.imbueGem(accountId, ticket);
  assert.equal(replay.alreadySecured, true);

  const [event, ...rest] = await events();
  assert.equal(rest.length, 0);
  assert.deepEqual(event.details, { gemLootId: 'GEM_TOXIC_GEM', pieceLootId: 'arming_sword', element: 'TOXIC', replaced: true, merchant: 'blacksmith', gemsConsumed: 1 });
  assert.deepEqual(goldOf(event), [{ direction: 'spent', category: 'gem_imbue', amount: 350 }]);
});

test('rejected imbuings emit nothing and leave currency and revision unchanged', async (t) => {
  await t.test('INSUFFICIENT_FUNDS', async () => {
    const { accountId } = await createCharacter({ schema: 6, currency: 349, pieces: [imbueGem()] });
    await assert.rejects(InventoryService.imbueGem(accountId, imbueTicket()), { errorCode: 'INSUFFICIENT_FUNDS' });
    await assertUnchanged(accountId, 1, 349);
  });
  await t.test('GEM_NOT_ELEMENTAL', async () => {
    const { accountId } = await createCharacter({ schema: 6, pieces: [imbueGem('GEM_SWIFTNESS_SHARD')] });
    await assert.rejects(InventoryService.imbueGem(accountId, imbueTicket({ gem: { list: 'loadout', slot: 10, lootId: 'GEM_SWIFTNESS_SHARD', instanceId: IMBUE_GEM_ID } })),
      { errorCode: 'GEM_NOT_ELEMENTAL' });
    await assertUnchanged(accountId, 1, 1000);
  });
  await t.test('IMBUE_PIECE_NOT_ELIGIBLE', async () => {
    // Training weapons stay out; magic weapons are imbuable since TASK-363.
    const trainingSword = { slot: 20, lootId: 'training_short_sword', amount: 1, instance: { instanceId: IMBUED_SWORD_ID } };
    const { accountId } = await createCharacter({ schema: 6, pieces: [imbueGem(), trainingSword] });
    await assert.rejects(InventoryService.imbueGem(accountId, imbueTicket({ instanceId: IMBUED_SWORD_ID, pieceSlot: 20 })), { errorCode: 'IMBUE_PIECE_NOT_ELIGIBLE' });
    await assertUnchanged(accountId, 1, 1000);
  });
  await t.test('INVENTORY_MIGRATION_REQUIRED before schema 6', async () => {
    const { accountId } = await createCharacter({ schema: 5, pieces: [imbueGem()] });
    await assert.rejects(InventoryService.imbueGem(accountId, imbueTicket()), { errorCode: 'INVENTORY_MIGRATION_REQUIRED' });
    await assertUnchanged(accountId, 1, 1000);
  });
});

test('rejected respecs emit nothing and leave currency and revision unchanged', async (t) => {
  await t.test('NO_ASSIGNED_POINTS', async () => {
    const zero = { vitality: 0, resistance: 0, strength: 0, dexterity: 0, intelligence: 0, luck: 0, availablePoints: 3 };
    const { accountId } = await createCharacter({ attributes: zero });
    await assert.rejects(ProgressionService.respec(accountId, { transactionId: 'tx-r', expectedRevision: 1 }), { errorCode: 'NO_ASSIGNED_POINTS' });
    await assertUnchanged(accountId, 1, 1000);
  });
  await t.test('INSUFFICIENT_FUNDS', async () => {
    const { accountId } = await createCharacter({ currency: RESPEC_GOLD_COST - 1 });
    await assert.rejects(ProgressionService.respec(accountId, { transactionId: 'tx-r', expectedRevision: 1 }), { errorCode: 'INSUFFICIENT_FUNDS' });
    await assertUnchanged(accountId, 1, RESPEC_GOLD_COST - 1);
  });
});
