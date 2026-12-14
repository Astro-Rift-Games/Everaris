'use strict';

const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const {
  BUY_CATALOG,
  SELL_CATALOG,
  BUYBACK_ELIGIBLE_IDS,
  getBuyOffer,
  getSellOffer,
  isBuybackEligible,
  isGemLootId
} = require('../src/config/shopCatalog');

const definitions = path.resolve(__dirname, '../../Project Grimhold/Assets/Scriptable Objects/Loot/Definitions');

function assetFiles(directory) {
  return fs.readdirSync(directory, { withFileTypes: true }).flatMap(entry => {
    const file = path.join(directory, entry.name);
    return entry.isDirectory() ? assetFiles(file) : entry.name.endsWith('.asset') ? [file] : [];
  });
}

test('shop catalogs mirror every Unity LootDefinition price and eligibility', t => {
  if (!fs.existsSync(definitions)) {
    t.skip('Unity LootDefinition folder is absent (backend deployed alone); catalog parity cannot be checked.');
    return;
  }

  const mismatches = [];
  const eligibleIds = new Set();
  let ids = 0;
  for (const file of assetFiles(definitions)) {
    const text = fs.readFileSync(file, 'utf8');
    const id = text.match(/^\s*_id:\s*(\S+)\s*$/m)?.[1];
    if (!id) continue; // Combat/visual definitions in this folder are not loot definitions.
    ids++;
    // Eligibility is a classification, independent of sell value. Unsellable equipment
    // stays classified but cannot create a buyback entry because shopSell rejects it.
    const category = Number(text.match(/^\s*_category:\s*(\d+)\s*$/m)?.[1]);
    const sellValue = Number(text.match(/^\s*_sellValuePerUnit:\s*(\d+)\s*$/m)?.[1] || 0);
    // LootCategory 5..10 are weapons, armor and shields; 12 is the Necklace (US-95), equipment appended after the other categories.
    const isEquipmentCategory = (category >= 5 && category <= 10) || category === 12;
    if (isEquipmentCategory) eligibleIds.add(id);
    // Doc 23 §8.3: every legitimately sold tradable item is eligible from v3 (gems from v4); currency and zero-sell items are excluded.
    const isTradableSellable = sellValue > 0 && id !== 'coins' && id !== 'gold_coin';
    assert.equal(isBuybackEligible(id), isTradableSellable && !isGemLootId(id), `${id} v3`);
    assert.equal(isBuybackEligible(id, 4), isTradableSellable, `${id} v4`);
    assert.equal(isBuybackEligible(id, 2), isEquipmentCategory, `${id} v2`);
    for (const [field, catalog, price] of [
      ['_buyValuePerUnit', BUY_CATALOG, 'buyPrice'],
      ['_sellValuePerUnit', SELL_CATALOG, 'sellValue']
    ]) {
      const value = Number(text.match(new RegExp(`^\\s*${field}:\\s*(\\d+)\\s*$`, 'm'))?.[1] || 0);
      const offer = Object.hasOwn(catalog, id) ? catalog[id] : undefined;
      if (value > 0 ? !offer || offer[price] !== value : offer !== undefined) {
        mismatches.push(`${id}: ${price} expected ${value > 0 ? value : 'no offer'}, got ${offer ? offer[price] : 'no offer'}`);
      }
    }
  }
  assert.deepEqual([...BUYBACK_ELIGIBLE_IDS].sort(), [...eligibleIds].sort());
  assert.ok(ids > 0, 'Expected at least one Unity loot id');
  assert.equal(mismatches.length, 0, `Catalog parity mismatches:\n${mismatches.join('\n')}`);

  // Reverse parity (FIX-24): BUY_CATALOG must never expose orphan or deprecated ids absent from Unity LootDefinitions.
  const unityBuyableIds = new Set();
  for (const file of assetFiles(definitions)) {
    const text = fs.readFileSync(file, 'utf8');
    const id = text.match(/^\s*_id:\s*(\S+)\s*$/m)?.[1];
    const buyValue = Number(text.match(/^\s*_buyValuePerUnit:\s*(\d+)\s*$/m)?.[1] || 0);
    if (id && buyValue > 0) unityBuyableIds.add(id);
  }
  const extraBuyIds = Object.keys(BUY_CATALOG).filter(id => !unityBuyableIds.has(id));
  assert.deepEqual(extraBuyIds, [], `Unexpected non-Unity ids in BUY_CATALOG: ${extraBuyIds.join(', ')}`);
});

test('legacy healthpotion alias resolves merchant offers without duplicate catalog keys', () => {
  assert.equal(Object.hasOwn(BUY_CATALOG, 'healthpotion'), false);
  assert.equal(Object.hasOwn(SELL_CATALOG, 'healthpotion'), false);
  assert.deepEqual(getBuyOffer('healthpotion'), { buyPrice: 40, isFree: false });
  assert.deepEqual(getSellOffer('healthpotion'), { sellValue: 20 });
});
