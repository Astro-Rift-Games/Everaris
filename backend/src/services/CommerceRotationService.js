'use strict';

const {
  BUY_CATALOG,
  SELL_CATALOG,
  EQUIPMENT_TEMPLATES,
  PERMANENT_BUY_CATALOG,
  GEM_CATALOG,
  GEM_FAMILIES,
  gemLootId,
  gemBuyPrice,
  isGemLootId,
  getBuyOffer,
  getDemandSellMultiplier
} = require('../config/shopCatalog');
const { normalizeLootId } = require('./InventoryLootIdNormalizer');

let commerceConfig = null;
try {
  commerceConfig = require('../config/commerceConfig.json');
} catch {
  commerceConfig = null;
}

const PHYSICAL_WEAPONS = Object.freeze(
  commerceConfig?.pools?.physicalWeapons || [
    'arming_sword',
    'long_sword',
    'great_hammer',
    'rondel_dagger',
    'compound_bow',
    'light_crossbow',
    'rapier'
  ]
);

const MAGICAL_WEAPONS = Object.freeze(
  commerceConfig?.pools?.magicalWeapons || [
    'magic_wand',
    'spell_book',
    'magic_staff',
    'magic_sword',
    'magic_cinquedea'
  ]
);

const WEAPON_POOL = Object.freeze([...PHYSICAL_WEAPONS, ...MAGICAL_WEAPONS]);

const ARMOR_POOL = Object.freeze(
  commerceConfig?.pools?.armors || [
    // Heavy Armor
    'heavy_armor_helmet', 'heavy_armor_breastplate', 'heavy_armor_gauntlets', 'heavy_armor_leg_plate',
    // Light Armor
    'light_armor_open_sallet', 'light_armor_chain_mail_armor', 'light_armor_gloves', 'light_armor_chain_mail_trousers',
    // Army Ranger
    'army_ranger_hat', 'army_ranger_armor', 'army_ranger_gloves', 'army_ranger_trousers',
    // Forest Ranger
    'forest_ranger_hood', 'forest_ranger_leather_armor', 'forest_ranger_gloves', 'forest_ranger_trousers',
    // Arcane Mage
    'placeholder_helmet', 'placeholder_armor', 'placeholder_gloves', 'placeholder_boots',
    // Fire Mage
    'fire_mage_hood', 'fire_mage_garb', 'fire_mage_gloves', 'fire_mage_trousers'
  ]
);

const UTILITY_POOL = Object.freeze(
  commerceConfig?.pools?.utilities?.map(u => u.lootId) || [
    'CON_LOCKPICK',
    'UTL_RUNE_COMPASS',
    'UTL_ARCANE_DETECTOR'
  ]
);

const UTILITY_STOCKS = Object.freeze(
  commerceConfig?.pools?.utilities
    ? Object.fromEntries(commerceConfig.pools.utilities.map(u => [u.lootId, u.stock]))
    : { CON_LOCKPICK: 3, UTL_RUNE_COMPASS: 1, UTL_ARCANE_DETECTOR: 1 }
);

const DEMAND_CANDIDATE_POOL = Object.freeze(
  commerceConfig?.pools?.demandCandidates || [
    // 21 Resources
    'RES_SLIME_GEL', 'RES_SLIME_CORE', 'RES_WITHERED_BONE', 'RES_CORRUPT_MARROW',
    'RES_ANCIENT_ARMOR', 'RES_GOBLIN_SCRAP', 'RES_GOBLIN_INSIGNIA', 'RES_GOBLIN_ARROWHEAD',
    'RES_BAT_WING', 'RES_BAT_FANG', 'RES_SPECTRAL_ESSENCE', 'RES_SOUL_FRAGMENT',
    'RES_GOLEM_CORE', 'RES_ETHER_DUST', 'RES_RUNE_FRAGMENT', 'RES_BLACK_IRON',
    'RES_TANNED_LEATHER', 'RES_ANCIENT_ROOT', 'RES_ATTUNEMENT_GEM', 'RES_LOST_GRIMOIRE_PAGE',
    'RES_CUSTODIAN_SEAL',
    // 8 Treasures
    'TRE_CHALICE', 'TRE_CROWN', 'TRE_FAMINE_IDOL', 'TRE_WANDERER_EYE',
    'TRE_PILGRIM_LIGHT', 'TRE_SANCTUARY_HEART', 'TRE_CHAOS_COIN', 'TRE_VOID_BELL'
  ]
);

const SPECIAL_MODIFIERS = Object.freeze(
  commerceConfig?.specialModifiers || [
    { type: 'scaling_E', prob: 30, increment: 20, description: 'Escalado E' },
    { type: 'scaling_D', prob: 25, increment: 35, description: 'Escalado D' },
    { type: 'scaling_C', prob: 15, increment: 50, description: 'Escalado C' },
    { type: 'empty_socket', prob: 30, increment: 60, description: '1 ranura vacía' }
  ]
);

const ROTATION_COUNTS = Object.freeze(
  commerceConfig?.rotationCounts || {
    normalWeapons: 3,
    specialWeapons: 1,
    armors: 3,
    utilities: 2,
    demandItems: 3
  }
);

/**
 * Validates the necklace part of the commerce configuration (US-95, Doc 23 section 5.4.1) and returns `{ pool, count }`. Unlike the older pools it
 * has no fallback literal: a missing key, an empty pool, an id that is not a necklace of the catalog (or has no price) or a count above the pool
 * size is a configuration error and fails when the module loads, naming the key, instead of surfacing as a TypeError in a later weekly rotation.
 * @param {object|null} config the parsed commerceConfig.json
 */
function resolveNecklaceConfig(config) {
  if (!config) throw new Error('commerceConfig.json could not be loaded: the necklace offer (pools.necklaces, rotationCounts.necklaces) needs it.');
  const pool = config.pools?.necklaces;
  const count = config.rotationCounts?.necklaces;
  if (!Array.isArray(pool)) throw new Error('commerceConfig.json pools.necklaces must be an array of necklace loot ids.');
  if (pool.length === 0) throw new Error('commerceConfig.json pools.necklaces is empty: the weekly necklace offer needs at least one necklace.');
  const seen = new Set();
  for (const lootId of pool) {
    if (seen.has(lootId)) throw new Error(`commerceConfig.json pools.necklaces lists '${lootId}' twice (duplicate).`);
    seen.add(lootId);
    const template = typeof lootId === 'string' ? EQUIPMENT_TEMPLATES[lootId] : undefined;
    if (!template) throw new Error(`commerceConfig.json pools.necklaces: '${lootId}' is not a known equipment template.`);
    if (template.category !== 'Necklace') throw new Error(`commerceConfig.json pools.necklaces: '${lootId}' is not a necklace (category '${template.category}').`);
    if (!getBuyOffer(lootId) || !SELL_CATALOG[lootId]) throw new Error(`commerceConfig.json pools.necklaces: '${lootId}' has no price in the shop catalog.`);
  }
  if (!Number.isInteger(count) || count < 1) throw new Error(`commerceConfig.json rotationCounts.necklaces must be a positive integer, got ${JSON.stringify(count)}.`);
  if (count > pool.length) throw new Error(`commerceConfig.json rotationCounts.necklaces (${count}) is above the size of pools.necklaces (${pool.length}).`);
  return Object.freeze({ pool: Object.freeze([...pool]), count });
}

// Necklace offer (US-95 T5): an independent rotating category of the Arcanist. The ids and the count come from the configuration; the prices
// are the ones of the static catalogs (BUY_CATALOG for the purchase, SELL_CATALOG for the value), so nothing is declared twice.
const NECKLACE_CONFIG = resolveNecklaceConfig(commerceConfig);
const NECKLACE_POOL = NECKLACE_CONFIG.pool;
const NECKLACE_MERCHANT = 'arcanist';
const NECKLACE_WEEKLY_STOCK = 1;

const MULTIPLIERS = Object.freeze({
  buyPriceMultiplier: 2.0,
  regularSellMultiplier: 1.0,
  demandSellMultiplier: 1.2,
  buybackPriceMultiplier: 1.5,
  maxBuybackEntries: 16,
  ...(commerceConfig?.multipliers || {})
});

// Gem catalog (TASK-350 S6, Doc 25 section 13): the stock numbers live in commerceConfig.json (`gemCatalog`), the prices in the gem value
// table (config/gemEconomy.js through shopCatalog.gemBuyPrice), so nothing is declared twice. Only the Arcanist sells gems (Doc 23 section 3).
const GEM_CATALOG_CONFIG = Object.freeze(commerceConfig?.gemCatalog || {
  merchant: 'arcanist',
  permanent: [{ size: 'FRAGMENT', weeklyStock: 6 }, { size: 'SHARD', weeklyStock: 3 }],
  rotating: { size: 'GEM', conventionalTypesPerWeek: 3, elementalTypesPerWeek: 2, weeklyStock: 1 }
});
const GEM_MERCHANT = GEM_CATALOG_CONFIG.merchant;
// Types a merchant can sell: conventional and elemental. Perfect gems and the special gems are never offered (Doc 25 section 13). The elemental
// gems have one size (TASK-362), so only the Gema-size rotating offers reach them; the permanent offers skip a type with no gem of that size.
const GEM_OFFER_TYPES = Object.freeze([...GEM_FAMILIES.conventional, ...GEM_FAMILIES.elemental]);

/**
 * Computes the weekly window (Monday 00:00 UTC to next Monday 00:00 UTC).
 * @param {Date|number|string} date
 */
function getWeeklyWindow(date = new Date()) {
  const d = new Date(date);
  const day = d.getUTCDay();
  const diffToMonday = (day + 6) % 7;
  const monday = new Date(Date.UTC(d.getUTCFullYear(), d.getUTCMonth(), d.getUTCDate() - diffToMonday, 0, 0, 0, 0));
  const nextMonday = new Date(monday.getTime() + 7 * 24 * 60 * 60 * 1000);
  const weekId = monday.toISOString().slice(0, 10);
  return {
    monday,
    nextMonday,
    weekId,
    timestamp: monday.getTime(),
    nextTimestamp: nextMonday.getTime()
  };
}

/**
 * Creates a deterministic PRNG using Mulberry32.
 * @param {string} seedStr
 */
function createPrng(seedStr) {
  let hash = 0;
  for (let i = 0; i < seedStr.length; i++) {
    hash = Math.imul(31, hash) + seedStr.charCodeAt(i) | 0;
  }
  let state = hash >>> 0;
  return function next() {
    state = (state + 0x6D2B79F5) | 0;
    let t = Math.imul(state ^ (state >>> 15), 1 | state);
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t;
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}

/**
 * Deterministically shuffles an array copy using Fisher-Yates and a PRNG.
 */
function shuffle(array, rand) {
  const copy = [...array];
  for (let i = copy.length - 1; i > 0; i--) {
    const j = Math.floor(rand() * (i + 1));
    const temp = copy[i];
    copy[i] = copy[j];
    copy[j] = temp;
  }
  return copy;
}

/**
 * Selects an initial modifier for the special weapon according to Doc 23 §5.6.
 * Probabilities: configured in TownCommerceConfiguration / SPECIAL_MODIFIERS.
 */
function rollSpecialModifier(rand) {
  const roll = rand() * 100;
  let cumulative = 0;
  for (const mod of SPECIAL_MODIFIERS) {
    cumulative += mod.prob;
    if (roll < cumulative) return mod;
  }
  return SPECIAL_MODIFIERS[SPECIAL_MODIFIERS.length - 1];
}

const WEEK_MS = 7 * 24 * 60 * 60 * 1000;
const DEMAND_EPOCH_MS = Date.UTC(2025, 0, 6, 0, 0, 0, 0); // Fixed Monday 00:00 UTC anchor
const MAX_DEMAND_CACHE_ENTRIES = 512;
const demandRotationCache = new Map();

/**
 * Selects `count` distinct demand items from `pool` prioritizing candidates NOT selected
 * in `previousSelectedIds`. Repeats from `previousSelectedIds` are allowed only when the
 * non-repeated pool is smaller than `count` (Doc 23 §7).
 */
function selectDemandItems(pool, count, weekId, previousSelectedIds = []) {
  const uniquePool = [...new Set(pool || [])];
  if (uniquePool.length === 0 || count <= 0) return [];
  const targetCount = Math.min(count, uniquePool.length);
  const previousSet = new Set(previousSelectedIds || []);
  const rand = createPrng(`grimhold_demand_${weekId}`);

  const fresh = shuffle(uniquePool.filter(id => !previousSet.has(id)), rand);
  if (fresh.length >= targetCount) {
    return fresh.slice(0, targetCount);
  }

  const repeated = shuffle(uniquePool.filter(id => previousSet.has(id)), rand);
  return [...fresh, ...repeated.slice(0, targetCount - fresh.length)];
}

/**
 * Deterministically resolves the weekly demand loot IDs for `window`, chaining from the
 * fixed Monday anchor so every week W prioritizes candidates absent from week W-1.
 */
function getWeeklyDemandIds(window, pool = DEMAND_CANDIDATE_POOL, count = ROTATION_COUNTS.demandItems) {
  const useDefaultCache = pool === DEMAND_CANDIDATE_POOL && count === ROTATION_COUNTS.demandItems;
  if (useDefaultCache && demandRotationCache.has(window.weekId)) {
    return demandRotationCache.get(window.weekId);
  }

  if (window.timestamp <= DEMAND_EPOCH_MS) {
    const selected = selectDemandItems(pool, count, window.weekId, []);
    if (useDefaultCache) cacheDemandWeek(window.weekId, selected);
    return selected;
  }

  const weeksFromEpoch = Math.floor((window.timestamp - DEMAND_EPOCH_MS) / WEEK_MS);
  // Start from the nearest cached predecessor if available
  let startStep = 0;
  let previous = [];
  if (useDefaultCache) {
    for (let step = weeksFromEpoch - 1; step >= 0; step--) {
      const candidateWeekId = new Date(DEMAND_EPOCH_MS + step * WEEK_MS).toISOString().slice(0, 10);
      if (demandRotationCache.has(candidateWeekId)) {
        previous = demandRotationCache.get(candidateWeekId);
        startStep = step + 1;
        break;
      }
    }
  }

  let current = previous;
  for (let step = startStep; step <= weeksFromEpoch; step++) {
    const stepWeekId = new Date(DEMAND_EPOCH_MS + step * WEEK_MS).toISOString().slice(0, 10);
    current = selectDemandItems(pool, count, stepWeekId, current);
    if (useDefaultCache) cacheDemandWeek(stepWeekId, current);
  }

  return current;
}

function cacheDemandWeek(weekId, ids) {
  if (demandRotationCache.size >= MAX_DEMAND_CACHE_ENTRIES) {
    const oldestKey = demandRotationCache.keys().next().value;
    demandRotationCache.delete(oldestKey);
  }
  demandRotationCache.set(weekId, ids);
}

function gemOffer(type, size, stock) {
  const lootId = gemLootId(type, size);
  const gem = GEM_CATALOG[lootId];
  return { lootId, merchant: GEM_MERCHANT, objectValue: gem.objectValue, buyPrice: gemBuyPrice(lootId), sellPrice: gem.sellValue, stock };
}

/**
 * The permanent gem offers: every type at each configured size, in the order of the configuration (Fragmento, then Esquirla). A type
 * with no gem of that size (the elemental gems have only the Gema, TASK-362) has no offer there: the catalog decides, never a family name.
 */
function getPermanentGemOffers() {
  return GEM_CATALOG_CONFIG.permanent.flatMap(({ size, weeklyStock }) =>
    GEM_OFFER_TYPES.filter(type => gemLootId(type, size) !== null).map(type => gemOffer(type, size, weeklyStock)));
}

/**
 * The rotating gem offers of one weekly window (Doc 23 section 5.2), two independent groups: `conventionalTypesPerWeek` distinct conventional
 * types at the rotating size, then `elementalTypesPerWeek` distinct elemental types at their single size (the catalog resolves it, so the
 * Gema-size loot id of an elemental type is its only gem). Each group draws from its own seed built from the week id with the same seeded
 * generator the rest of the rotation uses, so neither group moves the other and no other offer of the week moves.
 */
function getRotatingGemOffers(window) {
  const { size, conventionalTypesPerWeek, elementalTypesPerWeek, weeklyStock } = GEM_CATALOG_CONFIG.rotating;
  const draw = (group, types, count) => shuffle(types, createPrng(`grimhold_gems_${group}_${window.weekId}`)).slice(0, count);
  return [
    ...draw('conventional', GEM_FAMILIES.conventional, conventionalTypesPerWeek),
    ...draw('elemental', GEM_FAMILIES.elemental, elementalTypesPerWeek)
  ].map(type => gemOffer(type, size, weeklyStock));
}

/**
 * The necklace offer of one weekly window (Doc 23 section 5.4.1): `count` distinct necklaces of the pool, each with stock 1 per player. It draws
 * from its own seed built from the week id, never from the shared weekly stream, so adding it moves no weapon, armor, utility or demand offer.
 */
function getNecklaceOffers(window) {
  const picked = shuffle(NECKLACE_POOL, createPrng(`grimhold_necklace_${window.weekId}`)).slice(0, NECKLACE_CONFIG.count);
  return picked.map(lootId => {
    const objectValue = SELL_CATALOG[lootId].sellValue;
    return {
      lootId,
      merchant: NECKLACE_MERCHANT,
      objectValue,
      buyPrice: getBuyOffer(lootId).buyPrice,
      sellPrice: Math.floor(objectValue * MULTIPLIERS.regularSellMultiplier),
      stock: NECKLACE_WEEKLY_STOCK
    };
  });
}

/** Offer with the stock remaining for a player: `purchased` maps loot id to the units bought this week. Never negative. */
function withRemainingStock(item, purchased = new Map()) {
  if (item.stock === 'unlimited') return { ...item, remainingStock: 'unlimited' };
  const purchasedCount = purchased.get(normalizeLootId(item.lootId)) || 0;
  return { ...item, remainingStock: Math.max(0, (item.stock || 1) - purchasedCount) };
}

/** Pure view of the gem catalog of the week of `date` for one player (`purchased`: loot id to units bought this week). */
function getGemCatalogView(date = new Date(), purchased = new Map()) {
  const rotation = getWeeklyRotation(date);
  return {
    merchant: GEM_MERCHANT,
    weekId: rotation.weekId,
    nextRotationTimestamp: rotation.nextRotationTimestamp,
    permanentGems: rotation.permanentGems.map(offer => withRemainingStock(offer, purchased)),
    rotatingGems: rotation.rotatingGems.map(offer => withRemainingStock(offer, purchased))
  };
}

/**
 * Generates the authoritative weekly rotation for the given date.
 * @param {Date|number|string} date
 */
function getWeeklyRotation(date = new Date()) {
  const window = getWeeklyWindow(date);
  const rand = createPrng(`grimhold_week_${window.weekId}`);

  // 1. Normal Weapons from configured pool
  const shuffledWeapons = shuffle(WEAPON_POOL, rand);
  const selectedNormalWeapons = shuffledWeapons.slice(0, ROTATION_COUNTS.normalWeapons).map(lootId => {
    const template = EQUIPMENT_TEMPLATES[lootId];
    const objectValue = template.objectValue || template.sellValue;
    const isPhysical = PHYSICAL_WEAPONS.includes(lootId);
    return {
      lootId,
      merchant: isPhysical ? 'blacksmith' : 'arcanist',
      objectValue,
      buyPrice: Math.ceil(objectValue * MULTIPLIERS.buyPriceMultiplier),
      sellPrice: Math.floor(objectValue * MULTIPLIERS.regularSellMultiplier),
      stock: 1
    };
  });

  // 2. Special Weapon from remaining weapons
  const remainingWeapons = shuffledWeapons.slice(ROTATION_COUNTS.normalWeapons);
  const specialWeaponId = remainingWeapons[0];
  const specialTemplate = EQUIPMENT_TEMPLATES[specialWeaponId];
  const baseObjectValue = specialTemplate.objectValue || specialTemplate.sellValue;
  const modifier = rollSpecialModifier(rand);
  const specialObjectValue = baseObjectValue + modifier.increment;
  const isSpecialPhysical = PHYSICAL_WEAPONS.includes(specialWeaponId);
  const specialWeapon = {
    lootId: specialWeaponId,
    merchant: isSpecialPhysical ? 'blacksmith' : 'arcanist',
    baseObjectValue,
    objectValue: specialObjectValue,
    buyPrice: Math.ceil(specialObjectValue * MULTIPLIERS.buyPriceMultiplier),
    sellPrice: Math.floor(specialObjectValue * MULTIPLIERS.regularSellMultiplier),
    stock: 1,
    modifier: {
      type: modifier.type,
      increment: modifier.increment,
      description: modifier.description
    }
  };

  // 3. Normal Armors from configured pool (All sold by Herrero per Doc 23 §5.4)
  const shuffledArmors = shuffle(ARMOR_POOL, rand);
  const selectedArmors = shuffledArmors.slice(0, ROTATION_COUNTS.armors).map(lootId => {
    const template = EQUIPMENT_TEMPLATES[lootId];
    const objectValue = template.objectValue || template.sellValue;
    return {
      lootId,
      merchant: 'blacksmith',
      objectValue,
      buyPrice: Math.ceil(objectValue * MULTIPLIERS.buyPriceMultiplier),
      sellPrice: Math.floor(objectValue * MULTIPLIERS.regularSellMultiplier),
      stock: 1
    };
  });

  // 4. Utilities from configured pool (Sold by Mercader General per Doc 23 §5.5)
  const shuffledUtilities = shuffle(UTILITY_POOL, rand);
  const selectedUtilities = shuffledUtilities.slice(0, ROTATION_COUNTS.utilities).map(lootId => {
    const sellOffer = SELL_CATALOG[lootId];
    const objectValue = sellOffer.sellValue;
    const stock = UTILITY_STOCKS[lootId] !== undefined ? UTILITY_STOCKS[lootId] : (lootId === 'CON_LOCKPICK' ? 3 : 1);
    return {
      lootId,
      merchant: 'general',
      objectValue,
      buyPrice: Math.ceil(objectValue * MULTIPLIERS.buyPriceMultiplier),
      sellPrice: Math.floor(objectValue * MULTIPLIERS.regularSellMultiplier),
      stock
    };
  });

  // 5. Demand Items (Doc 23 §7): prioritize candidates absent from the previous weekly rotation
  const selectedDemandIds = getWeeklyDemandIds(window);
  const selectedDemand = selectedDemandIds.map(lootId => {
    const sellOffer = SELL_CATALOG[lootId];
    const objectValue = sellOffer.sellValue;
    return {
      lootId,
      merchant: 'general',
      objectValue,
      regularSellPrice: Math.floor(objectValue * MULTIPLIERS.regularSellMultiplier),
      demandSellPrice: Math.floor(objectValue * getDemandSellMultiplier())
    };
  });

  // 6. Permanent Offers (Doc 23 §5.1)
  const permanentOffers = commerceConfig?.permanentOffers
    ? commerceConfig.permanentOffers.map(p => {
        const sellOffer = SELL_CATALOG[p.lootId] || { sellValue: Math.floor(p.buyPrice / MULTIPLIERS.buyPriceMultiplier) };
        const objectValue = sellOffer.sellValue;
        return {
          lootId: p.lootId,
          merchant: 'general',
          objectValue,
          // An entry without its own price takes the one of the buy catalog (the Rune Fragment: the gem value table), never a second literal.
          buyPrice: p.buyPrice ?? PERMANENT_BUY_CATALOG[p.lootId].buyPrice,
          sellPrice: Math.floor(objectValue * MULTIPLIERS.regularSellMultiplier),
          stock: p.unlimited ? 'unlimited' : p.stock
        };
      })
    : Object.entries(PERMANENT_BUY_CATALOG).map(([lootId, offer]) => {
        const sellOffer = SELL_CATALOG[lootId];
        const objectValue = sellOffer.sellValue;
        return {
          lootId,
          merchant: 'general',
          objectValue,
          buyPrice: offer.buyPrice,
          sellPrice: Math.floor(objectValue * MULTIPLIERS.regularSellMultiplier),
          stock: 'unlimited'
        };
      });

  return {
    weekId: window.weekId,
    startTime: window.monday.toISOString(),
    endTime: window.nextMonday.toISOString(),
    timestamp: window.timestamp,
    nextRotationTimestamp: window.nextTimestamp,
    normalWeapons: selectedNormalWeapons,
    specialWeapon,
    armors: selectedArmors,
    utilities: selectedUtilities,
    demandItems: selectedDemand,
    permanentOffers,
    permanentGems: getPermanentGemOffers(),
    rotatingGems: getRotatingGemOffers(window),
    necklaces: getNecklaceOffers(window)
  };
}

/**
 * Filters the active weekly offers for a specific merchant.
 * @param {'general'|'blacksmith'|'arcanist'} merchantType
 * @param {Date|number|string} date
 */
function getMerchantOffers(merchantType, date = new Date()) {
  const rotation = getWeeklyRotation(date);
  const type = (merchantType || '').toLowerCase();

  if (type === 'general') {
    return {
      merchant: 'general',
      weekId: rotation.weekId,
      nextRotationTimestamp: rotation.nextRotationTimestamp,
      permanent: rotation.permanentOffers,
      rotating: rotation.utilities,
      demand: rotation.demandItems
    };
  }

  if (type === 'blacksmith') {
    const weapons = rotation.normalWeapons.filter(w => w.merchant === 'blacksmith');
    const special = rotation.specialWeapon.merchant === 'blacksmith' ? rotation.specialWeapon : null;
    return {
      merchant: 'blacksmith',
      weekId: rotation.weekId,
      nextRotationTimestamp: rotation.nextRotationTimestamp,
      weapons,
      specialWeapon: special,
      armors: rotation.armors
    };
  }

  if (type === 'arcanist') {
    const weapons = rotation.normalWeapons.filter(w => w.merchant === 'arcanist');
    const special = rotation.specialWeapon.merchant === 'arcanist' ? rotation.specialWeapon : null;
    return {
      merchant: 'arcanist',
      weekId: rotation.weekId,
      nextRotationTimestamp: rotation.nextRotationTimestamp,
      weapons,
      specialWeapon: special,
      armors: [],
      permanentGems: rotation.permanentGems,
      rotatingGems: rotation.rotatingGems,
      necklaces: rotation.necklaces
    };
  }

  return {
    merchant: type,
    weekId: rotation.weekId,
    nextRotationTimestamp: rotation.nextRotationTimestamp,
    offers: []
  };
}

/**
 * Checks whether an item action is permitted by a specific merchant type according to Doc 23 §3.
 * @param {'general'|'blacksmith'|'arcanist'|''} merchantType
 * @param {'buy'|'sell'|'buyback'} action
 * @param {string} lootId
 * @returns {boolean}
 */
function isAllowedByMerchant(merchantType, action, lootId) {
  const type = (merchantType || '').toLowerCase().trim();
  if (!type) return true; // If merchant unspecified, generic commerce rules apply
  const { normalizeLootId } = require('./InventoryLootIdNormalizer');
  const normalized = normalizeLootId(lootId);
  const isPhysical = PHYSICAL_WEAPONS.includes(normalized);
  const isMagical = MAGICAL_WEAPONS.includes(normalized);
  const isArmor = ARMOR_POOL.includes(normalized);
  const isUtility = UTILITY_POOL.includes(normalized) || UTILITY_POOL.includes(lootId);
  const isPermanent = Object.hasOwn(PERMANENT_BUY_CATALOG, lootId) || Object.hasOwn(PERMANENT_BUY_CATALOG, normalized);
  // A gem a merchant can ever sell (conventional or elemental, below Perfect); which ones are on offer this week is the catalog's decision.
  const isGemOffer = isGemLootId(normalized) && gemBuyPrice(normalized) !== null;
  // A necklace of the catalog (US-95): the Arcanist sells it; which one is on offer this week is the rotation's decision (checked by the trade).
  const isNecklace = EQUIPMENT_TEMPLATES[normalized]?.category === 'Necklace';

  if (action === 'buyback') {
    // Buyback is shared between the three merchants (Doc 23 §8.3)
    return ['general', 'blacksmith', 'arcanist'].includes(type);
  }

  if (type === 'general') {
    if (action === 'buy') {
      return isPermanent || isUtility;
    }
    if (action === 'sell') {
      return true; // General merchant buys all tradable items
    }
    return false;
  }

  if (type === 'blacksmith') {
    if (action === 'buy' || action === 'sell') {
      return isPhysical || isArmor;
    }
    return false;
  }

  if (type === 'arcanist') {
    if (action === 'buy') {
      return isMagical || isGemOffer || isNecklace;
    }
    if (action === 'sell') {
      // Doc 23 section 3: the Arcanist also buys every gem of the catalog (Perfect and special ones too, which are never offers).
      return isMagical || isGemLootId(normalized);
    }
    return false;
  }

  return false;
}

/**
 * Weekly demand (+20%) applies only when selling to the General Merchant (Doc 23 §7).
 * An omitted merchant keeps compatibility with clients that do not declare one.
 * @param {'general'|'blacksmith'|'arcanist'|''} merchantType
 * @returns {boolean}
 */
function isDemandAllowedForMerchant(merchantType) {
  const type = (merchantType || '').toLowerCase().trim();
  return !type || type === 'general';
}

module.exports = {
  PHYSICAL_WEAPONS,
  MAGICAL_WEAPONS,
  WEAPON_POOL,
  ARMOR_POOL,
  UTILITY_POOL,
  DEMAND_CANDIDATE_POOL,
  SPECIAL_MODIFIERS,
  GEM_MERCHANT,
  GEM_OFFER_TYPES,
  NECKLACE_POOL,
  resolveNecklaceConfig,
  getWeeklyWindow,
  getWeeklyRotation,
  getGemCatalogView,
  withRemainingStock,
  selectDemandItems,
  getMerchantOffers,
  isAllowedByMerchant,
  isDemandAllowedForMerchant
};
