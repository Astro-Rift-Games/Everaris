'use strict';
// TASK-350 S4 (Doc 25 section 13): buy price, sell value and ObjectValue of every gem and of the two materials. The numbers below are
// the Doc table, typed here on purpose: the production tables and the instance-level functions must reproduce them.
const test = require('node:test');
const assert = require('node:assert/strict');
const economy = require('../src/config/gemEconomy');
const shop = require('../src/config/shopCatalog');
const { createGem, gemSellValue, gemObjectValue, socketedGemSellValue, socketedGemObjectValue } = require('../src/services/ItemInstances');

const { GEM_FAMILIES, GEM_CATALOG } = shop;
const SIZES = ['FRAGMENT', 'SHARD', 'GEM', 'PERFECT'];
// Doc 25 section 13, conventional and elemental gems: size -> [buy, sell, ObjectValue]; no buy price for the Perfecta.
const BY_SIZE = { FRAGMENT: [50, 15, 20], SHARD: [200, 60, 60], GEM: [750, 225, 180], PERFECT: [null, 825, 540] };
const SECONDARY = { conventional: [null, 1050, 675], special: [null, 1300, 840] };
const SPECIAL = [null, 450, 300];
const MATERIALS = { RES_RUNE_FRAGMENT: [40, 12, 15], RES_ATTUNEMENT_GEM: [null, 75, 100] };
const row = ([buyPrice, sellValue, objectValue]) => ({ buyPrice, sellValue, objectValue });
const gemId = (type, size) => `GEM_${type}_${size}`;
const bareFamilies = ['conventional'];
// Doc 25 section 13 (TASK-362): the elemental gems have one size, with fixed values independent of the element.
const ELEMENTAL = [750, 225, 180];

test('the value tables hold exactly the Doc 25 section 13 rows, once, frozen', () => {
  assert.deepEqual(economy.GEM_VALUES_BY_SIZE, Object.fromEntries(SIZES.map(size => [size, row(BY_SIZE[size])])));
  assert.deepEqual(economy.PERFECT_SECONDARY_VALUES, { conventional: row(SECONDARY.conventional), special: row(SECONDARY.special) });
  assert.deepEqual(economy.SPECIAL_GEM_VALUES, row(SPECIAL));
  assert.deepEqual(economy.ELEMENTAL_GEM_VALUES, row(ELEMENTAL));
  assert.deepEqual(economy.MATERIAL_VALUES, Object.fromEntries(Object.entries(MATERIALS).map(([lootId, values]) => [lootId, row(values)])));
  for (const table of [economy.GEM_VALUES_BY_SIZE, economy.PERFECT_SECONDARY_VALUES, economy.SPECIAL_GEM_VALUES, economy.ELEMENTAL_GEM_VALUES, economy.MATERIAL_VALUES]) {
    assert.equal(Object.isFrozen(table), true);
  }
});

test('conventional gems: buy 50 / 200 / 750 for Fragmento / Esquirla / Gema, none for the Perfecta; sell 15 / 60 / 225 / 825; ObjectValue 20 / 60 / 180 / 540', () => {
  for (const family of bareFamilies) {
    for (const type of GEM_FAMILIES[family]) {
      for (const size of SIZES) {
        const lootId = gemId(type, size);
        const [buyPrice, sellValue, objectValue] = BY_SIZE[size];
        assert.equal(shop.gemBuyPrice(lootId), buyPrice, `${lootId} buy`);
        assert.equal(GEM_CATALOG[lootId].sellValue, sellValue, `${lootId} catalog sell`);
        assert.equal(GEM_CATALOG[lootId].objectValue, objectValue, `${lootId} catalog ObjectValue`);
        assert.equal(gemSellValue(lootId), sellValue, `${lootId} instance sell`);
        assert.equal(gemObjectValue(lootId), objectValue, `${lootId} instance ObjectValue`);
        assert.deepEqual(shop.getSellOffer(lootId), { sellValue }, `${lootId} sell offer`);
      }
    }
  }
});

test('TASK-362 S1: elemental gems (Fuego, Hielo, Electricidad, Toxico): one size, buy 750, sell 225, ObjectValue 180, the same for every element', () => {
  assert.deepEqual([...GEM_FAMILIES.elemental], ['FIRE', 'ICE', 'LIGHTNING', 'TOXIC']);
  assert.deepEqual(Object.keys(GEM_CATALOG).filter(lootId => GEM_CATALOG[lootId].family === 'elemental'), GEM_FAMILIES.elemental.map(type => gemId(type, 'GEM')));
  for (const type of GEM_FAMILIES.elemental) {
    const lootId = gemId(type, 'GEM');
    const [buyPrice, sellValue, objectValue] = ELEMENTAL;
    assert.equal(shop.gemBuyPrice(lootId), buyPrice, `${lootId} buy`);
    assert.equal(GEM_CATALOG[lootId].sellValue, sellValue, `${lootId} catalog sell`);
    assert.equal(GEM_CATALOG[lootId].objectValue, objectValue, `${lootId} catalog ObjectValue`);
    assert.equal(gemSellValue(lootId), sellValue, `${lootId} instance sell`);
    assert.equal(gemObjectValue(lootId), objectValue, `${lootId} instance ObjectValue`);
    assert.deepEqual(shop.getSellOffer(lootId), { sellValue }, `${lootId} sell offer`);
  }
});

test('a Perfecta with a secondary effect: conventional secondary sells 1050 and is worth 675, special secondary sells 1300 and is worth 840; neither has a buy price', () => {
  for (const family of bareFamilies) {
    for (const type of GEM_FAMILIES[family]) {
      const lootId = gemId(type, 'PERFECT');
      for (const [category, secondaries] of [['conventional', GEM_FAMILIES.conventional], ['special', GEM_FAMILIES.special]]) {
        const [, sellValue, objectValue] = SECONDARY[category];
        // The secondary never duplicates the principal effect, so a conventional Perfecta skips its own type.
        for (const secondary of secondaries.filter(candidate => candidate !== type)) {
          const { instance } = createGem(lootId, 'dungeon', secondary);
          assert.equal(gemSellValue(lootId, instance), sellValue, `${lootId} + ${secondary} sell`);
          assert.equal(gemObjectValue(lootId, instance), objectValue, `${lootId} + ${secondary} ObjectValue`);
        }
      }
      assert.equal(shop.gemBuyPrice(lootId), null, `${lootId} is never bought, with or without a secondary`);
    }
  }
});

test('a Perfecta without a secondary keeps 825 / 540, and the catalog entry never changes with the instance', () => {
  const { lootId, instance } = createGem('GEM_SWIFTNESS_PERFECT', 'town');
  assert.equal(Object.hasOwn(instance, 'secondaryEffect'), false);
  assert.equal(gemSellValue(lootId, instance), 825);
  assert.equal(gemObjectValue(lootId, instance), 540);
  assert.equal(GEM_CATALOG[lootId].sellValue, 825);
  assert.equal(GEM_CATALOG[lootId].objectValue, 540);
});

test('special gems (size Gema only): no buy price, sell 450, ObjectValue 300', () => {
  assert.deepEqual([...GEM_FAMILIES.special], ['STABILITY', 'HEALING', 'RECOVERY']);
  for (const type of GEM_FAMILIES.special) {
    const lootId = gemId(type, 'GEM');
    assert.equal(shop.gemBuyPrice(lootId), SPECIAL[0], `${lootId} buy`);
    assert.equal(gemSellValue(lootId), SPECIAL[1], `${lootId} sell`);
    assert.equal(gemObjectValue(lootId), SPECIAL[2], `${lootId} ObjectValue`);
    assert.equal(GEM_CATALOG[lootId].sellValue, SPECIAL[1]);
    assert.equal(GEM_CATALOG[lootId].objectValue, SPECIAL[2]);
    assert.equal(shop.getSellOffer(lootId).sellValue, SPECIAL[1]);
  }
});

test('materials: Rune Fragment buys 40, sells 12, is worth 15; Attunement Gem has no buy price, sells 75 (it was 70), is worth 100', () => {
  for (const [lootId, [buyPrice, sellValue, objectValue]] of Object.entries(MATERIALS)) {
    assert.deepEqual(economy.MATERIAL_VALUES[lootId], { buyPrice, sellValue, objectValue }, lootId);
    assert.deepEqual(shop.getSellOffer(lootId), { sellValue }, `${lootId} sell offer follows the table`);
    assert.equal(shop.isItemSellable(lootId), true);
  }
});

test('a buy price exists for three gem sizes and the Rune Fragment; only the Rune Fragment is in the buy catalog (permanent General offer), no gem is', () => {
  for (const type of GEM_FAMILIES.conventional) {
    assert.equal(shop.gemBuyPrice(gemId(type, 'FRAGMENT')), 50);
    assert.equal(shop.gemBuyPrice(gemId(type, 'SHARD')), 200);
    assert.equal(shop.gemBuyPrice(gemId(type, 'GEM')), 750);
  }
  for (const type of GEM_FAMILIES.elemental) assert.equal(shop.gemBuyPrice(gemId(type, 'GEM')), 750);
  for (const lootId of [...Object.keys(GEM_CATALOG), 'RES_ATTUNEMENT_GEM']) {
    assert.equal(shop.getBuyOffer(lootId), null, `${lootId} is not an offer`);
    assert.equal(shop.isItemBuyable(lootId), false, `${lootId} is not buyable`);
    assert.equal(Object.hasOwn(shop.BUY_CATALOG, lootId), false, `${lootId} is not in the buy catalog`);
  }
  // TASK-350 S6 (user decision): the Rune Fragment is a permanent offer of the General merchant at the price of the value table.
  assert.deepEqual(shop.getBuyOffer('RES_RUNE_FRAGMENT'), { buyPrice: MATERIALS.RES_RUNE_FRAGMENT[0], isFree: false });
  assert.equal(shop.isItemBuyable('RES_RUNE_FRAGMENT'), true);
  for (const lootId of ['arming_sword', 'RES_WITHERED_BONE', 'GEM_NOPE_GEM', '', null, undefined]) assert.equal(shop.gemBuyPrice(lootId), null, String(lootId));
});

test('the instance functions agree with the catalog for every gem without an instance, and value nothing for a non-gem', () => {
  for (const [lootId, gem] of Object.entries(GEM_CATALOG)) {
    assert.equal(gemSellValue(lootId), gem.sellValue, lootId);
    assert.equal(gemObjectValue(lootId), gem.objectValue, lootId);
    assert.equal(gemSellValue(lootId, { instanceId: 'a'.repeat(24), origin: 'town' }), gem.sellValue, `${lootId} with a plain instance`);
  }
  for (const lootId of ['arming_sword', 'RES_ATTUNEMENT_GEM', 'GEM_NOPE_GEM', '', null, undefined]) {
    assert.equal(gemSellValue(lootId), 0, String(lootId));
    assert.equal(gemObjectValue(lootId), 0, String(lootId));
  }
});

test('only a Perfecta carries a secondary value: the field is ignored on every other size and on an unknown effect', () => {
  assert.equal(gemSellValue('GEM_SWIFTNESS_GEM', { secondaryEffect: 'FORTITUDE' }), 225);
  assert.equal(gemObjectValue('GEM_SWIFTNESS_GEM', { secondaryEffect: 'HEALING' }), 180);
  assert.equal(gemSellValue('GEM_HEALING_GEM', { secondaryEffect: 'STABILITY' }), 450);
  assert.equal(gemSellValue('GEM_SWIFTNESS_PERFECT', { secondaryEffect: 'NOT_AN_EFFECT' }), 825);
  assert.equal(gemObjectValue('GEM_FIRE_GEM', { secondaryEffect: 'FORTITUDE' }), 180, 'an elemental gem has no secondary value');
  assert.equal(gemObjectValue('GEM_SWIFTNESS_PERFECT', { secondaryEffect: 'FIRE' }), 540, 'an elemental type is never a secondary effect');
});

test('an installed gem is valued like a loose one: sockets carry the lootId and the secondary on the same object', () => {
  const socket = (lootId, extra = {}) => ({ instanceId: 'b'.repeat(24), lootId, origin: 'town', ...extra });
  assert.equal(socketedGemObjectValue(null), 0);
  assert.equal(socketedGemObjectValue(socket('GEM_SWIFTNESS_GEM')), 180);
  assert.equal(socketedGemObjectValue(socket('GEM_SWIFTNESS_PERFECT')), 540);
  assert.equal(socketedGemObjectValue(socket('GEM_SWIFTNESS_PERFECT', { secondaryEffect: 'FORTITUDE' })), 675);
  assert.equal(socketedGemObjectValue(socket('GEM_SWIFTNESS_PERFECT', { secondaryEffect: 'RECOVERY' })), 840);
  assert.equal(socketedGemSellValue(socket('GEM_SWIFTNESS_PERFECT', { secondaryEffect: 'RECOVERY' })), 1300);
  assert.equal(socketedGemSellValue(socket('GEM_HEALING_GEM')), 450);
});

test('legacy v3 installed gems keep their flat value of 70; a v3 string that is a catalog id takes its ObjectValue', () => {
  for (const legacy of ['RES_RUBY_GEM', 'RES_SAPPHIRE_GEM', 'RES_ATTUNEMENT_GEM']) {
    assert.equal(socketedGemObjectValue(legacy), 70, legacy);
    assert.equal(socketedGemSellValue(legacy), 70, legacy);
  }
  assert.equal(socketedGemObjectValue('GEM_FORTITUDE_FRAGMENT'), 20);
  assert.equal(socketedGemObjectValue('GEM_NOT_A_GEM'), 0);
});
