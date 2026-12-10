'use strict';
// TASK-365 S5 (Docs 23 section 5.1 and 25 section 13): the Rune Fragment of the General merchant's permanent catalog has a weekly stock of
// 10 units per player, with no accumulation, replenished on Monday 00:00 UTC like the rest of the weekly commerce. The other permanent
// offers (the consumables) stay unlimited. Enforcement goes through the existing `shopTrade` stock check and `inventory.weeklyStock`.
const test = require('node:test');
const assert = require('node:assert/strict');
const mongoose = require('mongoose');
const Character = require('../src/models/Character');
const EconomyTelemetryEvent = require('../src/models/EconomyTelemetryEvent');
const Inventory = require('../src/services/InventoryService');
const { getWeeklyRotation, getMerchantOffers } = require('../src/services/CommerceRotationService');
const { EQUIPMENT_SLOTS } = require('../src/config/equipmentSlots');

const RUNE = 'RES_RUNE_FRAGMENT';
const POTION = 'CON_HEALTH_POTION';
const WEEK = '2026-11-16';
const NEXT_WEEK = '2026-11-23';
const NOW = Date.parse('2026-11-18T10:00:00Z');
const GOLD = 5000;
const emptyEquipment = () => Object.fromEntries(EQUIPMENT_SLOTS.map(slot => [slot, null]));
const accountId = new mongoose.Types.ObjectId().toString();
const otherAccountId = new mongoose.Types.ObjectId().toString();

test('TASK-365 S5: the Rune Fragment weekly stock of the General merchant', async t => {
  t.mock.timers.enable({ apis: ['Date'], now: NOW });
  let stored, writes;
  const originals = { find: Character.findOne, update: Character.findOneAndUpdate, create: EconomyTelemetryEvent.create };
  t.after(() => { Character.findOne = originals.find; Character.findOneAndUpdate = originals.update; EconomyTelemetryEvent.create = originals.create; });
  const character = owner => ({ _id: new mongoose.Types.ObjectId().toString(), accountId: owner, name: 'Buyer', revision: 4, level: 1, experience: 0,
    characterAttributes: { availablePoints: 0 }, appliedShopReceipts: [], appliedProgressionReceipts: [],
    inventory: { inventorySchemaVersion: 6, currency: GOLD, stash: [], loadout: [], preparedEquipment: emptyEquipment(), weeklyStock: {},
      pendingReservation: null, buyback: { sessionEpoch: 'town', entries: [] }, appliedExtractionReceipts: [] } });
  t.beforeEach(() => {
    t.mock.timers.setTime(NOW);
    writes = 0;
    stored = character(accountId);
    EconomyTelemetryEvent.create = async () => {};
    Character.findOne = async query => (query?.accountId === stored.accountId || !query ? structuredClone(stored) : null);
    Character.findOneAndUpdate = async (filter, update) => {
      if (filter.revision !== stored.revision) return null;
      if ('inventory.currency' in filter && stored.inventory.currency < filter['inventory.currency'].$gte) return null;
      writes++;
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
      return structuredClone(stored);
    };
  });

  let transaction = 0;
  const trade = (purchases, extra = {}) => Inventory.shopTrade(stored.accountId, { transactionId: `rune-${++transaction}`,
    expectedRevision: stored.revision, weekId: WEEK, merchant: 'general', purchases, sales: [], ...extra });
  const line = (lootId, amount = 1) => ({ lootId, amount });
  const purchasedOf = lootId => { const purchased = stored.inventory.weeklyStock.purchased; return (purchased instanceof Map ? purchased.get(lootId) : purchased?.[lootId]) ?? 0; };
  const runeCount = () => stored.inventory.loadout.filter(entry => entry.lootId === RUNE).reduce((sum, entry) => sum + entry.amount, 0);
  async function exhausted(purchases, extra = {}, remaining = 0) {
    const before = structuredClone(stored); const writesBefore = writes;
    await assert.rejects(() => trade(purchases, extra), error => {
      assert.equal(error.errorCode, 'STOCK_EXHAUSTED'); assert.equal(error.statusCode, 409);
      assert.match(error.message, new RegExp(`Remaining available: ${remaining}\\b`)); return true;
    });
    assert.deepEqual(stored, before, 'a rejected purchase changes nothing: Gold, stock, loadout, receipts and revision');
    assert.equal(writes, writesBefore, 'and performs no write');
  }

  await t.test('the General permanent catalog offers the Rune Fragment with a stock of 10 and the consumables stay unlimited', () => {
    const permanent = getWeeklyRotation(new Date(NOW)).permanentOffers;
    assert.deepEqual(permanent.map(offer => [offer.lootId, offer.stock]),
      [[POTION, 'unlimited'], ['CON_MANA_POTION', 'unlimited'], ['CON_MANA_FRAGMENT', 'unlimited'], [RUNE, 10]]);
    assert.equal(permanent.find(offer => offer.lootId === RUNE).buyPrice, 40, 'the price is untouched');
    assert.deepEqual(getMerchantOffers('general', new Date(NOW)).permanent.map(offer => offer.stock), ['unlimited', 'unlimited', 'unlimited', 10]);
  });

  await t.test('the commercial state reports the stock and the remaining units of the player, unlimited for the consumables', async () => {
    const view = async () => (await Inventory.getCommercialState(accountId, 'general')).offers.permanent;
    const rune = offers => offers.find(offer => offer.lootId === RUNE);
    assert.deepEqual([rune(await view()).stock, rune(await view()).remainingStock], [10, 10]);
    await trade([line(RUNE, 4)]);
    assert.deepEqual([rune(await view()).stock, rune(await view()).remainingStock], [10, 6]);
    for (const offer of (await view()).filter(entry => entry.lootId !== RUNE)) assert.deepEqual([offer.stock, offer.remainingStock], ['unlimited', 'unlimited'], offer.lootId);
  });

  await t.test('10 units are bought across trades, the 11th is STOCK_EXHAUSTED with nothing changed', async () => {
    await trade([line(RUNE, 4)]);
    await trade([line(RUNE, 6)]);
    assert.equal(purchasedOf(RUNE), 10); assert.equal(runeCount(), 10); assert.equal(stored.inventory.currency, GOLD - 400);
    await exhausted([line(RUNE)], {}, 0);
    assert.equal(runeCount(), 10);
  });

  await t.test('an over-quota amount, alone or spread over lines of the same cart, is rejected whole and tells the remaining units', async () => {
    await exhausted([line(RUNE, 11)], {}, 10);
    await exhausted([line(RUNE, 6), line(RUNE, 5)], {}, 4); // the second line sees the 6 of the first
    await trade([line(RUNE, 7)]);
    await exhausted([line(RUNE, 4)], {}, 3);
    await trade([line(RUNE, 3)]);
    assert.equal(purchasedOf(RUNE), 10);
  });

  await t.test('the quota is per player: another player starts the same week with the 10 units', async () => {
    await trade([line(RUNE, 10)]);
    await exhausted([line(RUNE)], {}, 0);
    stored = character(otherAccountId);
    await trade([line(RUNE, 10)]);
    assert.equal(purchasedOf(RUNE), 10); assert.equal(stored.inventory.currency, GOLD - 400);
    await exhausted([line(RUNE)], {}, 0);
  });

  await t.test('Monday 00:00 UTC restores the quota to 10, never to 10 plus the units left from the week before', async () => {
    await trade([line(RUNE, 2)]); // eight units unspent: they are lost
    t.mock.timers.setTime(Date.parse('2026-11-23T00:00:00Z') - 1);
    await exhausted([line(RUNE, 9)], {}, 8);
    t.mock.timers.setTime(Date.parse('2026-11-23T00:00:00Z'));
    await exhausted([line(RUNE, 11)], { weekId: NEXT_WEEK }, 10);
    await trade([line(RUNE, 10)], { weekId: NEXT_WEEK });
    assert.equal(stored.inventory.weeklyStock.weekId, NEXT_WEEK);
    assert.equal(purchasedOf(RUNE), 10, 'only this week is recorded');
    await exhausted([line(RUNE)], { weekId: NEXT_WEEK }, 0);
  });

  await t.test('the unlimited permanent consumables keep no counter and are never exhausted', async () => {
    await trade([line(POTION, 30), line('CON_MANA_POTION', 20)]);
    await trade([line(POTION, 30)]);
    assert.equal(purchasedOf(POTION), 0); assert.equal(purchasedOf('CON_MANA_POTION'), 0);
    assert.equal(stored.inventory.loadout.filter(entry => entry.lootId === POTION).reduce((sum, entry) => sum + entry.amount, 0), 60);
  });
  await t.test('the single purchase route (shopBuy) spends the same weekly quota: it cannot be used to go past the 10 units', async () => {
    const single = (lootId, amount, id) => Inventory.shopBuy(stored.accountId, lootId, amount, 0, stored.revision, id);
    await trade([line(RUNE, 6)]);
    await single(RUNE, 3, 'single-1');
    assert.equal(purchasedOf(RUNE), 9); assert.equal(runeCount(), 9);
    const before = structuredClone(stored); const writesBefore = writes;
    await assert.rejects(() => single(RUNE, 2, 'single-2'), error => {
      assert.equal(error.errorCode, 'STOCK_EXHAUSTED'); assert.equal(error.statusCode, 409); assert.match(error.message, /Remaining available: 1\b/); return true;
    });
    assert.deepEqual(stored, before, 'a rejected single purchase changes nothing'); assert.equal(writes, writesBefore);
    await single(RUNE, 1, 'single-3');
    await exhausted([line(RUNE)], {}, 0);
    await assert.rejects(() => single(RUNE, 1, 'single-4'), { errorCode: 'STOCK_EXHAUSTED' });
    // The replay of an applied single purchase answers from its receipt and does not spend the quota twice.
    const replay = await single(POTION, 1, 'single-potion'); const again = await single(POTION, 1, 'single-potion');
    assert.equal(again.alreadySecured, true); assert.equal(replay.alreadySecured, undefined);
    assert.equal(purchasedOf(POTION), 0, 'an unlimited consumable keeps no counter on the single route either');
    t.mock.timers.setTime(Date.parse('2026-11-23T00:00:00Z'));
    await Inventory.shopBuy(stored.accountId, RUNE, 10, 0, stored.revision, 'single-next-week');
    assert.equal(stored.inventory.weeklyStock.weekId, NEXT_WEEK); assert.equal(purchasedOf(RUNE), 10);
  });
});
