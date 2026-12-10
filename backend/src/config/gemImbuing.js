'use strict';

/**
 * Elemental imbuing parameters (TASK-348, redefined by TASK-363 for Doc 25 sections 10 and 13). Pure data and functions: the persisted validators
 * of ItemInstances (schema 6 and later), the Blacksmith operation of services/GemOperations.js and the ObjectValue of services/ItemUpgrades.js
 * read them, and the Unity mirror (GemImbuingRules.cs) repeats them; tests/gem.imbuing.parity.test.js fails when the two drift.
 *
 * There are no imbuing levels. Applying or replacing an imbuing costs a fixed 350 Gold plus one elemental gem of the chosen element (the gem
 * type is the element; the elemental gems have one size since TASK-362). The imbuing is exactly `{ element }`; replacing it drops the previous
 * element with no refund. A piece carrying one is worth a fixed ObjectValue (180, provisional FIX-165) whatever the element, and a defensive
 * piece (shield, armor) gives a fixed 15% resistance to its element; n active pieces of one element combine as 1 - 0.85^n up to the global cap.
 */
const { GEM_FAMILIES, GEM_CATALOG } = require('./shopCatalog');

// Inventory schema that introduces `modifiers.imbue` (schema 5 is TASK-344 sockets; a valid v5 document is a valid v6 one).
// TASK-363 changes the shape of the stored imbuing WITHOUT a schema bump: schemas 6 and 7 both carry `{ element }`, and
// scripts/migrate_imbue_levels.js strips the level of the documents stored before it.
const IMBUE_SCHEMA = 6;

// Elements are the elemental gem type tokens of the catalog (Doc 25 section 2: Fuego, Hielo, Electricidad, Toxico).
const IMBUE_ELEMENTS = Object.freeze([...GEM_FAMILIES.elemental]);

// Doc 25 section 10: the fixed cost of applying or replacing an imbuing, in Gold (one elemental gem of the chosen element is consumed too).
const IMBUE_GOLD_COST = 350;

// Doc 25 section 13 / Doc 23 section 9.3: the ObjectValue of the current imbuing, for every element. Provisional weight (FIX-165).
const IMBUE_OBJECT_VALUE = 180;

// Doc 25 section 10: the resistance one imbued defensive piece (shield or armor) gives to its element.
const DEFENSIVE_IMBUE_RESISTANCE = 0.15;

// INTERIM (TASK-363 D3, until TASK-367 redefines the weapon elemental damage): the elemental damage percent of an imbued weapon. It is the former
// level III percent, which every imbuing applied since TASK-362 already used, so combat keeps its effective behavior. Do not build on it.
const WEAPON_IMBUE_DAMAGE_PERCENT = 0.12;

// Doc 25 section 10: resistances combine multiplicatively and are bounded between 0% and 75%.
const ELEMENTAL_RESISTANCE_CAP = 0.75;

// Doc 25 section 10, PvE affinity of an enemy to an element; every enemy is Normal until Game Design assigns values.
const AFFINITY_MULTIPLIER = Object.freeze({ vulnerable: 2, normal: 1, resistant: 0.5, immune: 0 });

/** True for an imbuing element token (FIRE, ICE, LIGHTNING, TOXIC). */
const isImbueElement = element => typeof element === 'string' && IMBUE_ELEMENTS.includes(element);

/**
 * The imbuing an elemental gem gives when consumed: `{ element, gold }`, or null for any other loot id
 * (conventional and special gems, materials, unknown ids).
 */
function imbueOfGem(lootId) {
  const gem = typeof lootId === 'string' && Object.hasOwn(GEM_CATALOG, lootId) ? GEM_CATALOG[lootId] : null;
  if (!gem || gem.family !== 'elemental' || !isImbueElement(gem.type)) return null;
  return { element: gem.type, gold: IMBUE_GOLD_COST };
}

/** ObjectValue of an imbuing, independent of the element; 0 for no (or an invalid) imbuing. Replacing never accumulates: the value is not summed. */
const imbueObjectValue = imbue => (isImbueElement(imbue?.element) ? IMBUE_OBJECT_VALUE : 0);

module.exports = {
  IMBUE_SCHEMA,
  IMBUE_ELEMENTS,
  IMBUE_GOLD_COST,
  IMBUE_OBJECT_VALUE,
  DEFENSIVE_IMBUE_RESISTANCE,
  WEAPON_IMBUE_DAMAGE_PERCENT,
  ELEMENTAL_RESISTANCE_CAP,
  AFFINITY_MULTIPLIER,
  isImbueElement,
  imbueOfGem,
  imbueObjectValue
};
