'use strict';

/**
 * Reward rule for gems (TASK-350 S3, Doc 25 section 4.1). A pure module: it resolves a reward specification into new gem instances and
 * touches no store, no Gold and no loadout, so a later caller (the mission Claim, an event reward) decides where the instances go. The mission
 * Claim calls it; no mission grants a secondary today.
 *
 * A specification is a plain object:
 *
 *   { lootId: 'GEM_FIRE_GEM' }                          a fixed gem
 *   { family: 'conventional', size: 'PERFECT' }           a random gem: the type is uniform inside the family (conventional, elemental, special)
 *   { family: 'elemental' }                               a family with one size takes none (elemental and special): the size may be omitted or be that one
 *   amount                                                 units issued, each resolved on its own (default 1, at most MAX_REWARD_AMOUNT)
 *   secondary: { mode: 'none' }                            no secondary effect (the default)
 *            | { mode: 'fixed', effect: 'FOCUS' }          a guaranteed specific effect
 *            | { mode: 'random', category: 'special' }     an effect chosen uniformly in the category, conventional or special
 *
 * A secondary effect exists only where the game allows it: on a conventional Perfect gem (the fusion and loot precedent; no other gem
 * carries one), and it is compatible with the primary and never equal to it (Doc 25 section 5). The Origin is the caller's: `town` for a reward delivered in Town, `dungeon` for an
 * event that gives loot inside the current expedition. The randomness (`rng`, uniform in [0, 1)) is injected like the fusion roll.
 * Draw order per unit: the type (random gems only), then the effect (random secondary only).
 */
const { GEM_CATALOG, GEM_FAMILIES, GEM_FAMILY_SIZES, gemLootId } = require('../config/shopCatalog');
const { REWARD_SECONDARY_MODES, REWARD_SECONDARY_CATEGORIES, MAX_REWARD_AMOUNT } = require('../config/gemRewards');
const { GEM_ORIGINS, SECONDARY_EFFECT_TYPES, createGem } = require('./ItemInstances');
const { isCompatibleSecondary } = require('../config/gemSockets');
const { secondaryCandidates, pickUniform, secureRandom } = require('./GemOperations');

const SPEC_KEYS = Object.freeze(['lootId', 'family', 'size', 'secondary', 'amount']);
const SECONDARY_KEYS = Object.freeze({ none: ['mode'], fixed: ['mode', 'effect'], random: ['mode', 'category'] });

const plain = value => value !== null && typeof value === 'object' && !Array.isArray(value);
const reject = message => { throw { statusCode: 400, errorCode: 'INVALID_GEM_REWARD', message }; };
const onlyKeys = (value, keys) => Object.keys(value).every(key => keys.includes(key));

function validateSecondary(secondary) {
  if (secondary === undefined) return { mode: 'none' };
  if (!plain(secondary) || !REWARD_SECONDARY_MODES.includes(secondary.mode)) reject(`The secondary effect needs a mode: ${REWARD_SECONDARY_MODES.join(', ')}.`);
  const { mode } = secondary;
  if (!onlyKeys(secondary, SECONDARY_KEYS[mode])) reject(`A '${mode}' secondary accepts only ${SECONDARY_KEYS[mode].join(', ')}.`);
  if (mode === 'fixed' && !SECONDARY_EFFECT_TYPES.includes(secondary.effect)) reject('A guaranteed secondary needs a conventional or special effect.');
  if (mode === 'random' && !REWARD_SECONDARY_CATEGORIES.includes(secondary.category)) reject(`A random secondary needs a category: ${REWARD_SECONDARY_CATEGORIES.join(', ')}.`);
  return { ...secondary };
}

/** Types a random gem of `family` may be: with a guaranteed secondary, only the ones compatible with it. */
function primaryCandidates(family, secondary) {
  return GEM_FAMILIES[family].filter(type => secondary.mode !== 'fixed' || isCompatibleSecondary(type, secondary.effect));
}

/** Checks a reward specification and returns it normalized (`fixed` or `random`, `secondary` and `amount` filled in); rejects an invalid one. */
function validateGemRewardSpec(spec) {
  if (!plain(spec) || !onlyKeys(spec, SPEC_KEYS)) reject('A gem reward is an object with a lootId, or a family and a size.');
  const fixed = spec.lootId !== undefined;
  const random = spec.family !== undefined || spec.size !== undefined;
  if (fixed === random) reject('A gem reward names either a lootId or a family with a size, not both and not neither.');
  const amount = spec.amount ?? 1;
  if (!Number.isSafeInteger(amount) || amount < 1 || amount > MAX_REWARD_AMOUNT) reject(`The amount is an integer from 1 to ${MAX_REWARD_AMOUNT}.`);
  const secondary = validateSecondary(spec.secondary);

  let gem;
  if (fixed) {
    if (typeof spec.lootId !== 'string' || !Object.hasOwn(GEM_CATALOG, spec.lootId)) reject(`'${spec.lootId}' is not a gem.`);
    gem = { ...GEM_CATALOG[spec.lootId], lootId: spec.lootId };
  } else {
    if (typeof spec.family !== 'string' || !Object.hasOwn(GEM_FAMILIES, spec.family)) reject(`'${spec.family}' is not a gem family.`);
    // A family with a single size (elemental, special) rolls no size: the size is that one, and naming it is optional.
    const [onlySize, ...otherSizes] = GEM_FAMILY_SIZES[spec.family];
    const size = spec.size === undefined && otherSizes.length === 0 ? onlySize : spec.size;
    if (typeof size !== 'string' || gemLootId(GEM_FAMILIES[spec.family][0], size) === null) reject(`A ${spec.family} gem has no size '${spec.size}'.`);
    gem = { family: spec.family, size };
  }
  if (secondary.mode !== 'none') {
    if (gem.family !== 'conventional' || gem.size !== 'PERFECT') reject('A secondary effect is only valid on a conventional Perfect gem.');
    if (secondary.mode === 'fixed' && (fixed ? !isCompatibleSecondary(gem.type, secondary.effect) : primaryCandidates(gem.family, secondary).length === 0)) {
      reject(`The secondary effect '${secondary.effect}' is not compatible with the primary effect of the gem.`);
    }
  }
  return fixed ? { kind: 'fixed', lootId: spec.lootId, amount, secondary } : { kind: 'random', family: gem.family, size: gem.size, amount, secondary };
}

/**
 * Resolves `spec` into `amount` loose gem entries `{ lootId, amount: 1, instance: { instanceId, origin, secondaryEffect? } }`, the shape the
 * loadout stores. Rejects an invalid specification or Origin with INVALID_GEM_REWARD before drawing anything.
 */
function resolveGemReward(spec, { origin, rng = secureRandom, traceability } = {}) {
  const reward = validateGemRewardSpec(spec);
  if (!GEM_ORIGINS.includes(origin)) reject(`The Origin is one of ${GEM_ORIGINS.join(', ')}.`);
  const { secondary } = reward;
  const entries = [];
  for (let unit = 0; unit < reward.amount; unit++) {
    let lootId = reward.lootId;
    if (reward.kind === 'random') {
      lootId = gemLootId(pickUniform(primaryCandidates(reward.family, secondary), rng), reward.size);
    }
    const { type } = GEM_CATALOG[lootId];
    const secondaryEffect = secondary.mode === 'fixed' ? secondary.effect
      : secondary.mode === 'random' ? pickUniform(secondaryCandidates(type, secondary.category), rng) : undefined;
    entries.push({ lootId, amount: 1, instance: createGem(lootId, origin, secondaryEffect, traceability).instance });
  }
  return entries;
}

module.exports = { resolveGemReward, validateGemRewardSpec };
