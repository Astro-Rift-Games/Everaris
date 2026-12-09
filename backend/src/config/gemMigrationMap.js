'use strict';

/**
 * Legacy placeholder gems of schema v3 (TASK-343 S4, corrected by Game Design Doc 25 section 2 / FIX-157 / GD-27).
 *
 * The provisional placeholder gems are DELETED without compensation by scripts/migrate_gem_instances.js; there is no mapping
 * table. The rule is explicit (a lootId -> lootId table cannot express it):
 *   - RES_RUBY_GEM and RES_SAPPHIRE_GEM are deleted everywhere: loose stacks and installed sockets;
 *   - RES_ATTUNEMENT_GEM is deleted only when it is INSTALLED in a socket. A loose RES_ATTUNEMENT_GEM stack is the
 *     definitive Gema de Afinacion material (the same lootId, so it cannot be told apart) and is never deleted.
 * Pure data and two predicates, no catalog imports, so validators can use the file without cycles.
 */
const PLACEHOLDER_DELETED_EVERYWHERE = Object.freeze(['RES_RUBY_GEM', 'RES_SAPPHIRE_GEM']);
const PLACEHOLDER_DELETED_WHEN_INSTALLED = Object.freeze(['RES_ATTUNEMENT_GEM']);

/** True for a loose stack or a buy-back line that the migration deletes. */
const isDeletedPlaceholderStack = lootId => PLACEHOLDER_DELETED_EVERYWHERE.includes(lootId);
/** True for a v3 socket string that the migration empties. */
const isDeletedPlaceholderSocket = lootId => PLACEHOLDER_DELETED_EVERYWHERE.includes(lootId) || PLACEHOLDER_DELETED_WHEN_INSTALLED.includes(lootId);

// Gem ids that schema v3 documents may still hold (stacks and installed socket strings). Facts about v3 data: they are only
// known to the v3 validators and the migration, and stay readable until the migration has run on every database (decision D3).
const LEGACY_V3_GEM_IDS = Object.freeze(['RES_ATTUNEMENT_GEM', 'RES_RUBY_GEM', 'RES_SAPPHIRE_GEM']);

// Sell value the v3 backend gave every legacy installed gem (catalog entry removed in v4).
const LEGACY_GEM_SELL_VALUE = 70;

module.exports = { isDeletedPlaceholderStack, isDeletedPlaceholderSocket, LEGACY_V3_GEM_IDS, LEGACY_GEM_SELL_VALUE };
