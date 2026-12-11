'use strict';
// TASK-344 T3a S1: schema v5 persists gem sockets on every equipment piece, never above the piece maximum (Doc 25 section 6).
// Schema <= 4 keeps its exact contract (weapon <= 2 sockets, armor { upgradeLevel } only, shield without modifiers).
const test = require('node:test');
const assert = require('node:assert/strict');
const mongoose = require('mongoose');
const Character = require('../src/models/Character');
const env = require('../src/config/env');
const { EQUIPMENT_SLOTS } = require('../src/config/equipmentSlots');
const { EQUIPMENT_TEMPLATES } = require('../src/config/shopCatalog');
const sockets = require('../src/config/gemSockets');
const { INSTANCE_SCHEMA, validModifiers, validInventory, validateResultItems, validateResultEquipment, createInstance,
  resultEquipmentToInstances, equipmentToResult } = require('../src/services/ItemInstances');

const id = n => n.toString(16).padStart(24, '0');
const FORT = 'GEM_FORTITUDE_FRAGMENT';
const MANA = 'GEM_MANA_SHARD';
const socket = (n, lootId = FORT) => ({ instanceId: id(n), lootId, origin: 'town' });
const slotOf = Object.freeze({ weapon: 'weaponSlot1', shield: null, chest: 'armor', gloves: 'gloves', helmet: 'helmet', boots: 'boots' });
const empty = () => Object.fromEntries(EQUIPMENT_SLOTS.map(slot => [slot, null]));

// One piece per kind, with its LOOT id, the category of Doc 23 and the maximum of Doc 25 section 6.
const PIECES = Object.freeze([
  { kind: 'weapon', lootId: 'arming_sword', max: 4 },
  { kind: 'shield', lootId: 'shield', max: 4 },
  { kind: 'chest', lootId: 'placeholder_armor', max: 5 },
  { kind: 'gloves', lootId: 'placeholder_gloves', max: 2 },
  { kind: 'helmet', lootId: 'placeholder_helmet', max: 1 },
  { kind: 'boots', lootId: 'placeholder_boots', max: 2 }
]);

// Modifiers of a piece with `count` sockets, in the stored shape (gem instances) or the Raid result shape (lootIds).
function modifiersOf(piece, count, { result = false, level = 0, firstId = 100 } = {}) {
  const gems = Array.from({ length: count }, (_, index) => (result ? FORT : socket(firstId + index)));
  if (piece.kind === 'weapon' || piece.kind === 'shield') return { gemSocketCount: count, gems };
  return { upgradeLevel: level, ...(count === 0 ? {} : { gemSocketCount: count, gems }) };
}
const entryOf = (piece, modifiers, slot = 0, n = 1) => ({ slot, lootId: piece.lootId, amount: 1, instance: { instanceId: id(n), modifiers } });
const inventoryOf = (stash, version = INSTANCE_SCHEMA) => ({ inventorySchemaVersion: version, stash, loadout: [], preparedEquipment: empty(), pendingReservation: null });

test('the schema constant is 5 and the piece table of gemSockets maps every equipment category to a piece kind', () => {
  assert.equal(INSTANCE_SCHEMA, 5);
  assert.deepEqual({ ...sockets.PIECE_KIND_BY_CATEGORY },
    { Weapon: 'weapon', Shield: 'shield', Armor: 'chest', Helmet: 'helmet', Gloves: 'gloves', Boots: 'boots', Necklace: 'necklace' });
  for (const template of Object.values(EQUIPMENT_TEMPLATES)) {
    assert.ok(sockets.PIECE_KINDS.includes(sockets.pieceKindOfCategory(template.category)), template.category);
  }
  assert.equal(sockets.pieceKindOfCategory('Resource'), null);
  assert.equal(sockets.pieceKindOfCategory(undefined), null);
  // The necklace (US-95 T6) is not in PIECES: it has no upgrade level and a single socket, so necklace.sockets.test.js owns its shape.
  assert.deepEqual([...PIECES.map(piece => piece.kind), 'necklace'].sort(), [...sockets.PIECE_KINDS].sort());
});

for (const piece of PIECES) {
  test(`v5 ${piece.kind}: accepts 1..${piece.max} sockets in the stored shape and rejects ${piece.max + 1}`, () => {
    assert.equal(piece.max, sockets.maxSockets(piece.kind), 'the test table follows the Doc 25 maximum');
    for (let count = 1; count <= piece.max; count++) {
      assert.equal(validModifiers(piece.lootId, modifiersOf(piece, count), 'instance', 5), true, `${count} sockets`);
      assert.equal(validInventory(inventoryOf([entryOf(piece, modifiersOf(piece, count))])), true, `inventory with ${count} sockets`);
    }
    assert.equal(validModifiers(piece.lootId, modifiersOf(piece, piece.max + 1), 'instance', 5), false);
    assert.equal(validInventory(inventoryOf([entryOf(piece, modifiersOf(piece, piece.max + 1))])), false);
  });

  test(`v5 ${piece.kind}: the Raid result shape carries socketable lootIds up to the maximum and rejects ${piece.max + 1}`, () => {
    const item = count => [{ lootId: piece.lootId, amount: 1, modifiers: modifiersOf(piece, count, { result: true }) }];
    assert.deepEqual(validateResultItems(item(piece.max), 5), item(piece.max));
    assert.throws(() => validateResultItems(item(piece.max + 1), 5), { errorCode: 'INVALID_INVENTORY' });
    const equipment = count => ({ ...empty(), [slotOf[piece.kind] ?? 'weaponSlot2']: { lootId: piece.lootId, modifiers: modifiersOf(piece, count, { result: true }) } });
    assert.deepEqual(validateResultEquipment(equipment(piece.max), 5), equipment(piece.max));
    assert.throws(() => validateResultEquipment(equipment(piece.max + 1), 5), { errorCode: 'INVALID_INVENTORY' });
  });
}

test('v5 socket entries use the validator of their shape: instances stored, lootIds in results, never mixed or non-socketable', () => {
  const chest = PIECES[2];
  const stored = gems => ({ upgradeLevel: 1, gemSocketCount: gems.length, gems });
  assert.equal(validModifiers(chest.lootId, stored([null, socket(1), null]), 'instance', 5), true, 'empty and filled sockets mix');
  assert.equal(validModifiers(chest.lootId, stored([FORT]), 'instance', 5), false, 'a lootId string is not a stored socket');
  assert.equal(validModifiers(chest.lootId, stored([socket(1, 'GEM_FIRE_GEM')]), 'instance', 5), false, 'elemental gems are not socketable');
  assert.equal(validModifiers(chest.lootId, stored([{ ...socket(1), extra: true }]), 'instance', 5), false);
  assert.equal(validModifiers(chest.lootId, stored([socket(1)]), 'result', 5), false, 'a socket instance is not a result entry');
  assert.equal(validModifiers(chest.lootId, stored([FORT, null]), 'result', 5), true);
  assert.equal(validModifiers(chest.lootId, stored(['GEM_FIRE_GEM']), 'result', 5), false);
  assert.equal(validModifiers(chest.lootId, stored(['RES_WITHERED_BONE']), 'result', 5), false);
});

test('v5 non-weapon socket fields come together or not at all, keep upgradeLevel 0..3 and reject unknown keys', () => {
  for (const piece of PIECES.slice(2)) {
    const { lootId } = piece;
    assert.equal(validModifiers(lootId, { upgradeLevel: 3 }, 'instance', 5), true);
    assert.equal(validModifiers(lootId, { upgradeLevel: 4 }, 'instance', 5), false);
    assert.equal(validModifiers(lootId, { upgradeLevel: -1 }, 'instance', 5), false);
    assert.equal(validModifiers(lootId, { gemSocketCount: 1, gems: [null] }, 'instance', 5), false, 'upgradeLevel stays required');
    assert.equal(validModifiers(lootId, { upgradeLevel: 0, gemSocketCount: 1 }, 'instance', 5), false, 'count without gems');
    assert.equal(validModifiers(lootId, { upgradeLevel: 0, gems: [null] }, 'instance', 5), false, 'gems without count');
    assert.equal(validModifiers(lootId, { upgradeLevel: 0, gemSocketCount: 1, gems: [null, null] }, 'instance', 5), false, 'length must equal count');
    assert.equal(validModifiers(lootId, { upgradeLevel: 0, gemSocketCount: 1.5, gems: [null] }, 'instance', 5), false);
    assert.equal(validModifiers(lootId, { upgradeLevel: 0, gemSocketCount: -1, gems: [] }, 'instance', 5), false);
    // One canonical form (decided in L8): zero sockets omit both fields, so an explicit count 0 is invalid in every shape.
    for (const shape of ['instance', 'result']) {
      for (const schema of [4, 5]) {
        assert.equal(validModifiers(lootId, { upgradeLevel: 0, gemSocketCount: 0, gems: [] }, shape, schema), false, `explicit 0 ${shape} v${schema}`);
      }
      assert.equal(validModifiers(lootId, { upgradeLevel: 0, gemSocketCount: 0 }, shape, 5), false);
      assert.equal(validModifiers(lootId, { upgradeLevel: 0, gemSocketCount: 0, gems: [null] }, shape, 5), false);
      assert.equal(validModifiers(lootId, { upgradeLevel: 0, gems: null }, shape, 5), false);
    }
    assert.equal(validModifiers(lootId, { upgradeLevel: 0, primary: { attribute: 'strength', grade: 'E' } }, 'instance', 5), false);
  }
});

test('v5 armor with no sockets is identical to v4: the same document validates at both schemas and creates the same instance', () => {
  for (const piece of PIECES.slice(2)) {
    const plain = { upgradeLevel: 2 };
    assert.equal(validModifiers(piece.lootId, plain, 'instance', 4), true);
    assert.equal(validModifiers(piece.lootId, plain, 'instance', 5), true);
    assert.equal(validInventory(inventoryOf([entryOf(piece, plain)], 4)), true);
    assert.equal(validInventory(inventoryOf([entryOf(piece, plain)], 5)), true);
    const [v4, v5] = [4, 5].map(schema => createInstance(piece.lootId, plain, { schema }));
    assert.deepEqual({ ...v5, instanceId: 'x' }, { ...v4, instanceId: 'x' });
    assert.deepEqual(v5.modifiers, plain, 'no socket fields are invented');
  }
  assert.equal(validModifiers('placeholder_armor', undefined, 'instance', 5), true, 'an armor without modifiers stays valid');
});

test('v5 shield: modifiers are absent or exactly { gemSocketCount, gems } with 1..4 sockets; v4 rejects any shield modifier', () => {
  const shield = PIECES[1];
  assert.equal(validModifiers(shield.lootId, undefined, 'instance', 5), true, 'a shield with 0 sockets omits modifiers');
  assert.equal(validModifiers(shield.lootId, { gemSocketCount: 2, gems: [socket(1), null] }, 'instance', 5), true);
  for (const modifiers of [{ gemSocketCount: 0, gems: [] }, { gemSocketCount: 1, gems: [null], upgradeLevel: 0 }, { upgradeLevel: 0 },
    { gemSocketCount: 5, gems: Array(5).fill(null) }, { gemSocketCount: 1 }, { gems: [null] }, {}]) {
    assert.equal(validModifiers(shield.lootId, modifiers, 'instance', 5), false, JSON.stringify(modifiers));
  }
  for (const schema of [3, 4]) {
    assert.equal(validModifiers(shield.lootId, { gemSocketCount: 1, gems: [null] }, schema === 3 ? 'legacy' : 'instance', schema), false, `v${schema}`);
  }
  assert.equal(validInventory(inventoryOf([entryOf(shield, { gemSocketCount: 1, gems: [null] })], 4)), false);
  assert.equal(validInventory(inventoryOf([entryOf(shield, { gemSocketCount: 1, gems: [null] })], 5)), true);
});

test('v4 and older reject sockets on every non-weapon piece, through the validators and through the inventory', () => {
  for (const piece of PIECES.slice(2)) {
    const modifiers = modifiersOf(piece, 1);
    assert.equal(validModifiers(piece.lootId, modifiers, 'instance', 4), false, `${piece.kind} modifiers at v4`);
    assert.equal(validModifiers(piece.lootId, modifiers, 'instance'), false, `${piece.kind} default schema stays at the v4 contract`);
    assert.equal(validInventory(inventoryOf([entryOf(piece, modifiers)], 4)), false, `${piece.kind} inventory at v4`);
    assert.equal(validInventory(inventoryOf([entryOf(piece, modifiers)], 3)), false, `${piece.kind} inventory at v3`);
    assert.throws(() => validateResultItems([{ lootId: piece.lootId, amount: 1, modifiers: modifiersOf(piece, 1, { result: true }) }]), { errorCode: 'INVALID_INVENTORY' },
      `${piece.kind} result without a schema keeps the v4 contract`);
    assert.throws(() => validateResultItems([{ lootId: piece.lootId, amount: 1, modifiers: modifiersOf(piece, 1, { result: true }) }], 4), { errorCode: 'INVALID_INVENTORY' });
    assert.throws(() => createInstance(piece.lootId, modifiersOf(piece, 1, { result: true }), { schema: 4 }), { errorCode: 'INVALID_INVENTORY' });
  }
});

test('a weapon holds 3 or 4 sockets only at v5; 0..2 sockets and the rest of its contract are unchanged', () => {
  const weapon = PIECES[0];
  for (let count = 0; count <= 2; count++) {
    for (const schema of [4, 5]) assert.equal(validModifiers(weapon.lootId, modifiersOf(weapon, count), 'instance', schema), true, `${count} at v${schema}`);
  }
  for (const count of [3, 4]) {
    assert.equal(validModifiers(weapon.lootId, modifiersOf(weapon, count), 'instance', 4), false, `${count} at v4`);
    assert.equal(validModifiers(weapon.lootId, modifiersOf(weapon, count), 'instance'), false, `${count} at the default schema`);
    assert.equal(validModifiers(weapon.lootId, modifiersOf(weapon, count), 'instance', 5), true, `${count} at v5`);
    assert.equal(validInventory(inventoryOf([entryOf(weapon, modifiersOf(weapon, count))], 4)), false);
  }
  assert.equal(validModifiers(weapon.lootId, { gemSocketCount: 1, gems: [null] }, 'instance', 5), true);
  assert.equal(validModifiers(weapon.lootId, { gems: [] }, 'instance', 5), false, 'a weapon still declares its sockets');
  assert.equal(validModifiers(weapon.lootId, { gemSocketCount: 1, gems: [null], upgradeLevel: 1 }, 'instance', 5), false);
  assert.equal(validModifiers(weapon.lootId, { primary: { attribute: 'strength', grade: 'E' }, gemSocketCount: 4, gems: Array(4).fill(null) }, 'instance', 5), true);
  assert.equal(validModifiers(weapon.lootId, { primary: { attribute: 'dexterity', grade: 'E' }, gemSocketCount: 1, gems: [null] }, 'instance', 5), false, 'natural attribute still binds');
  assert.equal(validModifiers('training_short_sword', { primary: { attribute: 'strength', grade: 'E' }, gemSocketCount: 0, gems: [] }, 'instance', 5), false, 'training weapons carry no scaling');
});

test('the validators reuse the maximum of the piece table: every piece accepts exactly its max at v5', () => {
  for (const [category, kind] of Object.entries(sockets.PIECE_KIND_BY_CATEGORY)) {
    // The necklace (US-95 T6) has one socket and is validated in necklace.sockets.test.js.
    const piece = kind === 'necklace' ? { max: 1 } : PIECES.find(candidate => candidate.kind === kind);
    assert.equal(Object.values(EQUIPMENT_TEMPLATES).some(template => template.category === category), true, category);
    assert.equal(sockets.maxSockets(kind), piece.max, kind);
  }
});

test('installed gems of any piece share the one id space with loose gems and with every other location', () => {
  const [, shield, chest] = PIECES;
  const withGem = (piece, n) => entryOf(piece, modifiersOf(piece, 1, { firstId: n }), piece === shield ? 0 : 1, piece === shield ? 1 : 2);
  assert.equal(validInventory(inventoryOf([withGem(shield, 50), withGem(chest, 51)])), true);
  assert.equal(validInventory(inventoryOf([withGem(shield, 50), withGem(chest, 50)])), false, 'the same gem id in two pieces');
  const loose = { slot: 5, lootId: FORT, amount: 1, instance: { instanceId: id(50), origin: 'town' } };
  assert.equal(validInventory(inventoryOf([withGem(chest, 50), loose])), false, 'an installed gem id equals a loose gem id');
  const prepared = { ...empty(), armor: { lootId: chest.lootId, instance: withGem(chest, 50).instance } };
  assert.equal(validInventory({ ...inventoryOf([withGem(shield, 50)]), preparedEquipment: prepared }), false, 'across stash and prepared equipment');
  assert.equal(validInventory({ ...inventoryOf([]), preparedEquipment: prepared }), true, 'a piece with sockets can be prepared equipment');
  assert.equal(validInventory({ ...inventoryOf([]), pendingReservation: { items: [withGem(shield, 60)], preparedEquipment: prepared } }), true);
  assert.equal(validInventory({ ...inventoryOf([withGem(shield, 50)]), pendingReservation: { items: [], preparedEquipment: prepared } }), false, 'across the reservation');
});

test('prepared equipment with sockets leaves and returns through the Raid result keeping the stored contract', () => {
  const chest = PIECES[2];
  const prepared = { ...empty(), armor: { lootId: chest.lootId, instance: { instanceId: id(1), modifiers: { upgradeLevel: 2, gemSocketCount: 3, gems: [socket(2, MANA), null, socket(3)] } } } };
  const asResult = equipmentToResult(prepared);
  assert.deepEqual(asResult.armor, { lootId: chest.lootId, modifiers: { upgradeLevel: 2, gemSocketCount: 3, gems: [MANA, null, FORT] } });
  assert.equal(JSON.stringify(asResult).includes('instanceId'), false);
  assert.deepEqual(validateResultEquipment(asResult, 5), asResult);
  const issued = resultEquipmentToInstances(asResult, { schema: 5 });
  assert.equal(validInventory({ ...inventoryOf([]), preparedEquipment: issued }), true);
  assert.deepEqual(issued.armor.instance.modifiers.gems.map(gem => gem?.lootId ?? null), [MANA, null, FORT]);
  assert.notEqual(issued.armor.instance.instanceId, id(1), 'the Raid boundary re-issues identity');
  assert.throws(() => resultEquipmentToInstances(asResult, { schema: 4 }), { errorCode: 'INVALID_INVENTORY' });
  assert.throws(() => resultEquipmentToInstances(asResult), { errorCode: 'INVALID_INVENTORY' });
});

test('Character documents validate v5 sockets in every ownership location and keep the v4 strictness', () => {
  const accountId = new mongoose.Types.ObjectId();
  const [weapon, shield, chest] = PIECES;
  const make = (inv, version = 5) => new Character({ accountId, name: 'Sockets', inventory: { inventorySchemaVersion: version, ...inv } });
  const owned = { stash: [entryOf(shield, modifiersOf(shield, 4), 0, 1)], loadout: [entryOf(weapon, modifiersOf(weapon, 4, { firstId: 200 }), 0, 10)],
    preparedEquipment: { armor: { lootId: chest.lootId, instance: { instanceId: id(20), modifiers: modifiersOf(chest, 5, { firstId: 30 }) } } },
    pendingReservation: { reservationId: 'r', items: [entryOf(chest, modifiersOf(chest, 5, { firstId: 40 }), 0, 50)] } };
  assert.equal(make(owned).validateSync(), undefined);
  assert.ok(make(owned, 4).validateSync(), 'the same document is not a v4 document');
  assert.ok(make({ stash: [entryOf(chest, modifiersOf(chest, 6))] }).validateSync(), 'above the maximum');
  assert.equal(make({ stash: [entryOf(chest, { upgradeLevel: 1 })] }, 4).validateSync(), undefined, 'a v4 armor stays valid');
});

test('the sockets gate needs the gem gate, selects schema 5 and leaves the lower cutovers untouched', () => {
  const keys = ['INVENTORY_PROTOCOL_GATE', 'INVENTORY_INSTANCE_PROTOCOL_GATE', 'INVENTORY_GEM_PROTOCOL_GATE', 'INVENTORY_SOCKETS_PROTOCOL_GATE'];
  const previous = keys.map(key => process.env[key]);
  try {
    const set = (v2, v3, v4, v5) => keys.forEach((key, index) => { process.env[key] = [v2, v3, v4, v5][index]; });
    set('false', 'false', 'false', 'false'); assert.equal(env.inventorySocketsProtocolGate, false); assert.equal(env.newInventorySchemaVersion, 1);
    set('false', 'false', 'true', 'false'); assert.equal(env.newInventorySchemaVersion, 4);
    set('false', 'false', 'true', 'true'); assert.equal(env.inventorySocketsProtocolGate, true); assert.equal(env.newInventorySchemaVersion, 5);
    set('true', 'true', 'true', 'true'); assert.equal(env.newInventorySchemaVersion, 5);
    set('false', 'false', 'false', 'true');
    assert.equal(env.inventorySocketsProtocolGate, false, 'v5 implies v4: the sockets flag alone does nothing');
    assert.equal(env.newInventorySchemaVersion, 1);
    set('false', 'true', 'false', 'true'); assert.equal(env.newInventorySchemaVersion, 3);
    set('false', 'false', 'true', 'TRUE'); assert.equal(env.inventorySocketsProtocolGate, false, 'only the literal true enables the gate');
  } finally { keys.forEach((key, index) => { if (previous[index] === undefined) delete process.env[key]; else process.env[key] = previous[index]; }); }
});
