'use strict';

/**
 * Pure planning of the three Town gem operations (TASK-347, Doc 25 sections 5, 11 and 12). No database access:
 * InventoryService loads the character, asks a plan for the outcome, and commits it in one revision-guarded write.
 *
 *   planFusion      Arcanist  3 identical gems -> 1 gem of the next size (gold, optional spontaneous secondary)
 *   planExtraction  Arcanist  every installed gem returns to the loadout, the piece is destroyed (free)
 *   planGemRemoval  Blacksmith every installed gem is destroyed, the piece stays where it is (free)
 *   planImbue       Blacksmith one elemental gem is consumed, the piece gets its imbuing (TASK-348, gold)
 */
const { randomInt } = require('crypto');
const { GEM_CATALOG, GEM_FAMILIES, gemLootId, isGemLootId } = require('../config/shopCatalog');
const { FUSION_GOLD_COST, SECONDARY_CHANCE, nextGemSize } = require('../config/gemFusion');
const { imbueOfGem } = require('../config/gemImbuing');
const { isCompatibleSecondary } = require('../config/gemSockets');
const { getEquipmentTemplate } = require('../config/shopCatalog');
const { LOOT_SECONDARY_CHANCE } = require('../config/gemRewards');
const { ARMOR_CATEGORIES, createGem, plainModifiers, isImbuablePiece, gemOriginResolver } = require('./ItemInstances');
const { TRACEABILITY_SCHEMA, createTownTraceability } = require('./LootTraceability');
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

/** Effect types of `family` a conventional Perfect gem may take as its secondary: compatible with its primary and never equal to it (Doc 25 section 5). */
function secondaryCandidates(primaryType, family) {
  return GEM_FAMILIES[family].filter(type => isCompatibleSecondary(primaryType, type));
}

function pickUniform(candidates, rng) {
  return candidates[Math.min(candidates.length - 1, Math.floor(rng() * candidates.length))];
}

/**
 * Spontaneous secondary of a freshly fused Perfect gem (Doc 25 section 5, 15% = 12% conventional + 3% special).
 * One roll decides the family; the effect is then chosen uniformly among the ones of that family compatible with
 * the primary (`secondaryCandidates`); every primary has some in both families, so a won roll never needs a second draw. Returns the effect type or undefined.
 * `chance` is the table of the source: fusion by default, the loot table for a Perfect that comes out of a Raid.
 */
function rollSecondary(primaryType, rng, chance = SECONDARY_CHANCE) {
  const roll = rng();
  if (roll < chance.conventional) return pickUniform(secondaryCandidates(primaryType, 'conventional'), rng);
  if (roll < chance.conventional + chance.special) return pickUniform(secondaryCandidates(primaryType, 'special'), rng);
  return undefined;
}

/** Secondary of a conventional Perfect that comes out of a Raid (Doc 25 section 4, 10% = 8% conventional + 2% special), by the same rule. */
const rollLootSecondary = (primaryType, rng = secureRandom) => rollSecondary(primaryType, rng, LOOT_SECONDARY_CHANCE);

// Only a conventional Perfect carries a secondary effect (the fusion precedent; elemental gems have one size and never do).
const rollsLootSecondary = lootId => GEM_CATALOG[lootId]?.family === 'conventional' && GEM_CATALOG[lootId]?.size === 'PERFECT';

/**
 * Gem issuer of the extraction commit (TASK-350 S1): `{ gemFor }` for `receiveItem` / `createEquipment`. Each new gem unit takes the Origin of a
 * reserved gem of the same loot id when the player took one into the Raid (it is not new loot: no roll, whatever its Origin) and is `dungeon`
 * loot otherwise; new loot that is a conventional Perfect rolls its loot secondary from `rng` (tests inject it). The commit stores the instance
 * with the roll in the same write, so a replay returns what was stored and never reaches this issuer.
 */
function lootGemIssuer(reservation, rng = secureRandom) {
  const { take } = gemOriginResolver(reservation);
  return {
    gemFor(lootId, kind = 'loose') {
      const { origin, reserved } = take(lootId, kind);
      const secondaryEffect = !reserved && rollsLootSecondary(lootId) ? rollLootSecondary(GEM_CATALOG[lootId].type, rng) : undefined;
      return { origin, ...(secondaryEffect === undefined ? {} : { secondaryEffect }) };
    }
  };
}

/**
 * Plans the fusion of three resolved gem entries `{ lootId, instance }`: same lootId, conventional, below Perfect
 * (elemental and special gems have a single size and never fuse: TASK-362, Doc 25 section 5). The output is a brand-new instance with Origin `town`;
 * nothing of the consumed instances (id, secondary, history) carries over. The directed secondary (config
 * DIRECTED_SECONDARY_ENABLED = false) has no planning path here.
 */
function planFusion(inputs, rng = secureRandom, { version = 4, acquiredByPlayerId = '' } = {}) {
  if (!Array.isArray(inputs) || inputs.length !== FUSION_INPUT_COUNT || inputs.some(input => !isGemLootId(input?.lootId))) {
    reject(400, 'GEM_FUSION_INVALID_INPUT', `A fusion needs exactly ${FUSION_INPUT_COUNT} gems.`);
  }
  const [{ lootId }] = inputs;
  if (inputs.some(input => input.lootId !== lootId)) {
    reject(409, 'GEM_FUSION_MISMATCH', 'The three gems must share the same type and size.');
  }
  const { type, size, family } = GEM_CATALOG[lootId];
  // Only the conventional family has a size ladder; the guard is explicit, so a single-size family never reaches it.
  if (family !== 'conventional') reject(409, 'GEM_FUSION_MAX_SIZE', 'This gem cannot be fused to a larger size.');
  const outputSize = nextGemSize(size);
  if (outputSize === null) reject(409, 'GEM_FUSION_MAX_SIZE', 'This gem cannot be fused to a larger size.');
  const outputLootId = gemLootId(type, outputSize);
  const secondaryEffect = family === 'conventional' && outputSize === 'PERFECT' ? rollSecondary(type, rng) : undefined;
  const traceability = version >= TRACEABILITY_SCHEMA ? createTownTraceability(acquiredByPlayerId) : undefined;
  const output = createGem(outputLootId, 'town', secondaryEffect, traceability);
  return { gold: FUSION_GOLD_COST[size], consumedInstanceIds: inputs.map(input => input.instance.instanceId), output };
}

/** Loose loadout entry of an installed gem: it keeps its instanceId, Origin, traceability and secondary effect. */
function looseGemEntry(socket) {
  const { lootId, instanceId, origin, secondaryEffect, traceability } = socket;
  return {
    lootId,
    amount: 1,
    instance: {
      instanceId,
      origin,
      ...(secondaryEffect === undefined ? {} : { secondaryEffect }),
      ...(traceability === undefined ? {} : { traceability: structuredClone(traceability) })
    }
  };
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
 * Blacksmith gem removal (Doc 25 section 11, Doc 23 section 9, TASK-366): every installed gem is destroyed on any compatible
 * piece, physical or magic; the piece keeps its place, sockets, upgrades and imbuing. A piece without gems is rejected like extraction.
 */
function planGemRemoval(piece) {
  const gems = installedGems(piece);
  if (gems.length === 0) reject(409, 'NO_GEMS_INSTALLED', 'The piece has no installed gems to remove.');
  const modifiers = structuredClone(piece.instance.modifiers);
  modifiers.gems = modifiers.gems.map(() => null);
  return { modifiers, destroyedGemCount: gems.length };
}

/** Modifiers of a piece that has none stored yet, in the canonical form its kind takes once it carries an imbuing. */
function unmodified(lootId) {
  const { category } = getEquipmentTemplate(lootId);
  if (category === 'Weapon') return plainModifiers(lootId);
  // A plain armor piece carries its upgrade level; a shield with an imbuing and no sockets carries only the imbuing.
  return ARMOR_CATEGORIES.includes(category) ? { upgradeLevel: 0 } : {};
}

/**
 * Blacksmith imbuing (Doc 25 section 10, TASK-363): the elemental gem `gem` ({ lootId, instance }, already resolved in the
 * loadout or the stash) gives `piece` an `imbue` { element } for the fixed Gold cost, replacing any previous one with no
 * refund (only the new element remains). Only the imbuing changes: instance id, sockets, installed gems and upgrades stay. Success is
 * certain. Returns `{ gold, modifiers, imbue, replacedImbue?, consumedGemInstanceId }`; the caller checks the Gold and commits.
 * A conventional or special gem is GEM_NOT_ELEMENTAL; a training weapon or a piece that cannot be imbued is IMBUE_PIECE_NOT_ELIGIBLE.
 */
function planImbue(piece, gem) {
  const gain = imbueOfGem(gem.lootId);
  if (!gain) reject(409, 'GEM_NOT_ELEMENTAL', 'Only elemental gems can imbue equipment.');
  if (!isImbuablePiece(piece.lootId)) reject(409, 'IMBUE_PIECE_NOT_ELIGIBLE', 'This piece cannot be imbued.');
  const imbue = { element: gain.element };
  const previous = piece.instance.modifiers?.imbue;
  const modifiers = { ...(piece.instance.modifiers === undefined ? unmodified(piece.lootId) : structuredClone(piece.instance.modifiers)), imbue };
  return { gold: gain.gold, modifiers, imbue: { ...imbue }, ...(previous === undefined ? {} : { replacedImbue: structuredClone(previous) }),
    consumedGemInstanceId: gem.instance.instanceId };
}

module.exports = { FUSION_INPUT_COUNT, assertFusionRequest, planFusion, planExtraction, planGemRemoval, planImbue, rollSecondary, rollLootSecondary,
  lootGemIssuer, secondaryCandidates, pickUniform, secureRandom };
