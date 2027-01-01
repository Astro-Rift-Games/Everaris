'use strict';

/**
 * Gem socket rules per equipment piece (TASK-344 T1, Doc 25 section 6). Pure data and functions: the persisted
 * socket validators (T3, ItemInstances schema 5) consume the maximum per piece; the NPC unlock service (T4) builds
 * on the rest.
 *
 * Mirrors Project Grimhold/Assets/Scripts/Player/Equipment/GemSocketRules.cs; tests/gem.sockets.parity.test.js
 * keeps both tables aligned. The necklace (Collar, Doc 25 section 6, US-95) is the seventh piece kind: one socket, never unlocked by an NPC
 * (its only socket comes from the Dungeon Altar), and it takes offensive, defensive and utility gems alike.
 *
 *   piece    max  NPC-unlockable (only the Herrero, physical or magic)
 *   weapon    4   2 (1st and 2nd)
 *   shield    4   2
 *   chest     5   2
 *   gloves    2   1 (1st)
 *   helmet    1   0
 *   boots     2   1 (1st)
 *   necklace  1   0
 * The remaining sockets up to the max are unlocked at the Dungeon Altar, not by this module.
 */
// The order is a wire contract with Unity (GemSocketPieceKind): a new kind is appended, the existing ones keep their index.
const PIECE_KINDS = Object.freeze(['weapon', 'shield', 'chest', 'gloves', 'helmet', 'boots', 'necklace']);

// Piece kind of each equipment template category (shopCatalog `category`). The wire contract shared with Unity: the
// socket validators of ItemInstances (schema 5) and every later consumer resolve a piece's maximum through it.
const PIECE_KIND_BY_CATEGORY = Object.freeze({
  Weapon: 'weapon',
  Shield: 'shield',
  Armor: 'chest',
  Helmet: 'helmet',
  Gloves: 'gloves',
  Boots: 'boots',
  Necklace: 'necklace'
});

const MAX_SOCKETS = Object.freeze({ weapon: 4, shield: 4, chest: 5, gloves: 2, helmet: 1, boots: 2, necklace: 1 });
const NPC_UNLOCKABLE_SOCKETS = Object.freeze({ weapon: 2, shield: 2, chest: 2, gloves: 1, helmet: 0, boots: 1, necklace: 0 });

// Gold per NPC-unlocked socket ordinal (index 0 = first socket); no additional materials (Doc 25 section 6).
const NPC_UNLOCK_GOLD = Object.freeze([100, 250]);

// ---------------------------------------------------------------------------------------------------------
// Gem compatibility (TASK-344 T2, S2). To change the rules edit only the two tables below, and the Unity
// tables of GemSocketCompatibilityRules.cs with them; gem.sockets.parity.test.js fails when the two drift.
// ---------------------------------------------------------------------------------------------------------

const EFFECT_CATEGORIES = Object.freeze(['offensive', 'defensive', 'utility']);

// Source: Doc 25 sections 8 (conventional) and 9 (special). One line per gem type; elemental gems are not
// socketable and have no entry. Type names are the GEM_FAMILIES names of shopCatalog.js.
// The Unity mirror (EffectCategoryByGemType) must change together with it.
const GEM_EFFECT_CATEGORY = Object.freeze({
  SWIFTNESS: 'offensive',
  FOCUS: 'utility',
  FORTITUDE: 'defensive',
  PHYSICAL_PROTECTION: 'defensive',
  MAGIC_PROTECTION: 'defensive',
  GUARDIAN: 'defensive',
  ENERGY: 'utility',
  MANA: 'utility',
  AGILITY: 'utility',
  STABILITY: 'defensive',
  HEALING: 'defensive',
  RECOVERY: 'utility'
});

// Source: Doc 25 section 6, the pieces that accept each category. The Collar (necklace) accepts all three categories; it is the last entry of each list.
// The Unity mirror (PiecesByCategory) must change together with it.
const CATEGORY_PIECES = Object.freeze({
  offensive: Object.freeze(['weapon', 'shield', 'gloves', 'necklace']),
  defensive: Object.freeze(['shield', 'chest', 'gloves', 'helmet', 'boots', 'necklace']),
  utility: Object.freeze(['weapon', 'shield', 'chest', 'gloves', 'helmet', 'boots', 'necklace'])
});

// Source: Doc 25 section 5, the secondary categories each primary category accepts when a secondary effect is generated or modified.
// Backend only: Unity never generates a secondary.
const SECONDARY_CATEGORIES_BY_PRIMARY = Object.freeze({
  offensive: Object.freeze(['offensive', 'utility']),
  defensive: Object.freeze(['defensive', 'utility']),
  utility: Object.freeze(['utility'])
});

function assertKnownKind(kind) {
  if (!Object.prototype.hasOwnProperty.call(MAX_SOCKETS, kind)) {
    throw new TypeError(`Unknown gem socket piece kind: ${String(kind)}`);
  }
}

/** Piece kind of an equipment template category, or null when the category is not an equipment piece. */
function pieceKindOfCategory(category) {
  return typeof category === 'string' && Object.prototype.hasOwnProperty.call(PIECE_KIND_BY_CATEGORY, category)
    ? PIECE_KIND_BY_CATEGORY[category] : null;
}

function maxSockets(kind) {
  assertKnownKind(kind);
  return MAX_SOCKETS[kind];
}

function npcUnlockableSocketCount(kind) {
  assertKnownKind(kind);
  return NPC_UNLOCKABLE_SOCKETS[kind];
}

/** Gold cost of unlocking the 1-based socket ordinal at an NPC, or null when the NPC does not unlock it. */
function npcUnlockGoldCost(socketOrdinal) {
  if (!Number.isInteger(socketOrdinal) || socketOrdinal < 1 || socketOrdinal > NPC_UNLOCK_GOLD.length) return null;
  return NPC_UNLOCK_GOLD[socketOrdinal - 1];
}

/** The next socket an NPC can unlock given the sockets already unlocked, or null when the NPC has none left. */
function nextNpcUnlock(kind, currentSocketCount) {
  if (!Number.isInteger(currentSocketCount) || currentSocketCount < 0) return null;
  if (currentSocketCount >= npcUnlockableSocketCount(kind)) return null;
  const socketOrdinal = currentSocketCount + 1;
  return { socketOrdinal, gold: npcUnlockGoldCost(socketOrdinal) };
}

/**
 * Merchant that performs the NPC unlock: the Blacksmith for every unlockable piece, physical or magic (Doc 25 section 6,
 * TASK-385), null when the piece has no NPC unlock (helmet). The merchant is single-valued, so an unlock is never
 * charged at two NPCs; the Arcanist keeps the scaling of magic weapons but never unlocks sockets.
 */
function resolveUnlockMerchant(kind) {
  return npcUnlockableSocketCount(kind) === 0 ? null : 'blacksmith';
}

/** Effect category of a socketable gem type (GEM_FAMILIES name), or null for elemental and unknown types. */
function gemEffectCategory(type) {
  return Object.prototype.hasOwnProperty.call(GEM_EFFECT_CATEGORY, type) ? GEM_EFFECT_CATEGORY[type] : null;
}

/** True when a gem whose primary effect is `primaryType` may be given `secondaryType`: two distinct effects of compatible categories. */
function isCompatibleSecondary(primaryType, secondaryType) {
  const primary = gemEffectCategory(primaryType);
  return primary !== null && primaryType !== secondaryType && SECONDARY_CATEGORIES_BY_PRIMARY[primary].includes(gemEffectCategory(secondaryType));
}

/** True when pieces of the kind accept gems of the category. */
function isCompatible(kind, category) {
  assertKnownKind(kind);
  if (!Object.prototype.hasOwnProperty.call(CATEGORY_PIECES, category)) {
    throw new TypeError(`Unknown gem effect category: ${String(category)}`);
  }
  return CATEGORY_PIECES[category].includes(kind);
}

/** True when a gem of the type can be socketed into a piece of the kind; false for elemental gems. */
function canSocket(type, kind) {
  const category = gemEffectCategory(type);
  return category !== null && isCompatible(kind, category);
}

module.exports = {
  PIECE_KINDS,
  PIECE_KIND_BY_CATEGORY,
  MAX_SOCKETS,
  NPC_UNLOCKABLE_SOCKETS,
  NPC_UNLOCK_GOLD,
  EFFECT_CATEGORIES,
  GEM_EFFECT_CATEGORY,
  CATEGORY_PIECES,
  pieceKindOfCategory,
  maxSockets,
  npcUnlockableSocketCount,
  npcUnlockGoldCost,
  nextNpcUnlock,
  resolveUnlockMerchant,
  gemEffectCategory,
  isCompatibleSecondary,
  isCompatible,
  canSocket
};
