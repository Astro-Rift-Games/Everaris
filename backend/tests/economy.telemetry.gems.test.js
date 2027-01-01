'use strict';

// TASK-402: every gem operation, gem or material sale and Raid loss records its own metric, and the metrics aggregate exactly.
const test = require('node:test');
const assert = require('node:assert/strict');
const mongoose = require('mongoose');
const { MongoMemoryServer } = require('mongodb-memory-server');
const Character = require('../src/models/Character');
const Account = require('../src/models/Account');
const EconomyTelemetryEvent = require('../src/models/EconomyTelemetryEvent');
const EconomyTelemetry = require('../src/services/EconomyTelemetry');
const InventoryService = require('../src/services/InventoryService');
const { gemEconomyMetrics } = require('../src/services/EconomyTelemetryMetrics');
const { getWeeklyRotation } = require('../src/services/CommerceRotationService');
const { UPGRADE_MATERIAL_IDS, objectValue } = require('../src/services/ItemUpgrades');
const { GEM_CATALOG, getSellOffer } = require('../src/config/shopCatalog');

const FIXED_NOW = Date.parse('2026-11-18T10:00:00Z');
const DEMAND_IDS = getWeeklyRotation(FIXED_NOW).demandItems.map(item => item.lootId || item);
const MATERIAL_ID = UPGRADE_MATERIAL_IDS?.find(id => !DEMAND_IDS.includes(id));

let mongod;
test.before(async () => {
  mongod = await MongoMemoryServer.create();
  await mongoose.connect(mongod.getUri());
});
test.after(async () => {
  await mongoose.disconnect();
  await mongod.stop();
});
test.beforeEach(async t => {
  t.mock.timers.enable({ apis: ['Date'], now: FIXED_NOW });
  await Promise.all([Character.deleteMany({}), Account.deleteMany({}), EconomyTelemetryEvent.deleteMany({})]);
});

const id = (prefix, n = 0) => prefix.repeat(23) + n;
const SWORD_ID = id('1');
const ARMOR_ID = id('2');
const gemOf = (lootId, n) => ({ instanceId: id('a', n), lootId, origin: 'dungeon' });
const INSTALLED = [gemOf('GEM_SWIFTNESS_SHARD', 1), gemOf('GEM_MANA_GEM', 2)];
const INSTALLED_VALUE = GEM_CATALOG.GEM_SWIFTNESS_SHARD.objectValue + GEM_CATALOG.GEM_MANA_GEM.objectValue;
const sword = (gems = INSTALLED) => ({ slot: 0, lootId: 'arming_sword', amount: 1,
  instance: { instanceId: SWORD_ID, modifiers: { gemSocketCount: gems.length, gems } } });
const BARE_SWORD_VALUE = objectValue('arming_sword', { modifiers: { gemSocketCount: 2, gems: [null, null] } });
const looseGem = (slot, lootId, n) => ({ slot, lootId, amount: 1, instance: { instanceId: id('b', n), origin: 'dungeon' } });

async function createCharacter({ loadout = [sword()], equipment = {}, currency = 1000, ...inventory } = {}) {
  const account = await Account.create({ username: `user_${Math.random().toString(36).slice(2, 10)}`, passwordHash: 'hash' });
  await Character.create({
    accountId: account._id, name: 'Tabor', revision: 1,
    inventory: {
      inventorySchemaVersion: 6, currency, stash: [], loadout,
      preparedEquipment: { helmet: null, armor: null, gloves: null, boots: null, weaponSlot1: null, weaponSlot2: null, shield: null, ...equipment },
      ...inventory
    }
  });
  return account._id;
}

async function events() {
  await EconomyTelemetry.flush();
  return EconomyTelemetryEvent.find({}).sort({ _id: 1 }).lean();
}

const goldOf = event => event.gold.map(({ direction, category, offerType, amount }) => ({ direction, category, ...(offerType ? { offerType } : {}), amount }));
const pieceTicket = (overrides = {}) => ({ transactionId: 'tx-piece', expectedRevision: 1, pieceList: 'loadout', pieceSlot: 0, instanceId: SWORD_ID, ...overrides });
const INSTALL_LOADOUT = () => [sword([null]), looseGem(5, 'GEM_SWIFTNESS_SHARD', 1)];
const installTicket = (overrides = {}) => ({ transactionId: 'tx-install', expectedRevision: 1, weaponList: 'loadout', weaponSlot: 0, instanceId: SWORD_ID,
  gemList: 'loadout', gemSlot: 5, gemLootId: 'GEM_SWIFTNESS_SHARD', gemInstanceId: id('b', 1), ...overrides });

const OPERATIONS = {
  gem_extract: {
    loadout: () => [sword()], run: (accountId, overrides) => InventoryService.extractGems(accountId, pieceTicket(overrides)),
    details: { merchant: 'arcanist', pieceLootId: 'arming_sword', gemLootIds: ['GEM_SWIFTNESS_SHARD', 'GEM_MANA_GEM'], gemsRecovered: 2, gemsConsumed: 0,
      destroyedPieceValue: BARE_SWORD_VALUE }
  },
  gem_remove: {
    loadout: () => [sword()], run: (accountId, overrides) => InventoryService.removeGems(accountId, pieceTicket(overrides)),
    details: { merchant: 'blacksmith', pieceLootId: 'arming_sword', gemLootIds: ['GEM_SWIFTNESS_SHARD', 'GEM_MANA_GEM'], gemsConsumed: 2,
      destroyedGemsValue: INSTALLED_VALUE }
  },
  gem_install: {
    loadout: INSTALL_LOADOUT, run: (accountId, overrides) => InventoryService.installGem(accountId, installTicket(overrides)),
    details: { pieceLootId: 'arming_sword', gemLootId: 'GEM_SWIFTNESS_SHARD' }
  }
};

for (const [operation, { loadout, run, details }] of Object.entries(OPERATIONS)) {
  test(`${operation}: a committed operation records one event without Gold and a replay records none`, async () => {
    const accountId = await createCharacter({ loadout: loadout() });
    const response = await run(accountId);
    const replay = await run(accountId);
    assert.equal(replay.alreadySecured, true);

    const [event, ...rest] = await events();
    assert.equal(rest.length, 0);
    assert.equal(event.operation, operation);
    assert.deepEqual(event.gold, []);
    assert.equal(event.goldSpent, 0);
    assert.equal(event.balanceAfter, 1000);
    assert.deepEqual(event.details, details);
    for (const key of ['merchant', 'gemsConsumed', 'destroyedPieceValue', 'destroyedGemsValue', 'gemLootIds']) {
      assert.equal(key in response, false, `${key} is telemetry, not part of the response`);
    }
  });

  test(`${operation}: concurrent duplicates record one event`, async () => {
    const accountId = await createCharacter({ loadout: loadout() });
    await Promise.allSettled([run(accountId), run(accountId)]);
    assert.equal((await events()).length, 1);
  });

  test(`${operation}: a rejected operation records nothing`, async () => {
    const accountId = await createCharacter({ loadout: loadout() });
    await assert.rejects(run(accountId, { expectedRevision: 9 }), { errorCode: 'REVISION_CONFLICT' });
    await assert.rejects(run(accountId, { instanceId: id('9') }), { errorCode: 'INSTANCE_MISMATCH' });
    assert.deepEqual(await events(), []);
  });

  test(`${operation}: the operation does not wait for the sink and survives its failure`, async t => {
    let fail;
    t.mock.method(EconomyTelemetryEvent, 'create', () => new Promise((_, reject) => { fail = () => reject(new Error('sink down')); }));
    t.mock.method(console, 'warn', () => {});
    const accountId = await createCharacter({ loadout: loadout() });
    await run(accountId); // resolves while the sink is still pending
    assert.equal(typeof fail, 'function');
    fail();
    await EconomyTelemetry.flush();
    assert.equal((await Character.findOne({ accountId })).revision, 2);
  });
}

test('a metric that cannot be built is dropped and never fails the committed operation', async t => {
  t.mock.method(console, 'warn', () => {});
  await EconomyTelemetry.recordGemExtraction({ _id: 'c' }, { piece: { lootId: 'not_equipment', instance: {} } });
  await EconomyTelemetry.recordGemRemoval({ _id: 'c' }, { piece: null });
  assert.equal(console.warn.mock.callCount(), 2);
  assert.deepEqual(await events(), []);
});

test('an equipped piece is measured like a stored one', async () => {
  const { slot: _slot, amount: _amount, ...equipped } = sword();
  const accountId = await createCharacter({ loadout: [], equipment: { weaponSlot1: equipped } });
  await InventoryService.removeGems(accountId, { transactionId: 'tx-eq', expectedRevision: 1, pieceList: 'equipment', equipmentSlot: 'weaponSlot1', instanceId: SWORD_ID });
  const [event] = await events();
  assert.deepEqual(event.details, OPERATIONS.gem_remove.details);
});

test('the upgrade materials are the ones the upgrade services and the socket altar consume', () => {
  assert.deepEqual([...UPGRADE_MATERIAL_IDS].sort(), ['RES_ANCIENT_ARMOR', 'RES_ATTUNEMENT_GEM', 'RES_BLACK_IRON', 'RES_ETHER_DUST', 'RES_RUNE_FRAGMENT', 'RES_TANNED_LEATHER']);
});

test('a sale splits its Gold between gems, upgrade materials and the rest, and the lines add up to the revenue', async () => {
  const accountId = await createCharacter({ loadout: [sword(), looseGem(1, 'GEM_MANA_GEM', 1), looseGem(2, 'GEM_FIRE_GEM', 2), { slot: 3, lootId: MATERIAL_ID, amount: 4 }] });
  await InventoryService.shopTrade(accountId, { transactionId: 'tx-sale', expectedRevision: 1, sales: [
    { lootId: 'arming_sword', amount: 1, sourceSlot: 0 }, { lootId: 'GEM_MANA_GEM', amount: 1, sourceSlot: 1 },
    { lootId: 'GEM_FIRE_GEM', amount: 1, sourceSlot: 2 }, { lootId: MATERIAL_ID, amount: 4, sourceSlot: 3 }] });

  const [event] = await events();
  const swordRevenue = BARE_SWORD_VALUE + INSTALLED_VALUE;
  const materialRevenue = getSellOffer(MATERIAL_ID).sellValue * 4;
  assert.deepEqual(goldOf(event), [
    { direction: 'generated', category: 'npc_sale', amount: swordRevenue }, // a piece with gems is sold as equipment
    { direction: 'generated', category: 'npc_sale', offerType: 'gem', amount: 450 },
    { direction: 'generated', category: 'npc_sale', offerType: 'upgrade_material', amount: materialRevenue }
  ]);
  assert.equal(event.goldGenerated, event.details.sales.reduce((sum, sale) => sum + sale.revenue, 0));
  assert.equal(event.balanceAfter, 1000 + swordRevenue + 450 + materialRevenue);
});

test('an abandoned Raid splits the lost value into bare equipment, installed gems, loose gems and the rest', async () => {
  const { slot: _slot, amount: _amount, ...equipped } = sword();
  const accountId = await createCharacter({ loadout: [], pendingReservation: {
    reservationId: 'res-1', raidId: 'raid-1', admittedAt: new Date(FIXED_NOW), startedAt: null,
    items: [looseGem(0, 'GEM_MANA_GEM', 1), { slot: 1, lootId: 'CON_HEALTH_POTION', amount: 2 },
      { slot: 2, lootId: 'heavy_armor_helmet', amount: 1, instance: { instanceId: ARMOR_ID } }],
    preparedEquipment: { weaponSlot1: equipped }
  } });
  await InventoryService.clearPendingReservation(accountId);

  const [{ details }] = await events();
  assert.equal(details.outcome, 'abandon');
  assert.equal(details.lostEquipmentValue, BARE_SWORD_VALUE + 90);
  assert.equal(details.lostInstalledGemsValue, INSTALLED_VALUE);
  assert.equal(details.lostLooseGemsValue, 225);
  assert.equal(details.lostOtherValue, 40);
  assert.equal(details.lostGemCount, 3);
  assert.equal(details.lostValue, BARE_SWORD_VALUE + 90 + INSTALLED_VALUE + 225 + 40);
});

test('the metrics aggregate exactly over the events of real operations', async () => {
  const fuse = [1, 2, 3].map(n => looseGem(10 + n, 'GEM_SWIFTNESS_SHARD', n));
  const armor = { slot: 1, lootId: 'heavy_armor_breastplate', amount: 1, instance: { instanceId: ARMOR_ID } };
  const first = await createCharacter({ currency: 5000, loadout: [sword(), armor, { slot: 2, lootId: 'RES_RUNE_FRAGMENT', amount: 10 },
    { slot: 3, lootId: 'RES_BLACK_IRON', amount: 5 }, looseGem(4, 'GEM_ICE_GEM', 9), ...fuse] });
  const upgrade = (revision, operation, instanceId, slot) => InventoryService.upgradeItem(first, { transactionId: `tx-${revision}`, expectedRevision: revision,
    merchant: 'blacksmith', operation, instanceId, location: 'loadout', slot });
  await upgrade(1, 'unlock_socket', ARMOR_ID, 1);
  await upgrade(2, 'unlock_socket', ARMOR_ID, 1);
  await upgrade(3, 'primary_scaling', SWORD_ID, 0);
  await upgrade(4, 'armor_level', ARMOR_ID, 1);
  await InventoryService.fuseGems(first, { transactionId: 'tx-5', expectedRevision: 5,
    gems: fuse.map(({ slot, lootId, instance }) => ({ list: 'loadout', slot, lootId, instanceId: instance.instanceId })) });
  await InventoryService.imbueGem(first, pieceTicket({ transactionId: 'tx-6', expectedRevision: 6,
    gem: { list: 'loadout', slot: 4, lootId: 'GEM_ICE_GEM', instanceId: id('b', 9) } }));
  await InventoryService.removeGems(first, pieceTicket({ transactionId: 'tx-7', expectedRevision: 7 }));
  const second = await createCharacter({ loadout: [sword(), looseGem(1, 'GEM_MANA_GEM', 1), { slot: 2, lootId: MATERIAL_ID, amount: 2 }] });
  await InventoryService.extractGems(second, pieceTicket());
  await InventoryService.shopTrade(second, { transactionId: 'tx-sale', expectedRevision: 2, merchant: undefined,
    sales: [{ lootId: 'GEM_MANA_GEM', amount: 1, sourceSlot: 1 }, { lootId: MATERIAL_ID, amount: 2, sourceSlot: 2 }] });
  // A socket event recorded before TASK-402 was booked with its piece; it must count as a socket unlock.
  await EconomyTelemetry.record({ characterId: 'old', operation: 'upgrade', gold: [{ direction: 'spent', category: 'weapon_upgrade', amount: 100 }],
    details: { merchant: 'blacksmith', upgradeOperation: 'first_socket', lootId: 'arming_sword' } });
  // Same for a fusion and an imbuing recorded without their gem count and merchant.
  await EconomyTelemetry.record({ characterId: 'old', operation: 'gem_fusion', gold: [{ direction: 'spent', category: 'gem_fusion', amount: 50 }], details: {} });
  await EconomyTelemetry.record({ characterId: 'old', operation: 'gem_imbue', gold: [{ direction: 'spent', category: 'gem_imbue', amount: 350 }], details: {} });
  const raid = { raidId: 'r', reservation: { items: [{ lootId: 'GEM_MANA_GEM', amount: 1 }], preparedEquipment: { weaponSlot1: sword() } } };
  await EconomyTelemetry.recordRaidClose({ _id: 'x' }, { ...raid, outcome: 'defeat' });
  await EconomyTelemetry.recordRaidClose({ _id: 'x' }, { ...raid, outcome: 'abandon' });
  await EconomyTelemetry.recordRaidClose({ _id: 'x' }, { ...raid, outcome: 'extraction', extracted: [] });
  await EconomyTelemetry.flush();

  const metrics = await gemEconomyMetrics();
  assert.deepEqual(metrics.goldFromSales, { gem: 225, upgrade_material: getSellOffer(MATERIAL_ID).sellValue * 2 });
  assert.deepEqual(metrics.goldSpentByOperation, { armor_level: 40, gem_fusion: 200, gem_imbue: 700, primary_scaling: 60, socket_unlock: 450 });
  assert.deepEqual(metrics.gemsConsumedByOperation, { gem_fusion: 6, gem_imbue: 2, gem_remove: 2 });
  assert.deepEqual(metrics.serviceUses, [
    { merchant: 'arcanist', service: 'gem_extract', uses: 1 }, { merchant: 'arcanist', service: 'gem_fusion', uses: 2 },
    { merchant: 'blacksmith', service: 'armor_level', uses: 1 }, { merchant: 'blacksmith', service: 'gem_imbue', uses: 2 },
    { merchant: 'blacksmith', service: 'gem_remove', uses: 1 }, { merchant: 'blacksmith', service: 'primary_scaling', uses: 1 },
    { merchant: 'blacksmith', service: 'socket_unlock', uses: 3 }
  ]);
  assert.deepEqual(metrics.failedExpeditions, { expeditions: 2, lostValue: 2 * (BARE_SWORD_VALUE + INSTALLED_VALUE + 225), lostEquipmentValue: 2 * BARE_SWORD_VALUE,
    lostInstalledGemsValue: 2 * INSTALLED_VALUE, lostLooseGemsValue: 450, lostOtherValue: 0, lostGemCount: 6 });

  const nothing = { goldFromSales: {}, goldSpentByOperation: {}, gemsConsumedByOperation: {}, serviceUses: [],
    failedExpeditions: { expeditions: 0, lostValue: 0, lostEquipmentValue: 0, lostInstalledGemsValue: 0, lostLooseGemsValue: 0, lostOtherValue: 0, lostGemCount: 0 } };
  const edge = new Date('2100-01-01T00:00:00Z');
  await EconomyTelemetryEvent.updateMany({}, { $set: { occurredAt: edge } });
  assert.deepEqual(await gemEconomyMetrics({ from: edge, to: new Date(+edge + 1) }), metrics); // `from` is inclusive
  assert.deepEqual(await gemEconomyMetrics({ to: edge }), nothing); // `to` is exclusive
});
