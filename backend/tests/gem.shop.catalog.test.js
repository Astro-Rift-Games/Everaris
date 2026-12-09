'use strict';
// TASK-350 S6 (Doc 25 section 13, Doc 23 section 3): the gem catalog. Every conventional type is a permanent offer at
// sizes Fragmento (50 Gold, weekly stock 6) and Esquirla (200 Gold, weekly stock 3); the elemental gems have one size (TASK-362), so they
// have no permanent offer; two Gema-size types (conventional or elemental, 750 Gold, stock 1) rotate each week. Perfect gems, special gems and the Attunement Gem are never offered. Only the Arcanist sells gems. The weapon, armor,
// utility, demand and permanent offers of a week are unchanged by the gem catalog (pinned against the output captured before it).
const test = require('node:test');
const assert = require('node:assert/strict');
const shop = require('../src/config/shopCatalog');
const rotation = require('../src/services/CommerceRotationService');
const commerceConfig = require('../src/config/commerceConfig.json');
const economy = require('../src/config/gemEconomy');
const EconomyTelemetry = require('../src/services/EconomyTelemetry');
const EconomyTelemetryEvent = require('../src/models/EconomyTelemetryEvent');

const CONVENTIONAL = ['SWIFTNESS', 'FORTITUDE', 'PHYSICAL_PROTECTION', 'MAGIC_PROTECTION', 'GUARDIAN', 'ENERGY', 'MANA', 'AGILITY', 'FOCUS'];
const ELEMENTAL = ['FIRE', 'ICE', 'LIGHTNING', 'TOXIC'];
const TYPES = [...CONVENTIONAL, ...ELEMENTAL];
const SPECIAL = ['STABILITY', 'HEALING', 'RECOVERY'];
const at = weekId => new Date(`${weekId}T12:00:00Z`);
const WEEK = '2026-11-16';
// 52 consecutive Mondays from the pinned week.
const YEAR = Array.from({ length: 52 }, (_, week) => new Date(Date.UTC(2026, 10, 16 + 7 * week)).toISOString().slice(0, 10));
const gemOffersOf = rotationOfWeek => [...rotationOfWeek.permanentGems, ...rotationOfWeek.rotatingGems];

test('the gem catalog numbers live in the commerce configuration, next to the rest of the commerce data', () => {
  assert.deepEqual(commerceConfig.gemCatalog, {
    merchant: 'arcanist',
    permanent: [{ size: 'FRAGMENT', weeklyStock: 6 }, { size: 'SHARD', weeklyStock: 3 }],
    rotating: { size: 'GEM', typesPerWeek: 2, weeklyStock: 1 }
  });
});

test('S6 + TASK-362: 18 permanent offers, every conventional type at Fragmento (50 Gold, stock 6) and Esquirla (200 Gold, stock 3), none elemental', () => {
  for (const weekId of YEAR.slice(0, 6)) {
    const { permanentGems } = rotation.getWeeklyRotation(at(weekId));
    assert.equal(permanentGems.length, 18, weekId);
    assert.deepEqual(permanentGems.map(offer => offer.lootId),
      [...CONVENTIONAL.map(type => `GEM_${type}_FRAGMENT`), ...CONVENTIONAL.map(type => `GEM_${type}_SHARD`)], `${weekId}: every conventional type, both sizes, in catalog order`);
    assert.equal(permanentGems.some(offer => ELEMENTAL.some(type => offer.lootId.startsWith(`GEM_${type}_`))), false, `${weekId}: no elemental permanent offer`);
    for (const offer of permanentGems) {
      const fragment = offer.lootId.endsWith('_FRAGMENT');
      assert.deepEqual(offer, { lootId: offer.lootId, merchant: 'arcanist', objectValue: fragment ? 20 : 60,
        buyPrice: fragment ? 50 : 200, sellPrice: fragment ? 15 : 60, stock: fragment ? 6 : 3 }, offer.lootId);
      assert.equal(offer.buyPrice, shop.gemBuyPrice(offer.lootId), 'the price is the one of the value table, never re-declared');
    }
  }
});

test('S6: two Gema-size types rotate each week at 750 Gold with stock 1, deterministic for the week and never repeated inside it', () => {
  const sets = new Set();
  for (const weekId of YEAR) {
    const { rotatingGems } = rotation.getWeeklyRotation(at(weekId));
    assert.equal(rotatingGems.length, 2, weekId);
    const types = rotatingGems.map(offer => offer.lootId.replace(/^GEM_/, '').replace(/_GEM$/, ''));
    assert.equal(new Set(types).size, 2, `${weekId}: a type is never offered twice in one week`);
    for (const type of types) assert.ok(TYPES.includes(type), `${weekId}: ${type} is a conventional or elemental type`);
    for (const offer of rotatingGems) {
      assert.deepEqual(offer, { lootId: offer.lootId, merchant: 'arcanist', objectValue: 180, buyPrice: 750, sellPrice: 225, stock: 1 }, offer.lootId);
      assert.equal(offer.buyPrice, shop.gemBuyPrice(offer.lootId));
    }
    sets.add(types.join('+'));
  }
  assert.ok(sets.size > 1, 'the selection changes across weeks');
  assert.ok(sets.size >= 20, `a year of rotations should explore many pairs (got ${sets.size})`);
  // Same weekly window, any instant: the same selection (Monday 00:00 UTC to the next Monday).
  const monday = rotation.getWeeklyRotation(new Date('2026-11-16T00:00:00Z')).rotatingGems;
  assert.deepEqual(rotation.getWeeklyRotation(new Date('2026-11-22T23:59:59Z')).rotatingGems, monday);
  assert.deepEqual(rotation.getWeeklyRotation(new Date('2026-11-18T10:00:00Z')).rotatingGems, monday);
});

test('S6: the weekly Gema offer is chosen from the weekly window with the rotation seed, apart from the stream of the other offers', () => {
  // A second call for the same week is identical, and the pair is a function of the week id alone.
  const first = rotation.getWeeklyRotation(at('2026-11-23')).rotatingGems;
  const again = rotation.getWeeklyRotation(new Date('2026-11-25T03:00:00Z')).rotatingGems;
  assert.deepEqual(again, first);
  assert.notDeepEqual(rotation.getWeeklyRotation(at('2026-11-30')).rotatingGems.map(o => o.lootId).join(), first.map(o => o.lootId).join(),
    'the pinned weeks 2026-11-23 and 2026-11-30 offer different pairs');
});

test('S6: Perfect gems, special gems and the Attunement Gem are never offered in any week, and the Rune Fragment is never a gem-catalog (Arcanist) offer', () => {
  const forbidden = lootId => lootId.endsWith('_PERFECT') || SPECIAL.some(type => lootId === `GEM_${type}_GEM`) ||
    lootId === 'RES_ATTUNEMENT_GEM';
  for (const weekId of YEAR) {
    const week = rotation.getWeeklyRotation(at(weekId));
    const offered = [...gemOffersOf(week), ...week.normalWeapons, week.specialWeapon, ...week.armors, ...week.utilities, ...week.permanentOffers];
    for (const offer of gemOffersOf(week)) assert.notEqual(offer.lootId, 'RES_RUNE_FRAGMENT', `${weekId}: the Arcanist gem catalog does not sell it`);
    for (const offer of offered) assert.equal(forbidden(offer.lootId), false, `${weekId}: ${offer.lootId} is not a purchasable offer`);
    for (const offer of gemOffersOf(week)) assert.ok(shop.GEM_CATALOG[offer.lootId], offer.lootId);
  }
  // Prices exist for the three conventional sizes and the elemental gem; nothing else has a buy price.
  for (const lootId of Object.keys(shop.GEM_CATALOG)) {
    const gem = shop.GEM_CATALOG[lootId];
    assert.equal(shop.gemBuyPrice(lootId) !== null, gem.family !== 'special' && gem.size !== 'PERFECT', lootId);
  }
  // The Attunement Gem is a demand-pool item that only sells (75): it is in no purchasable pool, so nothing had to leave one.
  assert.equal(shop.isItemBuyable('RES_ATTUNEMENT_GEM'), false);
  assert.deepEqual(shop.getSellOffer('RES_ATTUNEMENT_GEM'), { sellValue: 75 });
});

test('S6 (user decision): the Rune Fragment is a permanent, unlimited offer of the General merchant at the Doc 25 price, modeled like the permanent consumables', () => {
  assert.deepEqual(shop.getBuyOffer('RES_RUNE_FRAGMENT'), { buyPrice: 40, isFree: false });
  assert.equal(shop.isItemBuyable('RES_RUNE_FRAGMENT'), true);
  assert.equal(shop.BUY_CATALOG.RES_RUNE_FRAGMENT.buyPrice, economy.MATERIAL_VALUES.RES_RUNE_FRAGMENT.buyPrice, 'the price is the one of the value table');
  assert.deepEqual(shop.PERMANENT_BUY_CATALOG.RES_RUNE_FRAGMENT, shop.BUY_CATALOG.RES_RUNE_FRAGMENT);
  assert.deepEqual(shop.PERMANENT_BUY_CATALOG.CON_HEALTH_POTION, shop.BUY_CATALOG.CON_HEALTH_POTION, 'the Health Potion is modeled the same way');
  assert.deepEqual(shop.getSellOffer('RES_RUNE_FRAGMENT'), { sellValue: 12 }, 'it still sells at 12');
  assert.equal(shop.isBuybackEligible('RES_RUNE_FRAGMENT', 6), true, 'and is still buyback-eligible');
  for (const weekId of YEAR.slice(0, 8)) {
    const week = rotation.getWeeklyRotation(at(weekId));
    const offer = week.permanentOffers.find(o => o.lootId === 'RES_RUNE_FRAGMENT');
    assert.deepEqual(offer, { lootId: 'RES_RUNE_FRAGMENT', merchant: 'general', objectValue: 12, buyPrice: 40, sellPrice: 12, stock: 'unlimited' }, weekId);
    assert.ok(commerceConfig.permanentOffers.every(entry => entry.lootId !== 'RES_RUNE_FRAGMENT' || entry.buyPrice === undefined), 'the configuration carries no second price literal');
  }
  assert.equal(rotation.getMerchantOffers('general', at(WEEK)).permanent.some(o => o.lootId === 'RES_RUNE_FRAGMENT'), true);
  for (const merchant of ['arcanist', 'blacksmith']) {
    assert.equal(rotation.isAllowedByMerchant(merchant, 'buy', 'RES_RUNE_FRAGMENT'), false, `${merchant} does not sell it`);
    const offers = rotation.getMerchantOffers(merchant, at(WEEK));
    assert.equal(JSON.stringify(offers).includes('RES_RUNE_FRAGMENT'), false, `${merchant} lists no Rune Fragment`);
  }
  assert.equal(rotation.isAllowedByMerchant('general', 'buy', 'RES_RUNE_FRAGMENT'), true);
  assert.equal(rotation.isAllowedByMerchant('general', 'sell', 'RES_RUNE_FRAGMENT'), true);
  assert.equal(EconomyTelemetry.purchaseOfferType('RES_RUNE_FRAGMENT'), 'consumable', 'booked like the permanent consumables');
  // The Attunement Gem, the Perfect and the special gems stay out of every purchase catalog.
  for (const lootId of ['RES_ATTUNEMENT_GEM', 'GEM_ENERGY_PERFECT', 'GEM_HEALING_GEM']) assert.equal(shop.isItemBuyable(lootId), false, lootId);
});

test('S6: the catalog keeps every other offer of a week exactly as it was (pinned against the output before the gem catalog)', () => {
  const PINNED = {
    '2026-11-16': { nw: ['magic_wand', 'spell_book', 'arming_sword'], sw: 'long_sword:scaling_E', ar: ['placeholder_boots', 'light_armor_chain_mail_armor', 'forest_ranger_leather_armor'],
      ut: ['UTL_RUNE_COMPASS', 'CON_LOCKPICK'], de: ['RES_GOBLIN_INSIGNIA', 'TRE_CROWN', 'RES_RUNE_FRAGMENT'] },
    '2026-11-23': { nw: ['rapier', 'compound_bow', 'rondel_dagger'], sw: 'magic_staff:scaling_D', ar: ['light_armor_chain_mail_armor', 'forest_ranger_gloves', 'heavy_armor_breastplate'],
      ut: ['UTL_RUNE_COMPASS', 'UTL_ARCANE_DETECTOR'], de: ['RES_BAT_FANG', 'RES_LOST_GRIMOIRE_PAGE', 'TRE_VOID_BELL'] },
    '2026-11-30': { nw: ['spell_book', 'magic_staff', 'light_crossbow'], sw: 'magic_cinquedea:empty_socket', ar: ['army_ranger_gloves', 'fire_mage_garb', 'fire_mage_gloves'],
      ut: ['CON_LOCKPICK', 'UTL_RUNE_COMPASS'], de: ['TRE_FAMINE_IDOL', 'RES_ANCIENT_ARMOR', 'RES_CUSTODIAN_SEAL'] },
    '2026-12-07': { nw: ['great_hammer', 'rapier', 'magic_cinquedea'], sw: 'magic_sword:scaling_E', ar: ['heavy_armor_gauntlets', 'light_armor_chain_mail_armor', 'heavy_armor_helmet'],
      ut: ['UTL_ARCANE_DETECTOR', 'UTL_RUNE_COMPASS'], de: ['RES_SLIME_CORE', 'TRE_VOID_BELL', 'RES_SLIME_GEL'] }
  };
  for (const [weekId, pinned] of Object.entries(PINNED)) {
    const week = rotation.getWeeklyRotation(at(weekId));
    assert.equal(week.weekId, weekId);
    assert.deepEqual(week.normalWeapons.map(o => o.lootId), pinned.nw, `${weekId} normal weapons`);
    assert.equal(`${week.specialWeapon.lootId}:${week.specialWeapon.modifier.type}`, pinned.sw, `${weekId} special weapon`);
    assert.deepEqual(week.armors.map(o => o.lootId), pinned.ar, `${weekId} armors`);
    assert.deepEqual(week.utilities.map(o => o.lootId), pinned.ut, `${weekId} utilities`);
    assert.deepEqual(week.demandItems.map(o => o.lootId), pinned.de, `${weekId} weekly demand`);
    assert.deepEqual(week.permanentOffers.map(o => [o.lootId, o.buyPrice, o.stock]),
      [['CON_HEALTH_POTION', 40, 'unlimited'], ['CON_MANA_POTION', 40, 'unlimited'], ['CON_MANA_FRAGMENT', 16, 'unlimited'], ['RES_RUNE_FRAGMENT', 40, 'unlimited']]);
    assert.deepEqual(Object.keys(week), ['weekId', 'startTime', 'endTime', 'timestamp', 'nextRotationTimestamp', 'normalWeapons', 'specialWeapon',
      'armors', 'utilities', 'demandItems', 'permanentOffers', 'permanentGems', 'rotatingGems'], 'the gem fields are additive');
  }
});

test('S6 + Doc 23 section 3: only the Arcanist sells gems; the General merchant and the Blacksmith do not', () => {
  const buyable = Object.keys(shop.GEM_CATALOG).filter(lootId => shop.gemBuyPrice(lootId) !== null);
  assert.equal(buyable.length, 9 * 3 + 4, '9 conventional types at three sizes and the 4 elemental gems');
  for (const lootId of buyable) {
    assert.equal(rotation.isAllowedByMerchant('arcanist', 'buy', lootId), true, `arcanist sells ${lootId}`);
    assert.equal(rotation.isAllowedByMerchant('general', 'buy', lootId), false, `general does not sell ${lootId}`);
    assert.equal(rotation.isAllowedByMerchant('blacksmith', 'buy', lootId), false, `blacksmith does not sell ${lootId}`);
  }
  for (const lootId of Object.keys(shop.GEM_CATALOG).filter(id => !buyable.includes(id))) {
    for (const merchant of ['arcanist', 'general', 'blacksmith']) assert.equal(rotation.isAllowedByMerchant(merchant, 'buy', lootId), false, `${merchant} does not sell ${lootId}`);
  }
  // Doc 23 section 3: the Arcanist also buys every gem of the catalog from the player (Perfect and special gems included, never offers).
  for (const lootId of Object.keys(shop.GEM_CATALOG)) {
    assert.equal(rotation.isAllowedByMerchant('arcanist', 'sell', lootId), true, `arcanist buys ${lootId}`);
    assert.equal(rotation.isAllowedByMerchant('blacksmith', 'sell', lootId), false, `blacksmith does not buy ${lootId}`);
    assert.equal(rotation.isAllowedByMerchant('general', 'sell', lootId), true, `general buys ${lootId}`);
  }
  for (const lootId of ['RES_ATTUNEMENT_GEM', 'RES_RUNE_FRAGMENT', 'RES_SLIME_GEL', 'arming_sword', 'CON_HEALTH_POTION', 'heavy_armor_helmet', 'GEM_NOPE_GEM']) {
    assert.equal(rotation.isAllowedByMerchant('arcanist', 'sell', lootId), false, `arcanist still refuses ${lootId}`);
  }
  assert.equal(rotation.isAllowedByMerchant('arcanist', 'sell', 'magic_wand'), true, 'the Arcanist buys its magic weapons as before');
  assert.equal(rotation.isAllowedByMerchant('arcanist', 'buy', 'magic_wand'), true, 'the Arcanist keeps its magic weapons');
  assert.equal(rotation.isAllowedByMerchant('arcanist', 'buy', 'arming_sword'), false);
  assert.equal(rotation.isAllowedByMerchant('general', 'buy', 'CON_HEALTH_POTION'), true);

  const arcanist = rotation.getMerchantOffers('arcanist', at(WEEK));
  assert.equal(arcanist.permanentGems.length, 18); assert.equal(arcanist.rotatingGems.length, 2);
  for (const merchant of ['general', 'blacksmith']) {
    const offers = rotation.getMerchantOffers(merchant, at(WEEK));
    assert.equal(offers.permanentGems, undefined, `${merchant} exposes no gem offers`); assert.equal(offers.rotatingGems, undefined);
  }
});

test('S6: the catalog view decorates every gem offer with the stock remaining for that player (never negative) and the merchant', () => {
  const week = rotation.getWeeklyRotation(at(WEEK));
  const [first, second] = week.rotatingGems.map(offer => offer.lootId);
  const view = rotation.getGemCatalogView(at(WEEK), new Map([['GEM_FOCUS_FRAGMENT', 2], ['GEM_FOCUS_SHARD', 3], [first, 1], ['GEM_ENERGY_FRAGMENT', 99]]));
  assert.deepEqual(Object.keys(view), ['merchant', 'weekId', 'nextRotationTimestamp', 'permanentGems', 'rotatingGems']);
  assert.equal(view.merchant, 'arcanist'); assert.equal(view.weekId, WEEK);
  assert.equal(view.nextRotationTimestamp, Date.UTC(2026, 10, 23));
  const remaining = lootId => gemOffersOf(view).find(offer => offer.lootId === lootId).remainingStock;
  assert.equal(remaining('GEM_FOCUS_FRAGMENT'), 4); assert.equal(remaining('GEM_FOCUS_SHARD'), 0);
  assert.equal(remaining('GEM_ENERGY_FRAGMENT'), 0, 'an over-spent counter never reports negative stock');
  assert.equal(remaining('GEM_ENERGY_SHARD'), 3); assert.equal(remaining('GEM_MANA_FRAGMENT'), 6);
  assert.equal(remaining(first), 0); assert.equal(remaining(second), 1);
  for (const offer of gemOffersOf(view)) assert.equal(offer.merchant, 'arcanist');
  // The view carries no write: the same view without purchases is the full stock.
  for (const offer of rotation.getGemCatalogView(at(WEEK)).permanentGems) assert.equal(offer.remainingStock, offer.stock);
});

test('telemetry: a gem purchase is its own offer type (append-only enum) and the event validates', () => {
  assert.equal(EconomyTelemetry.purchaseOfferType('GEM_FOCUS_FRAGMENT'), 'gem');
  assert.equal(EconomyTelemetry.purchaseOfferType('GEM_MANA_GEM'), 'gem');
  for (const [lootId, type] of [['CON_HEALTH_POTION', 'consumable'], ['arming_sword', 'weapon'], ['heavy_armor_helmet', 'armor'], ['CON_LOCKPICK', 'utility'], ['RES_SLIME_GEL', 'other']]) {
    assert.equal(EconomyTelemetry.purchaseOfferType(lootId), type, `${lootId} keeps its type`);
  }
  const event = new EconomyTelemetryEvent(EconomyTelemetry.buildEvent({ characterId: 'c', operation: 'buy',
    gold: [{ direction: 'spent', category: 'purchase', offerType: 'gem', amount: 50 }], balanceAfter: 10 }));
  assert.equal(event.validateSync(), undefined);
});
