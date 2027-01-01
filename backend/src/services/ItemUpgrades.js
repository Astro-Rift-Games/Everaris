// src/services/ItemUpgrades.js
//
// Pure Town NPC upgrade rules (Doc 23 §9, TASK-302). No persistence: InventoryService commits plans.
// Step tables drive every limit, so extending NPC services past C (Doc 23 §9.1) means adding rows.
'use strict';

const { getEquipmentTemplate } = require('../config/shopCatalog');
const { normalizeLootId } = require('./InventoryLootIdNormalizer');
const { PHYSICAL_WEAPONS, MAGICAL_WEAPONS } = require('./CommerceRotationService');
const { ARMOR_CATEGORIES, ARMOR_MAX_UPGRADE_LEVEL, INSTANCE_SCHEMA, SOCKETS_SCHEMA, socketedGemObjectValue } = require('./ItemInstances');
const { nextNpcUnlock, npcUnlockableSocketCount, pieceKindOfCategory, resolveUnlockMerchant } = require('../config/gemSockets');
const { imbueObjectValue } = require('../config/gemImbuing');
const { MATERIAL_VALUES } = require('../config/gemEconomy');

// `first_socket` is the pre-TASK-344 wire name of the weapon's first socket; it stays accepted as an alias that is
// `unlock_socket` only while the weapon has no socket.
const UPGRADE_OPERATIONS = Object.freeze(['primary_scaling', 'unlock_socket', 'first_socket', 'armor_level']);

// Physical weapons the Blacksmith upgrades but never sells in the weekly rotation (Doc 23 §14 pool stays at 12).
const UPGRADE_ONLY_PHYSICAL_WEAPONS = Object.freeze(['zweihander', 'long_bow']);

// Keyed by the current primary grade ('none' = no scaling). Doc 23 §9.1 table.
const PRIMARY_SCALING_STEPS = Object.freeze({
  none: Object.freeze({ grade: 'E', gold: 60, materials: Object.freeze({ RES_RUNE_FRAGMENT: 2 }) }),
  E: Object.freeze({ grade: 'D', gold: 100, materials: Object.freeze({ RES_RUNE_FRAGMENT: 3, RES_ETHER_DUST: 1 }) }),
  D: Object.freeze({ grade: 'C', gold: 160, materials: Object.freeze({ RES_RUNE_FRAGMENT: 4, RES_ETHER_DUST: 2 }) })
});
// Doc 23 §14 WeaponNpcMaxScaling = C; grades above it come only from the Dungeon.
const NPC_LOCKED_GRADES = Object.freeze(['B', 'A', 'S']);

// Index = target level. Each row is the transition from the previous level (Doc 23 §9.2).
const ARMOR_LEVEL_STEPS = Object.freeze([
  null,
  Object.freeze({ gold: 40, basic: 2, ancient: 0 }),
  Object.freeze({ gold: 80, basic: 3, ancient: 1 }),
  Object.freeze({ gold: 140, basic: 4, ancient: 2 })
]);
const ARMOR_DEFENSE_BONUS_PERCENT = Object.freeze([0, 5, 10, 15]);
const ARMOR_VALUE_BONUS = Object.freeze([0, 15, 35, 60]);
// Doc 23 §9.3. B/A/S value bonuses belong to GD-09 and are not invented here.
const PRIMARY_SCALING_VALUE_BONUS = Object.freeze({ E: 20, D: 35, C: 50 });
// Doc 25 section 14 leaves socket value weights open: the flat first-socket bonus (any socket) counts for weapons and for the necklace (Doc 09
// section 24, US-95 S8); shields and armor ignore sockets, a gap that predates the necklace and is not closed here.
const FIRST_SOCKET_VALUE_BONUS = 60;

// Family basic material (Doc 23 §9.2): Caballero = Black Iron, Ranger = Tanned Leather, Mago = Ether Dust.
const ARMOR_FAMILY_MATERIALS = Object.freeze([
  ['heavy_armor_', 'RES_BLACK_IRON'], ['light_armor_', 'RES_BLACK_IRON'],
  ['army_ranger_', 'RES_TANNED_LEATHER'], ['forest_ranger_', 'RES_TANNED_LEATHER'],
  ['placeholder_', 'RES_ETHER_DUST'], ['fire_mage_', 'RES_ETHER_DUST']
]);
const ARMOR_RARE_MATERIAL = 'RES_ANCIENT_ARMOR';

// Every material an equipment modification consumes: the NPC upgrades above and the two socket materials of Doc 25 section 13.
const UPGRADE_MATERIAL_IDS = Object.freeze([...new Set([
  ...Object.values(PRIMARY_SCALING_STEPS).flatMap(step => Object.keys(step.materials)),
  ...ARMOR_FAMILY_MATERIALS.map(([, lootId]) => lootId), ARMOR_RARE_MATERIAL,
  ...Object.keys(MATERIAL_VALUES)
])]);

const reject = (statusCode, errorCode, message) => { throw { statusCode, errorCode, message }; };
const limitReached = () => reject(409, 'UPGRADE_LIMIT_REACHED',
  'NPC upgrade limit reached; higher grades are available in the Dungeon.');
const socketLimit = () => reject(409, 'UPGRADE_SOCKET_LIMIT',
  'The NPC has no socket left to unlock on this piece; the remaining sockets are unlocked at the Dungeon Altar.');

function armorBasicMaterial(lootId) {
  return ARMOR_FAMILY_MATERIALS.find(([prefix]) => lootId.startsWith(prefix))?.[1] ?? null;
}

function itemKind(lootId) {
  const template = getEquipmentTemplate(lootId);
  if (PHYSICAL_WEAPONS.includes(lootId) || UPGRADE_ONLY_PHYSICAL_WEAPONS.includes(lootId)) return { kind: 'weapon', merchant: 'blacksmith' };
  if (MAGICAL_WEAPONS.includes(lootId)) return { kind: 'weapon', merchant: 'arcanist' };
  if (ARMOR_CATEGORIES.includes(template?.category) && armorBasicMaterial(lootId)) return { kind: 'armor', merchant: 'blacksmith' };
  return null;
}

function planPrimaryScaling(modifiers) {
  const current = modifiers.primary?.grade ?? 'none';
  if (NPC_LOCKED_GRADES.includes(current)) {
    reject(409, 'UPGRADE_GRADE_LOCKED', 'The NPC cannot modify a B, A or S primary scaling.');
  }
  const step = PRIMARY_SCALING_STEPS[current];
  if (!step) limitReached();
  return { gold: step.gold, materials: { ...step.materials },
    modifiers: { ...modifiers, primary: { attribute: modifiers.primary?.attribute, grade: step.grade } } };
}

/**
 * Piece an `unlock_socket` may target and the merchant that serves it (Doc 25 section 6): the Blacksmith for every
 * piece, physical or magic. Only the sellable or upgradable weapons of `itemKind` are eligible; every other equipment
 * piece resolves by its template category. The weapon scaling merchant (`itemKind`) does not decide the unlock.
 */
function socketTarget(lootId) {
  if (itemKind(lootId)?.kind === 'weapon') return { kind: 'weapon', merchant: resolveUnlockMerchant('weapon') };
  const kind = pieceKindOfCategory(getEquipmentTemplate(lootId)?.category);
  return kind && kind !== 'weapon' ? { kind, merchant: resolveUnlockMerchant(kind) } : null;
}

/**
 * Unlocks the next NPC-unlockable socket (Doc 25 section 6): 1st socket 100 Gold, 2nd 250 Gold, no materials. The new
 * socket is empty; every existing field and gem stays. The Altar owns the sockets past the NPC ones, and only
 * schema 5 stores sockets on pieces other than weapons.
 */
function planSocketUnlock({ merchant, lootId, modifiers, schema }) {
  const target = socketTarget(lootId);
  if (!target) reject(422, 'UPGRADE_NOT_ELIGIBLE', `Item '${lootId}' does not support the 'unlock_socket' upgrade.`);
  // A piece without NPC sockets (the helmet) has no merchant either: the limit is the meaningful answer.
  if (npcUnlockableSocketCount(target.kind) === 0) socketLimit();
  if (merchant !== target.merchant) reject(422, 'UPGRADE_WRONG_MERCHANT', `Merchant '${merchant}' does not upgrade '${lootId}'.`);
  if (target.kind !== 'weapon' && schema < SOCKETS_SCHEMA) {
    reject(409, 'INVENTORY_MIGRATION_REQUIRED', 'Inventory migration is required to unlock sockets on this piece.');
  }
  const count = modifiers?.gemSocketCount ?? 0;
  const next = nextNpcUnlock(target.kind, count);
  if (!next) socketLimit();
  const unlocked = {
    // A plain armor piece has no modifiers yet; the schema 5 armor shape always carries its upgrade level.
    ...(ARMOR_CATEGORIES.includes(getEquipmentTemplate(lootId).category) ? { upgradeLevel: 0 } : {}),
    ...structuredClone(modifiers ?? {}), gemSocketCount: next.socketOrdinal, gems: [...(modifiers?.gems ?? []), null]
  };
  return { gold: next.gold, materials: {}, modifiers: unlocked };
}

function planArmorLevel(lootId, modifiers) {
  const target = (modifiers?.upgradeLevel ?? 0) + 1;
  if (target > ARMOR_MAX_UPGRADE_LEVEL) limitReached();
  const step = ARMOR_LEVEL_STEPS[target];
  return { gold: step.gold,
    materials: { [armorBasicMaterial(lootId)]: step.basic, ...(step.ancient ? { [ARMOR_RARE_MATERIAL]: step.ancient } : {}) },
    // Only the level changes: schema 5 armor may also carry gem sockets (gemSocketCount, gems), which must survive.
    modifiers: { ...structuredClone(modifiers ?? {}), upgradeLevel: target } };
}

/**
 * Plan one upgrade for a validated instance. Returns { gold, materials: { lootId: amount }, modifiers }
 * with new modifiers; never mutates the input. Throws a service error when the upgrade is not allowed.
 */
function planUpgrade({ merchant, operation, lootId, instance, inventorySchemaVersion = INSTANCE_SCHEMA }) {
  if (!UPGRADE_OPERATIONS.includes(operation)) reject(400, 'VALIDATION_FAILED', 'Unknown upgrade operation.');
  lootId = normalizeLootId(lootId);
  if (operation === 'unlock_socket') {
    return planSocketUnlock({ merchant, lootId, modifiers: instance.modifiers, schema: inventorySchemaVersion });
  }
  const kind = itemKind(lootId);
  const wantsArmor = operation === 'armor_level';
  if (!kind || (kind.kind === 'armor') !== wantsArmor) {
    reject(422, 'UPGRADE_NOT_ELIGIBLE', `Item '${lootId}' does not support the '${operation}' upgrade.`);
  }
  // first_socket is the weapon alias of unlock_socket, so its merchant is the unlock merchant, not the scaling one.
  const expectedMerchant = operation === 'first_socket' ? resolveUnlockMerchant(kind.kind) : kind.merchant;
  if (merchant !== expectedMerchant) {
    reject(422, 'UPGRADE_WRONG_MERCHANT', `Merchant '${merchant}' does not upgrade '${lootId}'.`);
  }
  if (wantsArmor) return planArmorLevel(lootId, instance.modifiers);
  // A weapon instance may omit modifiers; that is the plain state (no scaling, no sockets).
  const modifiers = structuredClone(instance.modifiers ?? { gemSocketCount: 0, gems: [] });
  if (operation === 'first_socket') {
    if (modifiers.gemSocketCount > 0) reject(409, 'UPGRADE_SOCKET_EXISTS', 'The weapon already has a gem socket.');
    return planSocketUnlock({ merchant, lootId, modifiers, schema: inventorySchemaVersion });
  }
  if (!modifiers.primary) modifiers.primary = { attribute: getEquipmentTemplate(lootId).naturalAttribute };
  return planPrimaryScaling(modifiers);
}

/**
 * Total ObjectValue of one instance (Doc 23 section 9.3, Doc 25 section 13): the template value, the scaling grade, the first-socket
 * bonus (weapons and necklaces), the armor upgrade bonus, the imbuing and every installed gem. An imbuing adds a fixed 180 (TASK-363), whatever the
 * element; replacing it swaps the element, so the value never accumulates. Each installed gem adds 100% of its
 * instance ObjectValue, with no multiplier (TASK-350), so removing the gems returns the value the piece had without them.
 * The NPC sale price, the NPC upgrade outcome and the economy telemetry all read this total.
 */
function objectValue(lootId, instance) {
  const template = getEquipmentTemplate(lootId);
  const modifiers = instance?.modifiers;
  const imbueAndGems = imbueObjectValue(modifiers?.imbue) +
    (Array.isArray(modifiers?.gems) ? modifiers.gems.reduce((sum, gem) => sum + socketedGemObjectValue(gem), 0) : 0);
  if (template.category === 'Weapon') {
    return template.sellValue + (PRIMARY_SCALING_VALUE_BONUS[modifiers?.primary?.grade] ?? 0) +
      ((modifiers?.gemSocketCount ?? 0) > 0 ? FIRST_SOCKET_VALUE_BONUS : 0) + imbueAndGems;
  }
  // Doc 09 section 24: base, socket, gem and imbuing. A necklace has no upgrade level, so no armor term applies.
  if (template.category === 'Necklace') {
    return template.sellValue + ((modifiers?.gemSocketCount ?? 0) > 0 ? FIRST_SOCKET_VALUE_BONUS : 0) + imbueAndGems;
  }
  return template.sellValue + ARMOR_VALUE_BONUS[modifiers?.upgradeLevel ?? 0] + imbueAndGems;
}

/** DefensaFinal = floor(DefensaBase × (1 + BonoMejora)); applied separately to physical and magical defense. */
function upgradedDefense(baseDefense, upgradeLevel = 0) {
  const percent = ARMOR_DEFENSE_BONUS_PERCENT[upgradeLevel];
  if (!Number.isSafeInteger(baseDefense) || baseDefense < 0 || percent === undefined) {
    throw new RangeError('Invalid base defense or armor upgrade level.');
  }
  // Integer arithmetic avoids float error such as 20 × 1.15 = 22.999….
  return Math.floor(baseDefense * (100 + percent) / 100);
}

module.exports = { UPGRADE_OPERATIONS, UPGRADE_MATERIAL_IDS, planUpgrade, objectValue, upgradedDefense };
