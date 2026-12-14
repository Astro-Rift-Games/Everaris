'use strict';
// TASK-350 S7 (Doc 25 section 13, Doc 23 section 8.3): every gem sold to a merchant, Perfect and special gems included (they are never
// catalog offers), and the two gem materials, can be bought back from the shared FIFO of 16 with the instance intact (id, Origin,
// secondary effect; a piece also keeps its installed gems, scaling, sockets, armor level and imbuing) at ceil(1.5 x the Gold actually
// received). Buyback neither consumes nor restores catalog stock and never turns a Perfect or a special gem into a catalog offer.
const test = require('node:test');
const assert = require('node:assert/strict');
const mongoose = require('mongoose');
const Character = require('../src/models/Character');
const Inventory = require('../src/services/InventoryService');
const EconomyTelemetry = require('../src/services/EconomyTelemetry');
const { getWeeklyRotation } = require('../src/services/CommerceRotationService');
const shop = require('../src/config/shopCatalog');
const { EQUIPMENT_SLOTS } = require('../src/config/equipmentSlots');

const NOW = Date.parse('2026-11-18T10:00:00Z');
const WEEK = '2026-11-16'; // its weekly demand holds the Rune Fragment (+20%) and not the Attunement Gem
const GOLD = 5000;
const id = n => n.toString(16).padStart(24, '0');
const accountId = new mongoose.Types.ObjectId().toString();
const emptyEquipment = () => Object.fromEntries(EQUIPMENT_SLOTS.map(slot => [slot, null]));
const gemEntry = (slot, n, lootId, origin = 'dungeon', secondaryEffect) => ({ slot, amount: 1, lootId,
  instance: { instanceId: id(n), origin, ...(secondaryEffect === undefined ? {} : { secondaryEffect }) } });
const socket = (n, lootId, origin = 'dungeon', secondaryEffect) => ({ instanceId: id(n), lootId, origin, ...(secondaryEffect === undefined ? {} : { secondaryEffect }) });
const piece = (slot, n, lootId, modifiers) => ({ slot, amount: 1, lootId, instance: { instanceId: id(n), modifiers } });

test('buyback of gems, materials and modified pieces', async t => {
  t.mock.timers.enable({ apis: ['Date'], now: NOW });
  let stored, events;
  const originals = { find: Character.findOne, update: Character.findOneAndUpdate, commerce: EconomyTelemetry.recordCommerce };
  t.after(() => { Character.findOne = originals.find; Character.findOneAndUpdate = originals.update; EconomyTelemetry.recordCommerce = originals.commerce; });
  t.beforeEach(() => {
    events = [];
    stored = { _id: new mongoose.Types.ObjectId().toString(), accountId, name: 'Seller', revision: 4, level: 1, experience: 0,
      characterAttributes: { availablePoints: 0 }, appliedShopReceipts: [], appliedProgressionReceipts: [],
      inventory: { inventorySchemaVersion: 6, currency: GOLD, stash: [], loadout: [], preparedEquipment: emptyEquipment(), weeklyStock: {},
        pendingReservation: null, buyback: { sessionEpoch: 'town', entries: [] }, appliedExtractionReceipts: [] } };
    EconomyTelemetry.recordCommerce = (character, operation, details) => { events.push({ operation, ...details }); };
    Character.findOne = async () => structuredClone(stored);
    Character.findOneAndUpdate = async (filter, update) => {
      if (filter.revision !== stored.revision) return null;
      const get = path => path.split('.').reduce((object, key) => object[key], stored);
      const put = (path, value) => {
        const keys = path.split('.'); let object = stored;
        for (const key of keys.slice(0, -1)) object = object[key];
        object[keys.at(-1)] = structuredClone(value);
      };
      for (const [path, value] of Object.entries(update.$set || {})) put(path, value);
      for (const [path, amount] of Object.entries(update.$inc || {})) put(path, get(path) + amount);
      for (const [path, value] of Object.entries(update.$push || {})) {
        const values = (get(path) || []).concat(value.$each || [value]);
        put(path, value.$slice ? values.slice(value.$slice) : values);
      }
      for (const [path, match] of Object.entries(update.$pull || {})) put(path, get(path).filter(value => value.entryId !== match.entryId));
      return structuredClone(stored);
    };
  });
  const sell = (lootId, slot, transactionId, amount = 1) => Inventory.shopSell(accountId, lootId, amount, 99999, stored.revision, transactionId, slot);
  const rebuy = (entryId, transactionId, amount = 1) => Inventory.shopBuyback(accountId, entryId, amount, stored.revision, transactionId);

  // Sells one entry and buys it back; checks the Gold received, the frozen price, the intact instance and the stock.
  async function roundTrip(entry, { received, label }) {
    stored.inventory.loadout = [entry]; stored.inventory.currency = GOLD;
    const stockBefore = structuredClone(stored.inventory.weeklyStock);
    const sold = await sell(entry.lootId, entry.slot, `sell-${label}`);
    assert.equal(sold.currency, GOLD + received, `${label}: Gold received`);
    assert.deepEqual(sold.loadout, [], `${label}: left the loadout`);
    const [offered] = sold.buyback.entries;
    assert.equal(offered.unitPrice, Math.ceil(received * 1.5), `${label}: ceil(1.5 x the Gold received)`);
    assert.deepEqual(stored.inventory.buyback.entries[0].instance, entry.instance, `${label}: the stored entry keeps the instance`);
    const rebought = await rebuy(offered.entryId, `rebuy-${label}`);
    assert.equal(rebought.currency, GOLD + received - Math.ceil(received * 1.5), `${label}: Gold after the rebuy`);
    assert.equal(rebought.loadout.length, 1);
    assert.deepEqual({ ...rebought.loadout[0], slot: entry.slot }, entry, `${label}: the same instance id, Origin and modifiers come back`);
    assert.deepEqual(rebought.buyback.entries, [], `${label}: the entry is consumed`);
    assert.deepEqual(stored.inventory.weeklyStock, stockBefore, `${label}: catalog stock is neither consumed nor restored`);
    return rebought;
  }

  await t.test('a Fragmento sold at 15 comes back for 23 with the same instance id and Origin', async () => {
    const entry = gemEntry(6, 1, 'GEM_FOCUS_FRAGMENT', 'town');
    await roundTrip(entry, { received: 15, label: 'fragment' });
    assert.equal(events.length, 2); assert.deepEqual(events.map(event => event.operation), ['sell', 'buyback']);
    assert.deepEqual(events[1].buybacks, [{ lootId: 'GEM_FOCUS_FRAGMENT', amount: 1, cost: 23 }]);
  });

  await t.test('Esquirla and Gema come back at ceil(1.5 x 60) = 90 and ceil(1.5 x 225) = 338', async () => {
    await roundTrip(gemEntry(2, 2, 'GEM_MANA_SHARD'), { received: 60, label: 'shard' });
    await roundTrip(gemEntry(3, 3, 'GEM_SWIFTNESS_GEM', 'town'), { received: 225, label: 'gem' });
    assert.equal(Math.ceil(225 * 1.5), 338);
  });

  await t.test('a Perfect with no secondary, with a conventional secondary and with a special secondary keep their effect and price by value', async () => {
    await roundTrip(gemEntry(1, 4, 'GEM_SWIFTNESS_PERFECT'), { received: 825, label: 'perfect' });
    const conventional = await roundTrip(gemEntry(1, 5, 'GEM_SWIFTNESS_PERFECT', 'dungeon', 'FOCUS'), { received: 1050, label: 'perfect-conventional' });
    assert.equal(conventional.loadout[0].instance.secondaryEffect, 'FOCUS');
    await roundTrip(gemEntry(1, 6, 'GEM_SWIFTNESS_PERFECT', 'town', 'RECOVERY'), { received: 1300, label: 'perfect-special' });
    assert.deepEqual([Math.ceil(825 * 1.5), Math.ceil(1050 * 1.5), Math.ceil(1300 * 1.5)], [1238, 1575, 1950]);
  });

  await t.test('an elemental gem (225, its one size), a conventional Perfect and a special gem can be bought back, and that does not make the Perfect or the special gem an offer', async () => {
    await roundTrip(gemEntry(1, 7, 'GEM_FIRE_GEM'), { received: 225, label: 'elemental' });
    await roundTrip(gemEntry(1, 16, 'GEM_ENERGY_PERFECT'), { received: 825, label: 'conventional-perfect' });
    await roundTrip(gemEntry(1, 8, 'GEM_HEALING_GEM'), { received: 450, label: 'special' });
    for (const lootId of ['GEM_ENERGY_PERFECT', 'GEM_HEALING_GEM']) {
      await assert.rejects(() => Inventory.shopTrade(accountId, { transactionId: `offer-${lootId}`, expectedRevision: stored.revision, weekId: WEEK,
        purchases: [{ lootId, amount: 1 }], sales: [] }), { errorCode: 'ITEM_NOT_OFFERED' });
    }
  });

  await t.test('a piece with installed gems, scaling, sockets and imbuing comes back as the same instance at ceil(1.5 x its total ObjectValue)', async () => {
    // Weapon: base 60 + scaling E 20 + sockets 60 + Fragmento 20 + Perfect with a conventional secondary 675.
    const weapon = piece(8, 9, 'arming_sword', { primary: { attribute: 'strength', grade: 'E' }, gemSocketCount: 2,
      gems: [socket(10, 'GEM_SWIFTNESS_FRAGMENT', 'town'), socket(11, 'GEM_SWIFTNESS_PERFECT', 'dungeon', 'FOCUS')] });
    const back = await roundTrip(weapon, { received: 60 + 20 + 60 + 20 + 675, label: 'weapon' });
    assert.equal(Math.ceil((60 + 20 + 60 + 20 + 675) * 1.5), 1253);
    assert.deepEqual(back.loadout[0].instance.modifiers.gems.map(gem => gem.instanceId), [id(10), id(11)]);
    assert.equal(back.loadout[0].instance.modifiers.gems[1].secondaryEffect, 'FOCUS');
    // Armor with a level, a socket, a Gema and an imbuing: the Gold received is whatever the one sale rule pays (section 13), frozen into the entry.
    const armor = piece(9, 12, 'placeholder_armor', { upgradeLevel: 1, gemSocketCount: 1, gems: [socket(13, 'GEM_FOCUS_GEM', 'town')], imbue: { element: 'FIRE' } });
    const received = Inventory.saleUnitValue('placeholder_armor', armor.instance);
    assert.ok(received > 145 + 180, 'the installed Gema counts at its ObjectValue');
    const rebought = await roundTrip(armor, { received, label: 'armor' });
    assert.deepEqual(rebought.loadout[0].instance.modifiers.imbue, { element: 'FIRE' });
  });

  await t.test('the Rune Fragment (weekly demand, +20%: 14) and the Attunement Gem (75) are bought back from the same FIFO at 1.5 x the Gold received', async () => {
    const demand = getWeeklyRotation(NOW).demandItems.map(item => item.lootId);
    assert.ok(demand.includes('RES_RUNE_FRAGMENT') && !demand.includes('RES_ATTUNEMENT_GEM'));
    await roundTrip({ slot: 4, lootId: 'RES_RUNE_FRAGMENT', amount: 1 }, { received: Math.floor(12 * 1.2), label: 'rune' });
    await roundTrip({ slot: 5, lootId: 'RES_ATTUNEMENT_GEM', amount: 1 }, { received: 75, label: 'attunement' });
    assert.equal(Math.ceil(75 * 1.5), 113);
  });

  await t.test('a cart buyback returns the gem instance too, through the same entry', async () => {
    stored.inventory.loadout = [gemEntry(3, 14, 'GEM_ENERGY_PERFECT', 'dungeon', 'GUARDIAN')];
    const sold = await sell('GEM_ENERGY_PERFECT', 3, 'sell-energy');
    assert.equal(sold.currency, GOLD + 1050);
    const traded = await Inventory.shopTrade(accountId, { transactionId: 'cart-rebuy', expectedRevision: stored.revision,
      buybacks: [{ entryId: sold.buyback.entries[0].entryId, amount: 1 }] });
    assert.deepEqual(traded.loadout, [gemEntry(0, 14, 'GEM_ENERGY_PERFECT', 'dungeon', 'GUARDIAN')]);
    assert.equal(traded.currency, GOLD + 1050 - 1575);
    assert.deepEqual(traded.buyback.entries, []);
  });

  await t.test('the FIFO of 16 is shared: the 17th sold gem evicts the oldest entry, whatever it was', async () => {
    stored.inventory.buyback.entries = Array.from({ length: 16 }, (_, index) => ({ entryId: `old-${index + 1}`, lootId: 'CON_THROWING_DAGGER', amount: 1, unitPrice: 18,
      soldAt: new Date(NOW - (100 - index) * 1000) }));
    stored.inventory.loadout = [gemEntry(0, 15, 'GEM_ENERGY_PERFECT', 'dungeon')];
    const sold = await sell('GEM_ENERGY_PERFECT', 0, 'sell-17th');
    assert.equal(sold.buyback.entries.length, 16);
    assert.equal(sold.buyback.entries.some(entry => entry.entryId === 'old-1'), false, 'the oldest entry is evicted');
    assert.equal(sold.buyback.entries[15].lootId, 'GEM_ENERGY_PERFECT'); assert.equal(sold.buyback.entries[15].unitPrice, 1238);
    assert.equal(stored.inventory.buyback.entries[15].instance.instanceId, id(15));
  });

  await t.test('eligibility: gems from schema 4; materials, treasures, consumables from schema 3 (Doc 23 §8.3); training/currency excluded', () => {
    for (const lootId of Object.keys(shop.GEM_CATALOG)) {
      for (const version of [4, 5, 6]) assert.equal(shop.isBuybackEligible(lootId, version), true, `${lootId} v${version}`);
      for (const version of [2, 3]) assert.equal(shop.isBuybackEligible(lootId, version), false, `${lootId} v${version}`);
      assert.equal(shop.isBuybackEligible(lootId), false, `${lootId} with the default version 3`);
    }
    for (const lootId of ['RES_RUNE_FRAGMENT', 'RES_ATTUNEMENT_GEM', 'RES_WITHERED_BONE', 'TRE_CROWN']) {
      for (const version of [3, 4, 5, 6]) assert.equal(shop.isBuybackEligible(lootId, version), true, `${lootId} v${version}`);
      assert.equal(shop.isBuybackEligible(lootId, 2), false, `${lootId} v2`);
    }
    assert.equal(shop.isBuybackEligible('GEM_NOPE_GEM', 6), false);
    assert.equal(shop.isBuybackEligible('arming_sword', 6), true);
    assert.equal(shop.isBuybackEligible('training_short_sword', 6), false);
    assert.equal(shop.isBuybackEligible('CON_SELF_REVIVE', 6), true);
    assert.equal(shop.isBuybackEligible('coins', 6), false);
  });

  await t.test('a gem entry with no instance (a stale ledger) is refused as BUYBACK_NOT_ELIGIBLE and nothing changes', async () => {
    stored.inventory.buyback.entries = [{ entryId: 'stale', lootId: 'GEM_FOCUS_FRAGMENT', amount: 1, unitPrice: 23 }];
    const before = structuredClone(stored);
    await assert.rejects(() => rebuy('stale', 'rebuy-stale'), { errorCode: 'BUYBACK_NOT_ELIGIBLE' });
    assert.deepEqual(stored, before);
  });
});
