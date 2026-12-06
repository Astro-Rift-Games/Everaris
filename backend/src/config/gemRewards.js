'use strict';

/**
 * Gem obtention rules that the backend owns (TASK-350, Doc 25 sections 4 and 4.1). Pure data, no imports: services/GemOperations.js
 * reads the loot chance and services/GemRewards.js the reward limits.
 */

// Secondary effect of a conventional Perfect gem that comes out of a Raid (Doc 25 section 4: 10% = 8% conventional + 2% special). The
// effect is chosen uniformly among the eligible ones of its category and never equals the primary. It is rolled once, when the extraction
// commit gives the gem its instance (a gem the player took into the Raid keeps what it had). Fusion has its own chances (config/gemFusion.js).
const LOOT_SECONDARY_CHANCE = Object.freeze({ conventional: 0.08, special: 0.02 });

// Mission and event rewards (Doc 25 section 4.1): the secondary effect of a reward is absent, a guaranteed specific effect or random by
// category. One reward issues at most this many units (the capacity of the loadout).
const REWARD_SECONDARY_MODES = Object.freeze(['none', 'fixed', 'random']);
const REWARD_SECONDARY_CATEGORIES = Object.freeze(['conventional', 'special']);
const MAX_REWARD_AMOUNT = 30;

module.exports = { LOOT_SECONDARY_CHANCE, REWARD_SECONDARY_MODES, REWARD_SECONDARY_CATEGORIES, MAX_REWARD_AMOUNT };
