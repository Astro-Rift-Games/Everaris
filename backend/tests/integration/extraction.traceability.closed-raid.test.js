'use strict';

// US-102 / TASK-383: a unit keeps its records when its previous holder closes the raid before the
// teammate who carries it extracts. Runs on a real MongoDB so the schema and the queries take part.

const { describe, test, before, beforeEach, after } = require('node:test');
const assert = require('node:assert/strict');
const mongoose = require('mongoose');
const db = require('./testDb');

const Character = require('../../src/models/Character');
const Result = require('../../src/models/AuthoritativeExtractionResult');
const InventoryService = require('../../src/services/InventoryService');
const SessionTicketService = require('../../src/services/SessionTicketService');
const RaidResultService = require('../../src/services/RaidResultService');
const ExtractionCommitService = require('../../src/services/ExtractionCommitService');
const DefeatCommitService = require('../../src/services/DefeatCommitService');
const { createEquipment, createGem } = require('../../src/services/ItemInstances');
const {
  createTownTraceability, createDungeonTraceability, markFirstExtraction
} = require('../../src/services/LootTraceability');

const RAID = 'raid-300003';
const OLD_RAID = 'raid-200002';
const BONE = 'RES_WITHERED_BONE';
const GEM = 'GEM_SWIFTNESS_FRAGMENT';
const id = () => new mongoose.Types.ObjectId().toString();

function weapon(owner) {
  return createEquipment('arming_sword', undefined, { schema: 8, traceability: createTownTraceability(owner) });
}

function published(equipment) {
  const { modifiers, traceability } = equipment.instance;
  const gems = modifiers?.gems;
  return {
    lootId: equipment.lootId,
    ...(modifiers ? { modifiers: { ...modifiers, ...(gems ? { gems: gems.map(gem => gem?.lootId ?? null) } : {}) } } : {}),
    traceability,
    ...(gems ? { gemTraceabilities: gems.map(gem => gem?.traceability ?? null) } : {})
  };
}

// Two admitted raiders. A brings units with a history; B brings only a weapon.
async function duo() {
  const a = { accountId: id(), characterId: id() };
  const b = { accountId: id(), characterId: id() };
  const history = markFirstExtraction(createDungeonTraceability(OLD_RAID, a.characterId), OLD_RAID, a.characterId);
  const gemHistory = createTownTraceability(a.characterId);
  a.weapon = weapon(a.characterId);
  b.weapon = weapon(b.characterId);
  const sword = createEquipment('arming_sword', {
    gemSocketCount: 1,
    gems: [{ instanceId: id(), lootId: GEM, origin: 'town', traceability: gemHistory }]
  }, { schema: 8, traceability: history });
  const looseGem = createGem(GEM, 'dungeon', undefined, history);
  a.items = [
    { slot: 0, lootId: BONE, amount: 2, lots: [{ amount: 2, ...history }] },
    { slot: 1, amount: 1, ...sword },
    { slot: 2, amount: 1, ...looseGem }
  ];
  b.items = [];
  for (const player of [a, b]) {
    player.reservationId = `res-${player.characterId}`;
    await Character.create({
      _id: player.characterId, accountId: player.accountId, name: `P${player.characterId.slice(-6)}`,
      inventory: {
        inventorySchemaVersion: 8,
        pendingReservation: {
          reservationId: player.reservationId, raidId: RAID, admittedAt: new Date(),
          items: player.items, preparedEquipment: { weaponSlot1: player.weapon }
        }
      }
    });
  }
  return { a, b, history, gemHistory, sword };
}

const publish = (host, target, { items = [], equipment = { weaponSlot1: published(target.weapon) }, raidId = RAID, xp = 0 } = {}) =>
  RaidResultService.publishHostResult(host.accountId, {
    raidId, resultSequence: 1, targetAccountId: target.accountId, items, preparedEquipment: equipment, experienceGranted: xp
  });

const teammateLoot = ({ a, history, sword }) => [
  { lootId: BONE, amount: 3, lots: [{ amount: 2, ...history }, { amount: 1, ...createDungeonTraceability(RAID, a.characterId) }] },
  { ...published(sword), amount: 1 },
  { lootId: GEM, amount: 1, traceability: history }
];

async function extract(player, raidId = RAID) {
  await ExtractionCommitService.commit(player.accountId, { raidId, resultSequence: 1 });
  return (await Character.findOne({ accountId: player.accountId }).lean()).inventory;
}

function assertRecordsKept(inventory, { a, b, history, gemHistory }) {
  const find = lootId => inventory.loadout.find(item => item.lootId === lootId);
  assert.deepEqual(find(BONE).lots, [
    { amount: 2, ...history },
    { amount: 1, ...markFirstExtraction(createDungeonTraceability(RAID, a.characterId), RAID, b.characterId) }
  ]);
  assert.deepEqual(find('arming_sword').instance.traceability, history);
  assert.deepEqual(find('arming_sword').instance.modifiers.gems[0].traceability, markFirstExtraction(gemHistory, RAID, b.characterId));
  assert.deepEqual(find(GEM).instance.traceability, history);
}

const closed = async player =>
  (await Character.findOne({ accountId: player.accountId }).lean()).inventory.closedRaidReservations ?? [];

describe('TASK-383 traceability after the previous holder closed the raid', () => {
  before(() => db.connect());
  beforeEach(() => db.clearDatabase());
  after(() => db.closeDatabase());

  const closings = {
    'extracted': async ({ a, b }) => {
      await publish(b, a);
      await extract(a);
    },
    'was defeated': async ({ a, b }) => {
      await publish(b, a, { equipment: {}, xp: 10 });
      await DefeatCommitService.commit(a.accountId, { raidId: RAID, resultSequence: 1 });
    },
    'lost the reservation': ({ a }) =>
      InventoryService.clearPendingReservation(a.accountId, { expectedReservationId: a.reservationId })
  };

  for (const [name, close] of Object.entries(closings)) {
    test(`the teammate keeps every record when the holder ${name} first`, async () => {
      const raid = await duo();
      await close(raid);
      assert.equal((await Character.findOne({ accountId: raid.a.accountId })).inventory.pendingReservation, null);
      await publish(raid.b, raid.b, { items: teammateLoot(raid) });
      const extracted = await extract(raid.b);
      assertRecordsKept(extracted, raid);

      const retry = await ExtractionCommitService.commit(raid.b.accountId, { raidId: RAID, resultSequence: 1 });
      assert.equal(retry.alreadySecured, true);
      assertRecordsKept((await Character.findOne({ accountId: raid.b.accountId }).lean()).inventory, raid);
    });
  }

  test('the records survive another raid closed by the holder in between', async () => {
    const raid = await duo();
    await closings['was defeated'](raid);
    await Character.updateOne({ accountId: raid.a.accountId }, { $set: { 'inventory.pendingReservation': {
      reservationId: 'res-next', raidId: 'raid-400004', admittedAt: new Date(), items: [], preparedEquipment: { weaponSlot1: raid.a.weapon }
    } } });
    await InventoryService.clearPendingReservation(raid.a.accountId, { expectedReservationId: 'res-next' });
    await publish(raid.b, raid.b, { items: teammateLoot(raid) });
    assertRecordsKept(await extract(raid.b), raid);
  });

  test('a defeated Host still publishes the extraction of the teammate', async () => {
    const raid = await duo();
    await publish(raid.a, raid.a, { equipment: {}, xp: 10 });
    await DefeatCommitService.commit(raid.a.accountId, { raidId: RAID, resultSequence: 1 });
    await publish(raid.a, raid.b, { items: teammateLoot(raid) });
    assertRecordsKept(await extract(raid.b), raid);
  });

  test('a Host defeated in another raid cannot publish for this one', async () => {
    const { a, b } = await duo();
    await Character.updateOne({ accountId: a.accountId }, { $set: { 'inventory.pendingReservation.raidId': OLD_RAID } });
    await publish(a, a, { equipment: {}, xp: 10, raidId: OLD_RAID });
    await DefeatCommitService.commit(a.accountId, { raidId: OLD_RAID, resultSequence: 1 });
    await assert.rejects(publish(a, b), { statusCode: 403, errorCode: 'HOST_NOT_IN_RAID' });
  });

  test('a reservation closed in another raid proves nothing in this one', async () => {
    const raid = await duo();
    await Character.updateOne({ accountId: raid.a.accountId }, { $set: { 'inventory.pendingReservation.raidId': OLD_RAID } });
    await closings['lost the reservation'](raid);
    await publish(raid.b, raid.b, { items: [{ lootId: BONE, amount: 2, lots: [{ amount: 2, ...raid.history }] }] });
    const [bones] = (await extract(raid.b)).loadout;
    assert.deepEqual(bones.lots, [{ amount: 2, ...markFirstExtraction(createTownTraceability(''), RAID, raid.b.characterId) }]);
  });

  test('a claim beyond what the holder brought still falls back to town', async () => {
    const raid = await duo();
    await closings['was defeated'](raid);
    await publish(raid.b, raid.b, { items: [{ lootId: BONE, amount: 3, lots: [{ amount: 3, ...raid.history }] }] });
    const [bones] = (await extract(raid.b)).loadout;
    assert.deepEqual(bones.lots, [
      { amount: 2, ...raid.history },
      { amount: 1, ...markFirstExtraction(createTownTraceability(''), RAID, raid.b.characterId) }
    ]);
  });

  test('units returned to their owner leave no closed reservation', async () => {
    const { a, b } = await duo();
    await Character.updateOne({ accountId: a.accountId }, { $set: { 'inventory.pendingReservation.admittedAt': null } });
    await InventoryService.clearPendingReservation(a.accountId, { rollback: true, expectedReservationId: a.reservationId });
    assert.deepEqual(await closed(a), []);
    assert.equal((await InventoryService.refundPendingReservation(b.accountId, b.reservationId)).refunded, true);
    assert.deepEqual(await closed(b), []);
  });

  test('closed reservations are bounded and stay private', async () => {
    const { a } = await duo();
    for (let raid = 0; raid < 8; raid++) {
      await Character.updateOne({ accountId: a.accountId }, { $set: { 'inventory.pendingReservation': {
        reservationId: `res-${raid}`, raidId: `raid-50000${raid}`, admittedAt: new Date(), items: [], preparedEquipment: { weaponSlot1: a.weapon }
      } } });
      await InventoryService.clearPendingReservation(a.accountId, { expectedReservationId: `res-${raid}` });
    }
    assert.deepEqual((await closed(a)).map(entry => entry.raidId), [4, 5, 6, 7].map(raid => `raid-50000${raid}`));
    assert.doesNotMatch(JSON.stringify(await InventoryService.getInventory(a.accountId)), /closedRaidReservations/);
  });
});
