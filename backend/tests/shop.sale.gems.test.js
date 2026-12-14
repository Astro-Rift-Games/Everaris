'use strict';
// TASK-350 S4/S5 (Doc 25 section 13): a modified piece sells for its total ObjectValue (installed gems counted once, through it);
// a loose gem sells at its own table value, which prevails over the general formula; the buyback keeps deriving from the Gold
// received. Everything goes through the public service entry points, as the existing commerce tests do.
const test = require('node:test');
const assert = require('node:assert/strict');
const mongoose = require('mongoose');
const Character = require('../src/models/Character');
const EconomyTelemetryEvent = require('../src/models/EconomyTelemetryEvent');
const Inventory = require('../src/services/InventoryService');
const EconomyTelemetry = require('../src/services/EconomyTelemetry');
const { getWeeklyRotation } = require('../src/services/CommerceRotationService');
const { getSellOffer, getDemandSellMultiplier } = require('../src/config/shopCatalog');
const { EQUIPMENT_SLOTS } = require('../src/config/equipmentSlots');

const FIXED_NOW = Date.parse('2026-11-18T10:00:00Z');
const id = n => n.toString(16).padStart(24, '0');
const accountId = new mongoose.Types.ObjectId().toString();
const emptyEquipment = () => Object.fromEntries(EQUIPMENT_SLOTS.map(slot => [slot, null]));
const socket = (n, lootId, secondaryEffect) => ({ instanceId: id(n), lootId, origin: 'dungeon', ...(secondaryEffect === undefined ? {} : { secondaryEffect }) });
const piece = (slot, n, lootId, modifiers) => ({ slot, amount: 1, lootId, instance: { instanceId: id(n), ...(modifiers === undefined ? {} : { modifiers }) } });
const looseGem = (slot, n, lootId, secondaryEffect) => ({ slot, amount: 1, lootId,
  instance: { instanceId: id(n), origin: 'dungeon', ...(secondaryEffect === undefined ? {} : { secondaryEffect }) } });
const DEMAND_IDS = getWeeklyRotation(FIXED_NOW).demandItems.map(item => item.lootId || item);
// The weekly demand applies to the items of the pinned week; the expected unit follows the configured multiplier.
const unitFor = (lootId, listed) => DEMAND_IDS.includes(lootId) ? Math.floor(listed * getDemandSellMultiplier()) : listed;
const GOLD = 500;

test('NPC sale and buyback of gems and of pieces with installed gems', async t => {
  let stored, sales, upgrades;
  const originals = { find: Character.findOne, update: Character.findOneAndUpdate, commerce: EconomyTelemetry.recordCommerce, upgrade: EconomyTelemetry.recordUpgrade };
  t.after(() => {
    Character.findOne = originals.find; Character.findOneAndUpdate = originals.update;
    EconomyTelemetry.recordCommerce = originals.commerce; EconomyTelemetry.recordUpgrade = originals.upgrade;
  });
  function reset(schema = 6) {
    sales = []; upgrades = [];
    stored = { _id: new mongoose.Types.ObjectId().toString(), accountId, name: 'Gems', revision: 4, level: 1, experience: 0,
      characterAttributes: { availablePoints: 0 }, appliedShopReceipts: [], appliedProgressionReceipts: [],
      inventory: { inventorySchemaVersion: schema, currency: GOLD, stash: [], loadout: [], preparedEquipment: emptyEquipment(), weeklyStock: {},
        pendingReservation: null, buyback: { sessionEpoch: 'town', entries: [] }, appliedExtractionReceipts: [] } };
  }
  t.beforeEach(subT => {
    subT.mock.timers.enable({ apis: ['Date'], now: FIXED_NOW });
    reset();
    // The unit tests have no database: the telemetry sink is observed instead of written.
    EconomyTelemetry.recordCommerce = (character, operation, details) => { sales.push(...(details.sales ?? []).map(sale => ({ operation, ...sale }))); };
    EconomyTelemetry.recordUpgrade = (character, details) => { upgrades.push(details); };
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
  const sell = (lootId, slot, transactionId = 'sell', revision = 4) => Inventory.shopSell(accountId, lootId, 1, 99999, revision, transactionId, slot);

  // One piece, one gem line: the Gold received, the loadout, the buyback entry and the telemetry sale all follow the total ObjectValue.
  async function assertPieceSale(lootId, modifiers, objectValue, label) {
    const entry = piece(8, 1, lootId, modifiers);
    stored.inventory.loadout = [entry];
    const sold = await sell(lootId, 8);
    assert.equal(sold.currency, GOLD + objectValue, `${label}: Gold received`);
    assert.equal(stored.inventory.currency, GOLD + objectValue, `${label}: stored Gold`);
    assert.deepEqual(sold.loadout, [], `${label}: the piece left the loadout`);
    assert.equal(sold.buyback.entries.length, 1, `${label}: one buyback entry`);
    assert.equal(sold.buyback.entries[0].unitPrice, Math.ceil(objectValue * 1.5), `${label}: ceil(1.5 x Gold received)`);
    assert.deepEqual(stored.inventory.buyback.entries[0].instance, entry.instance, `${label}: the sold instance is kept whole`);
    assert.deepEqual(sales.map(({ lootId: sold, amount, revenue, demandBonus }) => ({ lootId: sold, amount, revenue, demandBonus })),
      [{ lootId, amount: 1, revenue: objectValue, demandBonus: false }], `${label}: telemetry revenue`);
  }

  await t.test('S5: a weapon with an installed Gema sells for the total ObjectValue: the gem contributes 180, not 225', async () => {
    // 60 + scaling E 20 + first socket 60 + Gema 180
    await assertPieceSale('arming_sword', { primary: { attribute: 'strength', grade: 'E' }, gemSocketCount: 2, gems: [socket(2, 'GEM_SWIFTNESS_GEM'), null] }, 320, 'weapon + Gema');
  });

  await t.test('S5: every installed gem counts once at its ObjectValue, with its secondary: Fragmento + Esquirla, Perfecta + special secondary', async () => {
    await assertPieceSale('arming_sword', { gemSocketCount: 2, gems: [socket(2, 'GEM_SWIFTNESS_FRAGMENT'), socket(3, 'GEM_SWIFTNESS_SHARD')] }, 60 + 60 + 20 + 60, 'two small gems');
    reset();
    await assertPieceSale('arming_sword', { gemSocketCount: 1, gems: [socket(2, 'GEM_SWIFTNESS_PERFECT', 'RECOVERY')] }, 60 + 60 + 840, 'Perfecta + special secondary');
    reset();
    await assertPieceSale('arming_sword', { gemSocketCount: 1, gems: [socket(2, 'GEM_SWIFTNESS_PERFECT', 'FOCUS')] }, 60 + 60 + 675, 'Perfecta + conventional secondary');
    reset();
    await assertPieceSale('arming_sword', { gemSocketCount: 1, gems: [socket(2, 'GEM_SWIFTNESS_PERFECT')] }, 60 + 60 + 540, 'Perfecta without secondary');
  });

  await t.test('S5: an armor piece with an upgrade level and a gem, and an imbued piece with gems, sell for their total ObjectValue', async () => {
    // 160 + upgrade level 2 (35) + Gema 180
    await assertPieceSale('heavy_armor_breastplate', { upgradeLevel: 2, gemSocketCount: 1, gems: [socket(2, 'GEM_FORTITUDE_GEM')] }, 375, 'armor + Gema');
    reset();
    // 145 + upgrade level 1 (15) + imbuing FIRE (180, fixed since TASK-363) + Focus Esquirla 60 + Mana Fragmento 20
    await assertPieceSale('placeholder_armor', { upgradeLevel: 1, gemSocketCount: 2, gems: [socket(2, 'GEM_FOCUS_SHARD'), socket(3, 'GEM_MANA_FRAGMENT')], imbue: { element: 'FIRE' } }, 420, 'imbued + gems');
  });

  await t.test('S5: a cart trade prices modified pieces the same way and sums every line', async () => {
    stored.inventory.loadout = [
      piece(8, 1, 'arming_sword', { primary: { attribute: 'strength', grade: 'E' }, gemSocketCount: 2, gems: [socket(2, 'GEM_SWIFTNESS_GEM'), null] }),
      piece(9, 3, 'heavy_armor_breastplate', { upgradeLevel: 2, gemSocketCount: 1, gems: [socket(4, 'GEM_FORTITUDE_GEM')] }),
      looseGem(10, 5, 'GEM_SWIFTNESS_PERFECT', 'FORTITUDE')
    ];
    const traded = await Inventory.shopTrade(accountId, { transactionId: 'trade', expectedRevision: 4, purchases: [],
      sales: [{ lootId: 'arming_sword', amount: 1, sourceSlot: 8 }, { lootId: 'heavy_armor_breastplate', amount: 1, sourceSlot: 9 },
        { lootId: 'GEM_SWIFTNESS_PERFECT', amount: 1, sourceSlot: 10 }] });
    assert.equal(traded.currency, GOLD + 320 + 375 + 1050);
    assert.deepEqual(traded.loadout, []);
    assert.deepEqual(sales.map(sale => sale.revenue), [320, 375, 1050]);
  });

  const LOOSE = [
    ['GEM_SWIFTNESS_FRAGMENT', undefined, 15], ['GEM_SWIFTNESS_SHARD', undefined, 60], ['GEM_SWIFTNESS_GEM', undefined, 225],
    ['GEM_FIRE_GEM', undefined, 225], ['GEM_SWIFTNESS_PERFECT', undefined, 825],
    ['GEM_SWIFTNESS_PERFECT', 'FORTITUDE', 1050], ['GEM_ENERGY_PERFECT', 'MANA', 1050],
    ['GEM_SWIFTNESS_PERFECT', 'RECOVERY', 1300], ['GEM_ENERGY_PERFECT', 'HEALING', 1300], ['GEM_HEALING_GEM', undefined, 450]
  ];
  for (const [lootId, secondary, expected] of LOOSE) {
    await t.test(`S4: a loose ${lootId}${secondary ? ` with ${secondary}` : ''} sells for its own table value, ${expected}`, async () => {
      stored.inventory.loadout = [looseGem(3, 1, lootId, secondary)];
      const sold = await sell(lootId, 3);
      assert.equal(sold.currency, GOLD + expected);
      assert.equal(stored.inventory.currency, GOLD + expected);
      assert.deepEqual(sold.loadout, []);
      assert.deepEqual(sales.map(sale => sale.revenue), [expected]);
    });
  }

  await t.test('S4: the Rune Fragment sells for 12 and the Attunement Gem for 75, with the weekly demand where the week applies it', async () => {
    stored.inventory.loadout = [{ slot: 3, lootId: 'RES_RUNE_FRAGMENT', amount: 3 }, { slot: 4, lootId: 'RES_ATTUNEMENT_GEM', amount: 2 }];
    const first = await Inventory.shopSell(accountId, 'RES_RUNE_FRAGMENT', 3, 0, 4, 'sell-rune', 3);
    assert.equal(first.currency, GOLD + 3 * unitFor('RES_RUNE_FRAGMENT', 12));
    const second = await Inventory.shopSell(accountId, 'RES_ATTUNEMENT_GEM', 2, 0, 5, 'sell-attunement', 4);
    assert.equal(second.currency, GOLD + 3 * unitFor('RES_RUNE_FRAGMENT', 12) + 2 * unitFor('RES_ATTUNEMENT_GEM', 75));
    assert.deepEqual(second.loadout, []);
  });

  await t.test('S5: the weekly demand bonus still applies to what it applied to, and now reads the total ObjectValue', async () => {
    const demandId = DEMAND_IDS[0];
    stored.inventory.loadout = [{ slot: 3, lootId: demandId, amount: 2 }];
    const sold = await Inventory.shopSell(accountId, demandId, 2, 0, 4, 'sell-demand', 3);
    assert.equal(sold.currency, GOLD + 2 * Math.floor(getSellOffer(demandId).sellValue * 1.2));
    assert.equal(sales[0].demandBonus, true);
    const total = { instanceId: id(1), modifiers: { primary: { attribute: 'strength', grade: 'E' }, gemSocketCount: 2, gems: [socket(2, 'GEM_SWIFTNESS_GEM'), null] } };
    assert.equal(Inventory.saleUnitValue('arming_sword', total, { version: 6, isDemand: false }), 320);
    assert.equal(Inventory.saleUnitValue('arming_sword', total, { version: 6, isDemand: true }), Math.floor(320 * 1.2), 'the bonus is over the total, gems included');
    assert.equal(Inventory.saleUnitValue('GEM_SWIFTNESS_PERFECT', { instanceId: id(1), origin: 'town', secondaryEffect: 'FORTITUDE' }, { version: 6, isDemand: true }), Math.floor(1050 * 1.2));
  });

  await t.test('S5: buying the sold piece back charges ceil(1.5 x Gold received) and returns the same instance with its gems', async () => {
    const entry = piece(8, 1, 'arming_sword', { primary: { attribute: 'strength', grade: 'E' }, gemSocketCount: 2, gems: [socket(2, 'GEM_SWIFTNESS_GEM'), null] });
    stored.inventory.loadout = [entry];
    const sold = await sell('arming_sword', 8);
    const rebought = await Inventory.shopBuyback(accountId, sold.buyback.entries[0].entryId, 1, 5, 'rebuy');
    assert.equal(rebought.currency, GOLD + 320 - 480);
    assert.deepEqual(rebought.loadout.map(({ lootId, instance }) => ({ lootId, instance })), [{ lootId: 'arming_sword', instance: entry.instance }]);
  });

  await t.test('PRESERVE: pieces without gems and non-gem items sell exactly as before', async () => {
    // 60 + scaling E 20 + first socket 60, and the armor at level 3: 160 + 60
    await assertPieceSale('arming_sword', { primary: { attribute: 'strength', grade: 'E' }, gemSocketCount: 1, gems: [null] }, 140, 'weapon without gems');
    reset();
    await assertPieceSale('heavy_armor_breastplate', { upgradeLevel: 3 }, 220, 'armor without gems');
    reset();
    await assertPieceSale('arming_sword', { gemSocketCount: 0, gems: [] }, 60, 'plain weapon');
    reset();
    stored.inventory.loadout = [{ slot: 3, lootId: 'CON_HEALTH_POTION', amount: 2 }, { slot: 4, lootId: 'CON_EXPLOSIVE_BOMB', amount: 1 }];
    const potions = await Inventory.shopSell(accountId, 'CON_HEALTH_POTION', 2, 0, 4, 'sell-potion', 3);
    assert.equal(potions.currency, GOLD + 40);
    // Doc 23 §8.3: legitimately sold consumables enter shared buyback at ceil(1.5 x gold received)
    assert.equal(potions.buyback.entries.length, 1);
    assert.equal(potions.buyback.entries[0].lootId, 'CON_HEALTH_POTION');
    assert.equal(potions.buyback.entries[0].unitPrice, 30);
    const bomb = await Inventory.shopSell(accountId, 'CON_EXPLOSIVE_BOMB', 1, 0, 5, 'sell-bomb', 4);
    assert.equal(bomb.currency, GOLD + 40 + 30);
    assert.equal(bomb.buyback.entries[1].unitPrice, 45);
  });

  await t.test('PRESERVE v3: legacy installed gems keep their flat value of 70 inside the total', async () => {
    reset(3);
    await assertPieceSale('arming_sword', { gemSocketCount: 2, gems: ['RES_RUBY_GEM', 'RES_ATTUNEMENT_GEM'] }, 60 + 60 + 70 + 70, 'legacy gems');
  });

  await t.test('S5: an NPC upgrade reports the new total ObjectValue, installed gems included, and a piece without gems is unchanged', async () => {
    stored.inventory.loadout = [piece(0, 1, 'heavy_armor_breastplate', { upgradeLevel: 0, gemSocketCount: 1, gems: [socket(2, 'GEM_FORTITUDE_GEM')] }),
      { slot: 1, lootId: 'RES_BLACK_IRON', amount: 2 }];
    const upgraded = await Inventory.upgradeItem(accountId, { transactionId: 'up', expectedRevision: 4, merchant: 'blacksmith', operation: 'armor_level',
      instanceId: id(1), location: 'loadout', slot: 0 });
    // 160 + level 1 (15) + Gema 180
    assert.equal(upgraded.upgrade.objectValue, 355);
    assert.equal(upgrades[0].objectValueAfter, 355);
    reset();
    stored.inventory.loadout = [piece(0, 1, 'heavy_armor_breastplate', { upgradeLevel: 0 }), { slot: 1, lootId: 'RES_BLACK_IRON', amount: 2 }];
    const plain = await Inventory.upgradeItem(accountId, { transactionId: 'up-plain', expectedRevision: 4, merchant: 'blacksmith', operation: 'armor_level',
      instanceId: id(1), location: 'loadout', slot: 0 });
    assert.equal(plain.upgrade.objectValue, 175);
    assert.equal(upgrades[0].objectValueAfter, 175); // reset() cleared the list
  });
});

test('S5: the value of what a Raid carries counts installed gems and loose gems at their instance value', async t => {
  const captured = [];
  const original = EconomyTelemetryEvent.create;
  EconomyTelemetryEvent.create = async event => { captured.push(event); };
  t.after(() => { EconomyTelemetryEvent.create = original; });
  const reservation = {
    items: [{ slot: 0, lootId: 'GEM_SWIFTNESS_PERFECT', amount: 1, instance: { instanceId: id(1), origin: 'town', secondaryEffect: 'RECOVERY' } },
      { slot: 1, lootId: 'GEM_SWIFTNESS_GEM', amount: 1, instance: { instanceId: id(2), origin: 'town' } },
      { slot: 2, lootId: 'CON_HEALTH_POTION', amount: 2 }],
    preparedEquipment: { weaponSlot1: { lootId: 'arming_sword', instance: { instanceId: id(3), modifiers: { gemSocketCount: 1, gems: [socket(4, 'GEM_SWIFTNESS_GEM')] } } } }
  };
  await EconomyTelemetry.recordRaidClose({ _id: 'character', inventory: { currency: 0 } }, { outcome: 'defeat', raidId: 'raid', reservation });
  await EconomyTelemetry.flush();
  assert.equal(captured.length, 1);
  // Perfecta + special secondary sells 1300, Gema 225, 2 potions 40, and the sword is worth 60 + 60 + Gema 180.
  assert.equal(captured[0].details.carriedItemsValue, 1300 + 225 + 40 + 300);
  assert.equal(captured[0].details.lostValue, 1300 + 225 + 40 + 300);
});
