'use strict';

/**
 * Value tables of gems and gem materials (TASK-350 S4, Doc 25 section 13): the one source of the buy price, the NPC sell value and
 * the ObjectValue of every conventional gem size, of a Perfecta with a secondary effect, of the elemental and special gems and of the two materials.
 * Pure data and one row lookup, no imports (the same pattern as gemMigrationMap.js): shopCatalog.js builds GEM_CATALOG and the
 * material sell offers from it, and ItemInstances.js values a gem instance with it. Unity mirrors the tables
 * (tests/fixtures/gem-economy-wire-contract.json pins both sides).
 *
 *   gem                                   buy   sell  ObjectValue
 *   Fragmento (conventional)               50    15     20
 *   Esquirla (conventional)               200    60     60
 *   Gema (conventional)                   750   225    180
 *   Perfecta without secondary             -    825    540
 *   Perfecta + conventional secondary      -   1050    675
 *   Perfecta + special secondary           -   1300    840
 *   elemental gem (one size)              750   225    180
 *   special gem (size Gema only)           -    450    300
 *   RES_RUNE_FRAGMENT                     40     12     15
 *   RES_ATTUNEMENT_GEM                     -     75    100
 *
 * `buyPrice: null` means the item is never bought from a Merchant (the Perfecta, the special gems and the Attunement Gem). A buy price
 * is not an offer: which gems are offered, and in what stock, is the catalog of TASK-350 T3.
 */
const value = (buyPrice, sellValue, objectValue) => Object.freeze({ buyPrice, sellValue, objectValue });

// Conventional gems by size.
const GEM_VALUES_BY_SIZE = Object.freeze({
  FRAGMENT: value(50, 15, 20),
  SHARD: value(200, 60, 60),
  GEM: value(750, 225, 180),
  PERFECT: value(null, 825, 540)
});

// A Perfecta that carries a secondary effect, by the category of that effect.
const PERFECT_SECONDARY_VALUES = Object.freeze({
  conventional: value(null, 1050, 675),
  special: value(null, 1300, 840)
});

// Elemental gems have a single size (TASK-362, Doc 25 sections 4 and 13): a fixed value independent of the element, with no size ladder.
const ELEMENTAL_GEM_VALUES = value(750, 225, 180);

// Special gems exist only in size Gema.
const SPECIAL_GEM_VALUES = value(null, 450, 300);

// Plain materials of the gem economy. The Rune Fragment and the Attunement Gem are not gems.
const MATERIAL_VALUES = Object.freeze({
  RES_RUNE_FRAGMENT: value(40, 12, 15),
  RES_ATTUNEMENT_GEM: value(null, 75, 100)
});

/**
 * Row of one gem: `{ buyPrice, sellValue, objectValue }`. `family` is conventional, elemental or special (the last two have one size), `size` the loot id size
 * and `secondaryCategory` the category (conventional or special) of the secondary effect of a Perfecta, absent otherwise. A
 * secondary only has value on a Perfecta, so it is ignored on every other size.
 */
function gemValues({ family, size, secondaryCategory }) {
  if (family === 'special') return SPECIAL_GEM_VALUES;
  if (family === 'elemental') return ELEMENTAL_GEM_VALUES;
  if (size === 'PERFECT' && Object.hasOwn(PERFECT_SECONDARY_VALUES, secondaryCategory)) return PERFECT_SECONDARY_VALUES[secondaryCategory];
  return GEM_VALUES_BY_SIZE[size];
}

module.exports = { GEM_VALUES_BY_SIZE, PERFECT_SECONDARY_VALUES, ELEMENTAL_GEM_VALUES, SPECIAL_GEM_VALUES, MATERIAL_VALUES, gemValues };
