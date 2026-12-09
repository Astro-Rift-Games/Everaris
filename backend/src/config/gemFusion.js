'use strict';

/**
 * Gem fusion parameters (TASK-347, Doc 25 section 5). Pure data: the Arcanist fusion rules of
 * services/GemOperations.js read them and the Unity mirror (GemFusionRules.cs) repeats them;
 * tests/gem.fusion.parity.test.js fails when the two drift.
 *
 * Sizes come from the shared gem catalog (shopCatalog GEM_SIZES: Fragment -> Shard -> Gem -> Perfect), never a copy.
 */
const { GEM_SIZES } = require('./shopCatalog');

// Gold per fusion by the size of the three consumed gems. Doc 25 gives no price; these are the approved TASK-347 values.
const FUSION_GOLD_COST = Object.freeze({ FRAGMENT: 50, SHARD: 150, GEM: 350 });

// Spontaneous secondary effect of a Perfect gem created by fusion (Doc 25 section 5: 15% = 12% conventional + 3% special).
// Only a conventional Perfect output rolls it (TASK-347 decision L3); elemental gems have one size, never fuse and never carry one.
const SECONDARY_CHANCE = Object.freeze({ conventional: 0.12, special: 0.03 });

// Directing or replacing the secondary effect has no approved cost yet (Doc 25 section 5): disabled, no endpoint exposes it.
const DIRECTED_SECONDARY_ENABLED = false;

/** Size produced by fusing three gems of `size`, or null when the size cannot be fused (Perfect). */
function nextGemSize(size) {
  const index = GEM_SIZES.indexOf(size);
  return index === -1 || index === GEM_SIZES.length - 1 ? null : GEM_SIZES[index + 1];
}

module.exports = { FUSION_GOLD_COST, SECONDARY_CHANCE, DIRECTED_SECONDARY_ENABLED, nextGemSize };
