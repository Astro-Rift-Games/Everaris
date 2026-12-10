'use strict';
// TASK-350 S6 (Doc 25 section 13): buying gems from the Arcanist through the existing shop transaction (`shopTrade`): server-side prices,
// one individual instance per unit with Origin Town, the per-player weekly stock of `inventory.weeklyStock` (reset by the UTC Monday
// window, no carry-over), atomic rejection, receipt replay, week validation and telemetry. The clock is mocked so the week is fixed.
const test = require('node:test');
const assert = require('node:assert/strict');
const mongoose = require('mongoose');
const Character = require('../src/models/Character');
const EconomyTelemetryEvent = require('../src/models/EconomyTelemetryEvent');
const Inventory = require('../src/services/InventoryService');
const EconomyTelemetry = require('../src/services/EconomyTelemetry');
const { getWeeklyRotation } = require('../src/services/CommerceRotationService');
const { validInventory } = require('../src/services/ItemInstances');
const { EQUIPMENT_SLOTS } = require('../src/config/equipmentSlots');

const WEEK = '2026-11-16';
const NEXT_WEEK = '2026-11-23';
const NOW = Date.parse('2026-11-18T10:00:00Z');
const NEXT_NOW = Date.parse('2026-11-25T10:00:00Z');
const GOLD = 5000;
const FOCUS_FRAGMENT = 'GEM_FOCUS_FRAGMENT';
const ENERGY_FRAGMENT = 'GEM_ENERGY_FRAGMENT';
const FOCUS_SHARD = 'GEM_FOCUS_SHARD';
const emptyEquipment = () => Object.fromEntries(EQUIPMENT_SLOTS.map(slot => [slot, null]));
const filler = slot => ({ slot, lootId: 'RES_WITHERED_BONE', amount: 1 });
const accountId = new mongoose.Types.ObjectId().toString();
const otherAccountId = new mongoose.Types.ObjectId().toString();

test('buying gems at the Arcanist', async t => {
  t.mock.timers.enable({ apis: ['Date'], now: NOW });
  let stored, writes, events;
  const originals = { find: Character.findOne, update: Character.findOneAndUpdate, create: EconomyTelemetryEvent.create };
  t.after(() => { Character.findOne = originals.find; Character.findOneAndUpdate = originals.update; EconomyTelemetryEvent.create = originals.create; });
  const character = (owner, schema = 6) => ({ _id: new mongoose.Types.ObjectId().toString(), accountId: owner, name: 'Buyer', revision: 4, level: 1, experience: 0,
    characterAttributes: { availablePoints: 0 }, appliedShopReceipts: [], appliedProgressionReceipts: [],
    inventory: { inventorySchemaVersion: schema, currency: GOLD, stash: [], loadout: [], preparedEquipment: emptyEquipment(), weeklyStock: {},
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

  let transaction = 0;
  const trade = (purchases, extra = {}) => Inventory.shopTrade(stored.accountId, { transactionId: `buy-${++transaction}`,
    expectedRevision: stored.revision, weekId: WEEK, purchases, sales: [], ...extra });
  const line = (lootId, amount = 1) => ({ lootId, amount });
  const purchasedOf = lootId => { const purchased = stored.inventory.weeklyStock.purchased; return (purchased instanceof Map ? purchased.get(lootId) : purchased?.[lootId]) ?? 0; };
  const rotatingIds = () => getWeeklyRotation(NOW).rotatingGems.map(offer => offer.lootId);
  async function rejected(body, code, statusCode = 409) {
    await EconomyTelemetry.flush(); events.length = 0; // earlier successful trades of the same subtest have booked their own events
    const before = structuredClone(stored); const writesBefore = writes;
    await assert.rejects(() => trade(...body), error => { assert.equal(error.errorCode, code); assert.equal(error.statusCode, statusCode); return true; });
    assert.deepEqual(stored, before, `a rejected purchase (${code}) changes nothing: Gold, stock, loadout, receipts and revision`);
    assert.equal(writes, writesBefore, `a rejected purchase (${code}) performs no write`);
    await EconomyTelemetry.flush(); assert.deepEqual(events.filter(event => event.operation !== 'capacity_block'), [], 'a rejected purchase books no commerce telemetry');
  }

  await t.test('D: buying two Fragmento spends 100 Gold and issues two individual gem instances with Origin Town, one slot each', async () => {
    const response = await trade([line(FOCUS_FRAGMENT, 2)]);
    assert.equal(response.alreadySecured, false); assert.equal(response.currency, GOLD - 100); assert.equal(response.revision, 5);
    assert.equal(stored.inventory.currency, GOLD - 100);
    assert.equal(stored.inventory.loadout.length, 2);
    const [first, second] = stored.inventory.loadout;
    assert.deepEqual([first.slot, second.slot], [0, 1]);
    for (const entry of stored.inventory.loadout) {
      assert.equal(entry.lootId, FOCUS_FRAGMENT); assert.equal(entry.amount, 1, 'a gem is never stacked');
      assert.deepEqual(Object.keys(entry.instance).sort(), ['instanceId', 'origin']);
      assert.equal(entry.instance.origin, 'town'); assert.match(entry.instance.instanceId, /^[a-f0-9]{24}$/);
    }
    assert.notEqual(first.instance.instanceId, second.instance.instanceId, 'each unit has its own id');
    assert.deepEqual(response.loadout, stored.inventory.loadout);
    assert.ok(validInventory(stored.inventory));
    assert.equal(stored.inventory.weeklyStock.weekId, WEEK); assert.equal(purchasedOf(FOCUS_FRAGMENT), 2);
    assert.equal(writes, 1); assert.equal(stored.appliedShopReceipts.length, 1);
    assert.equal(stored.appliedShopReceipts[0].type, 'trade'); assert.equal(stored.appliedShopReceipts[0].totalAmount, 100);
  });

  await t.test('D: Esquirla costs 200 and a Gema of the week 750, each bought into the loadout as its own instance', async () => {
    const [gem] = rotatingIds();
    await trade([line(FOCUS_SHARD, 3), line(gem)]);
    assert.equal(stored.inventory.currency, GOLD - 3 * 200 - 750);
    assert.deepEqual(stored.inventory.loadout.map(entry => entry.lootId), [FOCUS_SHARD, FOCUS_SHARD, FOCUS_SHARD, gem]);
    assert.equal(new Set(stored.inventory.loadout.map(entry => entry.instance.instanceId)).size, 4);
    assert.equal(purchasedOf(FOCUS_SHARD), 3); assert.equal(purchasedOf(gem), 1);
  });

  await t.test('E: the 7th Fragmento of a type in a week is rejected and nothing changes, in one cart and across carts', async () => {
    await rejected([[line(FOCUS_FRAGMENT, 7)], {}], 'STOCK_EXHAUSTED');
    await trade([line(FOCUS_FRAGMENT, 6)]);
    assert.equal(purchasedOf(FOCUS_FRAGMENT), 6); assert.equal(stored.inventory.currency, GOLD - 300);
    await rejected([[line(FOCUS_FRAGMENT, 1)], {}], 'STOCK_EXHAUSTED');
  });

  await t.test('E: the 4th Esquirla of a type in a week is rejected; the message reports what remains', async () => {
    await trade([line(FOCUS_SHARD, 3)]);
    await assert.rejects(() => trade([line(FOCUS_SHARD, 1)]), error => error.errorCode === 'STOCK_EXHAUSTED' && /Remaining available: 0/.test(error.message));
    await rejected([[line(FOCUS_SHARD, 1)], {}], 'STOCK_EXHAUSTED');
    const fresh = character(accountId); stored = fresh;
    await assert.rejects(() => trade([line(FOCUS_SHARD, 4)]), error => error.errorCode === 'STOCK_EXHAUSTED' && /Remaining available: 3/.test(error.message));
  });

  await t.test('E: a Gema of the week has stock 1 per type: the second unit is rejected, and only the offered types are on sale', async () => {
    const [first, second] = rotatingIds();
    await rejected([[line(first, 2)], {}], 'STOCK_EXHAUSTED');
    await trade([line(first)]);
    await rejected([[line(first)], {}], 'STOCK_EXHAUSTED');
    await trade([line(second)]);
    assert.equal(stored.inventory.currency, GOLD - 1500);
    const notOffered = ['SWIFTNESS', 'FORTITUDE', 'PHYSICAL_PROTECTION', 'MAGIC_PROTECTION', 'GUARDIAN', 'ENERGY', 'MANA', 'AGILITY', 'FOCUS', 'FIRE', 'ICE', 'LIGHTNING', 'TOXIC']
      .map(type => `GEM_${type}_GEM`).filter(lootId => !rotatingIds().includes(lootId));
    assert.equal(notOffered.length, 8, 'thirteen offerable types, five of them on sale this week');
    await rejected([[line(notOffered[0])], {}], 'ITEM_NOT_OFFERED', 404);
  });

  await t.test('TASK-365 S3: exhausting the single unit of a rotating type blocks that player only; his other rotating types and another player are unaffected', async () => {
    const offered = rotatingIds();
    assert.equal(offered.length, 5);
    const [spent, ...others] = offered;
    await trade([line(spent)]);
    assert.equal(purchasedOf(spent), 1);
    await rejected([[line(spent)], {}], 'STOCK_EXHAUSTED');
    for (const other of others) await trade([line(other)]); // each other offered type still has its own unit
    assert.equal(stored.inventory.currency, GOLD - 5 * 750);
    for (const lootId of offered) await rejected([[line(lootId)], {}], 'STOCK_EXHAUSTED');
    // Another player starts the same week with the full unit of every offered type, the spent one included.
    stored = character(otherAccountId);
    await trade(offered.map(lootId => line(lootId)));
    assert.equal(stored.inventory.currency, GOLD - 5 * 750);
    for (const lootId of offered) assert.equal(purchasedOf(lootId), 1, lootId);
  });

  await t.test('TASK-365 S4: at Monday 00:00 UTC the quota of a rotating type is back to one unit, never added to the previous week', async () => {
    // A type that the Arcanist offers in two consecutive weeks, so the reset is visible on the very same loot id.
    let pair = null;
    for (let week = 0; week < 52 && !pair; week++) {
      const first = new Date(Date.UTC(2026, 10, 16 + 7 * week)); const second = new Date(first.getTime() + 7 * 24 * 60 * 60 * 1000);
      const inSecond = new Set(getWeeklyRotation(second).rotatingGems.map(offer => offer.lootId));
      const shared = getWeeklyRotation(first).rotatingGems.map(offer => offer.lootId).find(lootId => inSecond.has(lootId));
      if (shared) pair = { gem: shared, weekId: first.toISOString().slice(0, 10), nextWeekId: second.toISOString().slice(0, 10), first, second };
    }
    assert.ok(pair, 'some type is offered two weeks in a row within a year');
    t.mock.timers.setTime(pair.first.getTime() + 12 * 60 * 60 * 1000);
    await trade([line(pair.gem)], { weekId: pair.weekId });
    assert.equal(purchasedOf(pair.gem), 1);
    // The last millisecond before the Monday: the same week, still exhausted.
    t.mock.timers.setTime(pair.second.getTime() - 1);
    await rejected([[line(pair.gem)], { weekId: pair.weekId }], 'STOCK_EXHAUSTED');
    // Monday 00:00:00.000 UTC: the quota is one unit again, and only one (the unit of the old week is not added).
    t.mock.timers.setTime(pair.second.getTime());
    await rejected([[line(pair.gem, 2)], { weekId: pair.nextWeekId }], 'STOCK_EXHAUSTED');
    await trade([line(pair.gem)], { weekId: pair.nextWeekId });
    assert.equal(stored.inventory.weeklyStock.weekId, pair.nextWeekId);
    assert.equal(purchasedOf(pair.gem), 1, 'the counter of the old week is gone, only this week is recorded');
    await rejected([[line(pair.gem)], { weekId: pair.nextWeekId }], 'STOCK_EXHAUSTED');
  });

  await t.test('E: stock is per loot id and per player: another type and another player are unaffected', async () => {
    await trade([line(FOCUS_FRAGMENT, 6)]);
    await rejected([[line(FOCUS_FRAGMENT)], {}], 'STOCK_EXHAUSTED');
    await trade([line(ENERGY_FRAGMENT, 6), line(FOCUS_SHARD, 3)]);
    assert.equal(purchasedOf(ENERGY_FRAGMENT), 6); assert.equal(purchasedOf(FOCUS_SHARD), 3); assert.equal(purchasedOf(FOCUS_FRAGMENT), 6);
    // Another player starts from a full stock of the same loot id in the same week.
    stored = character(otherAccountId);
    await trade([line(FOCUS_FRAGMENT, 6)]);
    assert.equal(purchasedOf(FOCUS_FRAGMENT), 6); assert.equal(stored.inventory.currency, GOLD - 300);
  });

  await t.test('E: a new week restores the full stock with no carry-over of the unspent or the spent units', async () => {
    await trade([line(FOCUS_FRAGMENT, 2)]);
    assert.equal(purchasedOf(FOCUS_FRAGMENT), 2);
    t.mock.timers.setTime(NEXT_NOW);
    // Four units were left unspent last week: they are lost, not added (6, never 10).
    await assert.rejects(() => trade([line(FOCUS_FRAGMENT, 7)], { weekId: NEXT_WEEK }), error => error.errorCode === 'STOCK_EXHAUSTED' && /Remaining available: 6/.test(error.message));
    await trade([line(FOCUS_FRAGMENT, 6)], { weekId: NEXT_WEEK });
    assert.equal(stored.inventory.weeklyStock.weekId, NEXT_WEEK);
    assert.equal(purchasedOf(FOCUS_FRAGMENT), 6, 'the counter of the old week is gone, only this week is recorded');
    await rejected([[line(FOCUS_FRAGMENT)], { weekId: NEXT_WEEK }], 'STOCK_EXHAUSTED');
  });

  await t.test('E: a week that rolled over while the client was open is rejected as ROTATION_EXPIRED without changes', async () => {
    await rejected([[line(FOCUS_FRAGMENT)], { weekId: '2026-11-09' }], 'ROTATION_EXPIRED');
    t.mock.timers.setTime(NEXT_NOW);
    await rejected([[line(FOCUS_FRAGMENT)], { weekId: WEEK }], 'ROTATION_EXPIRED');
  });

  await t.test('D: a purchase that does not fit is rejected atomically with INVENTORY_FULL: no Gold and no stock consumed', async () => {
    stored.inventory.loadout = Array.from({ length: 29 }, (_, slot) => filler(slot));
    await rejected([[line(FOCUS_FRAGMENT, 2)], {}], 'INVENTORY_FULL');
    assert.equal(purchasedOf(FOCUS_FRAGMENT), 0); assert.equal(stored.inventory.currency, GOLD);
    assert.deepEqual(events.map(event => [event.operation, event.details.source]), [['capacity_block', 'trade']], 'only the existing capacity-block analytics is recorded');
    await trade([line(FOCUS_FRAGMENT, 1)]);
    assert.equal(stored.inventory.loadout.length, 30, 'one free slot fits exactly one gem');
    assert.equal(purchasedOf(FOCUS_FRAGMENT), 1);
  });

  await t.test('D: not enough Gold is rejected INSUFFICIENT_FUNDS with the stock untouched', async () => {
    stored.inventory.currency = 99;
    await rejected([[line(FOCUS_FRAGMENT, 2)], {}], 'INSUFFICIENT_FUNDS');
    assert.equal(purchasedOf(FOCUS_FRAGMENT), 0);
  });

  await t.test('D: replaying a transaction id returns the stored result without spending again; a different cart under the id is refused', async () => {
    const body = { transactionId: 'same', expectedRevision: 4, weekId: WEEK, purchases: [line(FOCUS_FRAGMENT, 2)], sales: [] };
    const first = await Inventory.shopTrade(accountId, body);
    const replay = await Inventory.shopTrade(accountId, body);
    assert.equal(first.alreadySecured, false); assert.equal(replay.alreadySecured, true);
    assert.deepEqual({ ...replay, alreadySecured: false }, first);
    assert.equal(stored.inventory.currency, GOLD - 100); assert.equal(purchasedOf(FOCUS_FRAGMENT), 2); assert.equal(writes, 1);
    assert.equal(stored.inventory.loadout.length, 2);
    await assert.rejects(() => Inventory.shopTrade(accountId, { ...body, purchases: [line(FOCUS_FRAGMENT, 3)] }), { errorCode: 'TRANSACTION_ID_REUSED' });
    assert.equal(writes, 1);
    await EconomyTelemetry.flush(); assert.equal(events.length, 1, 'the replay emits no second event');
  });

  await t.test('D: a stale revision is a REVISION_CONFLICT and consumes no stock', async () => {
    await rejected([[line(FOCUS_FRAGMENT)], { expectedRevision: 3 }], 'REVISION_CONFLICT');
  });

  await t.test('TASK-362: the elemental gems have no permanent offer and their removed sizes are no loot at all: nothing is sold, nothing changes', async () => {
    for (const type of ['FIRE', 'ICE', 'LIGHTNING', 'TOXIC']) {
      for (const size of ['FRAGMENT', 'SHARD', 'PERFECT']) {
        await rejected([[line(`GEM_${type}_${size}`)], {}], 'ITEM_NOT_OFFERED', 404);
        await rejected([[line(`GEM_${type}_${size}`)], { merchant: 'arcanist' }], 'INVALID_MERCHANT_ITEM', 422);
      }
    }
    const permanent = (await Inventory.getCommercialState(accountId)).offers.permanentGems;
    assert.equal(permanent.length, 18); assert.ok(permanent.every(offer => !/^GEM_(FIRE|ICE|LIGHTNING|TOXIC)_/.test(offer.lootId)));
    assert.equal(stored.inventory.currency, GOLD);
  });

  await t.test('D: Perfect gems, special gems and the materials are not offered (404 ITEM_NOT_OFFERED, 422 for the Arcanist) and never change anything', async () => {
    for (const lootId of ['GEM_ENERGY_PERFECT', 'GEM_SWIFTNESS_PERFECT', 'GEM_HEALING_GEM', 'GEM_STABILITY_GEM', 'GEM_RECOVERY_GEM', 'RES_ATTUNEMENT_GEM']) {
      await rejected([[line(lootId)], {}], 'ITEM_NOT_OFFERED', 404);
      await rejected([[line(lootId)], { merchant: 'arcanist' }], 'INVALID_MERCHANT_ITEM', 422);
    }
    assert.equal(stored.inventory.currency, GOLD);
  });

  await t.test('merchant: the Arcanist sells gems; the General merchant and the Blacksmith refuse them', async () => {
    await rejected([[line(FOCUS_FRAGMENT)], { merchant: 'general' }], 'INVALID_MERCHANT_ITEM', 422);
    await rejected([[line(FOCUS_FRAGMENT)], { merchant: 'blacksmith' }], 'INVALID_MERCHANT_ITEM', 422);
    await trade([line(FOCUS_FRAGMENT)], { merchant: 'arcanist' });
    assert.equal(stored.appliedShopReceipts[0].intent.merchant, 'arcanist');
    assert.equal(purchasedOf(FOCUS_FRAGMENT), 1);
  });

  await t.test('Rune Fragment: a permanent General offer at 40 Gold with a weekly stock of 10 per player, bought like the Health Potion in the cart and the single purchase', async () => {
    const potion = await trade([line('CON_HEALTH_POTION', 5)], { merchant: 'general' });
    assert.equal(potion.currency, GOLD - 200);
    const rune = await trade([line('RES_RUNE_FRAGMENT', 5)], { merchant: 'general' });
    assert.equal(rune.currency, GOLD - 200 - 200);
    assert.deepEqual(stored.inventory.loadout, [{ slot: 0, lootId: 'CON_HEALTH_POTION', amount: 5 }, { slot: 1, lootId: 'RES_RUNE_FRAGMENT', amount: 5 }],
      'one stack with no instance, exactly like the potion');
    await EconomyTelemetry.flush();
    const [event] = events;
    assert.deepEqual(event.gold.map(({ category, offerType, amount }) => ({ category, offerType, amount })), [{ category: 'purchase', offerType: 'consumable', amount: 200 }]);
    // TASK-365 S5: the Rune Fragment spends a weekly quota of 10 per player; the Health Potion is unlimited and keeps no counter.
    assert.equal(purchasedOf('RES_RUNE_FRAGMENT'), 5); assert.equal(purchasedOf('CON_HEALTH_POTION'), 0);
    await trade([line('CON_HEALTH_POTION', 50)], { merchant: 'general' });
    assert.equal(purchasedOf('CON_HEALTH_POTION'), 0, 'any amount of an unlimited consumable, and no counter');
    const gold = stored.inventory.currency;
    await rejected([[line('RES_RUNE_FRAGMENT', 6)], { merchant: 'general' }], 'STOCK_EXHAUSTED');
    assert.equal(stored.inventory.currency, gold); assert.equal(purchasedOf('RES_RUNE_FRAGMENT'), 5);
    await trade([line('RES_RUNE_FRAGMENT', 2)]);
    const single = await Inventory.shopBuy(accountId, 'RES_RUNE_FRAGMENT', 3, 0, stored.revision, 'single-rune');
    assert.equal(single.currency, gold - 80 - 120);
    assert.equal(stored.inventory.loadout.find(entry => entry.lootId === 'RES_RUNE_FRAGMENT').amount, 10, 'purchases merge into the one stack');
    assert.equal(purchasedOf('RES_RUNE_FRAGMENT'), 10, 'the single purchase spends the same quota');
    await rejected([[line('RES_RUNE_FRAGMENT')], {}], 'STOCK_EXHAUSTED');
    await assert.rejects(() => Inventory.shopBuy(accountId, 'RES_RUNE_FRAGMENT', 1, 0, stored.revision, 'single-rune-11'), { errorCode: 'STOCK_EXHAUSTED' });
  });

  await t.test('Rune Fragment: capacity is respected like any stack, a replayed transaction charges once, and rejections change nothing', async () => {
    stored.inventory.loadout = Array.from({ length: 30 }, (_, slot) => filler(slot));
    await rejected([[line('RES_RUNE_FRAGMENT', 3)], { merchant: 'general' }], 'INVENTORY_FULL');
    assert.equal(purchasedOf('RES_RUNE_FRAGMENT'), 0, 'a purchase rejected for capacity does not consume the weekly stock');
    stored.inventory.loadout = [...Array.from({ length: 29 }, (_, slot) => filler(slot)), { slot: 29, lootId: 'RES_RUNE_FRAGMENT', amount: 2 }];
    await trade([line('RES_RUNE_FRAGMENT', 5)]);
    assert.equal(stored.inventory.loadout.find(entry => entry.lootId === 'RES_RUNE_FRAGMENT').amount, 7, 'an existing stack still takes more with a full inventory');
    const body = { transactionId: 'rune-same', expectedRevision: stored.revision, weekId: WEEK, purchases: [line('RES_RUNE_FRAGMENT', 2)], sales: [] };
    const gold = stored.inventory.currency;
    await Inventory.shopTrade(accountId, body);
    const replay = await Inventory.shopTrade(accountId, body);
    assert.equal(replay.alreadySecured, true); assert.equal(stored.inventory.currency, gold - 80);
    assert.equal(stored.inventory.loadout.find(entry => entry.lootId === 'RES_RUNE_FRAGMENT').amount, 9);
    assert.equal(purchasedOf('RES_RUNE_FRAGMENT'), 7, 'the replay did not spend the quota twice');
    await rejected([[line('RES_RUNE_FRAGMENT', 4)], {}], 'STOCK_EXHAUSTED'); // 3 units left this week
    stored.inventory.currency = 39;
    await rejected([[line('RES_RUNE_FRAGMENT')], {}], 'INSUFFICIENT_FUNDS');
  });

  await t.test('Rune Fragment: the Arcanist and the Blacksmith do not sell it; the Attunement Gem is still not on offer anywhere', async () => {
    for (const merchant of ['arcanist', 'blacksmith']) await rejected([[line('RES_RUNE_FRAGMENT')], { merchant }], 'INVALID_MERCHANT_ITEM', 422);
    await rejected([[line('RES_ATTUNEMENT_GEM')], { merchant: 'general' }], 'INVALID_MERCHANT_ITEM', 422);
    await rejected([[line('RES_ATTUNEMENT_GEM')], {}], 'ITEM_NOT_OFFERED', 404);
    await assert.rejects(() => Inventory.shopBuy(accountId, 'RES_ATTUNEMENT_GEM', 1, 0, stored.revision, 'single-attunement'), { errorCode: 'ITEM_NOT_OFFERED' });
    const general = await Inventory.getCommercialState(accountId, 'general');
    const offer = general.offers.permanent.find(entry => entry.lootId === 'RES_RUNE_FRAGMENT');
    assert.deepEqual([offer.merchant, offer.buyPrice, offer.stock, offer.remainingStock], ['general', 40, 10, 10]);
    assert.deepEqual(general.offers.permanent.map(entry => [entry.lootId, entry.buyPrice]),
      [['CON_HEALTH_POTION', 40], ['CON_MANA_POTION', 40], ['CON_MANA_FRAGMENT', 16], ['RES_RUNE_FRAGMENT', 40]], 'the consumables are unchanged');
    for (const merchant of ['arcanist', 'blacksmith']) assert.equal(JSON.stringify((await Inventory.getCommercialState(accountId, merchant)).offers).includes('RES_RUNE_FRAGMENT'), false);
  });

  await t.test('merchant: the Arcanist buys every gem from the player at the General price and keeps each sale in the buyback ledger', async () => {
    const entry = (slot, n, lootId, secondaryEffect) => ({ slot, amount: 1, lootId, instance: { instanceId: n.toString(16).padStart(24, '0'), origin: 'dungeon', ...(secondaryEffect ? { secondaryEffect } : {}) } });
    const gems = [entry(0, 1, FOCUS_FRAGMENT), entry(1, 2, 'GEM_SWIFTNESS_PERFECT', 'FOCUS'), entry(2, 3, 'GEM_HEALING_GEM'), entry(3, 4, 'GEM_FIRE_GEM')];
    const sales = gems.map(gem => ({ lootId: gem.lootId, amount: 1, sourceSlot: gem.slot }));
    const unit = gem => Inventory.saleUnitValue(gem.lootId, gem.instance);
    assert.deepEqual(gems.map(unit), [15, 1050, 450, 225]);
    stored.inventory.loadout = structuredClone(gems);
    const response = await trade([], { sales, merchant: 'arcanist' });
    assert.equal(response.currency, GOLD + 15 + 1050 + 450 + 225); assert.deepEqual(response.loadout, []);
    assert.deepEqual(response.buyback.entries.map(({ lootId, amount, unitPrice }) => [lootId, amount, unitPrice]),
      gems.map(gem => [gem.lootId, 1, Math.ceil(unit(gem) * 1.5)]));
    assert.deepEqual(stored.inventory.buyback.entries.map(item => item.instance), gems.map(gem => gem.instance), 'the instances are kept whole');
    assert.equal(stored.appliedShopReceipts[0].intent.merchant, 'arcanist');
    const purchased = stored.inventory.weeklyStock.purchased;
    assert.equal(purchased instanceof Map ? purchased.size : Object.keys(purchased ?? {}).length, 0, 'selling consumes no catalog stock');
    // The same sale through the General merchant or with no merchant pays the same.
    for (const merchant of ['general', undefined]) {
      stored = character(accountId); stored.inventory.loadout = structuredClone(gems);
      const same = await trade([], { sales, ...(merchant ? { merchant } : {}) });
      assert.equal(same.currency, GOLD + 15 + 1050 + 450 + 225, String(merchant));
    }
  });

  await t.test('merchant: the Arcanist still refuses what it never bought, and the Blacksmith still refuses a gem sale', async () => {
    stored.inventory.loadout = [{ slot: 0, amount: 1, lootId: FOCUS_FRAGMENT, instance: { instanceId: 'a'.repeat(24), origin: 'town' } },
      { slot: 1, lootId: 'RES_ATTUNEMENT_GEM', amount: 1 }, { slot: 2, lootId: 'RES_SLIME_GEL', amount: 1 }];
    await rejected([[], { merchant: 'blacksmith', sales: [{ lootId: FOCUS_FRAGMENT, amount: 1, sourceSlot: 0 }] }], 'INVALID_MERCHANT_ITEM', 422);
    await rejected([[], { merchant: 'arcanist', sales: [{ lootId: 'RES_ATTUNEMENT_GEM', amount: 1, sourceSlot: 1 }] }], 'INVALID_MERCHANT_ITEM', 422);
    await rejected([[], { merchant: 'arcanist', sales: [{ lootId: 'RES_SLIME_GEL', amount: 1, sourceSlot: 2 }] }], 'INVALID_MERCHANT_ITEM', 422);
  });

  await t.test('schema: below schema 4 a gem cannot be an instance, so the purchase asks for the migration instead of stacking plain gems', async () => {
    stored = character(accountId, 3);
    await rejected([[line(FOCUS_FRAGMENT)], {}], 'INVENTORY_MIGRATION_REQUIRED');
  });

  await t.test('the single-item purchase never sells a gem: stock and week are only enforced by the cart', async () => {
    for (const lootId of [FOCUS_FRAGMENT, FOCUS_SHARD, 'GEM_FIRE_GEM', 'GEM_ENERGY_PERFECT']) {
      const before = structuredClone(stored);
      await assert.rejects(() => Inventory.shopBuy(accountId, lootId, 1, 50, stored.revision, `single-${lootId}`), { errorCode: 'ITEM_NOT_OFFERED', statusCode: 404 });
      assert.deepEqual(stored, before); assert.equal(writes, 0);
    }
  });

  await t.test('the offers the client receives carry the stock remaining for that player, and a new week shows the full stock', async () => {
    await trade([line(FOCUS_FRAGMENT, 2), line(FOCUS_SHARD, 3)]);
    const [gem] = rotatingIds(); await trade([line(gem)]);
    const state = await Inventory.getCommercialState(accountId, 'arcanist');
    assert.equal(state.weekId, WEEK); assert.equal(state.currency, stored.inventory.currency);
    const remaining = (list, lootId) => list.find(offer => offer.lootId === lootId).remainingStock;
    assert.equal(state.offers.permanentGems.length, 18); assert.equal(state.offers.rotatingGems.length, 5);
    assert.equal(remaining(state.offers.permanentGems, FOCUS_FRAGMENT), 4); assert.equal(remaining(state.offers.permanentGems, FOCUS_SHARD), 0);
    assert.equal(remaining(state.offers.permanentGems, ENERGY_FRAGMENT), 6); assert.equal(remaining(state.offers.permanentGems, 'GEM_ENERGY_SHARD'), 3);
    assert.equal(remaining(state.offers.rotatingGems, gem), 0);
    assert.equal(state.offers.rotatingGems.find(offer => offer.lootId !== gem).remainingStock, 1);
    assert.ok(state.offers.permanentGems.every(offer => offer.merchant === 'arcanist' && offer.stock >= 3));
    // Every merchant view stays as it was: the General merchant and the Blacksmith expose no gems; the all-merchant view carries them.
    assert.equal((await Inventory.getCommercialState(accountId, 'general')).offers.permanentGems, undefined);
    assert.equal((await Inventory.getCommercialState(accountId, 'blacksmith')).offers.permanentGems, undefined);
    assert.equal(remaining((await Inventory.getCommercialState(accountId)).offers.permanentGems, FOCUS_FRAGMENT), 4);
    // Next week: the counters of this week do not apply.
    t.mock.timers.setTime(NEXT_NOW);
    const next = await Inventory.getCommercialState(accountId, 'arcanist');
    assert.equal(next.weekId, NEXT_WEEK);
    assert.ok(next.offers.permanentGems.every(offer => offer.remainingStock === offer.stock), 'the full stock is back');
    assert.ok(next.offers.rotatingGems.every(offer => offer.remainingStock === 1));
  });

  await t.test('buyback does not consume or restore catalog stock', async () => {
    await trade([line(FOCUS_FRAGMENT, 6)]);
    const { loadout } = stored.inventory;
    const sold = await Inventory.shopSell(accountId, FOCUS_FRAGMENT, 1, 0, stored.revision, 'sell-one', loadout[0].slot);
    assert.equal(purchasedOf(FOCUS_FRAGMENT), 6, 'selling a gem back to the merchant does not free catalog stock');
    await rejected([[line(FOCUS_FRAGMENT)], {}], 'STOCK_EXHAUSTED');
    await Inventory.shopBuyback(accountId, sold.buyback.entries[0].entryId, 1, stored.revision, 'rebuy-one');
    assert.equal(purchasedOf(FOCUS_FRAGMENT), 6, 'buying it back does not consume stock either');
    assert.equal(stored.inventory.loadout.filter(entry => entry.lootId === FOCUS_FRAGMENT).length, 6);
  });

  await t.test('telemetry: a confirmed gem purchase is booked as purchase gold of offer type gem; the cart and its units are in the details', async () => {
    await trade([line(FOCUS_FRAGMENT, 2), line(FOCUS_SHARD)]);
    await EconomyTelemetry.flush();
    assert.equal(events.length, 1);
    const [event] = events;
    assert.equal(event.operation, 'trade'); assert.equal(event.goldSpent, 300);
    assert.deepEqual(event.gold.map(({ direction, category, offerType, amount }) => ({ direction, category, offerType, amount })),
      [{ direction: 'spent', category: 'purchase', offerType: 'gem', amount: 300 }]);
    assert.deepEqual(event.details.purchases, [{ lootId: FOCUS_FRAGMENT, amount: 2, cost: 100, offerType: 'gem' }, { lootId: FOCUS_SHARD, amount: 1, cost: 200, offerType: 'gem' }]);
  });

  await t.test('preserve: a non-gem cart (potions, this week utilities) buys exactly as before and touches no gem counter', async () => {
    const [utility] = getWeeklyRotation(NOW).utilities;
    await trade([line('CON_HEALTH_POTION', 3), line(utility.lootId)]);
    assert.equal(stored.inventory.currency, GOLD - 120 - utility.buyPrice);
    assert.equal(purchasedOf(utility.lootId), 1); assert.equal(purchasedOf('CON_HEALTH_POTION'), 0);
    assert.deepEqual(stored.inventory.loadout.map(entry => [entry.lootId, entry.amount]), [['CON_HEALTH_POTION', 3], [utility.lootId, 1]]);
    await rejected([[line(utility.lootId, utility.stock)], {}], 'STOCK_EXHAUSTED');
  });
});
