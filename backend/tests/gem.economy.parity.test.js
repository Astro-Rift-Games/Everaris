'use strict';
// TASK-350 S4/S5 (Doc 25 section 13): the shared wire fixture of the gem economy that Unity mirrors. It lists, for every gem loot id and
// secondary category, its buy price, sell value and ObjectValue, the two materials, and a set of legal equipment instances with the
// ObjectValue and the NPC sale price the server computes. Every number is produced by the production tables and functions below,
// never typed into the fixture; this test pins the published file to them and checks the Doc table and the legality of each piece.
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');

// ---- fixture builder (the published file is regenerated from this block with WRITE_GEM_ECONOMY_WIRE_FIXTURE=1, see the first test) ----
const shop = require('../src/config/shopCatalog');
const economy = require('../src/config/gemEconomy');
const { createGem, gemSellValue, gemObjectValue } = require('../src/services/ItemInstances');
const { objectValue } = require('../src/services/ItemUpgrades');
const InventoryService = require('../src/services/InventoryService');

const WIRE_SCHEMA = 6;
// 24 hex characters, the same id space as the other wire fixtures.
const fixtureId = n => n.toString(16).padStart(24, 'a');
const installed = (n, lootId, secondaryEffect) => ({ instanceId: fixtureId(n), lootId, origin: 'dungeon', ...(secondaryEffect === undefined ? {} : { secondaryEffect }) });

// [name, lootId, stored modifiers (undefined = the piece carries none)]. Every gem fits its piece (Doc 25 section 6 compatibility).
const PIECES = [
  ['weaponScalingTwoGems', 'arming_sword', { primary: { attribute: 'strength', grade: 'C' }, gemSocketCount: 2, gems: [installed(101, 'GEM_SWIFTNESS_GEM'), installed(102, 'GEM_SWIFTNESS_SHARD')] }],
  ['armorLevelOneGem', 'heavy_armor_breastplate', { upgradeLevel: 2, gemSocketCount: 1, gems: [installed(111, 'GEM_FORTITUDE_GEM')] }],
  ['weaponPerfectSpecialSecondary', 'arming_sword', { gemSocketCount: 1, gems: [installed(121, 'GEM_SWIFTNESS_PERFECT', 'RECOVERY')] }],
  ['weaponPerfectConventionalSecondary', 'arming_sword', { gemSocketCount: 1, gems: [installed(122, 'GEM_SWIFTNESS_PERFECT', 'FOCUS')] }],
  ['weaponPerfectNoSecondary', 'arming_sword', { gemSocketCount: 1, gems: [installed(123, 'GEM_SWIFTNESS_PERFECT')] }],
  ['armorImbuedWithGems', 'placeholder_armor', { upgradeLevel: 1, gemSocketCount: 2, gems: [installed(131, 'GEM_FOCUS_SHARD'), installed(132, 'GEM_MANA_FRAGMENT')], imbue: { element: 'FIRE', level: 2 } }],
  ['weaponImbuedWithGem', 'arming_sword', { primary: { attribute: 'strength', grade: 'E' }, gemSocketCount: 2, gems: [installed(141, 'GEM_SWIFTNESS_FRAGMENT'), null], imbue: { element: 'ICE', level: 3 } }],
  ['weaponScalingNoGems', 'arming_sword', { primary: { attribute: 'strength', grade: 'D' }, gemSocketCount: 1, gems: [null] }],
  ['armorLevelNoGems', 'heavy_armor_breastplate', { upgradeLevel: 3 }],
  ['armorImbuedNoGems', 'placeholder_armor', { upgradeLevel: 0, imbue: { element: 'TOXIC', level: 4 } }],
  ['weaponPlain', 'arming_sword', { gemSocketCount: 0, gems: [] }],
  ['weaponNoModifiers', 'arming_sword', undefined]
];

function instanceOf(modifiers, n = 1) {
  return { instanceId: fixtureId(n), ...(modifiers === undefined ? {} : { modifiers }) };
}

// A secondary effect of each category that is legal for the gem: never its own type.
const secondaryOf = (category, type) => (category === 'special' ? shop.GEM_FAMILIES.special : shop.GEM_FAMILIES.conventional).find(effect => effect !== type);

function gemRows() {
  return Object.entries(shop.GEM_CATALOG).flatMap(([lootId, gem]) => {
    const categories = gem.size === 'PERFECT' ? ['none', 'conventional', 'special'] : ['none'];
    return categories.map(category => {
      const secondaryEffect = category === 'none' ? null : secondaryOf(category, gem.type);
      const { instance } = createGem(lootId, 'town', secondaryEffect ?? undefined);
      return { lootId, family: gem.family, size: gem.size, secondary: category, secondaryEffect,
        buyPrice: shop.gemBuyPrice(lootId), sellValue: gemSellValue(lootId, instance), objectValue: gemObjectValue(lootId, instance) };
    });
  });
}

function materialRows() {
  return Object.entries(economy.MATERIAL_VALUES).map(([lootId, values]) => ({
    lootId, buyPrice: values.buyPrice, sellValue: shop.getSellOffer(lootId).sellValue, objectValue: values.objectValue }));
}

function equipmentRows() {
  return PIECES.map(([name, lootId, modifiers]) => {
    const instance = instanceOf(modifiers);
    return { name, lootId, instance, objectValue: objectValue(lootId, instance),
      saleValue: InventoryService.saleUnitValue(lootId, instance, { version: WIRE_SCHEMA, isDemand: false }) };
  });
}

function build() {
  return { contract: 'gem-economy-wire-contract', schema: WIRE_SCHEMA, gems: gemRows(), materials: materialRows(), equipment: equipmentRows() };
}
// ---- end fixture builder ----

const FIXTURE = path.join(__dirname, 'fixtures', 'gem-economy-wire-contract.json');

// The Doc 25 section 13 table, typed: size -> [buy, sell, ObjectValue].
const BY_SIZE = { FRAGMENT: [50, 15, 20], SHARD: [200, 60, 60], GEM: [750, 225, 180], PERFECT: [null, 825, 540] };
// The elemental gems (TASK-362) have one size and one row, independent of the element.
const ELEMENTAL = [750, 225, 180];
const SECONDARY = { conventional: [null, 1050, 675], special: [null, 1300, 840] };
const SPECIAL = [null, 450, 300];
// Total ObjectValue of each piece, summed by hand from the terms (template value, scaling, first socket, armor level, imbuing, gems).
const EXPECTED_OBJECT_VALUE = {
  weaponScalingTwoGems: 60 + 50 + 60 + 180 + 60,
  armorLevelOneGem: 160 + 35 + 180,
  weaponPerfectSpecialSecondary: 60 + 60 + 840,
  weaponPerfectConventionalSecondary: 60 + 60 + 675,
  weaponPerfectNoSecondary: 60 + 60 + 540,
  armorImbuedWithGems: 145 + 15 + 60 + 60 + 20,
  weaponImbuedWithGem: 60 + 20 + 60 + 180 + 20,
  weaponScalingNoGems: 60 + 35 + 60,
  armorLevelNoGems: 160 + 60,
  armorImbuedNoGems: 145 + 540,
  weaponPlain: 60,
  weaponNoModifiers: 60
};

test('the published fixture is exactly what the production tables and functions produce (the Unity test loads the same file)', () => {
  // Maintainers regenerate it with: WRITE_GEM_ECONOMY_WIRE_FIXTURE=1 node --require ./tests/setup.js --test tests/gem.economy.parity.test.js
  if (process.env.WRITE_GEM_ECONOMY_WIRE_FIXTURE === '1') {
    fs.mkdirSync(path.dirname(FIXTURE), { recursive: true });
    fs.writeFileSync(FIXTURE, `${JSON.stringify(build(), null, 2)}\n`);
  }
  const published = JSON.parse(fs.readFileSync(FIXTURE, 'utf8'));
  assert.deepEqual(published, JSON.parse(JSON.stringify(build())), 'regenerate tests/fixtures/gem-economy-wire-contract.json from the production tables');
  assert.deepEqual(Object.keys(published), ['contract', 'schema', 'gems', 'materials', 'equipment']);
});

test('the fixture lists every gem loot id with its buy, sell and ObjectValue, and the secondary categories of each Perfecta', () => {
  const { gems } = JSON.parse(fs.readFileSync(FIXTURE, 'utf8'));
  const perfects = Object.keys(shop.GEM_CATALOG).filter(lootId => lootId.endsWith('_PERFECT'));
  assert.equal(Object.keys(shop.GEM_CATALOG).length, 43);
  assert.equal(perfects.length, 9, 'only the conventional gems have a Perfecta');
  assert.equal(gems.length, 43 + 2 * perfects.length, 'one row per gem, plus conventional and special secondary rows per Perfecta');
  assert.equal(new Set(gems.map(row => `${row.lootId}/${row.secondary}`)).size, gems.length, 'rows are unique');
  for (const lootId of Object.keys(shop.GEM_CATALOG)) assert.ok(gems.some(row => row.lootId === lootId && row.secondary === 'none'), `${lootId} has its base row`);
  for (const row of gems) {
    const gem = shop.GEM_CATALOG[row.lootId];
    assert.ok(gem, `${row.lootId} is a gem of the catalog`);
    const [buyPrice, sellValue, value] = row.secondary !== 'none' ? SECONDARY[row.secondary] : gem.family === 'special' ? SPECIAL : gem.family === 'elemental' ? ELEMENTAL : BY_SIZE[gem.size];
    assert.deepEqual([row.buyPrice, row.sellValue, row.objectValue], [buyPrice, sellValue, value], `${row.lootId} ${row.secondary}`);
    assert.equal(row.secondary === 'none', row.secondaryEffect === null);
    if (row.secondary !== 'none') assert.equal(row.size, 'PERFECT', 'only a Perfecta carries a secondary effect');
  }
});

test('the fixture lists both materials: Rune Fragment 40 / 12 / 15, Attunement Gem no buy price / 75 / 100', () => {
  const { materials } = JSON.parse(fs.readFileSync(FIXTURE, 'utf8'));
  assert.deepEqual(materials, [
    { lootId: 'RES_RUNE_FRAGMENT', buyPrice: 40, sellValue: 12, objectValue: 15 },
    { lootId: 'RES_ATTUNEMENT_GEM', buyPrice: null, sellValue: 75, objectValue: 100 }]);
});

test('the fixture pieces are legal schema 6 instances whose ObjectValue and NPC sale price follow the section 13 rule', () => {
  const { equipment } = JSON.parse(fs.readFileSync(FIXTURE, 'utf8'));
  const { validInstance } = require('../src/services/ItemInstances');
  const { canSocket, pieceKindOfCategory } = require('../src/config/gemSockets');
  assert.deepEqual(equipment.map(piece => piece.name), PIECES.map(([name]) => name));
  assert.equal(new Set(equipment.map(piece => piece.name)).size, equipment.length, 'names are unique');
  for (const piece of equipment) {
    assert.equal(validInstance(piece.lootId, piece.instance, WIRE_SCHEMA), true, `${piece.name} is a valid schema ${WIRE_SCHEMA} instance`);
    const kind = pieceKindOfCategory(shop.getEquipmentTemplate(piece.lootId).category);
    for (const gem of piece.instance.modifiers?.gems ?? []) {
      if (gem) assert.equal(canSocket(shop.GEM_CATALOG[gem.lootId].type, kind), true, `${piece.name}: ${gem.lootId} fits a ${kind}`);
    }
    assert.equal(piece.objectValue, EXPECTED_OBJECT_VALUE[piece.name], `${piece.name} ObjectValue`);
    assert.equal(piece.saleValue, piece.objectValue, `${piece.name} sells for its total ObjectValue`);
  }
  const covered = piece => piece.instance.modifiers?.gems?.some(Boolean);
  assert.ok(equipment.some(piece => piece.lootId === 'arming_sword' && piece.instance.modifiers?.primary && covered(piece) && piece.instance.modifiers.gems.filter(Boolean).length === 2), 'a weapon with scaling and two gems');
  assert.ok(equipment.some(piece => piece.instance.modifiers?.upgradeLevel > 0 && covered(piece)), 'an armor piece with an upgrade level and a gem');
  assert.ok(equipment.some(piece => piece.instance.modifiers?.gems?.some(gem => gem?.secondaryEffect === 'RECOVERY')), 'a Perfecta carrying a special secondary');
  assert.ok(equipment.some(piece => piece.instance.modifiers?.imbue && covered(piece)), 'an imbued piece with gems');
  assert.ok(equipment.some(piece => !covered(piece)), 'pieces without gems');
});
