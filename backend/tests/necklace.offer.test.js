'use strict';
// US-95 T5 (Doc 23 section 5.4.1, backend half; HacknPlan S6): the Arcanist's weekly necklace offer. Necklaces are an independent rotating
// category: a pool of 5, one offer per week from its own seed, stock 1 per player, bought at 120 and sold at 60, outside the weapon and
// armor rotation. The clock is mocked so the week is fixed; Character is replaced by an in-memory store (same pattern as the gem shop tests).
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const mongoose = require('mongoose');
const Character = require('../src/models/Character');
const EconomyTelemetryEvent = require('../src/models/EconomyTelemetryEvent');
const Inventory = require('../src/services/InventoryService');
const EconomyTelemetry = require('../src/services/EconomyTelemetry');
const rotationService = require('../src/services/CommerceRotationService');
const { validInventory } = require('../src/services/ItemInstances');
const { EQUIPMENT_SLOTS } = require('../src/config/equipmentSlots');
const { BUY_CATALOG, EQUIPMENT_TEMPLATES } = require('../src/config/shopCatalog');

const { getWeeklyRotation, getMerchantOffers, isAllowedByMerchant } = rotationService;
const POOL = ['vitality_necklace', 'endurance_necklace', 'arcane_necklace', 'protection_necklace', 'mystic_necklace'];
const WEEK = '2026-11-16';
const NEXT_WEEK = '2026-11-23';
const NOW = Date.parse('2026-11-18T10:00:00Z');
const NEXT_NOW = Date.parse('2026-11-25T10:00:00Z');
const MONDAY_MS = Date.UTC(2026, 10, 16);
const WEEK_MS = 7 * 24 * 60 * 60 * 1000;
const GOLD = 1000;
const SCHEMA = 7;
const NECKLACE_PRICE = 120;
const NECKLACE_SELL = 60;
const accountId = new mongoose.Types.ObjectId().toString();
const otherAccountId = new mongoose.Types.ObjectId().toString();
const emptyEquipment = () => Object.fromEntries(EQUIPMENT_SLOTS.map(slot => [slot, null]));
const configPath = path.resolve(__dirname, '../src/config/commerceConfig.json');
const baselinePath = path.resolve(__dirname, 'fixtures/commerce-rotation-baseline.json');

const offeredAt = ms => getWeeklyRotation(new Date(ms)).necklaces?.[0]?.lootId ?? null; // tolerant: the "not offered" tests must not hinge on the offer existing
const weekStart = index => MONDAY_MS + index * WEEK_MS;

// ---------------------------------------------------------------------------------------------------------------- N1 rotation
test('N1: the weekly rotation offers exactly one necklace of the pool, with the Arcanist price list', () => {
  const rotation = getWeeklyRotation(new Date(NOW));
  assert.ok(Array.isArray(rotation.necklaces), 'the rotation carries a `necklaces` array');
  assert.equal(rotation.necklaces.length, 1);
  const [offer] = rotation.necklaces;
  assert.ok(POOL.includes(offer.lootId), `${offer.lootId} is one of the 5 necklaces`);
  assert.deepEqual(offer, { lootId: offer.lootId, merchant: 'arcanist', objectValue: NECKLACE_SELL, buyPrice: NECKLACE_PRICE, sellPrice: NECKLACE_SELL, stock: 1 });
  assert.equal(offer.buyPrice, BUY_CATALOG[offer.lootId].buyPrice, 'the displayed price is the one the purchase charges (one source, no second literal)');
});

test('N1: the necklace of a week is deterministic for its weekId, whatever the day of the week', () => {
  const first = getWeeklyRotation(new Date('2026-11-16T00:00:00Z')).necklaces;
  const last = getWeeklyRotation(new Date('2026-11-22T23:59:59Z')).necklaces;
  assert.ok(Array.isArray(first) && first.length === 1);
  assert.deepEqual(first, last);
  assert.deepEqual(getWeeklyRotation(new Date(NOW)).necklaces, first);
});

test('N1: the necklace of the pinned weeks is the one the own seed `grimhold_necklace_<weekId>` draws (literal parity vectors), whatever else the week offers', () => {
  // Seeded Mulberry32 over the pool order of commerceConfig.json, Fisher-Yates, first element. Captured from the implementation of this change.
  const PINNED = { '2025-01-06': 'protection_necklace', '2026-01-05': 'protection_necklace', '2026-11-16': 'vitality_necklace',
    '2026-11-23': 'vitality_necklace', '2026-12-14': 'endurance_necklace', '2027-03-01': 'mystic_necklace' };
  const { weeks } = JSON.parse(fs.readFileSync(baselinePath, 'utf8'));
  assert.deepEqual(weeks.map(({ rotation }) => rotation.weekId), Object.keys(PINNED));
  for (const { at, rotation } of weeks) {
    const necklaces = getWeeklyRotation(new Date(at)).necklaces;
    assert.deepEqual(necklaces?.map(offer => offer.lootId), [PINNED[rotation.weekId]], `week ${rotation.weekId}`);
  }
});

test('N1: over consecutive weeks every necklace of the pool is offered, and the offer is not frozen on one', () => {
  const seen = new Map();
  for (let week = 0; week < 104; week++) {
    const necklaces = getWeeklyRotation(new Date(weekStart(week) + 3600 * 1000)).necklaces;
    assert.ok(Array.isArray(necklaces) && necklaces.length === 1, `week ${week} offers one necklace`);
    seen.set(necklaces[0].lootId, (seen.get(necklaces[0].lootId) || 0) + 1);
  }
  assert.deepEqual([...seen.keys()].sort(), [...POOL].sort(), 'all 5 necklaces appear in two years of weeks');
  for (const [lootId, weeks] of seen) assert.ok(weeks >= 8, `${lootId} is offered in a fair share of the weeks (${weeks} of 104)`);
});

test('N1 (characterization, passes before the change): the offers a week already had are byte-identical with a necklace draw added', () => {
  // The baseline was captured with a scratch script from the code of HEAD 7a93d2f50, before this change existed.
  const { weeks } = JSON.parse(fs.readFileSync(baselinePath, 'utf8'));
  assert.ok(weeks.length >= 5, 'at least five fixed weeks are pinned');
  for (const { at, rotation: before } of weeks) {
    const { necklaces, ...rest } = getWeeklyRotation(new Date(at));
    assert.deepEqual(rest, before, `week ${before.weekId}: weapons, special weapon, armors, utilities, demand, permanent and rotating gems did not move`);
    assert.ok(necklaces === undefined || necklaces.length === 1);
  }
});

// -------------------------------------------------------------------------------------------------------------------- N2 config
test('N2: the pool and the count come from commerceConfig.json (rotationCounts.necklaces and pools.necklaces)', () => {
  const config = JSON.parse(fs.readFileSync(configPath, 'utf8').replace(/^﻿/, ''));
  assert.equal(config.rotationCounts.necklaces, 1);
  assert.deepEqual(config.pools.necklaces, POOL);
  assert.deepEqual([...rotationService.NECKLACE_POOL], POOL);
  for (const lootId of config.pools.necklaces) {
    assert.equal(EQUIPMENT_TEMPLATES[lootId]?.category, 'Necklace', `${lootId} is a necklace template`);
    assert.ok(BUY_CATALOG[lootId], `${lootId} has a buy price in the static catalog`);
  }
});

test('N2: a necklace configuration with an unknown id, an empty pool or a count above the pool size fails at load, naming the key', () => {
  const resolve = rotationService.resolveNecklaceConfig;
  assert.equal(typeof resolve, 'function', 'the validator is exported so it can be exercised with bad configurations');
  const config = (necklaces, count) => ({ rotationCounts: { necklaces: count }, pools: { necklaces } });
  const ok = resolve(config(POOL, 1));
  assert.deepEqual([...ok.pool], POOL); assert.equal(ok.count, 1);
  assert.equal(resolve(config(POOL, 5)).count, 5, 'the whole pool may be offered');
  assert.throws(() => resolve(config([...POOL.slice(0, 4), 'ghost_necklace'], 1)), /pools\.necklaces.*ghost_necklace/s);
  assert.throws(() => resolve(config([...POOL.slice(0, 4), 'arming_sword'], 1)), /pools\.necklaces.*arming_sword.*not a necklace/s);
  assert.throws(() => resolve(config([...POOL.slice(0, 4), POOL[0]], 1)), /pools\.necklaces.*duplicate/s);
  assert.throws(() => resolve(config([], 1)), /pools\.necklaces.*empty/s);
  assert.throws(() => resolve(config('vitality_necklace', 1)), /pools\.necklaces.*array/s);
  assert.throws(() => resolve(config(POOL, 6)), /rotationCounts\.necklaces.*6.*5/s);
  assert.throws(() => resolve(config(POOL, 0)), /rotationCounts\.necklaces/);
  assert.throws(() => resolve(config(POOL, 1.5)), /rotationCounts\.necklaces/);
  assert.throws(() => resolve({ pools: { necklaces: POOL } }), /rotationCounts\.necklaces/);
  assert.throws(() => resolve({ rotationCounts: { necklaces: 1 } }), /pools\.necklaces/);
  assert.throws(() => resolve(null), /commerceConfig/);
});

// ----------------------------------------------------------------------------------------------------------- merchant rules
test('N4/N5: only the Arcanist buys a necklace into a cart; nobody changes how a necklace is sold', () => {
  for (const lootId of POOL) {
    assert.equal(isAllowedByMerchant('arcanist', 'buy', lootId), true, `the Arcanist sells ${lootId}`);
    assert.equal(isAllowedByMerchant('general', 'buy', lootId), false);
    assert.equal(isAllowedByMerchant('blacksmith', 'buy', lootId), false);
    // N5 characterization: selling is untouched by this task (General buys every tradable item; the other two do not take a necklace).
    assert.equal(isAllowedByMerchant('general', 'sell', lootId), true);
    assert.equal(isAllowedByMerchant('blacksmith', 'sell', lootId), false);
    assert.equal(isAllowedByMerchant('arcanist', 'sell', lootId), false);
    for (const merchant of ['general', 'blacksmith', 'arcanist']) assert.equal(isAllowedByMerchant(merchant, 'buyback', lootId), true);
  }
});

// ------------------------------------------------------------------------------------------------------------------ N3 .. N6
test('the weekly necklace through the shop state and the shop transaction', async t => {
  t.mock.timers.enable({ apis: ['Date'], now: NOW });
  let stored, writes, events;
  const originals = { find: Character.findOne, update: Character.findOneAndUpdate, create: EconomyTelemetryEvent.create };
  t.after(() => { Character.findOne = originals.find; Character.findOneAndUpdate = originals.update; EconomyTelemetryEvent.create = originals.create; });
  const character = (owner, loadout = []) => ({ _id: new mongoose.Types.ObjectId().toString(), accountId: owner, name: 'Buyer', revision: 4, level: 1, experience: 0,
    characterAttributes: { availablePoints: 0 }, appliedShopReceipts: [], appliedProgressionReceipts: [],
    inventory: { inventorySchemaVersion: SCHEMA, currency: GOLD, stash: [], loadout, preparedEquipment: emptyEquipment(), weeklyStock: {},
      pendingReservation: null, buyback: { sessionEpoch: 'town', entries: [] }, appliedExtractionReceipts: [] } });
  t.beforeEach(() => {
    t.mock.timers.setTime(NOW);
    writes = 0; events = [];
    stored = character(accountId);
    EconomyTelemetryEvent.create = async event => { events.push(event); };
    Character.findOne = async query => (query?.accountId === stored.accountId || !query ? structuredClone(stored) : null);
    Character.findOneAndUpdate = async (filter, update) => {
      if (filter.revision !== stored.revision) return null;
      if ('inventory.currency' in filter && stored.inventory.currency < filter['inventory.currency'].$gte) return null;
      writes++;
      const get = key => key.split('.').reduce((object, part) => object[part], stored);
      const put = (key, value) => {
        const parts = key.split('.'); let object = stored;
        for (const part of parts.slice(0, -1)) object = object[part];
        object[parts.at(-1)] = structuredClone(value);
      };
      for (const [key, value] of Object.entries(update.$set || {})) put(key, value);
      for (const [key, amount] of Object.entries(update.$inc || {})) put(key, get(key) + amount);
      for (const [key, value] of Object.entries(update.$push || {})) {
        const values = (get(key) || []).concat(value.$each || [value]);
        put(key, value.$slice ? values.slice(value.$slice) : values);
      }
      return structuredClone(stored);
    };
  });

  let transaction = 0;
  const trade = (purchases, extra = {}) => Inventory.shopTrade(stored.accountId, { transactionId: `necklace-${++transaction}`,
    expectedRevision: stored.revision, weekId: WEEK, merchant: 'arcanist', purchases, sales: [], ...extra });
  const line = (lootId, amount = 1) => ({ lootId, amount });
  const offered = () => offeredAt(Date.now());
  const unoffered = () => POOL.find(lootId => lootId !== offered());
  const purchasedOf = lootId => { const purchased = stored.inventory.weeklyStock.purchased; return (purchased instanceof Map ? purchased.get(lootId) : purchased?.[lootId]) ?? 0; };
  const necklacesInLoadout = () => stored.inventory.loadout.filter(entry => POOL.includes(entry.lootId));
  async function rejected(body, code, statusCode = 409) {
    await EconomyTelemetry.flush(); events.length = 0;
    const before = structuredClone(stored); const writesBefore = writes;
    await assert.rejects(() => trade(...body), error => { assert.equal(error.errorCode, code); assert.equal(error.statusCode, statusCode); return true; });
    assert.deepEqual(stored, before, `a rejected purchase (${code}) changes nothing: Gold, stock, loadout, receipts and revision`);
    assert.equal(writes, writesBefore, `a rejected purchase (${code}) performs no write`);
    await EconomyTelemetry.flush();
    assert.deepEqual(events.filter(event => event.operation !== 'capacity_block'), [], 'a rejected purchase books no commerce telemetry');
  }
  const state = merchant => Inventory.getCommercialState(stored.accountId, merchant);

  // ---- N3: shop state
  await t.test('N3: the Arcanist state lists the week\'s necklace at 120 / 60 with stock 1 and the player\'s remaining stock (1, then 0 after buying)', async () => {
    const fresh = (await state('arcanist')).offers.necklaces;
    assert.ok(Array.isArray(fresh), 'the Arcanist offers carry `necklaces`');
    assert.equal(fresh.length, 1);
    assert.deepEqual(fresh[0], { lootId: offered(), merchant: 'arcanist', objectValue: NECKLACE_SELL, buyPrice: NECKLACE_PRICE, sellPrice: NECKLACE_SELL, stock: 1, remainingStock: 1 });
    await trade([line(offered())]);
    assert.deepEqual((await state('arcanist')).offers.necklaces.map(offer => [offer.lootId, offer.remainingStock]), [[offered(), 0]]);
    // Another player is untouched, and the counter of a previous week is ignored.
    stored = character(otherAccountId);
    assert.equal((await state('arcanist')).offers.necklaces[0].remainingStock, 1);
    stored.inventory.weeklyStock = { weekId: '2026-11-09', purchased: { [offered()]: 1 } };
    assert.equal((await state('arcanist')).offers.necklaces[0].remainingStock, 1, 'a counter of another week does not count');
  });

  await t.test('N3: the necklace is not listed by the General merchant nor by the Blacksmith, and the all-merchants view carries it once', async () => {
    for (const merchant of ['general', 'blacksmith']) {
      const { offers } = await state(merchant);
      assert.equal(Object.hasOwn(offers, 'necklaces'), false, `${merchant} has no necklaces list`);
      for (const list of Object.values(offers)) {
        for (const offer of Array.isArray(list) ? list : (list ? [list] : [])) assert.equal(POOL.includes(offer.lootId), false, `${merchant} must not list ${offer.lootId}`);
      }
    }
    assert.deepEqual(getMerchantOffers('general').rotating.concat(getMerchantOffers('general').permanent).filter(offer => POOL.includes(offer.lootId)), []);
    assert.equal(getMerchantOffers('blacksmith').necklaces, undefined);
    assert.deepEqual(getMerchantOffers('arcanist').necklaces, getWeeklyRotation().necklaces);
    const all = (await state('')).offers;
    assert.deepEqual(all.necklaces?.map(offer => offer.lootId), [offered()], 'the unfiltered shop state does not silently omit the offer');
    assert.equal(all.necklaces?.[0].remainingStock, 1);
  });

  // ---- N4: purchase
  await t.test('N4: buying the offered necklace from the Arcanist charges 120, delivers one plain instance, records the weekly purchase and bumps the revision', async () => {
    const lootId = offered(); assert.ok(POOL.includes(lootId));
    const response = await trade([line(lootId)]);
    assert.equal(response.alreadySecured, false);
    assert.equal(response.currency, GOLD - NECKLACE_PRICE); assert.equal(stored.inventory.currency, GOLD - NECKLACE_PRICE);
    assert.equal(response.revision, 5); assert.equal(stored.revision, 5);
    assert.equal(stored.inventory.loadout.length, 1);
    const [entry] = stored.inventory.loadout;
    assert.deepEqual([entry.slot, entry.lootId, entry.amount], [0, lootId, 1], 'one necklace, in the loadout where bought equipment is delivered');
    assert.deepEqual(Object.keys(entry.instance), ['instanceId'], 'a plain instance: no modifiers, sockets, upgrade level or imbuing');
    assert.match(entry.instance.instanceId, /^[a-f0-9]{24}$/);
    assert.deepEqual(response.loadout, stored.inventory.loadout);
    assert.ok(validInventory(stored.inventory), 'the stored inventory is valid with the new instance');
    assert.equal(stored.inventory.weeklyStock.weekId, WEEK); assert.equal(purchasedOf(lootId), 1);
    assert.equal(writes, 1); assert.equal(stored.appliedShopReceipts.length, 1);
    assert.equal(stored.appliedShopReceipts[0].type, 'trade'); assert.equal(stored.appliedShopReceipts[0].totalAmount, NECKLACE_PRICE);
    await EconomyTelemetry.flush();
    const purchase = events.find(event => event.operation === 'trade');
    assert.ok(purchase, 'the purchase is booked as commerce telemetry');
  });

  await t.test('N4: a second purchase in the same week is STOCK_EXHAUSTED and changes nothing; so is amount 2 in one line and 1 + 1 in two lines', async () => {
    await rejected([[line(offered(), 2)], {}], 'STOCK_EXHAUSTED');
    await rejected([[line(offered()), line(offered())], {}], 'STOCK_EXHAUSTED');
    await trade([line(offered())]);
    await rejected([[line(offered())], {}], 'STOCK_EXHAUSTED');
    assert.equal(necklacesInLoadout().length, 1); assert.equal(stored.inventory.currency, GOLD - NECKLACE_PRICE); assert.equal(purchasedOf(offered()), 1);
  });

  await t.test('N4: stock is per player: another player has his own unit of the same offer in the same week', async () => {
    await trade([line(offered())]);
    stored = character(otherAccountId);
    await trade([line(offered())]);
    assert.equal(purchasedOf(offered()), 1); assert.equal(stored.inventory.currency, GOLD - NECKLACE_PRICE);
  });

  await t.test('N4: a necklace that is not this week\'s offer is not for sale, with or without a declared merchant', async () => {
    assert.ok(offered() && unoffered() && offered() !== unoffered());
    await rejected([[line(unoffered())], {}], 'ITEM_NOT_OFFERED', 404);
    await rejected([[line(unoffered())], { merchant: undefined }], 'ITEM_NOT_OFFERED', 404);
    await rejected([[line(unoffered())], { merchant: 'ARCANIST' }], 'ITEM_NOT_OFFERED', 404);
    for (const lootId of POOL.filter(id => id !== offered())) await rejected([[line(lootId)], { merchant: undefined }], 'ITEM_NOT_OFFERED', 404);
    // Mixed in a cart with a valid line, the whole ticket fails.
    await rejected([[line(offered()), line(unoffered())], {}], 'ITEM_NOT_OFFERED', 404);
    assert.equal(stored.inventory.currency, GOLD); assert.equal(necklacesInLoadout().length, 0);
  });

  await t.test('N4: the General merchant and the Blacksmith do not sell the necklace: INVALID_MERCHANT_ITEM, 422, nothing changes', async () => {
    for (const merchant of ['general', 'blacksmith']) {
      await rejected([[line(offered())], { merchant }], 'INVALID_MERCHANT_ITEM', 422);
      await rejected([[line(unoffered())], { merchant }], 'INVALID_MERCHANT_ITEM', 422);
    }
  });

  await t.test('N4: the same line with no merchant is still bound to the weekly offer and its stock of 1', async () => {
    await trade([line(offered())], { merchant: undefined });
    assert.equal(purchasedOf(offered()), 1); assert.equal(stored.inventory.currency, GOLD - NECKLACE_PRICE);
    await rejected([[line(offered())], { merchant: undefined }], 'STOCK_EXHAUSTED');
    await rejected([[line(offered(), 2)], { merchant: undefined }], 'STOCK_EXHAUSTED');
    // The Arcanist and no-merchant purchases draw from the same counter.
    await rejected([[line(offered())], {}], 'STOCK_EXHAUSTED');
  });

  await t.test('N4: not enough Gold (119) rejects with INSUFFICIENT_FUNDS and changes nothing; exactly 120 buys it', async () => {
    stored.inventory.currency = NECKLACE_PRICE - 1;
    await rejected([[line(offered())], {}], 'INSUFFICIENT_FUNDS');
    stored.inventory.currency = NECKLACE_PRICE;
    await trade([line(offered())]);
    assert.equal(stored.inventory.currency, 0);
  });

  await t.test('N4: an expired weekId is ROTATION_EXPIRED, whichever necklace the line names', async () => {
    await rejected([[line(offered())], { weekId: '2026-11-09' }], 'ROTATION_EXPIRED');
    await rejected([[line(unoffered())], { weekId: NEXT_WEEK }], 'ROTATION_EXPIRED');
  });

  await t.test('N4: repeating the same transactionId and intent neither charges nor delivers again; the same id with another intent is rejected', async () => {
    const body = { transactionId: 'necklace-replay', expectedRevision: stored.revision, weekId: WEEK, merchant: 'arcanist', purchases: [line(offered())], sales: [] };
    const first = await Inventory.shopTrade(stored.accountId, body);
    assert.equal(first.alreadySecured, false);
    const after = structuredClone(stored); const writesAfter = writes;
    const replay = await Inventory.shopTrade(stored.accountId, body);
    assert.equal(replay.alreadySecured, true);
    assert.equal(replay.currency, GOLD - NECKLACE_PRICE);
    assert.deepEqual(stored, after); assert.equal(writes, writesAfter); assert.equal(necklacesInLoadout().length, 1);
    await assert.rejects(() => Inventory.shopTrade(stored.accountId, { ...body, merchant: undefined }), error => error.errorCode === 'TRANSACTION_ID_REUSED');
    assert.deepEqual(stored, after);
  });

  await t.test('N4: a cart that mixes the necklace with a General item charges both at catalog prices when no merchant is declared', async () => {
    await trade([line(offered()), line('CON_HEALTH_POTION', 2)], { merchant: undefined });
    assert.equal(stored.inventory.currency, GOLD - NECKLACE_PRICE - 80);
  });

  await t.test('N4: after the week rolls over the unit is back and the offer is the new week\'s (a counter of the old week is gone)', async () => {
    // A pair of consecutive weeks that offer the very same necklace (the stock reset is visible on one loot id) and a pair that offer different ones.
    let same = null; let different = null;
    for (let week = 0; week < 103 && !(same && different); week++) {
      const [a, b] = [offeredAt(weekStart(week)), offeredAt(weekStart(week + 1))];
      if (a === b && !same) same = { week, lootId: a };
      if (a !== b && !different) different = { week, previous: a, next: b };
    }
    assert.ok(same && different, 'both kinds of consecutive weeks exist within two years');
    const idOf = week => new Date(weekStart(week)).toISOString().slice(0, 10);

    t.mock.timers.setTime(weekStart(same.week) + 12 * 3600 * 1000);
    stored = character(accountId);
    await trade([line(same.lootId)], { weekId: idOf(same.week) });
    await rejected([[line(same.lootId)], { weekId: idOf(same.week) }], 'STOCK_EXHAUSTED');
    t.mock.timers.setTime(weekStart(same.week + 1) - 1);
    await rejected([[line(same.lootId)], { weekId: idOf(same.week) }], 'STOCK_EXHAUSTED');
    t.mock.timers.setTime(weekStart(same.week + 1));
    await rejected([[line(same.lootId, 2)], { weekId: idOf(same.week + 1) }], 'STOCK_EXHAUSTED');
    assert.equal((await state('arcanist')).offers.necklaces[0].remainingStock, 1, 'the new week shows the unit again');
    await trade([line(same.lootId)], { weekId: idOf(same.week + 1) });
    assert.equal(stored.inventory.weeklyStock.weekId, idOf(same.week + 1));
    assert.equal(purchasedOf(same.lootId), 1, 'only the new week is recorded, the unit of the old week is not added');
    assert.equal(necklacesInLoadout().length, 2);

    // A different necklace the next week: the old one is no longer an offer, the new one is, with its full unit.
    stored = character(accountId);
    t.mock.timers.setTime(weekStart(different.week) + 3600 * 1000);
    await trade([line(different.previous)], { weekId: idOf(different.week) });
    t.mock.timers.setTime(weekStart(different.week + 1) + 3600 * 1000);
    assert.deepEqual((await state('arcanist')).offers.necklaces.map(offer => [offer.lootId, offer.remainingStock]), [[different.next, 1]]);
    await rejected([[line(different.previous)], { weekId: idOf(different.week + 1) }], 'ITEM_NOT_OFFERED', 404);
    await trade([line(different.next)], { weekId: idOf(different.week + 1) });
    assert.deepEqual(necklacesInLoadout().map(entry => entry.lootId), [different.previous, different.next]);
  });

  // ---- N5: characterization of the sale side (no behaviour change in this task)
  const necklaceUnit = (slot, lootId = POOL[0], instanceId = 'a'.repeat(24)) => ({ slot, lootId, amount: 1, instance: { instanceId } });

  await t.test('N5 (characterization): through shopTrade the General merchant, or no merchant, buys a necklace at 60 and keeps the sale for buyback; the Blacksmith and the Arcanist do not take it', async () => {
    stored = character(accountId, [necklaceUnit(3)]);
    await rejected([[], { merchant: 'blacksmith', sales: [{ lootId: POOL[0], amount: 1, sourceSlot: 3 }] }], 'INVALID_MERCHANT_ITEM', 422);
    await rejected([[], { merchant: 'arcanist', sales: [{ lootId: POOL[0], amount: 1, sourceSlot: 3 }] }], 'INVALID_MERCHANT_ITEM', 422);
    const sold = await trade([], { merchant: 'general', sales: [{ lootId: POOL[0], amount: 1, sourceSlot: 3 }] });
    assert.equal(sold.currency, GOLD + NECKLACE_SELL);
    assert.deepEqual(stored.inventory.loadout, []);
    const [entry] = stored.inventory.buyback.entries;
    assert.equal(entry.lootId, POOL[0]); assert.equal(entry.unitPrice, Math.ceil(NECKLACE_SELL * 1.5), 'buyback costs 1.5x the paid 60');
    assert.deepEqual(entry.instance, { instanceId: 'a'.repeat(24) }, 'the buyback entry keeps the instance');

    stored = character(accountId, [necklaceUnit(3)]);
    const withoutMerchant = await trade([], { merchant: undefined, sales: [{ lootId: POOL[0], amount: 1, sourceSlot: 3 }] });
    assert.equal(withoutMerchant.currency, GOLD + NECKLACE_SELL);
  });

  await t.test('N5 (characterization): a sold necklace is bought back for 90 as the same instance, like the other v3 equipment, at any of the three merchants', async () => {
    stored = character(accountId, [necklaceUnit(3, POOL[2], 'b'.repeat(24))]);
    await trade([], { merchant: 'general', sales: [{ lootId: POOL[2], amount: 1, sourceSlot: 3 }] });
    const { entryId } = stored.inventory.buyback.entries[0];
    const bought = await trade([], { merchant: 'arcanist', buybacks: [{ entryId, amount: 1 }] });
    assert.equal(bought.currency, GOLD + NECKLACE_SELL - 90);
    assert.equal(stored.inventory.buyback.entries.length, 0);
    assert.deepEqual(stored.inventory.loadout.map(entry => [entry.lootId, entry.amount, entry.instance]), [[POOL[2], 1, { instanceId: 'b'.repeat(24) }]]);
    assert.ok(validInventory(stored.inventory));
  });

  await t.test('N5 (characterization): the sell route (no merchant parameter) also pays 60 for a necklace and records the buyback entry', async () => {
    stored = character(accountId, [necklaceUnit(3, POOL[4], 'c'.repeat(24))]);
    const response = await Inventory.shopSell(stored.accountId, POOL[4], 1, undefined, stored.revision, 'necklace-sell-route', 3);
    assert.equal(response.currency, GOLD + NECKLACE_SELL);
    assert.deepEqual(stored.inventory.loadout, []);
    assert.deepEqual(stored.inventory.buyback.entries.map(entry => [entry.lootId, entry.unitPrice]), [[POOL[4], 90]]);
  });

  // ---- N6: the single-item purchase stays closed
  await t.test('N6: shopBuy still rejects every necklace with 404 ITEM_NOT_OFFERED, offered this week or not', async () => {
    for (const lootId of POOL) {
      const before = structuredClone(stored);
      await assert.rejects(() => Inventory.shopBuy(stored.accountId, lootId, 1, NECKLACE_PRICE, stored.revision, `necklace-buy-${lootId}`),
        error => { assert.equal(error.statusCode, 404); assert.equal(error.errorCode, 'ITEM_NOT_OFFERED'); return true; });
      assert.deepEqual(stored, before);
    }
  });
});
