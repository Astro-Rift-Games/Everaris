// src/config/itemCatalog.js
//
// Single backend registry of every item identifier the game can grant (FIX-18).
// It is the union of the backend catalogs; tests/item.catalog.parity.test.js
// keeps it a superset of Unity's LootDefinitions.

'use strict';

const { EQUIPMENT_TEMPLATES, GEM_CATALOG, BUY_CATALOG, SELL_CATALOG } = require('./shopCatalog');
const { normalizeLootId } = require('../services/InventoryLootIdNormalizer');

// Traversal utility items introduced by US-94 / TASK-356 (pricing/merchant offers deferred to Docs 14 & 22).
const NON_MERCHANT_UTILITY_IDS = Object.freeze([
  'UTIL_PORTABLE_LADDER',
  'UTIL_ROPE'
]);

const KNOWN_LOOT_IDS = Object.freeze(new Set([
  ...Object.keys(EQUIPMENT_TEMPLATES),
  ...Object.keys(GEM_CATALOG),
  ...Object.keys(BUY_CATALOG),
  ...Object.keys(SELL_CATALOG),
  ...NON_MERCHANT_UTILITY_IDS
]));

/**
 * True when the identifier, after legacy alias normalization, names a game item.
 * Matching is exact: a padded identifier would be stored and credited padded.
 */
function isKnownLootId(lootId) {
  return typeof lootId === 'string' && KNOWN_LOOT_IDS.has(normalizeLootId(lootId));
}

module.exports = { KNOWN_LOOT_IDS, isKnownLootId };
