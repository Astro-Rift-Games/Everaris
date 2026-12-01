'use strict';

/**
 * Legacy placeholder gems of schema v3 and their v3 -> v4 mapping (TASK-343 S4, user decision L2).
 *
 * FIX-157 (GD-27) has not decided the final mapping, so it is a configurable table with placeholder
 * defaults. Changing the table before running scripts/migrate_gem_instances.js is the only edit needed
 * once FIX-157 decides. Pure data: no catalog imports, so validators can use it without cycles.
 *
 * Each value is the lootId a legacy gem becomes:
 *   - a gem of GEM_CATALOG  -> every unit (loose stack unit or installed gem) becomes a gem instance;
 *   - any other lootId      -> it becomes a plain item of that lootId (a material); an installed one
 *                              leaves its socket and returns to the Inventory list.
 */
const LEGACY_GEM_MIGRATION_MAP = Object.freeze({
  RES_RUBY_GEM: 'GEM_FORTITUDE_FRAGMENT',
  RES_SAPPHIRE_GEM: 'GEM_MANA_FRAGMENT',
  // The Attunement Gem is now a material (RES_ATTUNEMENT_GEM, StackMax 3), not a socketable gem.
  RES_ATTUNEMENT_GEM: 'RES_ATTUNEMENT_GEM'
});

// Gem ids that schema v3 documents may still hold (stacks and installed socket strings). Facts about v3 data,
// not part of the editable table: they are only known to the v3 validators and the migration.
const LEGACY_V3_GEM_IDS = Object.freeze(['RES_ATTUNEMENT_GEM', 'RES_RUBY_GEM', 'RES_SAPPHIRE_GEM']);

// Sell value the v3 backend gave every legacy installed gem (catalog entry removed in v4).
const LEGACY_GEM_SELL_VALUE = 70;

module.exports = { LEGACY_GEM_MIGRATION_MAP, LEGACY_V3_GEM_IDS, LEGACY_GEM_SELL_VALUE };
