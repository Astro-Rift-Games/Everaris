'use strict';

/**
 * Elemental imbuing parameters (TASK-348, Doc 25 section 10). Pure data and functions: the persisted validators of
 * ItemInstances (schema 6), the Blacksmith operation of services/GemOperations.js and the ObjectValue of
 * services/ItemUpgrades.js read them, and the Unity mirror (GemImbuingRules.cs) repeats them;
 * tests/gem.imbuing.parity.test.js fails when the two drift.
 *
 * One elemental gem consumed gives one imbuing level, by the size of the gem (the element is the gem type):
 *
 *   consumed   level  elemental damage / resistance  Gold  ObjectValue
 *   FRAGMENT     1          +5%                        50       20
 *   SHARD        2          +9%                       150       60
 *   GEM          3         +12%                       350      180
 *   PERFECT      4         +14%                       700      540
 *
 * TASK-362: the elemental gems have a single size (GEM), so every gem an imbuing can consume gives the GEM row (level III, 350 Gold). The four
 * rows stay because stored pieces imbued at the other levels remain valid; redesigning them belongs to TASK-363.
 *
 * The ObjectValue weights are provisional (FIX-165) and equal to the ObjectValue of the consumed gem; the percentages
 * are the Doc 25 table. Combat consumes the percentage, the affinity multipliers and the resistance cap (TASK-348 T4).
 */
const { GEM_FAMILIES, GEM_CATALOG } = require('./shopCatalog');

// Inventory schema that introduces `modifiers.imbue` (schema 5 is TASK-344 sockets; a valid v5 document is a valid v6 one).
const IMBUE_SCHEMA = 6;

// Elements are the elemental gem type tokens of the catalog (Doc 25 section 2: Fuego, Hielo, Electricidad, Toxico).
const IMBUE_ELEMENTS = Object.freeze([...GEM_FAMILIES.elemental]);

const IMBUE_BY_GEM_SIZE = Object.freeze({
  FRAGMENT: Object.freeze({ level: 1, percent: 0.05, gold: 50, objectValue: 20 }),
  SHARD: Object.freeze({ level: 2, percent: 0.09, gold: 150, objectValue: 60 }),
  GEM: Object.freeze({ level: 3, percent: 0.12, gold: 350, objectValue: 180 }),
  PERFECT: Object.freeze({ level: 4, percent: 0.14, gold: 700, objectValue: 540 })
});

// Doc 25 section 10: resistances combine multiplicatively and are bounded between 0% and 75%.
const ELEMENTAL_RESISTANCE_CAP = 0.75;

// Doc 25 section 10, PvE affinity of an enemy to an element; every enemy is Normal until Game Design assigns values.
const AFFINITY_MULTIPLIER = Object.freeze({ vulnerable: 2, normal: 1, resistant: 0.5, immune: 0 });

const rows = Object.values(IMBUE_BY_GEM_SIZE);

/** True for an imbuing element token (FIRE, ICE, LIGHTNING, TOXIC). */
const isImbueElement = element => typeof element === 'string' && IMBUE_ELEMENTS.includes(element);

/** True for an imbuing level, an integer 1 to 4. */
const isImbueLevel = level => Number.isInteger(level) && rows.some(row => row.level === level);

/** Row of one imbuing level (`{ level, percent, gold, objectValue }`), or null when the level does not exist. */
const imbueLevelConfig = level => rows.find(row => row.level === level) ?? null;

/**
 * The imbuing an elemental gem gives when consumed: `{ element, level, gold }`, or null for any other loot id
 * (conventional and special gems, materials, unknown ids).
 */
function imbueOfGem(lootId) {
  const gem = typeof lootId === 'string' && Object.hasOwn(GEM_CATALOG, lootId) ? GEM_CATALOG[lootId] : null;
  if (!gem || gem.family !== 'elemental' || !isImbueElement(gem.type)) return null;
  const row = IMBUE_BY_GEM_SIZE[gem.size];
  return row ? { element: gem.type, level: row.level, gold: row.gold } : null;
}

/** ObjectValue of an imbuing by its level, independent of the element; 0 for no imbuing. Replacing never accumulates. */
const imbueObjectValue = imbue => imbueLevelConfig(imbue?.level)?.objectValue ?? 0;

module.exports = {
  IMBUE_SCHEMA,
  IMBUE_ELEMENTS,
  IMBUE_BY_GEM_SIZE,
  ELEMENTAL_RESISTANCE_CAP,
  AFFINITY_MULTIPLIER,
  isImbueElement,
  isImbueLevel,
  imbueLevelConfig,
  imbueOfGem,
  imbueObjectValue
};
