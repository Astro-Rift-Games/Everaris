'use strict';

/**
 * Pure planning of the three Town gem operations (TASK-347, Doc 25 sections 5, 11 and 12). No database access:
 * InventoryService loads the character, asks a plan for the outcome, and commits it in one revision-guarded write.
 *
 *   planFusion      Arcanist  3 identical gems -> 1 gem of the next size (gold, optional spontaneous secondary)
 *   planExtraction  Arcanist  every installed gem returns to the loadout, the piece is destroyed (free)
 *   planGemRemoval  Blacksmith every installed gem is destroyed, the piece stays where it is (free)
 */
const { randomInt } = require('crypto');
const { GEM_CATALOG, GEM_FAMILIES, gemLootId, isGemLootId } = require('../config/shopCatalog');
const { FUSION_GOLD_COST, SECONDARY_CHANCE, nextGemSize } = require('../config/gemFusion');
const { createGem } = require('./ItemInstances');
const { normalizeLootId } = require('./InventoryLootIdNormalizer');
const { MAGICAL_WEAPONS } = require('./CommerceRotationService');
const { receiveItem } = require('./InventoryEntries');

const FUSION_INPUT_COUNT = 3;

const reject = (statusCode, errorCode, message) => { throw { statusCode, errorCode, message }; };

/** Uniform [0, 1) from the system CSPRNG; the production RNG of planFusion (tests inject their own). */
const secureRandom = () => randomInt(0, 0x100000000) / 0x100000000;

/**
 * Shape rules of a fusion request that need no stored state: exactly three distinct gem instances of the catalog.
 * `requested` items carry `{ list, slot, lootId, instanceId }`.
 */
function assertFusionRequest(requested) {
  if (!Array.isArray(requested) || requested.length !== FUSION_INPUT_COUNT) {
    reject(400, 'GEM_FUSION_INVALID_INPUT', `A fusion needs exactly ${FUSION_INPUT_COUNT} gems.`);
  }
  if (new Set(requested.map(gem => gem.instanceId)).size !== FUSION_INPUT_COUNT) {
    reject(400, 'GEM_FUSION_INVALID_INPUT', 'A fusion needs three distinct gem instances.');
  }
  if (requested.some(gem => !isGemLootId(gem.lootId))) {
    reject(409, 'GEM_FUSION_INVALID_INPUT', 'Only gems can be fused.');
  }
}

/** Effect types a conventional Perfect gem may take as its spontaneous secondary, never repeating its primary. */
function secondaryCandidates(primaryType, family) {
  return GEM_FAMILIES[family].filter(type => type !== primaryType);
}

function pickUniform(candidates, rng) {
  return candidates[Math.min(candidates.length - 1, Math.floor(rng() * candidates.length))];
}

/**
 * Spontaneous secondary of a freshly fused Perfect gem (Doc 25 section 5, 15% = 12% conventional + 3% special).
 * One roll decides the family; the effect is then chosen uniformly among the eligible ones of that family and never
 * equals the primary (assumption A1, by analogy with the Perfect loot rule). Returns the effect type or undefined.
 */
function rollSecondary(primaryType, rng) {
  const roll = rng();
  if (roll < SECONDARY_CHANCE.conventional) return pickUniform(secondaryCandidates(primaryType, 'conventional'), rng);
  if (roll < SECONDARY_CHANCE.conventional + SECONDARY_CHANCE.special) return pickUniform(secondaryCandidates(primaryType, 'special'), rng);
  return undefined;
}

/**
 * Plans the fusion of three resolved gem entries `{ lootId, instance }`: same lootId, conventional or elemental, below
 * Perfect (special gems have a single size and never fuse). The output is a brand-new instance with Origin `town`;
 * nothing of the consumed instances (id, secondary, history) carries over. The directed secondary (config
 * DIRECTED_SECONDARY_ENABLED = false) has no planning path here.
 */
function planFusion(inputs, rng = secureRandom) {
  if (!Array.isArray(inputs) || inputs.length !== FUSION_INPUT_COUNT || inputs.some(input => !isGemLootId(input?.lootId))) {
    reject(400, 'GEM_FUSION_INVALID_INPUT', `A fusion needs exactly ${FUSION_INPUT_COUNT} gems.`);
  }
  const [{ lootId }] = inputs;
  if (inputs.some(input => input.lootId !== lootId)) {
    reject(409, 'GEM_FUSION_MISMATCH', 'The three gems must share the same type and size.');
  }
  const { type, size, family } = GEM_CATALOG[lootId];
  const outputSize = family === 'special' ? null : nextGemSize(size);
  if (outputSize === null) reject(409, 'GEM_FUSION_MAX_SIZE', 'This gem cannot be fused to a larger size.');
  const outputLootId = gemLootId(type, outputSize);
  const secondaryEffect = family === 'conventional' && outputSize === 'PERFECT' ? rollSecondary(type, rng) : undefined;
  const output = createGem(outputLootId, 'town', secondaryEffect);
  return { gold: FUSION_GOLD_COST[size], consumedInstanceIds: inputs.map(input => input.instance.instanceId), output };
}

/** Loose loadout entry of an installed gem: it keeps its instanceId, Origin and secondary effect. */
function looseGemEntry(socket) {
  const { lootId, instanceId, origin, secondaryEffect } = socket;
  return { lootId, amount: 1, instance: { instanceId, origin, ...(secondaryEffect === undefined ? {} : { secondaryEffect }) } };
}

const installedGems = piece => (piece.instance.modifiers?.gems ?? []).filter(gem => gem !== null && gem !== undefined);

/**
 * Arcanist extraction (Doc 25 section 11): every installed gem moves to the loadout, the piece is destroyed with its
 * upgrades. `location` is the list holding the piece (`'equipment'` for an equipped piece, which the caller clears); only a
 * loadout piece frees a loadout slot for the gems. Works on
 * copies of `lists` (`{ stash, loadout }`, slot-addressed) and throws INVENTORY_FULL before anything is returned when the
 * gems do not fit, so the caller either commits the whole result or nothing. A piece without gems is rejected (A2).
 */
function planExtraction(piece, location, lists, version) {
  const gems = installedGems(piece);
  if (gems.length === 0) reject(409, 'NO_GEMS_INSTALLED', 'The piece has no installed gems to extract.');
  const next = { stash: structuredClone(lists.stash), loadout: structuredClone(lists.loadout) };
  if (location !== 'equipment') {
    const at = next[location].findIndex(item => item.instance?.instanceId === piece.instance.instanceId);
    next[location].splice(at, 1);
  }
  const extracted = [];
  for (const socket of gems) {
    receiveItem(next.loadout, 'loadout', looseGemEntry(socket), version);
    const placed = next.loadout.at(-1);
    extracted.push({ slot: placed.slot, lootId: placed.lootId, instanceId: placed.instance.instanceId });
  }
  return { lists: next, extractedGems: extracted, destroyedInstanceId: piece.instance.instanceId };
}

/**
 * Blacksmith gem removal (Doc 25 section 11): every installed gem is destroyed; the piece keeps its place, sockets and
 * upgrades. Magic weapons belong to the Arcanist and are rejected. A piece without gems is rejected like extraction.
 */
function planGemRemoval(piece) {
  if (MAGICAL_WEAPONS.includes(normalizeLootId(piece.lootId))) {
    reject(409, 'GEM_REMOVE_WRONG_MERCHANT', 'Magic weapons are not served by the Blacksmith.');
  }
  const gems = installedGems(piece);
  if (gems.length === 0) reject(409, 'NO_GEMS_INSTALLED', 'The piece has no installed gems to remove.');
  const modifiers = structuredClone(piece.instance.modifiers);
  modifiers.gems = modifiers.gems.map(() => null);
  return { modifiers, destroyedGemCount: gems.length };
}

module.exports = { FUSION_INPUT_COUNT, assertFusionRequest, planFusion, planExtraction, planGemRemoval, rollSecondary, secureRandom };
