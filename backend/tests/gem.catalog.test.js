'use strict';
// TASK-343 S1 / TASK-362 S1 S4: the 43 gem definitions (Doc 25: conventional in four sizes, elemental and special in one), their socketability and the retired gems.
const test = require('node:test');
const assert = require('node:assert/strict');
const shop = require('../src/config/shopCatalog');
const { KNOWN_LOOT_IDS, isKnownLootId } = require('../src/config/itemCatalog');

const CONVENTIONAL = ['SWIFTNESS', 'FORTITUDE', 'PHYSICAL_PROTECTION', 'MAGIC_PROTECTION', 'GUARDIAN', 'ENERGY', 'MANA', 'AGILITY', 'FOCUS'];
const ELEMENTAL = ['FIRE', 'ICE', 'LIGHTNING', 'TOXIC'];
const SPECIAL = ['STABILITY', 'HEALING', 'RECOVERY'];
const SIZES = ['FRAGMENT', 'SHARD', 'GEM', 'PERFECT'];
// Doc 25 §13 placeholders per size: [sellValue, objectValue].
const VALUES = { FRAGMENT: [15, 20], SHARD: [60, 60], GEM: [225, 180], PERFECT: [825, 540] };
const SPECIAL_VALUES = [450, 300];

function expectedCatalog() {
  const expected = {};
  const add = (type, family, sizes) => {
    for (const size of sizes) {
      const [sellValue, objectValue] = family === 'special' ? SPECIAL_VALUES : VALUES[size];
      expected[`GEM_${type}_${size}`] = { type, size, family, socketable: family !== 'elemental', sellValue, objectValue };
    }
  };
  CONVENTIONAL.forEach(type => add(type, 'conventional', SIZES));
  ELEMENTAL.forEach(type => add(type, 'elemental', ['GEM']));
  SPECIAL.forEach(type => add(type, 'special', ['GEM']));
  return expected;
}

test('GEM_CATALOG holds exactly the 43 definitions with type, size, family, socketability and Doc 25 §13 values (elemental gems: one size, 225 sell, 180 ObjectValue each)', () => {
  const expected = expectedCatalog();
  assert.equal(Object.keys(expected).length, 43);
  assert.deepEqual(shop.GEM_CATALOG, expected);
  assert.equal(Object.isFrozen(shop.GEM_CATALOG), true);
  for (const entry of Object.values(shop.GEM_CATALOG)) assert.equal(Object.isFrozen(entry), true);
});

test('only conventional and special gems are socketable; elemental gems and both materials never are', () => {
  for (const [lootId, gem] of Object.entries(shop.GEM_CATALOG)) {
    assert.equal(shop.isSocketableGem(lootId), gem.family !== 'elemental', lootId);
  }
  for (const lootId of ['RES_ATTUNEMENT_GEM', 'RES_RUNE_FRAGMENT', 'RES_RUBY_GEM', 'RES_WITHERED_BONE', 'arming_sword', '', null, undefined]) {
    assert.equal(shop.isSocketableGem(lootId), false, String(lootId));
    assert.equal(shop.isGemLootId(lootId), false, String(lootId));
  }
  assert.equal(shop.isGemLootId('GEM_FIRE_GEM'), true);
  assert.equal(shop.isGemLootId('GEM_SWIFTNESS_PERFECT'), true);
  assert.equal(Object.keys(shop.GEM_CATALOG).filter(shop.isSocketableGem).length, 43 - 4);
});

test('TASK-362 S1: elemental gems exist only as GEM; the twelve removed sizes are not definitions, not known loot and not buildable', () => {
  const removed = ELEMENTAL.flatMap(type => ['FRAGMENT', 'SHARD', 'PERFECT'].map(size => `GEM_${type}_${size}`));
  assert.equal(removed.length, 12);
  for (const lootId of removed) {
    assert.equal(Object.hasOwn(shop.GEM_CATALOG, lootId), false, lootId);
    assert.equal(shop.isGemLootId(lootId), false, lootId);
    assert.equal(isKnownLootId(lootId), false, lootId);
    assert.equal(shop.gemBuyPrice(lootId), null, lootId);
  }
  for (const type of ELEMENTAL) {
    const lootId = `GEM_${type}_GEM`;
    assert.equal(shop.gemLootId(type, 'GEM'), lootId);
    for (const size of ['FRAGMENT', 'SHARD', 'PERFECT']) assert.equal(shop.gemLootId(type, size), null, `${type} ${size}`);
    assert.deepEqual(shop.GEM_CATALOG[lootId], { type, size: 'GEM', family: 'elemental', socketable: false, sellValue: 225, objectValue: 180 });
    assert.equal(shop.gemBuyPrice(lootId), 750);
    assert.equal(isKnownLootId(lootId), true);
  }
});

test('gemLootId builds the GEM_<TYPE>_<SIZE> identifier of an existing definition only', () => {
  assert.equal(shop.gemLootId('SWIFTNESS', 'SHARD'), 'GEM_SWIFTNESS_SHARD');
  assert.equal(shop.gemLootId('HEALING', 'GEM'), 'GEM_HEALING_GEM');
  assert.equal(shop.gemLootId('HEALING', 'PERFECT'), null, 'special gems exist only as GEM size');
  assert.equal(shop.gemLootId('NOPE', 'GEM'), null);
});

test('placeholder Ruby/Sapphire gems are retired from every backend catalog; Attunement Gem is a plain material', () => {
  for (const lootId of ['RES_RUBY_GEM', 'RES_SAPPHIRE_GEM']) {
    assert.equal(Object.hasOwn(shop.GEM_CATALOG, lootId), false);
    assert.equal(Object.hasOwn(shop.SELL_CATALOG, lootId), false);
    assert.equal(Object.hasOwn(shop.BUY_CATALOG, lootId), false);
    assert.equal(Object.hasOwn(shop.EQUIPMENT_TEMPLATES, lootId), false);
    assert.equal(KNOWN_LOOT_IDS.has(lootId), false);
    assert.equal(isKnownLootId(lootId), false);
  }
  assert.equal(Object.hasOwn(shop.GEM_CATALOG, 'RES_ATTUNEMENT_GEM'), false);
  assert.equal(isKnownLootId('RES_ATTUNEMENT_GEM'), true);
  // TASK-350 S4 (Doc 25 section 13): the Attunement Gem sells for 75 (it was 70).
  assert.deepEqual(shop.getSellOffer('RES_ATTUNEMENT_GEM'), { sellValue: 75 });
  assert.equal(shop.isItemSellable('RES_ATTUNEMENT_GEM'), true);
});

test('every gem is known to the registry and sells for its catalog value; a buy price exists for three sizes, but BUY_CATALOG stays free of gems: the offers of a week come from the gem catalog (tests/gem.shop.catalog.test.js)', () => {
  // Doc 25 section 13: Fragmento 50, Esquirla 200, Gema 750 Gold; the Perfecta and the special gems are never bought.
  const BUY_PRICE = { FRAGMENT: 50, SHARD: 200, GEM: 750, PERFECT: null };
  for (const [lootId, gem] of Object.entries(expectedCatalog())) {
    assert.equal(isKnownLootId(lootId), true, lootId);
    assert.deepEqual(shop.getSellOffer(lootId), { sellValue: gem.sellValue }, lootId);
    assert.equal(shop.gemBuyPrice(lootId), gem.family === 'special' ? null : BUY_PRICE[gem.size], `${lootId} buy price`);
    assert.equal(shop.getBuyOffer(lootId), null, `${lootId} is not an offer`);
    assert.equal(shop.isItemBuyable(lootId), false, `${lootId} is not buyable`);
    assert.equal(Object.hasOwn(shop.BUY_CATALOG, lootId), false, `${lootId} is not in the buy catalog`);
  }
});
