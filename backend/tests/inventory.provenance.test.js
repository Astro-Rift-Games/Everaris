'use strict';

// Sprint 21 T3 (FIX-104 S13/S15/S16): loot provenance (`origin` + `expeditionId`) on stackable inventory items, inventory
// schema 7 / protocol "7". Real Mongoose schemas against an in-memory Mongo, because the failure modes worth catching are
// the ones Mongoose causes (undeclared fields are stripped) and the ones the services cause (merge keys, restoration).
const { test, describe, before, after, beforeEach } = require('node:test');
const assert = require('node:assert/strict');
const crypto = require('node:crypto');
const mongoose = require('mongoose');
const request = require('supertest');
const jwt = require('jsonwebtoken');
const { startMemoryMongo } = require('./support/memoryMongo');
const app = require('../src/app');
const env = require('../src/config/env');
const Character = require('../src/models/Character');
const Result = require('../src/models/AuthoritativeExtractionResult');
const Inventory = require('../src/services/InventoryService');
const RaidResult = require('../src/services/RaidResultService');
const Extraction = require('../src/services/ExtractionCommitService');
const Session = require('../src/services/SessionTicketService');
const { createEquipment } = require('../src/services/ItemInstances');
const { KNOWN_LOOT_IDS } = require('../src/config/itemCatalog');
const { getEquipmentTemplate, isGemLootId } = require('../src/config/shopCatalog');
const { buildCanonicalResultString } = require('../src/utils/raidResultCanonicalizer');

const BONE = 'RES_WITHERED_BONE';
const RUNE = 'RES_RUNE_FRAGMENT'; // buyable, sellable and buy-back eligible
const RAID_ID = 'raid-482913';
const OLD_RAID = 'raid-100200';
const OTHER_RAID = 'raid-777888';
const GATES = ['INVENTORY_GEM_PROTOCOL_GATE', 'INVENTORY_SOCKETS_PROTOCOL_GATE', 'INVENTORY_IMBUE_PROTOCOL_GATE', 'INVENTORY_PROVENANCE_PROTOCOL_GATE'];

const town = (slot, lootId, amount) => ({ slot, lootId, amount, origin: 'town', expeditionId: '' });
const dungeon = (slot, lootId, amount, expeditionId = RAID_ID) => ({ slot, lootId, amount, origin: 'dungeon', expeditionId });
const plain = value => JSON.parse(JSON.stringify(value));
const bySlot = list => plain(list).sort((a, b) => a.slot - b.slot);
// `{ lootId, amount, origin, expeditionId }` regardless of slot, sorted for order-insensitive comparison.
const shape = list => plain(list).map(({ slot, ...rest }) => rest)
  .sort((a, b) => `${a.lootId}|${a.origin}|${a.expeditionId}`.localeCompare(`${b.lootId}|${b.origin}|${b.expeditionId}`));
const units = (list, lootId) => list.filter(item => item.lootId === lootId).reduce((sum, item) => sum + item.amount, 0);

describe('loot provenance (schema 7)', () => {
  let mongoServer;
  const previousGates = GATES.map(key => process.env[key]);

  before(async () => {
    mongoServer = await startMemoryMongo();
    await mongoose.connect(mongoServer.getUri());
  });
  after(async () => {
    GATES.forEach((key, index) => { if (previousGates[index] === undefined) delete process.env[key]; else process.env[key] = previousGates[index]; });
    await mongoose.disconnect();
    await mongoServer.stop();
  });
  beforeEach(async () => {
    GATES.forEach(key => { process.env[key] = 'false'; });
    await Promise.all([Character.deleteMany({}), Result.deleteMany({})]);
  });

  async function make({ version = 7, stash = [], loadout = [], currency = 5000, reservation = null, buyback = [], equipped = false } = {}) {
    const accountId = new mongoose.Types.ObjectId();
    await Character.create({ accountId, name: `Hero${accountId}`.slice(0, 20),
      inventory: { inventorySchemaVersion: version, currency, stash, loadout, pendingReservation: reservation,
        ...(equipped ? { preparedEquipment: { weaponSlot1: createEquipment('arming_sword', undefined, { schema: version }) } } : {}),
        buyback: { sessionEpoch: 'town', entries: buyback } } });
    return accountId;
  }
  const stored = accountId => Character.findOne({ accountId }).lean();
  const revisionOf = async accountId => (await stored(accountId)).revision;
  const admitted = (items, raidId = RAID_ID) => ({ reservationId: `res-${raidId}`, raidId, admittedAt: new Date('2026-12-08T12:00:00Z'), items,
    preparedEquipment: { weaponSlot1: createEquipment('arming_sword', undefined, { schema: 7 }) } });
  const rejection = async promise => { try { await promise; } catch (error) { return error; } return assert.fail('expected a rejection'); };

  describe('storage and hydration', () => {
    test('stash, loadout and the reservation keep origin and expeditionId (Mongoose must not strip them)', async () => {
      const accountId = await make({ stash: [dungeon(0, BONE, 3, OLD_RAID), town(1, BONE, 2)], loadout: [dungeon(0, RUNE, 4)],
        reservation: admitted([dungeon(0, BONE, 5, OLD_RAID)]) });
      const doc = await stored(accountId);
      assert.deepEqual(bySlot(doc.inventory.stash), [dungeon(0, BONE, 3, OLD_RAID), town(1, BONE, 2)]);
      assert.deepEqual(bySlot(doc.inventory.loadout), [dungeon(0, RUNE, 4)]);
      assert.deepEqual(bySlot(doc.inventory.pendingReservation.items), [dungeon(0, BONE, 5, OLD_RAID)]);
      const hydrated = await Inventory.getInventory(accountId);
      assert.equal(hydrated.inventorySchemaVersion, 7);
      assert.deepEqual(hydrated.stash, [dungeon(0, BONE, 3, OLD_RAID), town(1, BONE, 2)]);
      assert.deepEqual(hydrated.pendingReservation.items, [dungeon(0, BONE, 5, OLD_RAID)]);
    });

    test('a v7 stack stored without provenance hydrates as town, never as dungeon (fail closed)', async () => {
      const accountId = await make({ stash: [{ slot: 0, lootId: BONE, amount: 3 }] });
      assert.deepEqual((await Inventory.getInventory(accountId)).stash, [town(0, BONE, 3)]);
    });

    test('equipment and gem entries never gain top-level provenance', async () => {
      const sword = createEquipment('arming_sword', undefined, { schema: 7 });
      const accountId = await make({ stash: [{ slot: 0, amount: 1, ...sword }, town(1, BONE, 1)] });
      const hydrated = await Inventory.getInventory(accountId);
      assert.equal(Object.hasOwn(hydrated.stash[0], 'origin'), false);
      assert.equal(Object.hasOwn(hydrated.stash[0], 'expeditionId'), false);
      assert.equal(hydrated.stash[1].origin, 'town');
    });

    test('a v6 inventory is untouched: no provenance appears on hydration or after a shop purchase', async () => {
      const accountId = await make({ version: 6, stash: [{ slot: 0, lootId: BONE, amount: 3 }] });
      assert.deepEqual((await Inventory.getInventory(accountId)).stash, [{ slot: 0, lootId: BONE, amount: 3 }]);
      const bought = await Inventory.shopBuy(accountId, RUNE, 1, 0, 0, 'v6-buy');
      assert.deepEqual(bought.loadout, [{ slot: 0, lootId: RUNE, amount: 1 }]);
    });
  });

  describe('merge key: lootId + origin + expeditionId', () => {
    test('moveToLoadout merges only into a stack with the same provenance and keeps the rest apart', async () => {
      const accountId = await make({ stash: [dungeon(0, BONE, 3), dungeon(1, BONE, 2, OLD_RAID), town(2, BONE, 4)],
        loadout: [town(0, BONE, 1)] });
      let revision = 0;
      let result = await Inventory.moveToLoadout(accountId, BONE, 2, revision++, 0);
      assert.deepEqual(shape(result.loadout), shape([town(0, BONE, 1), dungeon(0, BONE, 2)]));
      result = await Inventory.moveToLoadout(accountId, BONE, 4, revision++, 2);
      assert.deepEqual(shape(result.loadout), shape([town(0, BONE, 5), dungeon(0, BONE, 2)]));
      result = await Inventory.moveToLoadout(accountId, BONE, 2, revision++, 1);
      assert.deepEqual(shape(result.loadout), shape([town(0, BONE, 5), dungeon(0, BONE, 2), dungeon(0, BONE, 2, OLD_RAID)]));
      result = await Inventory.moveToLoadout(accountId, BONE, 1, revision++, 0);
      assert.deepEqual(shape(result.loadout), shape([town(0, BONE, 5), dungeon(0, BONE, 3), dungeon(0, BONE, 2, OLD_RAID)]));
      assert.equal(units(result.stash, BONE), 0);
    });

    test('moveToStash keeps the source provenance on the destination stack', async () => {
      const accountId = await make({ loadout: [dungeon(0, BONE, 5, OLD_RAID)], stash: [town(0, BONE, 1)] });
      const result = await Inventory.moveToStash(accountId, BONE, 2, 0, 0);
      assert.deepEqual(shape(result.stash), shape([town(0, BONE, 1), dungeon(0, BONE, 2, OLD_RAID)]));
      assert.deepEqual(shape(result.loadout), shape([dungeon(0, BONE, 3, OLD_RAID)]));
    });

    test('transfer-all moves every stack with its own provenance and never combines units of different provenance', async () => {
      const accountId = await make({ stash: [dungeon(0, BONE, 3), town(1, BONE, 2), dungeon(2, BONE, 4, OLD_RAID), dungeon(3, BONE, 1)],
        loadout: [town(0, BONE, 1)] });
      const result = await Inventory.transferAll(accountId, 'toLoadout', 0);
      assert.deepEqual(shape(result.loadout), shape([town(0, BONE, 3), dungeon(0, BONE, 4), dungeon(0, BONE, 4, OLD_RAID)]));
      assert.deepEqual(result.stash, []);
      assert.equal(result.results.every(entry => entry.moved), true);
    });

    test('capacity accounts for stacks that no longer merge: a full loadout rejects a different-provenance stack without changing anything', async () => {
      const full = Array.from({ length: 30 }, (_, slot) => town(slot, slot === 5 ? BONE : `item_${slot}`, 1));
      const accountId = await make({ stash: [dungeon(0, BONE, 2)], loadout: full });
      const before = await stored(accountId);
      const error = await rejection(Inventory.moveToLoadout(accountId, BONE, 2, 0, 0));
      assert.equal(error.errorCode, 'INVENTORY_FULL');
      assert.deepEqual(await stored(accountId), before);
      // The same units with the matching provenance still merge into the full loadout.
      await Character.updateOne({ accountId }, { $set: { 'inventory.stash': [town(0, BONE, 2)] } });
      const merged = await Inventory.moveToLoadout(accountId, BONE, 2, 0, 0);
      assert.equal(units(merged.loadout, BONE), 3);
    });

    test('moveSlot merges equal provenance and swaps different provenance instead of merging', async () => {
      const accountId = await make({ stash: [dungeon(0, BONE, 3), dungeon(1, BONE, 2), dungeon(2, BONE, 4, OLD_RAID), town(3, BONE, 5)] });
      let result = await Inventory.moveSlot(accountId, 'stash', 0, 'stash', 1, BONE, 0);
      assert.deepEqual(bySlot(result.stash).filter(item => item.slot <= 1), [dungeon(1, BONE, 5)]);
      result = await Inventory.moveSlot(accountId, 'stash', 1, 'stash', 2, BONE, 1);
      assert.deepEqual(bySlot(result.stash), [dungeon(1, BONE, 4, OLD_RAID), dungeon(2, BONE, 5), town(3, BONE, 5)]);
      result = await Inventory.moveSlot(accountId, 'stash', 2, 'stash', 3, BONE, 2);
      assert.deepEqual(bySlot(result.stash), [dungeon(1, BONE, 4, OLD_RAID), town(2, BONE, 5), dungeon(3, BONE, 5)]);
      assert.equal(units(result.stash, BONE), 14);
    });

    test('split keeps the provenance on both halves', async () => {
      const accountId = await make({ loadout: [dungeon(0, BONE, 6, OLD_RAID)] });
      const result = await Inventory.splitSlot(accountId, 'loadout', 0, 2, 1, BONE, 0);
      assert.deepEqual(bySlot(result.loadout), [dungeon(0, BONE, 4, OLD_RAID), dungeon(1, BONE, 2, OLD_RAID)]);
    });

    test('reordering keeps every field of every entry', async () => {
      const accountId = await make({ loadout: [dungeon(0, BONE, 6, OLD_RAID), town(1, BONE, 1)] });
      const result = await Inventory.updateOrder(accountId, 'loadout', undefined, 0, [1, 0]);
      assert.deepEqual(bySlot(result.loadout), [town(0, BONE, 1), dungeon(1, BONE, 6, OLD_RAID)]);
    });
  });

  describe('Town sources are town; shop and buy-back carry provenance', () => {
    test('a purchase is stamped town and merges only into the town stack', async () => {
      const accountId = await make({ loadout: [dungeon(0, RUNE, 3)] });
      let result = await Inventory.shopBuy(accountId, RUNE, 2, 0, 0, 'buy-1');
      assert.deepEqual(shape(result.loadout), shape([dungeon(0, RUNE, 3), town(1, RUNE, 2)]));
      result = await Inventory.shopBuy(accountId, RUNE, 1, 0, 1, 'buy-2');
      assert.deepEqual(shape(result.loadout), shape([dungeon(0, RUNE, 3), town(1, RUNE, 3)]));
    });

    test('a cart trade stamps purchases town and keeps a sold dungeon stack apart', async () => {
      const accountId = await make({ loadout: [dungeon(0, RUNE, 3, OLD_RAID)] });
      const traded = await Inventory.shopTrade(accountId, { transactionId: 'trade-1', expectedRevision: 0,
        purchases: [{ lootId: RUNE, amount: 2 }], sales: [{ lootId: RUNE, amount: 1, sourceSlot: 0 }] });
      assert.deepEqual(shape(traded.loadout), shape([dungeon(0, RUNE, 2, OLD_RAID), town(1, RUNE, 2)]));
      assert.deepEqual(traded.buyback.entries.map(({ lootId, amount, origin, expeditionId }) => ({ lootId, amount, origin, expeditionId })),
        [{ lootId: RUNE, amount: 1, origin: 'dungeon', expeditionId: OLD_RAID }]);
    });

    test('selling a dungeon stack records its provenance in the buy-back entry and buying it back restores it', async () => {
      const accountId = await make({ loadout: [dungeon(0, RUNE, 5, OLD_RAID), town(1, RUNE, 2)] });
      const sold = await Inventory.shopSell(accountId, RUNE, 3, 0, 0, 'sell-1', 0);
      const [entry] = sold.buyback.entries;
      assert.deepEqual([entry.lootId, entry.amount, entry.origin, entry.expeditionId], [RUNE, 3, 'dungeon', OLD_RAID]);
      assert.equal((await stored(accountId)).inventory.buyback.entries[0].origin, 'dungeon');
      const rebought = await Inventory.shopBuyback(accountId, entry.entryId, 2, 1, 'back-1');
      assert.deepEqual(shape(rebought.loadout), shape([dungeon(0, RUNE, 4, OLD_RAID), town(1, RUNE, 2)]));
      // The remainder of the entry keeps the provenance too.
      assert.deepEqual([rebought.buyback.entries[0].origin, rebought.buyback.entries[0].expeditionId, rebought.buyback.entries[0].amount], ['dungeon', OLD_RAID, 1]);
      const last = await Inventory.shopBuyback(accountId, entry.entryId, 1, 2, 'back-2');
      assert.deepEqual(shape(last.loadout), shape([dungeon(0, RUNE, 5, OLD_RAID), town(1, RUNE, 2)]));
    });

    test('a sold town stack comes back as town', async () => {
      const accountId = await make({ loadout: [town(0, RUNE, 2), dungeon(1, RUNE, 2)] });
      const sold = await Inventory.shopSell(accountId, RUNE, 2, 0, 0, 'sell-2', 0);
      assert.deepEqual([sold.buyback.entries[0].origin, sold.buyback.entries[0].expeditionId], ['town', '']);
      const back = await Inventory.shopBuyback(accountId, sold.buyback.entries[0].entryId, 2, 1, 'back-3');
      assert.deepEqual(shape(back.loadout), shape([town(0, RUNE, 2), dungeon(1, RUNE, 2)]));
    });
  });

  describe('reservation restoration', () => {
    test('saving a reservation snapshots every stack with its provenance and refund/rollback restore them', async () => {
      const accountId = await make({ loadout: [dungeon(0, BONE, 3, OLD_RAID), town(1, BONE, 2), dungeon(2, RUNE, 1)],
        stash: [town(0, BONE, 9)], equipped: true });
      const saved = await Inventory.savePendingReservation(accountId, 'res-1');
      assert.deepEqual(bySlot(saved.pendingReservation.items), [dungeon(0, BONE, 3, OLD_RAID), town(1, BONE, 2), dungeon(2, RUNE, 1)]);
      const rolledBack = await Inventory.clearPendingReservation(accountId, { rollback: true });
      assert.equal(rolledBack.pendingReservation, null);
      const doc = await stored(accountId);
      assert.deepEqual(bySlot(doc.inventory.loadout), [dungeon(0, BONE, 3, OLD_RAID), town(1, BONE, 2), dungeon(2, RUNE, 1)]);
      assert.deepEqual(bySlot(doc.inventory.stash), [town(0, BONE, 9)]);
    });

    test('a pre-start refund of an admitted reservation restores the units with their provenance', async () => {
      const accountId = await make({ loadout: [dungeon(4, BONE, 3, OLD_RAID)], equipped: true });
      await Inventory.savePendingReservation(accountId, 'res-2');
      await Inventory.admitPendingReservation(accountId, 'res-2');
      const refunded = await Inventory.refundPendingReservation(accountId, 'res-2');
      assert.equal(refunded.refunded, true);
      assert.deepEqual(bySlot((await stored(accountId)).inventory.loadout), [dungeon(4, BONE, 3, OLD_RAID)]);
    });

    test('restoring never merges units of different provenance even when the loadout already holds the same lootId', async () => {
      const accountId = await make({ loadout: [dungeon(0, BONE, 3, OLD_RAID)], equipped: true });
      await Inventory.savePendingReservation(accountId, 'res-3');
      await Character.updateOne({ accountId }, { $set: { 'inventory.loadout': [town(0, BONE, 1)] } });
      await Inventory.clearPendingReservation(accountId, { rollback: true });
      assert.deepEqual(shape((await stored(accountId)).inventory.loadout), shape([town(0, BONE, 1), dungeon(1, BONE, 3, OLD_RAID)]));
    });

    test('a loss clear (no rollback) returns nothing to the loadout', async () => {
      const accountId = await make({ loadout: [dungeon(0, BONE, 3)], equipped: true });
      await Inventory.savePendingReservation(accountId, 'res-4');
      await Inventory.clearPendingReservation(accountId);
      assert.deepEqual((await stored(accountId)).inventory.loadout, []);
    });
  });

  describe('raid admission ticket', () => {
    test('the signed admission snapshot carries the provenance of each carried stack so the Host can keep it, and none on equipment', async () => {
      const accountId = await make({ loadout: [dungeon(0, BONE, 3, OLD_RAID), town(1, BONE, 2)], equipped: true });
      await Inventory.savePendingReservation(accountId, 'res-ticket');
      const issued = await Session.issueRaidAdmissionTicket(accountId, '482913', 'res-ticket');
      const verified = Session.verifyRaidAdmissionTicket(issued.ticket, '482913');
      assert.equal(verified.valid, true);
      const items = JSON.parse(Buffer.from(issued.ticket.split('.')[0], 'base64url').toString('utf8')).snapshot.items;
      assert.deepEqual(items, [{ lootId: BONE, amount: 3, origin: 'dungeon', expeditionId: OLD_RAID }, { lootId: BONE, amount: 2, origin: 'town', expeditionId: '' }]);
      const weapon = JSON.parse(Buffer.from(issued.ticket.split('.')[0], 'base64url').toString('utf8')).snapshot.preparedEquipment.weaponSlot1;
      assert.equal(Object.hasOwn(weapon, 'origin'), false);
    });
  });

  describe('extraction: published result and commit', () => {
    const publish = (accountId, items, extra = {}) => RaidResult.publishHostResult(accountId.toString(),
      { raidId: RAID_ID, resultSequence: 1, items, experienceGranted: 0, ...extra });
    const commit = accountId => Extraction.commit(accountId.toString(), { raidId: RAID_ID, resultSequence: 1 });

    test('units acquired in the raid are stamped dungeon with the raid id as expedition, whatever expedition the host sent', async () => {
      const accountId = await make({ reservation: admitted([]) });
      await publish(accountId, [{ lootId: BONE, amount: 4, origin: 'dungeon' }, { lootId: RUNE, amount: 2, origin: 'dungeon', expeditionId: RAID_ID }]);
      const result = await Result.findOne({ raidId: RAID_ID }).lean();
      assert.deepEqual(shape(result.items), shape([dungeon(0, BONE, 4), dungeon(0, RUNE, 2)]));
      const committed = await commit(accountId);
      assert.deepEqual(shape(committed.loadout), shape([dungeon(0, BONE, 4), dungeon(0, RUNE, 2)]));
      assert.deepEqual(shape((await stored(accountId)).inventory.loadout), shape([dungeon(0, BONE, 4), dungeon(0, RUNE, 2)]));
    });

    test('units carried into the raid keep the provenance they had at admission and are never re-stamped with the current expedition', async () => {
      const accountId = await make({ reservation: admitted([town(0, BONE, 5), dungeon(1, BONE, 3, OLD_RAID)]) });
      await publish(accountId, [{ lootId: BONE, amount: 5, origin: 'town' }, { lootId: BONE, amount: 3, origin: 'dungeon', expeditionId: OLD_RAID },
        { lootId: BONE, amount: 2, origin: 'dungeon' }]);
      const committed = await commit(accountId);
      assert.deepEqual(shape(committed.loadout), shape([town(0, BONE, 5), dungeon(0, BONE, 3, OLD_RAID), dungeon(0, BONE, 2)]));
      assert.equal(units(committed.loadout, BONE), 10);
    });

    test('carried town units cannot be relabeled as acquired in the raid when nothing new exists to carry the label', async () => {
      const accountId = await make({ reservation: admitted([town(0, BONE, 5)]) });
      await publish(accountId, [{ lootId: BONE, amount: 5, origin: 'dungeon' }]);
      const committed = await commit(accountId);
      assert.deepEqual(shape(committed.loadout), shape([town(0, BONE, 5)]));
    });

    test('only the units beyond what the player carried in can be acquired; the rest of that lootId resolves to town', async () => {
      const accountId = await make({ reservation: admitted([town(0, BONE, 5)]) });
      await publish(accountId, [{ lootId: BONE, amount: 8, origin: 'dungeon' }]);
      const committed = await commit(accountId);
      assert.deepEqual(shape(committed.loadout), shape([town(0, BONE, 5), dungeon(0, BONE, 3)]));
    });

    test('a carried claim never exceeds what was admitted with that provenance; the excess is town, never dungeon', async () => {
      const accountId = await make({ reservation: admitted([dungeon(0, BONE, 2, OLD_RAID), town(1, BONE, 1)]) });
      await publish(accountId, [{ lootId: BONE, amount: 4, origin: 'dungeon', expeditionId: OLD_RAID }, { lootId: BONE, amount: 1, origin: 'dungeon', expeditionId: OTHER_RAID }]);
      const committed = await commit(accountId);
      assert.deepEqual(shape(committed.loadout), shape([dungeon(0, BONE, 2, OLD_RAID), town(0, BONE, 3)]));
    });

    test('a result carrying no provenance (an older host) resolves to town, not dungeon', async () => {
      const accountId = await make({ reservation: admitted([]) });
      await publish(accountId, [{ lootId: BONE, amount: 3 }]);
      const committed = await commit(accountId);
      assert.deepEqual(shape(committed.loadout), shape([town(0, BONE, 3)]));
    });

    test('the commit applies the stored authoritative result: provenance fields in the commit body are ignored', async () => {
      const accountId = await make({ reservation: admitted([]) });
      await publish(accountId, [{ lootId: BONE, amount: 3, origin: 'town' }]);
      const committed = await Extraction.commit(accountId.toString(), { raidId: RAID_ID, resultSequence: 1,
        items: [{ lootId: BONE, amount: 3, origin: 'dungeon', expeditionId: RAID_ID }] });
      assert.deepEqual(shape(committed.loadout), shape([town(0, BONE, 3)]));
    });

    test('a replayed commit returns the stored loadout and applies nothing twice', async () => {
      const accountId = await make({ reservation: admitted([town(0, BONE, 1)]) });
      await publish(accountId, [{ lootId: BONE, amount: 1, origin: 'town' }, { lootId: BONE, amount: 2, origin: 'dungeon' }]);
      const first = await commit(accountId);
      const replay = await commit(accountId);
      assert.equal(replay.alreadySecured, true);
      assert.deepEqual(shape(replay.loadout), shape(first.loadout));
      assert.equal(units((await stored(accountId)).inventory.loadout, BONE), 3);
    });

    test('a republish that lost the admitted provenance (Host Migration) is the same result: the first publish wins; a real difference still conflicts', async () => {
      const accountId = await make({ reservation: admitted([town(0, BONE, 5)]) });
      const first = [{ lootId: BONE, amount: 5, origin: 'town' }, { lootId: BONE, amount: 3, origin: 'dungeon' }, { lootId: RUNE, amount: 1, origin: 'dungeon', expeditionId: OLD_RAID }];
      await publish(accountId, first);
      const lost = await publish(accountId, [{ lootId: BONE, amount: 8 }, { lootId: RUNE, amount: 1, origin: 'town' }]);
      assert.equal(lost.alreadyPublished, true);
      assert.deepEqual(shape((await Result.findOne({ raidId: RAID_ID }).lean()).items), shape([town(0, BONE, 5), dungeon(0, BONE, 3), dungeon(0, RUNE, 1, OLD_RAID)]));
      for (const different of [[{ lootId: BONE, amount: 7 }, { lootId: RUNE, amount: 1 }], [{ lootId: BONE, amount: 8 }, { lootId: RUNE, amount: 2 }],
        [{ lootId: BONE, amount: 8 }, { lootId: 'CON_HEALTH_POTION', amount: 1 }], [{ lootId: BONE, amount: 8 }]]) {
        assert.equal((await rejection(publish(accountId, different))).errorCode, 'RESULT_CONFLICT', JSON.stringify(different));
      }
    });

    test('republishing the same payload is idempotent; the same stacks with other provenance conflict', async () => {
      const accountId = await make({ reservation: admitted([town(0, BONE, 1)]) });
      const items = [{ lootId: BONE, amount: 1, origin: 'town' }, { lootId: BONE, amount: 2, origin: 'dungeon' }];
      assert.equal((await publish(accountId, items)).alreadyPublished, false);
      assert.equal((await publish(accountId, items)).alreadyPublished, true);
      // A retry that leaves the acquired provenance implicit is the same canonical result.
      assert.equal((await publish(accountId, [items[0], { lootId: BONE, amount: 2, origin: 'dungeon', expeditionId: RAID_ID }])).alreadyPublished, true);
      const error = await rejection(publish(accountId, [{ lootId: BONE, amount: 1, origin: 'town' }, { lootId: BONE, amount: 3, origin: 'town' }]));
      assert.equal(error.errorCode, 'RESULT_CONFLICT');
    });

    test('malformed provenance is rejected at publication without storing anything', async () => {
      const accountId = await make({ reservation: admitted([]) });
      for (const bad of [{ origin: 'Raid' }, { origin: 7 }, { origin: 'dungeon', expeditionId: 5 }, { origin: 'dungeon', expeditionId: 'x'.repeat(65) },
        { origin: 'town', expeditionId: OLD_RAID }]) {
        const error = await rejection(publish(accountId, [{ lootId: BONE, amount: 1, ...bad }]));
        assert.equal(error.errorCode, 'INVALID_INVENTORY', JSON.stringify(bad));
      }
      assert.equal(await Result.countDocuments({}), 0);
    });

    test('origin tokens are normalized at the boundary (case and whitespace) and stored canonical', async () => {
      const accountId = await make({ reservation: admitted([]) });
      await publish(accountId, [{ lootId: BONE, amount: 1, origin: ' Dungeon ' }]);
      assert.deepEqual(shape((await Result.findOne({ raidId: RAID_ID }).lean()).items), shape([dungeon(0, BONE, 1)]));
    });

    test('equipment entries cannot carry provenance in a result', async () => {
      const accountId = await make({ reservation: admitted([]) });
      const error = await rejection(publish(accountId, [{ lootId: 'arming_sword', amount: 1, origin: 'dungeon' }]));
      assert.equal(error.errorCode, 'INVALID_INVENTORY');
    });

    test('a schema 6 recipient ignores provenance fields: nothing is stored and the loadout stays v6-shaped', async () => {
      const accountId = await make({ version: 6, reservation: { ...admitted([]), preparedEquipment: { weaponSlot1: createEquipment('arming_sword', undefined, { schema: 6 }) } } });
      await publish(accountId, [{ lootId: BONE, amount: 3, origin: 'dungeon', expeditionId: RAID_ID }]);
      assert.deepEqual(plain((await Result.findOne({ raidId: RAID_ID }).lean()).items), [{ lootId: BONE, amount: 3 }]);
      const committed = await commit(accountId);
      assert.deepEqual(committed.loadout, [{ slot: 0, lootId: BONE, amount: 3 }]);
    });

    test('a signed (dedicated server) result without a reservation resolves carried claims to town and still stamps acquired units', async () => {
      const accountId = await make({});
      const payload = { raidId: RAID_ID, resultId: `${RAID_ID}:${accountId}:1`, resultSequence: 1, targetAccountId: accountId.toString(),
        items: [{ lootId: BONE, amount: 2, origin: 'dungeon' }, { lootId: BONE, amount: 1, origin: 'dungeon', expeditionId: OLD_RAID }],
        preparedEquipment: {}, experienceGranted: 0, issuedAt: '2026-12-08T12:00:00.000Z' };
      payload.hostSignature = crypto.createHmac('sha256', env.webhookSecret)
        .update(buildCanonicalResultString({ ...payload, targetAccountId: accountId.toString() })).digest('hex');
      await RaidResult.publishHostResult('host-account', payload);
      const committed = await commit(accountId);
      assert.deepEqual(shape(committed.loadout), shape([dungeon(0, BONE, 2), town(0, BONE, 1)]));
    });

    test('splitting by provenance never makes a legitimate extraction fail on capacity: the extra stacks fold into the least eligible stack of their lootId', async () => {
      const carried = Array.from({ length: 16 }, (_, index) => dungeon(index, `item_${index}`, 1, OLD_RAID));
      const accountId = await make({ reservation: admitted(carried) });
      const items = Array.from({ length: 30 }, (_, index) => index < 16
        ? [{ lootId: `item_${index}`, amount: 1, origin: 'dungeon', expeditionId: OLD_RAID }, { lootId: `item_${index}`, amount: 1, origin: 'dungeon', expeditionId: RAID_ID }]
        : [{ lootId: `item_${index}`, amount: 1, origin: 'dungeon', expeditionId: RAID_ID }]).flat();
      await Result.create({ resultId: 'direct', raidId: RAID_ID, accountId: accountId.toString(), reservationId: `res-${RAID_ID}`, resultSequence: 1, items, experienceGranted: 0 });
      const committed = await commit(accountId);
      assert.equal(committed.loadout.length, 30, 'the 30-slot invariant holds: no overflow address is ever created');
      assert.equal(committed.loadout.every(item => item.slot < 30), true);
      assert.equal(committed.loadout.reduce((sum, item) => sum + item.amount, 0), 46, 'no unit is lost');
      const byLoot = Object.fromEntries(committed.loadout.map(item => [item.lootId, item]));
      for (let index = 0; index < 16; index++) {
        assert.deepEqual([byLoot[`item_${index}`].amount, byLoot[`item_${index}`].origin, byLoot[`item_${index}`].expeditionId], [2, 'town', ''],
          'no town stack existed: the carried stack is relabeled town and receives the acquired units, so neither keeps an expedition that could complete CON_E_006');
      }
      for (let index = 16; index < 30; index++) assert.deepEqual([byLoot[`item_${index}`].amount, byLoot[`item_${index}`].expeditionId], [1, RAID_ID]);
    });

    test('a split folds into the town stack when the lootId has one, so carried town units are never upgraded', async () => {
      const carried = Array.from({ length: 30 }, (_, index) => town(index, `item_${index}`, 1));
      const accountId = await make({ reservation: admitted(carried) });
      const items = carried.flatMap((_, index) => [{ lootId: `item_${index}`, amount: 1, origin: 'town' }, { lootId: `item_${index}`, amount: 1, origin: 'dungeon', expeditionId: RAID_ID }]);
      await Result.create({ resultId: 'direct-town', raidId: RAID_ID, accountId: accountId.toString(), reservationId: `res-${RAID_ID}`, resultSequence: 1, items, experienceGranted: 0 });
      const committed = await commit(accountId);
      assert.equal(committed.loadout.length, 30);
      // Total 2, admitted 1: one unit may be acquired, but it folds into the town stack and takes its provenance.
      assert.equal(committed.loadout.every(item => item.origin === 'town' && item.amount === 2), true);
    });

    test('capacity is still enforced for distinct lootIds: 31 distinct stacks reject without consuming the result', async () => {
      const accountId = await make({ reservation: admitted([]) });
      const items = Array.from({ length: 31 }, (_, index) => ({ lootId: `item_${index}`, amount: 1, origin: 'dungeon', expeditionId: RAID_ID }));
      await Result.create({ resultId: 'direct-31', raidId: RAID_ID, accountId: accountId.toString(), reservationId: `res-${RAID_ID}`, resultSequence: 1, items, experienceGranted: 0 });
      const error = await rejection(commit(accountId));
      assert.equal(error.errorCode, 'INVENTORY_FULL');
      assert.equal((await Result.findOne({ raidId: RAID_ID })).consumed, false);
    });

    test('the publish bound counts slots, not provenance splits: 20 lootIds with two stacks each pass, 31 lootIds do not', async () => {
      const accountId = await make({ reservation: admitted([]) });
      const stackables = [...KNOWN_LOOT_IDS].filter(lootId => !getEquipmentTemplate(lootId) && !isGemLootId(lootId));
      assert.ok(stackables.length >= 31);
      const split = stackables.slice(0, 20).flatMap(lootId => [{ lootId, amount: 1, origin: 'town' }, { lootId, amount: 1, origin: 'dungeon' }]);
      assert.equal(split.length, 40);
      assert.equal((await publish(accountId, split)).alreadyPublished, false);
      const other = await make({ reservation: admitted([], OTHER_RAID) });
      const many = stackables.slice(0, 31).map(lootId => ({ lootId, amount: 1, origin: 'dungeon' }));
      const error = await rejection(RaidResult.publishHostResult(other.toString(), { raidId: OTHER_RAID, resultSequence: 1, items: many, experienceGranted: 0 }));
      assert.equal(error.errorCode, 'EXCEEDS_INVENTORY_CAPACITY');
    });
  });

  describe('protocol 7 gate: an older client cannot write inventories that would lose provenance', () => {
    const token = accountId => jwt.sign({ sub: accountId.toString() }, env.jwtSecret);
    const call = (accountId, method, path, header) => {
      const req = request(app)[method](`/character${path}`).set('Authorization', `Bearer ${token(accountId)}`);
      if (header !== undefined) req.set('X-Grimhold-Inventory-Protocol', header);
      return req;
    };
    const gateOn = () => GATES.forEach(key => { process.env[key] = 'true'; });

    test('the provenance gate needs the whole chain and selects schema 7', () => {
      process.env.INVENTORY_PROVENANCE_PROTOCOL_GATE = 'true';
      assert.equal(env.inventoryProvenanceProtocolGate, false, 'the flag alone changes nothing');
      gateOn();
      assert.equal(env.inventoryProvenanceProtocolGate, true);
      assert.equal(env.newInventorySchemaVersion, 7);
      process.env.INVENTORY_PROVENANCE_PROTOCOL_GATE = 'false';
      assert.equal(env.newInventorySchemaVersion, 6);
    });

    test('with the gate on, protocols below 7 get 426 and nothing is written', async () => {
      gateOn();
      const accountId = await make({ stash: [dungeon(0, BONE, 3, OLD_RAID)], loadout: [dungeon(0, RUNE, 2)] });
      const before = await stored(accountId);
      const routes = [['get', '/me/inventory'], ['post', '/me/inventory/slots/move'], ['post', '/me/inventory/slots/split'], ['post', '/me/inventory/transfer-all'],
        ['post', '/me/inventory/stash/move-to-loadout'], ['post', '/me/inventory/shop/sell'], ['post', '/me/inventory/shop/buyback'], ['post', '/me/inventory/reservation'],
        ['post', '/me/extraction/commit'], ['post', '/raid/extraction-result'], ['put', '/me/inventory/order']];
      for (const [method, path] of routes) {
        for (const header of [undefined, '2', '5', '6']) {
          const res = await call(accountId, method, path, header).send({});
          assert.equal(res.status, 426, `${method} ${path} header ${header}`);
          assert.deepEqual(res.body, { error: 'CLIENT_UPGRADE_REQUIRED', message: 'Inventory protocol 7 is required.' });
        }
      }
      assert.deepEqual(await stored(accountId), before);
    });

    test('protocol 7 reads a v7 inventory with provenance; a v6 document needs the migration first', async () => {
      gateOn();
      const accountId = await make({ stash: [dungeon(0, BONE, 3, OLD_RAID)] });
      const res = await call(accountId, 'get', '/me/inventory', '7');
      assert.equal(res.status, 200, JSON.stringify(res.body));
      assert.deepEqual(res.body.stash, [dungeon(0, BONE, 3, OLD_RAID)]);
      assert.equal(res.body.inventorySchemaVersion, 7);
      const old = await make({ version: 6, stash: [{ slot: 0, lootId: BONE, amount: 1 }] });
      const stale = await call(old, 'get', '/me/inventory', '7');
      assert.equal(stale.status, 409);
      assert.deepEqual(stale.body, { error: 'INVENTORY_MIGRATION_REQUIRED', message: 'Inventory migration is required.' });
    });

    test('with only the lower gates on, protocol 7 clients are accepted and v7 documents are admitted', async () => {
      process.env.INVENTORY_GEM_PROTOCOL_GATE = 'true'; process.env.INVENTORY_SOCKETS_PROTOCOL_GATE = 'true'; process.env.INVENTORY_IMBUE_PROTOCOL_GATE = 'true';
      const accountId = await make({ stash: [town(0, BONE, 1)] });
      for (const header of ['6', '7']) assert.equal((await call(accountId, 'get', '/me/inventory', header)).status, 200, header);
      assert.equal((await call(accountId, 'get', '/me/inventory', '5')).status, 426);
    });

    test('a character created under the full gate starts at schema 7', async () => {
      gateOn();
      const accountId = new mongoose.Types.ObjectId();
      const created = await call(accountId, 'post', '/me', '7').send({ name: 'Newcomer' });
      assert.equal(created.status, 201, JSON.stringify(created.body));
      assert.equal((await stored(accountId)).inventory.inventorySchemaVersion, 7);
    });

    test('over HTTP a result published with provenance is committed with it', async () => {
      gateOn();
      const accountId = await make({ reservation: admitted([dungeon(0, BONE, 2, OLD_RAID)]) });
      const published = await call(accountId, 'post', '/raid/extraction-result', '7').send({ raidId: RAID_ID, resultSequence: 1, experienceGranted: 0,
        items: [{ lootId: BONE, amount: 2, origin: 'dungeon', expeditionId: OLD_RAID }, { lootId: BONE, amount: 3, origin: 'dungeon' }] });
      assert.equal(published.status, 200, JSON.stringify(published.body));
      const committed = await call(accountId, 'post', '/me/extraction/commit', '7').send({ raidId: RAID_ID, resultSequence: 1 });
      assert.equal(committed.status, 201, JSON.stringify(committed.body));
      assert.deepEqual(shape(committed.body.loadout), shape([dungeon(0, BONE, 2, OLD_RAID), dungeon(0, BONE, 3)]));
    });
  });

  describe('material consumption', () => {
    const upgrade = (accountId, sword, loadout) => Inventory.upgradeItem(accountId, { transactionId: 'up', expectedRevision: 0, merchant: 'blacksmith',
      operation: 'primary_scaling', instanceId: sword.instance.instanceId, location: 'loadout', slot: 0 });
    const sword = () => ({ slot: 0, amount: 1, ...createEquipment('arming_sword', undefined, { schema: 7 }) });

    test('upgrades consume the least eligible units first: town before dungeon, even when the town stack has the higher slot', async () => {
      const piece = sword();
      const accountId = await make({ loadout: [piece, dungeon(1, RUNE, 2), town(2, RUNE, 1), dungeon(3, RUNE, 1, OLD_RAID)] });
      const result = await upgrade(accountId, piece);
      assert.deepEqual(shape(result.loadout.filter(item => item.lootId === RUNE)), shape([dungeon(0, RUNE, 1), dungeon(0, RUNE, 1, OLD_RAID)]));
    });

    test('with no town units the dungeon stacks go in slot order', async () => {
      const piece = sword();
      const accountId = await make({ loadout: [piece, dungeon(1, RUNE, 1, OLD_RAID), dungeon(2, RUNE, 5)] });
      const result = await upgrade(accountId, piece);
      assert.deepEqual(shape(result.loadout.filter(item => item.lootId === RUNE)), shape([dungeon(0, RUNE, 4)]));
    });
  });

  describe('legacy debug extraction', () => {
    test('never trusts client provenance: every unit lands as town', async () => {
      const accountId = await make({});
      const result = await Inventory.commitExtraction(accountId, RAID_ID, 1, [{ lootId: BONE, amount: 2, origin: 'dungeon', expeditionId: RAID_ID }]);
      assert.deepEqual(shape(result.loadout), shape([town(0, BONE, 2)]));
    });
  });
});
