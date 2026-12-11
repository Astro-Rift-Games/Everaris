'use strict';
// TASK-348 S1/S2/S5 (Doc 25 section 10): schema v6 persists one elemental `modifiers.imbue` { element, level } on physical
// weapons, shields and the four armor pieces, in the stored shape and in the Raid result shape. Schema <= 5 keeps its exact
// contract, a document without `imbue` stays valid at every schema, and the shared wire fixture is published for Unity.
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const mongoose = require('mongoose');
const Character = require('../src/models/Character');
const env = require('../src/config/env');
const imbuing = require('../src/config/gemImbuing');
const { EQUIPMENT_SLOTS } = require('../src/config/equipmentSlots');
const { EQUIPMENT_TEMPLATES, GEM_FAMILIES, GEM_CATALOG } = require('../src/config/shopCatalog');
const { INSTANCE_SCHEMA, IMBUE_SCHEMA, PROVENANCE_SCHEMA, isImbuablePiece, validModifiers, validInventory, validateResultItems, validateResultEquipment, createInstance,
  resultEquipmentToInstances, equipmentToResult } = require('../src/services/ItemInstances');

const MAGIC = ['magic_cinquedea', 'magic_staff', 'magic_sword', 'magic_wand', 'spell_book'];
const TRAINING = ['training_short_sword', 'training_dagger', 'training_wand'];
const ELEMENTS = ['FIRE', 'ICE', 'LIGHTNING', 'TOXIC'];
const empty = () => Object.fromEntries(EQUIPMENT_SLOTS.map(slot => [slot, null]));

// ---- wire contract table (also published as tests/fixtures/imbue-wire-contract.json) ----
// 24 hex characters, distinct from every gem id below (id(1) is the instance id of the one stored piece).
const id = n => n.toString(16).padStart(24, 'a');
const g = (n, lootId = 'GEM_FORTITUDE_FRAGMENT') => ({ instanceId: id(n), lootId, origin: 'town' });
const nulls = count => Array(count).fill(null);
// TASK-363: the persisted imbuing is exactly { element }; a stored { element, level } (the pre-TASK-363 shape) is invalid until migrate_imbue_levels.js strips the level.
const imbue = element => ({ element });
const legacy = (element, level) => ({ element, level });
const noSockets = { gemSocketCount: 0, gems: [] };

// [name, schema, lootId, modifiers (stored shape; undefined = no modifiers), expected verdict of validInventory]
const TABLE = [
  // valid: each eligible piece kind, with and without sockets (a shield with an imbuing and no sockets carries only `imbue`)
  ['imbueWeaponFire', 6, 'arming_sword', { ...noSockets, imbue: imbue('FIRE') }, true],
  ['imbueWeaponIce2Sockets', 6, 'long_sword', { gemSocketCount: 2, gems: [g(101), null], imbue: imbue('ICE') }, true],
  ['imbueWeaponLightningPrimary', 6, 'compound_bow', { primary: { attribute: 'dexterity', grade: 'E' }, gemSocketCount: 1, gems: [null], imbue: imbue('LIGHTNING') }, true],
  ['imbueWeaponToxic4Sockets', 6, 'zweihander', { gemSocketCount: 4, gems: nulls(4), imbue: imbue('TOXIC') }, true],
  ['imbueShieldOnly', 6, 'shield', { imbue: imbue('FIRE') }, true],
  ['imbueShieldSockets', 6, 'shield', { gemSocketCount: 2, gems: [null, g(111)], imbue: imbue('ICE') }, true],
  ['imbueChestUpgrade', 6, 'placeholder_armor', { upgradeLevel: 2, imbue: imbue('LIGHTNING') }, true],
  ['imbueChestSockets', 6, 'placeholder_armor', { upgradeLevel: 0, gemSocketCount: 5, gems: nulls(5), imbue: imbue('TOXIC') }, true],
  ['imbueHelmet', 6, 'placeholder_helmet', { upgradeLevel: 0, imbue: imbue('FIRE') }, true],
  ['imbueGloves', 6, 'placeholder_gloves', { upgradeLevel: 1, gemSocketCount: 2, gems: [g(121), g(122)], imbue: imbue('ICE') }, true],
  ['imbueBoots', 6, 'placeholder_boots', { upgradeLevel: 3, imbue: imbue('LIGHTNING') }, true],
  // valid: the necklace (US-95 T7): its imbuing is independent of its single socket, and a socketless imbued necklace carries only `imbue`
  ['imbueNecklaceOnly', 6, 'vitality_necklace', { imbue: imbue('FIRE') }, true],
  ['imbueNecklaceEmptySocket', 6, 'arcane_necklace', { gemSocketCount: 1, gems: [null], imbue: imbue('ICE') }, true],
  ['imbueNecklaceInstalledGem', 6, 'protection_necklace', { gemSocketCount: 1, gems: [g(131)], imbue: imbue('LIGHTNING') }, true],
  ['imbueNecklaceV7', 7, 'mystic_necklace', { imbue: imbue('TOXIC') }, true],
  ['imbueNecklaceSocketV7', 7, 'endurance_necklace', { gemSocketCount: 1, gems: [null], imbue: imbue('FIRE') }, true],
  ['noImbueNecklaceSocketV6', 6, 'vitality_necklace', { gemSocketCount: 1, gems: [null] }, true],
  ['noImbueNecklaceNoMods', 6, 'vitality_necklace', undefined, true],
  // valid: magic weapons are imbuable since TASK-363 (Doc 23 section 9, Doc 25 section 10)
  ['imbueMagicStaff', 6, 'magic_staff', { ...noSockets, imbue: imbue('FIRE') }, true],
  ['imbueMagicWand', 6, 'magic_wand', { gemSocketCount: 1, gems: [null], imbue: imbue('ICE') }, true],
  ['imbueMagicSword', 6, 'magic_sword', { ...noSockets, imbue: imbue('LIGHTNING') }, true],
  ['imbueMagicCinquedea', 6, 'magic_cinquedea', { ...noSockets, imbue: imbue('TOXIC') }, true],
  ['imbueSpellBook', 6, 'spell_book', { ...noSockets, imbue: imbue('FIRE') }, true],
  // valid: every element
  ...ELEMENTS.map(element => [`imbueSword${element}`, 6, 'arming_sword', { ...noSockets, imbue: imbue(element) }, true]),
  // valid: the current schema (7) carries the same element-only imbuing
  ['imbueWeaponV7', 7, 'arming_sword', { gemSocketCount: 1, gems: [null], imbue: imbue('ICE') }, true],
  ['imbueShieldV7', 7, 'shield', { imbue: imbue('TOXIC') }, true],
  ['imbueArmorV7', 7, 'placeholder_helmet', { upgradeLevel: 1, imbue: imbue('FIRE') }, true],
  ['imbueMagicStaffV7', 7, 'magic_staff', { ...noSockets, imbue: imbue('LIGHTNING') }, true],
  // valid: a document without `imbue` stays valid at schema 7 and below
  ['noImbueV7Weapon', 7, 'arming_sword', { gemSocketCount: 1, gems: [null] }, true],
  ['noImbueV6Weapon', 6, 'arming_sword', { gemSocketCount: 1, gems: [null] }, true],
  ['noImbueV6Armor', 6, 'placeholder_armor', { upgradeLevel: 1 }, true],
  ['noImbueV6ShieldSockets', 6, 'shield', { gemSocketCount: 1, gems: [null] }, true],
  ['noImbueV6ShieldNoMods', 6, 'shield', undefined, true],
  ['noImbueV5Weapon', 5, 'arming_sword', { gemSocketCount: 1, gems: [null] }, true],
  ['noImbueV5Armor', 5, 'placeholder_armor', { upgradeLevel: 1 }, true],
  // invalid: the stored { element, level } of the removed level model; migrate_imbue_levels.js strips the level
  ['imbueLegacyLevel1V6', 6, 'arming_sword', { ...noSockets, imbue: legacy('FIRE', 1) }, false],
  ['imbueLegacyLevel3V6', 6, 'arming_sword', { ...noSockets, imbue: legacy('ICE', 3) }, false],
  ['imbueLegacyLevel4ArmorV7', 7, 'placeholder_armor', { upgradeLevel: 0, imbue: legacy('TOXIC', 4) }, false],
  ['imbueLegacyLevel3ShieldV7', 7, 'shield', { imbue: legacy('LIGHTNING', 3) }, false],
  ['imbueLegacyLevel3V7', 7, 'arming_sword', { ...noSockets, imbue: legacy('FIRE', 3) }, false],
  // invalid: training weapons (fixed damage, returned to the Trainer) never carry an imbuing
  ['imbueTrainingShortSword', 6, 'training_short_sword', { ...noSockets, imbue: imbue('FIRE') }, false],
  ['imbueTrainingDagger', 6, 'training_dagger', { ...noSockets, imbue: imbue('ICE') }, false],
  ['imbueTrainingWand', 6, 'training_wand', { ...noSockets, imbue: imbue('TOXIC') }, false],
  // invalid: the element
  ['imbueBadElement', 6, 'arming_sword', { ...noSockets, imbue: imbue('WIND') }, false],
  ['imbueLowercaseElement', 6, 'arming_sword', { ...noSockets, imbue: imbue('fire') }, false],
  ['imbueGemTokenElement', 6, 'arming_sword', { ...noSockets, imbue: imbue('GEM_FIRE_GEM') }, false],
  ['imbueNumericElement', 6, 'arming_sword', { ...noSockets, imbue: { element: 1 } }, false],
  // invalid: the imbuing object is exactly { element }
  ['imbueNoElement', 6, 'arming_sword', { ...noSockets, imbue: { level: 1 } }, false],
  ['imbueExtraKey', 6, 'arming_sword', { ...noSockets, imbue: { element: 'FIRE', percent: 0.12 } }, false],
  ['imbueNull', 6, 'arming_sword', { ...noSockets, imbue: null }, false],
  ['imbueEmptyObject', 6, 'arming_sword', { ...noSockets, imbue: {} }, false],
  ['imbueArray', 6, 'arming_sword', { ...noSockets, imbue: ['FIRE'] }, false],
  ['imbueString', 6, 'arming_sword', { ...noSockets, imbue: 'FIRE' }, false],
  // invalid: the schema 5 and 4 contracts do not know the imbuing
  ['imbueWeaponV5', 5, 'arming_sword', { ...noSockets, imbue: imbue('FIRE') }, false],
  ['imbueArmorV5', 5, 'placeholder_armor', { upgradeLevel: 0, imbue: imbue('FIRE') }, false],
  ['imbueShieldV5', 5, 'shield', { imbue: imbue('FIRE') }, false],
  ['imbueShieldSocketsV5', 5, 'shield', { gemSocketCount: 1, gems: [null], imbue: imbue('FIRE') }, false],
  ['imbueWeaponV4', 4, 'arming_sword', { ...noSockets, imbue: imbue('FIRE') }, false],
  // invalid: the canonical form of each piece is unchanged
  ['imbueShieldEmptyModifiers', 6, 'shield', {}, false],
  ['imbueShieldCount0', 6, 'shield', { gemSocketCount: 0, gems: [], imbue: imbue('FIRE') }, false],
  ['imbueShieldWithUpgrade', 6, 'shield', { upgradeLevel: 0, imbue: imbue('FIRE') }, false],
  ['imbueArmorNoUpgrade', 6, 'placeholder_armor', { imbue: imbue('FIRE') }, false],
  ['imbueArmorCount0', 6, 'placeholder_armor', { upgradeLevel: 0, gemSocketCount: 0, gems: [], imbue: imbue('FIRE') }, false],
  ['imbueWeaponNoSocketFields', 6, 'arming_sword', { imbue: imbue('FIRE') }, false],
  ['imbueWeapon5Sockets', 6, 'arming_sword', { gemSocketCount: 5, gems: nulls(5), imbue: imbue('FIRE') }, false],
  ['imbueChest6Sockets', 6, 'placeholder_armor', { upgradeLevel: 0, gemSocketCount: 6, gems: nulls(6), imbue: imbue('FIRE') }, false],
  // invalid: the necklace keeps its canonical form: no upgrade level, no scaling, at most one socket, no explicit zero count, the same element-only imbuing
  ['imbueNecklaceV5', 5, 'vitality_necklace', { imbue: imbue('FIRE') }, false],
  ['imbueNecklaceSocketV5', 5, 'vitality_necklace', { gemSocketCount: 1, gems: [null], imbue: imbue('FIRE') }, false],
  ['imbueNecklaceUpgradeLevel', 6, 'vitality_necklace', { upgradeLevel: 0, imbue: imbue('FIRE') }, false],
  ['imbueNecklaceScaling', 6, 'vitality_necklace', { primary: { attribute: 'strength', grade: 'E' }, imbue: imbue('FIRE') }, false],
  ['imbueNecklaceTwoSockets', 6, 'vitality_necklace', { gemSocketCount: 2, gems: nulls(2), imbue: imbue('FIRE') }, false],
  ['imbueNecklaceCount0', 6, 'vitality_necklace', { gemSocketCount: 0, gems: [], imbue: imbue('FIRE') }, false],
  ['imbueNecklaceBadElement', 6, 'vitality_necklace', { imbue: imbue('WIND') }, false],
  ['imbueNecklaceLegacyLevel', 6, 'vitality_necklace', { imbue: legacy('FIRE', 2) }, false],
  ['imbueNecklaceEmptyModifiers', 6, 'vitality_necklace', {}, false]
];

const inventoryOf = (schema, lootId, modifiers) => ({
  inventorySchemaVersion: schema, currency: 0,
  stash: [{ slot: 0, lootId, amount: 1, instance: { instanceId: id(1), ...(modifiers === undefined ? {} : { modifiers }) } }],
  loadout: [], preparedEquipment: {}, pendingReservation: null
});
const entries = () => TABLE.map(([name, schema, lootId, modifiers, expected]) => ({ name, schema, lootId, expected, inventory: inventoryOf(schema, lootId, modifiers) }));
// ---- end wire contract table ----

const FIXTURE = path.join(__dirname, 'fixtures', 'imbue-wire-contract.json');

// One piece per eligible kind: a weapon of each way to be physical, a magic weapon, the shield and the four armor pieces.
// `plain` is a valid document of the piece without an imbuing, `invalid` one that is invalid at every schema, and `base` the
// modifiers an imbuing starts from.
const PIECES = Object.freeze([
  { kind: 'weapon', lootId: 'arming_sword', plain: { gemSocketCount: 1, gems: [null] }, invalid: { gemSocketCount: 5, gems: nulls(5) }, base: noSockets },
  { kind: 'ranged weapon', lootId: 'compound_bow', plain: { gemSocketCount: 0, gems: [] }, invalid: { gemSocketCount: 5, gems: nulls(5) }, base: noSockets },
  { kind: 'upgrade-only weapon', lootId: 'zweihander', plain: { gemSocketCount: 2, gems: [null, null] }, invalid: { gemSocketCount: 5, gems: nulls(5) }, base: noSockets },
  { kind: 'magic weapon', lootId: 'magic_staff', plain: { gemSocketCount: 1, gems: [null] }, invalid: { gemSocketCount: 5, gems: nulls(5) }, base: noSockets },
  { kind: 'shield', lootId: 'shield', plain: undefined, invalid: {}, base: {} },
  { kind: 'chest', lootId: 'placeholder_armor', plain: { upgradeLevel: 1 }, invalid: { upgradeLevel: 4 }, base: { upgradeLevel: 0 } },
  { kind: 'gloves', lootId: 'placeholder_gloves', plain: { upgradeLevel: 2 }, invalid: { upgradeLevel: -1 }, base: { upgradeLevel: 1 } },
  { kind: 'helmet', lootId: 'placeholder_helmet', plain: { upgradeLevel: 3 }, invalid: { upgradeLevel: 0, gemSocketCount: 2, gems: nulls(2) }, base: { upgradeLevel: 0 } },
  { kind: 'boots', lootId: 'placeholder_boots', plain: { upgradeLevel: 0 }, invalid: { upgradeLevel: 0, gemSocketCount: 0, gems: [] }, base: { upgradeLevel: 3 } }
]);
const withImbue = (piece, value) => ({ ...piece.base, imbue: value });
const slotOf = lootId => (lootId === 'placeholder_armor' ? 'armor' : lootId === 'placeholder_gloves' ? 'gloves' : lootId === 'placeholder_helmet' ? 'helmet'
  : lootId === 'placeholder_boots' ? 'boots' : lootId === 'shield' ? 'weaponSlot2' : 'weaponSlot1');
const entryOf = (lootId, modifiers, slot = 0, n = 1) => ({ slot, lootId, amount: 1, instance: { instanceId: id(n), ...(modifiers === undefined ? {} : { modifiers }) } });
const stashOf = (entry, version = IMBUE_SCHEMA) => ({ inventorySchemaVersion: version, stash: [entry], loadout: [], preparedEquipment: empty(), pendingReservation: null });

test('the schema constants and the imbuing config: element tokens from the catalog, fixed Gold, ObjectValue and resistance, cap and affinity multipliers', () => {
  assert.equal(IMBUE_SCHEMA, 6); assert.equal(imbuing.IMBUE_SCHEMA, 6);
  assert.equal(INSTANCE_SCHEMA, 5, 'a caller that names no schema never gets the imbuing: the default stays at the sockets schema');
  assert.deepEqual([...imbuing.IMBUE_ELEMENTS], ['FIRE', 'ICE', 'LIGHTNING', 'TOXIC']);
  assert.deepEqual([...imbuing.IMBUE_ELEMENTS], [...GEM_FAMILIES.elemental], 'the elements are the elemental gem types of the catalog');
  // TASK-363 S1/S3 (Doc 25 sections 10 and 13): one fixed cost, one fixed ObjectValue, one fixed resistance per defensive piece, no levels.
  assert.equal(imbuing.IMBUE_GOLD_COST, 350);
  assert.equal(imbuing.IMBUE_OBJECT_VALUE, 180);
  assert.equal(imbuing.DEFENSIVE_IMBUE_RESISTANCE, 0.15);
  assert.equal('WEAPON_IMBUE_DAMAGE_PERCENT' in imbuing, false, 'TASK-367: a weapon imbuing assigns the element to the whole hit and has no damage percent');
  assert.equal(imbuing.ELEMENTAL_RESISTANCE_CAP, 0.75);
  assert.deepEqual({ ...imbuing.AFFINITY_MULTIPLIER }, { vulnerable: 2, normal: 1, resistant: 0.5, immune: 0 });
  for (const removed of ['IMBUE_BY_GEM_SIZE', 'isImbueLevel', 'imbueLevelConfig']) assert.equal(removed in imbuing, false, `${removed} no longer exists: there are no imbuing levels`);
  assert.deepEqual(['FIRE', 'fire', 'WIND', undefined].map(imbuing.isImbueElement), [true, false, false, false]);
  // S3: 180 for every valid imbuing, whatever the element, and 0 for none or an unknown element; a replacement never accumulates because the value is not summed.
  assert.deepEqual(ELEMENTS.map(element => imbuing.imbueObjectValue({ element })), [180, 180, 180, 180]);
  assert.deepEqual([undefined, null, {}, { element: 'WIND' }].map(imbuing.imbueObjectValue), [0, 0, 0, 0]);
});

test('every elemental gem of the catalog gives its element for the fixed Gold (one size since TASK-362); nothing else imbues', () => {
  for (const element of ELEMENTS) {
    assert.deepEqual(imbuing.imbueOfGem(`GEM_${element}_GEM`), { element, gold: 350 }, element);
    // The removed sizes are no definitions: they imbue nothing.
    for (const size of ['FRAGMENT', 'SHARD', 'PERFECT']) assert.equal(imbuing.imbueOfGem(`GEM_${element}_${size}`), null, `${element} ${size}`);
  }
  const elementalIds = Object.entries(GEM_CATALOG).filter(([, gem]) => gem.family === 'elemental').map(([lootId]) => lootId);
  assert.equal(elementalIds.length, 4);
  for (const lootId of Object.keys(GEM_CATALOG).filter(lootId => !elementalIds.includes(lootId))) assert.equal(imbuing.imbueOfGem(lootId), null, lootId);
  for (const other of ['RES_WITHERED_BONE', 'GEM_FIRE_HUGE', '', undefined, null, 7]) assert.equal(imbuing.imbueOfGem(other), null);
});

test('isImbuablePiece (S6): physical and magic weapons, shields, armor and necklaces (US-95 T7); never a training weapon or anything that is not equipment', () => {
  for (const lootId of Object.keys(EQUIPMENT_TEMPLATES)) {
    assert.equal(isImbuablePiece(lootId), !TRAINING.includes(lootId), lootId);
  }
  for (const lootId of MAGIC) assert.equal(isImbuablePiece(lootId), true, `${lootId} is imbuable at the Blacksmith`);
  for (const lootId of ['GEM_FIRE_GEM', 'RES_WITHERED_BONE', 'unknown_item', '', undefined, null]) assert.equal(isImbuablePiece(lootId), false);
  assert.equal(isImbuablePiece('training_sword'), true, 'a legacy alias resolves to the arming sword it was migrated to');
});

for (const piece of PIECES) {
  test(`v6 and v7 ${piece.kind}: accepts every element in the stored shape, the Raid result shape and the inventory`, () => {
    for (const element of ELEMENTS) {
      const modifiers = withImbue(piece, imbue(element));
      assert.equal(validModifiers(piece.lootId, modifiers, 'instance', 6), true, `${element} stored`);
      assert.equal(validModifiers(piece.lootId, modifiers, 'instance', PROVENANCE_SCHEMA), true, `${element} stored v7`);
      assert.equal(validModifiers(piece.lootId, modifiers, 'result', 6), true, `${element} result`);
      assert.equal(validInventory(stashOf(entryOf(piece.lootId, modifiers))), true, `${element} inventory`);
      assert.equal(validInventory(stashOf(entryOf(piece.lootId, modifiers), PROVENANCE_SCHEMA)), true, `${element} inventory v7`);
    }
  });

  test(`v6 ${piece.kind}: rejects a bad element, any level (S2) and a malformed imbuing object`, () => {
    const bads = [imbue('WIND'), imbue('fire'), imbue('GEM_FIRE_GEM'), imbue(undefined), imbue(null), legacy('FIRE', 1), legacy('FIRE', 3), legacy('FIRE', 4), legacy('FIRE', 0),
      legacy('FIRE', null), legacy('FIRE', undefined), { level: 1 }, { element: 'FIRE', percent: 0.12 }, {}, null, undefined, [], 'FIRE', 1];
    for (const bad of bads) {
      const modifiers = withImbue(piece, bad);
      assert.equal(validModifiers(piece.lootId, modifiers, 'instance', 6), false, JSON.stringify(bad));
      assert.equal(validModifiers(piece.lootId, modifiers, 'instance', PROVENANCE_SCHEMA), false, `${JSON.stringify(bad)} v7`);
      assert.equal(validModifiers(piece.lootId, modifiers, 'result', 6), false, `${JSON.stringify(bad)} result`);
      assert.equal(validInventory(stashOf(entryOf(piece.lootId, modifiers))), false, `${JSON.stringify(bad)} inventory`);
    }
  });

  test(`v6 ${piece.kind}: the imbuing exists only from schema 6; the schema 5 and 4 contracts reject it, with or without a schema argument`, () => {
    const modifiers = withImbue(piece, imbue('ICE'));
    for (const schema of [4, 5]) {
      assert.equal(validModifiers(piece.lootId, modifiers, 'instance', schema), false, `stored v${schema}`);
      assert.equal(validModifiers(piece.lootId, modifiers, 'result', schema), false, `result v${schema}`);
      assert.equal(validInventory(stashOf(entryOf(piece.lootId, modifiers), schema)), false, `inventory v${schema}`);
    }
    assert.equal(validModifiers(piece.lootId, modifiers, 'instance'), false, 'no schema argument: the strict pre-5 contract');
    assert.equal(validModifiers(piece.lootId, modifiers, 'result'), false);
    assert.throws(() => validateResultItems([{ lootId: piece.lootId, amount: 1, modifiers }]), { errorCode: 'INVALID_INVENTORY' });
    assert.throws(() => validateResultItems([{ lootId: piece.lootId, amount: 1, modifiers }], 5), { errorCode: 'INVALID_INVENTORY' });
    assert.throws(() => createInstance(piece.lootId, modifiers, { schema: 5 }), { errorCode: 'INVALID_INVENTORY' });
  });

  test(`regression ${piece.kind}: a document without an imbuing is accepted and rejected exactly as before, at schema 4, 5 and 6`, () => {
    for (const schema of [4, 5, 6]) {
      assert.equal(validModifiers(piece.lootId, piece.plain, 'instance', schema), true, `plain v${schema}`);
      assert.equal(validModifiers(piece.lootId, piece.plain, 'result', schema), true, `plain result v${schema}`);
      assert.equal(validInventory(stashOf(entryOf(piece.lootId, piece.plain), schema)), true, `plain inventory v${schema}`);
      assert.equal(validModifiers(piece.lootId, piece.invalid, 'instance', schema), false, `invalid v${schema}`);
      assert.equal(validModifiers(piece.lootId, piece.invalid, 'result', schema), false, `invalid result v${schema}`);
      assert.equal(validInventory(stashOf(entryOf(piece.lootId, piece.invalid), schema)), false, `invalid inventory v${schema}`);
    }
    assert.equal(validModifiers(piece.lootId, undefined, 'instance', 6), true, 'no modifiers at all stays valid');
    // The same document is the same instance at schema 5 and 6: nothing is invented.
    const [v5, v6] = [5, 6].map(schema => createInstance(piece.lootId, piece.plain, { schema }));
    assert.deepEqual({ ...v6, instanceId: 'x' }, { ...v5, instanceId: 'x' });
  });
}

test('v6 training weapons never carry an imbuing (S6), but keep their documents without one; magic weapons do (D2)', () => {
  for (const lootId of TRAINING) {
    const modifiers = { gemSocketCount: 0, gems: [], imbue: imbue('FIRE') };
    assert.equal(validModifiers(lootId, modifiers, 'instance', 6), false, lootId);
    assert.equal(validModifiers(lootId, modifiers, 'result', 6), false, `${lootId} result`);
    assert.equal(validInventory(stashOf(entryOf(lootId, modifiers))), false, `${lootId} inventory`);
    assert.throws(() => createInstance(lootId, modifiers, { schema: 6 }), { errorCode: 'INVALID_INVENTORY' }, lootId);
    assert.throws(() => validateResultEquipment({ ...empty(), weaponSlot1: { lootId, modifiers } }, 6), { errorCode: 'INVALID_INVENTORY' }, lootId);
    assert.equal(validModifiers(lootId, { gemSocketCount: 0, gems: [] }, 'instance', 6), true, `${lootId} without an imbuing`);
  }
  for (const lootId of MAGIC) {
    const modifiers = { gemSocketCount: 0, gems: [], imbue: imbue('FIRE') };
    assert.equal(validModifiers(lootId, modifiers, 'instance', 6), true, lootId);
    assert.equal(validInventory(stashOf(entryOf(lootId, modifiers))), true, `${lootId} inventory`);
    assert.deepEqual(createInstance(lootId, modifiers, { schema: 6 }).modifiers, modifiers, lootId);
  }
});

test('v6 canonical forms: a shield with only an imbuing carries just `imbue`; no piece invents a socket field or an upgrade level', () => {
  const fire = imbue('FIRE');
  assert.equal(validModifiers('shield', { imbue: fire }, 'instance', 6), true);
  assert.equal(validModifiers('shield', { gemSocketCount: 2, gems: [null, null], imbue: fire }, 'instance', 6), true);
  for (const modifiers of [{}, { gemSocketCount: 0, gems: [], imbue: fire }, { upgradeLevel: 0, imbue: fire }, { gemSocketCount: 5, gems: Array(5).fill(null), imbue: fire },
    { gemSocketCount: 1, imbue: fire }, { gems: [null], imbue: fire }]) {
    assert.equal(validModifiers('shield', modifiers, 'instance', 6), false, JSON.stringify(modifiers));
  }
  assert.equal(validModifiers('placeholder_armor', { imbue: fire }, 'instance', 6), false, 'an armor piece keeps its upgrade level');
  assert.equal(validModifiers('placeholder_armor', { upgradeLevel: 0, gemSocketCount: 0, gems: [], imbue: fire }, 'instance', 6), false, 'an explicit count 0 stays invalid');
  assert.equal(validModifiers('placeholder_armor', { upgradeLevel: 0, gemSocketCount: 1, imbue: fire }, 'instance', 6), false);
  assert.equal(validModifiers('arming_sword', { imbue: fire }, 'instance', 6), false, 'a weapon still declares its sockets');
  assert.equal(validModifiers('arming_sword', { gemSocketCount: 5, gems: Array(5).fill(null), imbue: fire }, 'instance', 6), false, 'the socket maximum stays');
  assert.equal(validModifiers('arming_sword', { primary: { attribute: 'dexterity', grade: 'E' }, gemSocketCount: 0, gems: [], imbue: fire }, 'instance', 6), false, 'natural attribute still binds');
  assert.equal(validModifiers('arming_sword', { primary: { attribute: 'strength', grade: 'C' }, secondary: { attribute: 'dexterity', grade: 'E' }, gemSocketCount: 4, gems: Array(4).fill(null), imbue: fire }, 'instance', 6), true);
});

test('the imbuing never takes a socket and never touches the installed gems, in the id space or in the value of the sockets', () => {
  const sword = entryOf('arming_sword', { gemSocketCount: 2, gems: [g(50), g(51)], imbue: imbue('FIRE') });
  assert.equal(validInventory(stashOf(sword)), true);
  const clash = entryOf('placeholder_armor', { upgradeLevel: 0, gemSocketCount: 1, gems: [g(50)], imbue: imbue('ICE') }, 1, 2);
  assert.equal(validInventory({ ...stashOf(sword), stash: [sword, clash] }), false, 'installed gem ids stay unique across pieces');
  assert.equal(validInventory(stashOf(entryOf('arming_sword', { gemSocketCount: 1, gems: [g(50, 'GEM_FIRE_GEM')], imbue: imbue('FIRE') }))), false, 'an elemental gem is still not socketable');
});

test('the Raid result shape carries the imbuing both ways, and only for an owner at schema 6', () => {
  for (const piece of PIECES) {
    const modifiers = withImbue(piece, imbue('TOXIC'));
    const items = [{ lootId: piece.lootId, amount: 1, modifiers }];
    const validated = validateResultItems(items, 6);
    assert.deepEqual(validated, items);
    assert.notEqual(validated[0].modifiers, modifiers, 'the result is a copy');
    assert.deepEqual(validated[0].modifiers.imbue, { element: 'TOXIC' });
    const equipment = { ...empty(), [slotOf(piece.lootId)]: { lootId: piece.lootId, modifiers } };
    assert.deepEqual(validateResultEquipment(equipment, 6), equipment, piece.kind);
    assert.throws(() => validateResultEquipment(equipment, 5), { errorCode: 'INVALID_INVENTORY' }, `${piece.kind} for a v5 owner`);
    assert.throws(() => validateResultEquipment(equipment), { errorCode: 'INVALID_INVENTORY' }, `${piece.kind} without a schema`);
  }
  assert.throws(() => validateResultItems([{ lootId: 'training_dagger', amount: 1, modifiers: { ...noSockets, imbue: imbue('FIRE') } }], 6), { errorCode: 'INVALID_INVENTORY' });
  assert.throws(() => validateResultItems([{ lootId: 'arming_sword', amount: 1, modifiers: { ...noSockets, imbue: legacy('FIRE', 3) } }], 6), { errorCode: 'INVALID_INVENTORY' },
    'a Raid result still carrying a level is refused');
});

test('prepared equipment with an imbuing leaves and returns through the Raid result keeping the element and sockets (S5)', () => {
  const socket = (n, lootId = 'GEM_FORTITUDE_FRAGMENT') => ({ instanceId: id(n), lootId, origin: 'town' });
  const prepared = { ...empty(),
    weaponSlot1: { lootId: 'arming_sword', instance: { instanceId: id(1), modifiers: { gemSocketCount: 2, gems: [socket(2, 'GEM_MANA_SHARD'), null], imbue: imbue('LIGHTNING') } } },
    weaponSlot2: { lootId: 'shield', instance: { instanceId: id(3), modifiers: { imbue: imbue('ICE') } } },
    armor: { lootId: 'placeholder_armor', instance: { instanceId: id(4), modifiers: { upgradeLevel: 2, gemSocketCount: 1, gems: [socket(5)], imbue: imbue('FIRE') } } } };
  const asResult = equipmentToResult(prepared);
  assert.deepEqual(asResult.weaponSlot1, { lootId: 'arming_sword', modifiers: { gemSocketCount: 2, gems: ['GEM_MANA_SHARD', null], imbue: imbue('LIGHTNING') } });
  assert.deepEqual(asResult.weaponSlot2, { lootId: 'shield', modifiers: { imbue: imbue('ICE') } });
  assert.deepEqual(asResult.armor, { lootId: 'placeholder_armor', modifiers: { upgradeLevel: 2, gemSocketCount: 1, gems: ['GEM_FORTITUDE_FRAGMENT'], imbue: imbue('FIRE') } });
  assert.equal(JSON.stringify(asResult).includes('instanceId'), false);
  assert.equal(JSON.stringify(asResult).includes('level"'), false, 'no imbuing level travels in a Raid result');
  assert.deepEqual(validateResultEquipment(asResult, 6), asResult);
  const issued = resultEquipmentToInstances(asResult, { schema: 6 });
  assert.equal(validInventory({ ...stashOf(entryOf('arming_sword')), preparedEquipment: issued }), true);
  assert.deepEqual(issued.weaponSlot1.instance.modifiers.imbue, imbue('LIGHTNING'));
  assert.deepEqual(issued.weaponSlot2.instance.modifiers, { imbue: imbue('ICE') });
  assert.deepEqual(issued.armor.instance.modifiers.imbue, imbue('FIRE'));
  assert.deepEqual(issued.armor.instance.modifiers.gems.map(gem => gem.lootId), ['GEM_FORTITUDE_FRAGMENT']);
  assert.notEqual(issued.armor.instance.instanceId, id(4), 'the Raid boundary re-issues identity');
  assert.throws(() => resultEquipmentToInstances(asResult, { schema: 5 }), { errorCode: 'INVALID_INVENTORY' });
  assert.throws(() => resultEquipmentToInstances(asResult), { errorCode: 'INVALID_INVENTORY' });
});

test('createInstance keeps an imbuing at schema 6 and never invents one', () => {
  const modifiers = { primary: { attribute: 'strength', grade: 'E' }, gemSocketCount: 1, gems: [null], imbue: imbue('FIRE') };
  const created = createInstance('arming_sword', modifiers, { schema: 6 });
  assert.deepEqual(created.modifiers, modifiers); assert.notEqual(created.modifiers, modifiers);
  assert.equal(Object.hasOwn(createInstance('arming_sword', undefined, { schema: 6 }).modifiers, 'imbue'), false);
  assert.throws(() => createInstance('training_wand', { ...noSockets, imbue: imbue('FIRE') }, { schema: 6 }), { errorCode: 'INVALID_INVENTORY' });
  assert.throws(() => createInstance('arming_sword', { ...noSockets, imbue: legacy('FIRE', 3) }, { schema: 6 }), { errorCode: 'INVALID_INVENTORY' });
});

test('Character documents validate an imbuing in every ownership location at schema 6 and reject it below', () => {
  const accountId = new mongoose.Types.ObjectId();
  const make = (inv, version = 6) => new Character({ accountId, name: 'Imbue', inventory: { inventorySchemaVersion: version, ...inv } });
  const owned = { stash: [entryOf('shield', { imbue: imbue('ICE') }, 0, 1)], loadout: [entryOf('arming_sword', { ...noSockets, imbue: imbue('FIRE') }, 0, 10)],
    preparedEquipment: { armor: { lootId: 'placeholder_armor', instance: { instanceId: id(20), modifiers: { upgradeLevel: 1, imbue: imbue('TOXIC') } } } },
    pendingReservation: { reservationId: 'r', items: [entryOf('placeholder_boots', { upgradeLevel: 0, imbue: imbue('LIGHTNING') }, 0, 50)] } };
  assert.equal(make(owned).validateSync(), undefined);
  assert.ok(make(owned, 5).validateSync(), 'the same document is not a v5 document');
  assert.ok(make({ stash: [entryOf('training_wand', { ...noSockets, imbue: imbue('FIRE') })] }).validateSync(), 'a training weapon cannot be imbued');
  assert.equal(make({ stash: [entryOf('magic_staff', { ...noSockets, imbue: imbue('FIRE') })] }).validateSync(), undefined, 'a magic weapon can');
  assert.ok(make({ stash: [entryOf('arming_sword', { ...noSockets, imbue: legacy('FIRE', 3) })] }).validateSync(), 'a stored level is invalid until the migration strips it');
  assert.equal(make({ stash: [entryOf('arming_sword', { gemSocketCount: 1, gems: [null] })] }).validateSync(), undefined, 'a document without an imbuing is valid at v6');
  assert.equal(make({ stash: [entryOf('placeholder_armor', { upgradeLevel: 1 })] }, 5).validateSync(), undefined, 'and at v5');
});

test('the imbue gate needs the sockets gate (and through it the gem gate), selects schema 6 and leaves the lower cutovers untouched', () => {
  const keys = ['INVENTORY_PROTOCOL_GATE', 'INVENTORY_INSTANCE_PROTOCOL_GATE', 'INVENTORY_GEM_PROTOCOL_GATE', 'INVENTORY_SOCKETS_PROTOCOL_GATE', 'INVENTORY_IMBUE_PROTOCOL_GATE'];
  const previous = keys.map(key => process.env[key]);
  try {
    const set = (...values) => keys.forEach((key, index) => { process.env[key] = values[index]; });
    set('false', 'false', 'false', 'false', 'false'); assert.equal(env.inventoryImbueProtocolGate, false); assert.equal(env.newInventorySchemaVersion, 1);
    set('false', 'false', 'true', 'true', 'false'); assert.equal(env.inventoryImbueProtocolGate, false); assert.equal(env.newInventorySchemaVersion, 5, 'the sockets cutover is unchanged');
    set('false', 'false', 'true', 'true', 'true'); assert.equal(env.inventoryImbueProtocolGate, true); assert.equal(env.newInventorySchemaVersion, 6);
    set('true', 'true', 'true', 'true', 'true'); assert.equal(env.newInventorySchemaVersion, 6);
    set('false', 'false', 'true', 'false', 'true');
    assert.equal(env.inventoryImbueProtocolGate, false, 'v6 implies v5: without the sockets gate the imbue flag does nothing');
    assert.equal(env.newInventorySchemaVersion, 4);
    set('false', 'false', 'false', 'false', 'true'); assert.equal(env.inventoryImbueProtocolGate, false); assert.equal(env.newInventorySchemaVersion, 1);
    set('false', 'false', 'false', 'true', 'true'); assert.equal(env.inventoryImbueProtocolGate, false, 'the sockets flag alone does nothing, so neither does the imbue one');
    set('false', 'true', 'false', 'true', 'true'); assert.equal(env.newInventorySchemaVersion, 3);
    set('false', 'false', 'true', 'true', 'TRUE'); assert.equal(env.inventoryImbueProtocolGate, false, 'only the literal true enables the gate');
    assert.equal(env.newInventorySchemaVersion, 5);
  } finally { keys.forEach((key, index) => { if (previous[index] === undefined) delete process.env[key]; else process.env[key] = previous[index]; }); }
});

for (const [name, schema, lootId, modifiers, expected] of TABLE) {
  test(`wire contract ${name}: schema ${schema} ${lootId} is ${expected ? 'valid' : 'invalid'}`, () => {
    assert.equal(validInventory(inventoryOf(schema, lootId, modifiers)), expected);
  });
}

test('the published fixture is exactly this table (the Unity test loads the same documents)', () => {
  // Maintainers regenerate the fixture with: WRITE_IMBUE_WIRE_FIXTURE=1 node --require ./tests/setup.js --test tests/item.instances.imbue.test.js
  if (process.env.WRITE_IMBUE_WIRE_FIXTURE === '1') {
    fs.mkdirSync(path.dirname(FIXTURE), { recursive: true });
    fs.writeFileSync(FIXTURE, `${JSON.stringify(entries(), null, 2)}
`);
  }
  const published = JSON.parse(fs.readFileSync(FIXTURE, 'utf8'));
  assert.deepEqual(published, JSON.parse(JSON.stringify(entries())), 'regenerate tests/fixtures/imbue-wire-contract.json from the table');
  assert.equal(new Set(published.map(entry => entry.name)).size, published.length, 'names are unique');
  for (const entry of published) assert.equal(validInventory(entry.inventory), entry.expected, entry.name);
  assert.ok(published.some(entry => entry.expected) && published.some(entry => !entry.expected), 'both verdicts are covered');
});
