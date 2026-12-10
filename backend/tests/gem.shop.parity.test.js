'use strict';
// TASK-350 S6 (Doc 25 section 13, Doc 23 section 3): the shared wire fixture of the Arcanist gem catalog that Unity mirrors (T5). It lists the
// permanent offers (loot id, price, weekly stock, merchant), an example weekly rotation for a fixed week id, and example responses of the catalog
// request (GET /character/me/inventory/shop/state?merchant=arcanist) showing the stock remaining for a player. Every value is produced by the
// production catalog and by `InventoryService.getCommercialState`, never typed into the fixture; this test pins the published file to them.
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');

// ---- fixture builder (the published file is regenerated from this block with WRITE_GEM_SHOP_WIRE_FIXTURE=1, see the first test) ----
const { mock } = require('node:test');
const Character = require('../src/models/Character');
const shop = require('../src/config/shopCatalog');
const rotation = require('../src/services/CommerceRotationService');
const InventoryService = require('../src/services/InventoryService');
const { EQUIPMENT_SLOTS } = require('../src/config/equipmentSlots');

const WIRE_SCHEMA = 6;
const WEEK = '2026-11-16';
const NOW = Date.parse('2026-11-18T10:00:00Z');
const PLAYER = 'a'.repeat(24);

// The production catalog request for one stored player. The clock is fixed so the week is the pinned one.
async function catalogResponse(weeklyStock, now = NOW) {
  const doc = { _id: 'b'.repeat(24), accountId: PLAYER, revision: 7, appliedShopReceipts: [],
    inventory: { inventorySchemaVersion: WIRE_SCHEMA, currency: 2500, stash: [], loadout: [], weeklyStock,
      preparedEquipment: Object.fromEntries(EQUIPMENT_SLOTS.map(slot => [slot, null])), buyback: { sessionEpoch: 'town', entries: [] } } };
  const original = Character.findOne;
  Character.findOne = async () => structuredClone(doc);
  mock.timers.enable({ apis: ['Date'], now });
  try {
    return JSON.parse(JSON.stringify(await InventoryService.getCommercialState(PLAYER, 'arcanist')));
  } finally {
    mock.timers.reset(); Character.findOne = original;
  }
}

async function build() {
  const week = rotation.getWeeklyRotation(new Date(NOW));
  const rotatingTypes = week.rotatingGems.map(offer => offer.lootId);
  const [firstRotating] = rotatingTypes;
  const spent = { GEM_SWIFTNESS_FRAGMENT: 2, GEM_FORTITUDE_FRAGMENT: 6, GEM_SWIFTNESS_SHARD: 3, [firstRotating]: 1 };
  return {
    contract: 'gem-shop-wire-contract', schema: WIRE_SCHEMA, merchant: 'arcanist', weekId: WEEK,
    stateRequest: { method: 'GET', path: '/character/me/inventory/shop/state?merchant=arcanist' },
    permanentOffers: week.permanentGems,
    rotation: { weekId: week.weekId, nextRotationTimestamp: week.nextRotationTimestamp, offers: week.rotatingGems },
    stateResponses: [
      { name: 'freshPlayer', weeklyStock: {}, response: await catalogResponse({}) },
      { name: 'afterPurchases', weeklyStock: { weekId: WEEK, purchased: spent }, response: await catalogResponse({ weekId: WEEK, purchased: spent }) },
      { name: 'countersOfAPreviousWeek', weeklyStock: { weekId: '2026-11-09', purchased: spent }, response: await catalogResponse({ weekId: '2026-11-09', purchased: spent }) },
      { name: 'nextWeek', weeklyStock: { weekId: WEEK, purchased: spent }, response: await catalogResponse({ weekId: WEEK, purchased: spent }, Date.parse('2026-11-25T10:00:00Z')) }
    ],
    exampleRotatingTypes: rotatingTypes
  };
}
// ---- end fixture builder ----

const FIXTURE = path.join(__dirname, 'fixtures', 'gem-shop-wire-contract.json');
// The permanent offers are the conventional types only: the elemental gems have one size (TASK-362) and rotate at Gema size.
const TYPES = ['SWIFTNESS', 'FORTITUDE', 'PHYSICAL_PROTECTION', 'MAGIC_PROTECTION', 'GUARDIAN', 'ENERGY', 'MANA', 'AGILITY', 'FOCUS'];

test('the published fixture is exactly what the production catalog produces (the Unity test loads the same file)', async () => {
  // Maintainers regenerate it with: WRITE_GEM_SHOP_WIRE_FIXTURE=1 node --require ./tests/setup.js --test tests/gem.shop.parity.test.js
  if (process.env.WRITE_GEM_SHOP_WIRE_FIXTURE === '1') {
    fs.mkdirSync(path.dirname(FIXTURE), { recursive: true });
    fs.writeFileSync(FIXTURE, `${JSON.stringify(await build(), null, 2)}\n`);
  }
  const published = JSON.parse(fs.readFileSync(FIXTURE, 'utf8'));
  assert.deepEqual(published, JSON.parse(JSON.stringify(await build())), 'regenerate tests/fixtures/gem-shop-wire-contract.json from the production catalog');
  assert.deepEqual(Object.keys(published), ['contract', 'schema', 'merchant', 'weekId', 'stateRequest', 'permanentOffers', 'rotation', 'stateResponses', 'exampleRotatingTypes']);
});

test('the fixture lists the 18 permanent offers (conventional types only) with the Doc 25 section 13 prices and the weekly stock, sold by the Arcanist', () => {
  const { permanentOffers, merchant } = JSON.parse(fs.readFileSync(FIXTURE, 'utf8'));
  assert.equal(merchant, 'arcanist');
  assert.deepEqual(permanentOffers.map(offer => offer.lootId), [...TYPES.map(type => `GEM_${type}_FRAGMENT`), ...TYPES.map(type => `GEM_${type}_SHARD`)]);
  for (const offer of permanentOffers) {
    const fragment = offer.lootId.endsWith('_FRAGMENT');
    assert.deepEqual([offer.buyPrice, offer.stock, offer.merchant], [fragment ? 50 : 200, fragment ? 6 : 3, 'arcanist'], offer.lootId);
    assert.equal(offer.buyPrice, shop.gemBuyPrice(offer.lootId));
  }
});

test('the fixture rotation is the pinned week: 3 conventional and 2 elemental distinct Gema-size types at 750 Gold with stock 1 and the next Monday as its end', () => {
  const { rotation: example, weekId, exampleRotatingTypes } = JSON.parse(fs.readFileSync(FIXTURE, 'utf8'));
  assert.equal(weekId, '2026-11-16'); assert.equal(example.weekId, weekId);
  assert.equal(example.nextRotationTimestamp, Date.UTC(2026, 10, 23));
  assert.equal(example.offers.length, 5); assert.equal(new Set(example.offers.map(offer => offer.lootId)).size, 5);
  assert.deepEqual(example.offers.map(offer => shop.GEM_CATALOG[offer.lootId].family), ['conventional', 'conventional', 'conventional', 'elemental', 'elemental'],
    'three conventional types, then two elemental ones');
  for (const offer of example.offers) {
    assert.match(offer.lootId, /^GEM_[A-Z_]+_GEM$/); assert.ok(shop.GEM_CATALOG[offer.lootId].family !== 'special', 'special gems are never offered');
    assert.deepEqual([offer.buyPrice, offer.stock, offer.merchant], [750, 1, 'arcanist']);
  }
  assert.deepEqual(exampleRotatingTypes, example.offers.map(offer => offer.lootId));
});

test('the fixture catalog responses show the stock remaining for the player and reset it with the week, with no carry-over', () => {
  const { stateResponses, permanentOffers, exampleRotatingTypes } = JSON.parse(fs.readFileSync(FIXTURE, 'utf8'));
  assert.deepEqual(stateResponses.map(entry => entry.name), ['freshPlayer', 'afterPurchases', 'countersOfAPreviousWeek', 'nextWeek']);
  const remaining = (name, list, lootId) => stateResponses.find(entry => entry.name === name).response.offers[list].find(offer => offer.lootId === lootId).remainingStock;
  for (const entry of stateResponses) {
    assert.deepEqual(Object.keys(entry.response), ['merchant', 'weekId', 'nextRotationTimestamp', 'currency', 'revision', 'offers', 'buyback']);
    assert.equal(entry.response.merchant, 'arcanist');
    assert.equal(entry.response.offers.permanentGems.length, 18); assert.equal(entry.response.offers.rotatingGems.length, 5);
  }
  for (const offer of permanentOffers) assert.equal(remaining('freshPlayer', 'permanentGems', offer.lootId), offer.stock, `${offer.lootId} starts full`);
  for (const lootId of exampleRotatingTypes) assert.equal(remaining('freshPlayer', 'rotatingGems', lootId), 1);
  // 2 of 6 Swiftness Fragmentos spent, 6 of 6 Fortitude Fragmentos, 3 of 3 Swiftness Esquirlas and the first Gema of the week.
  assert.equal(remaining('afterPurchases', 'permanentGems', 'GEM_SWIFTNESS_FRAGMENT'), 4);
  assert.equal(remaining('afterPurchases', 'permanentGems', 'GEM_FORTITUDE_FRAGMENT'), 0);
  assert.equal(remaining('afterPurchases', 'permanentGems', 'GEM_SWIFTNESS_SHARD'), 0);
  assert.equal(remaining('afterPurchases', 'permanentGems', 'GEM_FORTITUDE_SHARD'), 3);
  assert.equal(remaining('afterPurchases', 'rotatingGems', exampleRotatingTypes[0]), 0);
  for (const lootId of exampleRotatingTypes.slice(1)) assert.equal(remaining('afterPurchases', 'rotatingGems', lootId), 1, lootId);
  for (const name of ['countersOfAPreviousWeek', 'nextWeek']) {
    const { response } = stateResponses.find(entry => entry.name === name);
    for (const offer of [...response.offers.permanentGems, ...response.offers.rotatingGems]) assert.equal(offer.remainingStock, offer.stock, `${name}: ${offer.lootId} is full again`);
  }
  assert.equal(stateResponses.find(entry => entry.name === 'nextWeek').response.weekId, '2026-11-23');
  assert.equal(stateResponses.find(entry => entry.name === 'afterPurchases').response.weekId, '2026-11-16');
});

test('the Arcanist fixture offers no Perfect gem, special gem, Rune Fragment (a General offer) or Attunement Gem anywhere', () => {
  const text = fs.readFileSync(FIXTURE, 'utf8');
  for (const forbidden of ['_PERFECT', 'GEM_STABILITY', 'GEM_HEALING', 'GEM_RECOVERY', 'RES_RUNE_FRAGMENT', 'RES_ATTUNEMENT_GEM']) assert.equal(text.includes(forbidden), false, forbidden);
});
