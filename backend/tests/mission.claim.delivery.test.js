'use strict';

// Sprint 21 T6 / I3: the mission claim consumes the delivered items on the backend, atomically with the gold credit. The backend
// mission catalog knows rewards only (no delivery requirements), so the claim validates possession and consumption; it does not
// validate that the delivery satisfies CON_E_005/CON_E_006 (the client mission engine owns that).
const { test, describe, before, after, beforeEach } = require('node:test');
const assert = require('node:assert/strict');
const mongoose = require('mongoose');
const request = require('supertest');
const jwt = require('jsonwebtoken');
const { startMemoryMongo } = require('./support/memoryMongo');
const app = require('../src/app');
const env = require('../src/config/env');
const Character = require('../src/models/Character');
const MissionClaim = require('../src/services/MissionClaimService');
const { createEquipment } = require('../src/services/ItemInstances');

const BONE = 'RES_WITHERED_BONE';
const RAID = 'raid-482913';
const OLD = 'raid-100200';
const town = (slot, lootId, amount) => ({ slot, lootId, amount, origin: 'town', expeditionId: '' });
const dungeon = (slot, lootId, amount, expeditionId = RAID) => ({ slot, lootId, amount, origin: 'dungeon', expeditionId });
const give = (lootId, amount, origin, expeditionId) => ({ lootId, amount, origin, expeditionId });
const plain = value => JSON.parse(JSON.stringify(value));
const rejection = async promise => { try { await promise; } catch (error) { return error; } return assert.fail('expected a rejection'); };

describe('mission claim consumes delivered items', () => {
  let server;
  before(async () => { server = await startMemoryMongo(); await mongoose.connect(server.getUri()); });
  after(async () => { await mongoose.disconnect(); await server.stop(); });
  beforeEach(async () => { await Character.deleteMany({}); });

  let sequence = 0;
  async function make({ version = 7, loadout = [], stash = [], currency = 100, reservation = null } = {}) {
    const accountId = new mongoose.Types.ObjectId();
    await Character.create({ accountId, name: `Claimer${++sequence}`, inventory: { inventorySchemaVersion: version, currency, loadout, stash, pendingReservation: reservation } });
    return accountId;
  }
  const stored = accountId => Character.findOne({ accountId }).lean();
  let tx = 0;
  const claim = (accountId, body = {}) => MissionClaim.claim(accountId, { transactionId: `tx-${++tx}`, missionId: 'CON_E_005', claimKey: `CON_E_005:${tx}`, expectedRevision: 0, ...body });
  const sameState = async (accountId, before) => assert.deepEqual(plain(await stored(accountId)), plain(before));

  test('removes exactly the delivered units with that provenance, credits the gold once and returns the inventory to hydrate', async () => {
    const accountId = await make({ loadout: [dungeon(0, BONE, 5), town(1, BONE, 3), dungeon(2, BONE, 2, OLD)] });
    const result = await claim(accountId, { deliveredItems: [give(BONE, 3, 'dungeon', RAID)] });
    assert.equal(result.alreadySecured, false);
    assert.equal(result.goldGranted, 20);
    assert.equal(result.currency, 120);
    assert.equal(result.revision, 1);
    assert.deepEqual(result.deliveredItems, [give(BONE, 3, 'dungeon', RAID)]);
    assert.deepEqual(result.loadout, [dungeon(0, BONE, 2), town(1, BONE, 3), dungeon(2, BONE, 2, OLD)]);
    assert.deepEqual(result.stash, []);
    const doc = await stored(accountId);
    assert.deepEqual(plain(doc.inventory.loadout), result.loadout);
    assert.equal(doc.inventory.currency, 120);
  });

  test('a stack delivered in full disappears and units are taken across several stacks of the same provenance in slot order', async () => {
    const accountId = await make({ loadout: [dungeon(3, BONE, 1), dungeon(1, BONE, 2), town(2, BONE, 4)] });
    const result = await claim(accountId, { deliveredItems: [give(BONE, 3, 'dungeon', RAID)] });
    assert.deepEqual(result.loadout, [town(2, BONE, 4)]);
  });

  test('duplicate entries of the same unit are summed; different provenance of one lootId are separate lines', async () => {
    const accountId = await make({ loadout: [dungeon(0, BONE, 4), town(1, BONE, 2), dungeon(2, BONE, 1, OLD)] });
    const result = await claim(accountId, { deliveredItems: [give(BONE, 2, 'dungeon', RAID), give(BONE, 1, 'dungeon', RAID), give(BONE, 2, 'town', ''), give(BONE, 1, 'dungeon', OLD)] });
    assert.deepEqual(result.loadout, [dungeon(0, BONE, 1)]);
    assert.deepEqual(result.deliveredItems, [give(BONE, 1, 'dungeon', OLD), give(BONE, 3, 'dungeon', RAID), give(BONE, 2, 'town', '')]);
  });

  test('units that are not there with that exact provenance reject with MISSION_DELIVERY_ITEMS_UNAVAILABLE and change nothing', async () => {
    const accountId = await make({ loadout: [dungeon(0, BONE, 2), town(1, BONE, 1)], stash: [dungeon(0, BONE, 9, OLD)] });
    const before = await stored(accountId);
    for (const delivered of [[give(BONE, 3, 'dungeon', RAID)], [give(BONE, 2, 'dungeon', OLD)], [give(BONE, 2, 'town', '')], [give(BONE, 1, 'dungeon', RAID), give('RES_RUNE_FRAGMENT', 1, 'town', '')]]) {
      const error = await rejection(claim(accountId, { deliveredItems: delivered }));
      assert.deepEqual([error.statusCode, error.errorCode], [409, 'MISSION_DELIVERY_ITEMS_UNAVAILABLE'], JSON.stringify(delivered));
      await sameState(accountId, before);
    }
    // The claim key was never spent: the legitimate delivery still works afterwards.
    const ok = await claim(accountId, { claimKey: 'CON_E_005:retry', deliveredItems: [give(BONE, 2, 'dungeon', RAID)] });
    assert.equal(ok.alreadySecured, false);
  });

  test('the stash is not a delivery source', async () => {
    const accountId = await make({ stash: [dungeon(0, BONE, 5)] });
    const error = await rejection(claim(accountId, { deliveredItems: [give(BONE, 1, 'dungeon', RAID)] }));
    assert.equal(error.errorCode, 'MISSION_DELIVERY_ITEMS_UNAVAILABLE');
  });

  test('a replay of the same transaction answers alreadySecured without consuming twice; the same id with other items is TRANSACTION_ID_REUSED', async () => {
    const accountId = await make({ loadout: [dungeon(0, BONE, 5)] });
    const body = { transactionId: 'tx-replay', missionId: 'CON_E_005', claimKey: 'CON_E_005:r', expectedRevision: 0, deliveredItems: [give(BONE, 2, 'dungeon', RAID)] };
    const first = await MissionClaim.claim(accountId, body);
    const replay = await MissionClaim.claim(accountId, body);
    assert.equal(replay.alreadySecured, true);
    assert.deepEqual(replay.deliveredItems, first.deliveredItems);
    assert.deepEqual(replay.loadout, [dungeon(0, BONE, 3)]);
    assert.equal(replay.currency, 120);
    const doc = await stored(accountId);
    assert.deepEqual([doc.inventory.currency, doc.revision, doc.inventory.loadout[0].amount], [120, 1, 3]);
    const other = await rejection(MissionClaim.claim(accountId, { ...body, deliveredItems: [give(BONE, 1, 'dungeon', RAID)] }));
    assert.equal(other.errorCode, 'TRANSACTION_ID_REUSED');
    const none = await rejection(MissionClaim.claim(accountId, { ...body, deliveredItems: undefined }));
    assert.equal(none.errorCode, 'TRANSACTION_ID_REUSED');
  });

  test('an already claimed key, a stale revision and a pending reservation consume nothing', async () => {
    const accountId = await make({ loadout: [dungeon(0, BONE, 5)] });
    await claim(accountId, { claimKey: 'CON_E_005:once', deliveredItems: [give(BONE, 1, 'dungeon', RAID)] });
    const before = await stored(accountId);
    const again = await rejection(claim(accountId, { claimKey: 'CON_E_005:once', expectedRevision: 1, deliveredItems: [give(BONE, 1, 'dungeon', RAID)] }));
    assert.equal(again.errorCode, 'MISSION_ALREADY_CLAIMED');
    const stale = await rejection(claim(accountId, { claimKey: 'CON_E_005:two', expectedRevision: 0, deliveredItems: [give(BONE, 1, 'dungeon', RAID)] }));
    assert.equal(stale.errorCode, 'REVISION_CONFLICT');
    await sameState(accountId, before);
    const reserved = await make({ loadout: [dungeon(0, BONE, 5)], reservation: { reservationId: 'r', raidId: RAID, items: [], preparedEquipment: { weaponSlot1: createEquipment('arming_sword', undefined, { schema: 7 }) } } });
    const blocked = await rejection(claim(reserved, { deliveredItems: [give(BONE, 1, 'dungeon', RAID)] }));
    assert.equal(blocked.errorCode, 'RESERVATION_PENDING');
  });

  test('schema 7 needs the exact provenance of every line; malformed lines are VALIDATION_FAILED', async () => {
    const accountId = await make({ loadout: [dungeon(0, BONE, 5), { slot: 1, amount: 1, ...createEquipment('arming_sword', undefined, { schema: 7 }) }] });
    const before = await stored(accountId);
    const sword = before.inventory.loadout.find(item => item.instance);
    const bad = [[{ lootId: BONE, amount: 1 }], [give(BONE, 1, 'dungeon', '')], [give(BONE, 1, 'Dungeon', RAID)], [give(BONE, 1, 'town', RAID)], [give(BONE, 1, 'raid', RAID)],
      [give(BONE, 0, 'dungeon', RAID)], [give(BONE, 1.5, 'dungeon', RAID)], [{ ...give(BONE, 1, 'dungeon', RAID), extra: 1 }], [give('arming_sword', 1, 'town', '')],
      [give(sword.lootId, 1, 'town', '')], [give('GEM_SWIFTNESS_FRAGMENT', 1, 'town', '')], [give('', 1, 'town', '')], 'BONE', [null],
      Array.from({ length: 31 }, () => give(BONE, 1, 'dungeon', RAID))];
    for (const delivered of bad) {
      const error = await rejection(claim(accountId, { deliveredItems: delivered }));
      assert.deepEqual([error.statusCode, error.errorCode], [400, 'VALIDATION_FAILED'], JSON.stringify(delivered).slice(0, 80));
    }
    await sameState(accountId, before);
  });

  test('before schema 7 a delivery is consumed by lootId and provenance fields are ignored', async () => {
    const accountId = await make({ version: 6, loadout: [{ slot: 0, lootId: BONE, amount: 4 }] });
    const result = await claim(accountId, { deliveredItems: [{ lootId: BONE, amount: 3 }] });
    assert.deepEqual(result.loadout, [{ slot: 0, lootId: BONE, amount: 1 }]);
    assert.deepEqual(result.deliveredItems, [{ lootId: BONE, amount: 3 }]);
  });

  test('a claim with no delivery is exactly the old claim: no inventory fields in the response', async () => {
    const accountId = await make({ loadout: [dungeon(0, BONE, 5)] });
    const result = await claim(accountId, {});
    assert.deepEqual(Object.keys(result).sort(), ['alreadySecured', 'claimKey', 'currency', 'goldGranted', 'missionId', 'revision', 'transactionId']);
    assert.equal((await stored(accountId)).inventory.loadout[0].amount, 5);
    const empty = await claim(accountId, { expectedRevision: 1, deliveredItems: [] });
    assert.equal(Object.hasOwn(empty, 'loadout'), false);
  });

  test('over HTTP the route accepts deliveredItems and rejects an unknown field', async () => {
    const accountId = await make({ loadout: [dungeon(0, BONE, 5)] });
    const token = jwt.sign({ sub: accountId.toString() }, env.jwtSecret);
    const post = body => request(app).post('/character/me/missions/claim').set('Authorization', `Bearer ${token}`).send(body);
    const base = { transactionId: 'http-1', missionId: 'CON_E_005', claimKey: 'CON_E_005:http', expectedRevision: 0 };
    const rejected = await post({ ...base, deliveredItems: [give(BONE, 9, 'dungeon', RAID)] });
    assert.deepEqual([rejected.status, rejected.body.error], [409, 'MISSION_DELIVERY_ITEMS_UNAVAILABLE']);
    assert.equal((await post({ ...base, gold: 5 })).status, 400);
    assert.equal((await post({ ...base, deliveredItems: 'x' })).status, 400);
    const ok = await post({ ...base, deliveredItems: [give(BONE, 2, 'dungeon', RAID)] });
    assert.equal(ok.status, 200, JSON.stringify(ok.body));
    assert.deepEqual(ok.body.loadout, [dungeon(0, BONE, 3)]);
  });
});
