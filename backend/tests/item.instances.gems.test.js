'use strict';
// TASK-343 S2/S3: schema v4 gem instances — validators, issuer, receiver and Raid-origin resolver (pure rules).
const test = require('node:test');
const assert = require('node:assert/strict');
const mongoose = require('mongoose');
const Character = require('../src/models/Character');
const env = require('../src/config/env');
const { EQUIPMENT_SLOTS } = require('../src/config/equipmentSlots');
const { validItem, validModifiers, validInstance, validInventory, validateResultItems, validateResultEquipment,
  createInstance, createEquipment, createGem, gemOriginResolver, equipmentToResult, resultEquipmentToInstances,
  socketedGemSellValue } = require('../src/services/ItemInstances');
const { receiveItem, usesInstance, serializePreparedEquipment } = require('../src/services/InventoryEntries');

const id = n => n.toString(16).padStart(24, '0');
const FORT = 'GEM_FORTITUDE_FRAGMENT';
const MANA_SHARD = 'GEM_MANA_SHARD';
const PERFECT_SWIFT = 'GEM_SWIFTNESS_PERFECT';
const gem = (slot, lootId = FORT, n = 1, origin = 'town', extra = {}) => ({ slot, lootId, amount: 1, instance: { instanceId: id(n), origin, ...extra } });
const socket = (lootId = FORT, n = 1, origin = 'town', extra = {}) => ({ instanceId: id(n), lootId, origin, ...extra });
const weapon = (slot, n, gems = [null, null], lootId = 'arming_sword') => ({ slot, lootId, amount: 1,
  instance: { instanceId: id(n), modifiers: { gemSocketCount: gems.length, gems } } });
const empty = () => Object.fromEntries(EQUIPMENT_SLOTS.map(slot => [slot, null]));
const inventory = (patch = {}) => ({ inventorySchemaVersion: 4, stash: [], loadout: [], preparedEquipment: empty(), pendingReservation: null, ...patch });

test('v4 gem entries are single non-stackable units with a backend-style instance {instanceId, origin, secondaryEffect?}', () => {
  assert.equal(validItem(gem(0), true, 4), true);
  assert.equal(validItem(gem(0, 'GEM_HEALING_GEM', 2, 'dungeon'), true, 4), true);
  assert.equal(validItem(gem(0, 'GEM_FIRE_GEM'), true, 4), true, 'elemental gems are items; they are only not socketable');
  for (const lootId of ['GEM_FIRE_FRAGMENT', 'GEM_ICE_SHARD', 'GEM_LIGHTNING_PERFECT', 'GEM_TOXIC_PERFECT']) {
    assert.equal(validItem(gem(0, lootId), true, 4), false, `${lootId} is a removed definition (TASK-362), not an item`);
  }
  const invalid = [
    { ...gem(0), amount: 2 }, { slot: 0, lootId: FORT, amount: 1 }, { ...gem(0), instance: { instanceId: id(1) } },
    { ...gem(0), instance: { instanceId: id(1), origin: 'MAP_7' } }, { ...gem(0), instance: { instanceId: 'XYZ', origin: 'town' } },
    { ...gem(0), instance: { instanceId: id(1), origin: 'town', modifiers: {} } }, { ...gem(0), instance: { instanceId: id(1), origin: 'town', extra: 1 } }
  ];
  for (const item of invalid) assert.equal(validItem(item, true, 4), false, JSON.stringify(item));
  assert.equal(validItem({ slot: 0, lootId: 'RES_WITHERED_BONE', amount: 1, instance: { instanceId: id(1), origin: 'town' } }, true, 4), false, 'non-gems carry no instance');
  assert.equal(validItem({ slot: 0, lootId: 'RES_ATTUNEMENT_GEM', amount: 3 }, true, 4), true, 'the Attunement Gem is a plain material stack');
  assert.equal(validItem({ slot: 0, lootId: 'RES_ATTUNEMENT_GEM', amount: 1, instance: { instanceId: id(1), origin: 'town' } }, true, 4), false);
});

test('secondaryEffect is only valid on PERFECT gems, as a different conventional or special type', () => {
  const perfect = extra => gem(0, PERFECT_SWIFT, 1, 'town', extra);
  assert.equal(validItem(perfect({ secondaryEffect: 'FORTITUDE' }), true, 4), true);
  assert.equal(validItem(perfect({ secondaryEffect: 'HEALING' }), true, 4), true);
  assert.equal(validItem(gem(0, 'GEM_FIRE_GEM', 1, 'town', { secondaryEffect: 'MANA' }), true, 4), false, 'an elemental gem is single-size and never carries a secondary');
  for (const secondaryEffect of ['SWIFTNESS', 'FIRE', 'NOPE', '', null, 7, { type: 'MANA' }]) {
    assert.equal(validItem(perfect({ secondaryEffect }), true, 4), false, JSON.stringify(secondaryEffect));
  }
  assert.equal(validItem(gem(0, 'GEM_SWIFTNESS_GEM', 1, 'town', { secondaryEffect: 'MANA' }), true, 4), false, 'only PERFECT');
  assert.equal(validItem(gem(0, FORT, 1, 'town', { secondaryEffect: 'MANA' }), true, 4), false);
  assert.equal(validItem(gem(0, 'GEM_HEALING_GEM', 1, 'town', { secondaryEffect: 'MANA' }), true, 4), false);
});

test('weapon sockets hold gem instances; only socketable gems fit and the shape is exact', () => {
  const mods = gems => ({ gemSocketCount: gems.length, gems });
  const valid = [[null], [socket()], [socket(FORT, 1, 'dungeon'), null], [socket(PERFECT_SWIFT, 2, 'town', { secondaryEffect: 'MANA' }), socket('GEM_HEALING_GEM', 3)]];
  for (const gems of valid) assert.equal(validInstance('arming_sword', { instanceId: id(9), modifiers: mods(gems) }, 4), true, JSON.stringify(gems));
  const invalid = [[FORT], [socket('GEM_FIRE_GEM')], [socket('RES_ATTUNEMENT_GEM')], [socket('RES_WITHERED_BONE')], [{ ...socket(), origin: 'x' }],
    [{ instanceId: id(1), lootId: FORT }], [{ lootId: FORT, origin: 'town' }], [{ ...socket(), amount: 1 }], [socket(FORT, 1, 'town', { secondaryEffect: 'MANA' })]];
  for (const gems of invalid) assert.equal(validInstance('arming_sword', { instanceId: id(9), modifiers: mods(gems) }, 4), false, JSON.stringify(gems));
});

test('gem instance ids are unique across entries, installed sockets, prepared equipment and the reservation', () => {
  assert.equal(validInventory(inventory({ stash: [gem(0, FORT, 1), gem(1, FORT, 2)], loadout: [weapon(0, 3, [socket(FORT, 4), null])] })), true);
  const collisions = [
    inventory({ stash: [gem(0, FORT, 1), gem(1, MANA_SHARD, 1)] }),
    inventory({ stash: [gem(0, FORT, 1)], loadout: [weapon(0, 2, [socket(FORT, 1), null])] }),
    inventory({ loadout: [weapon(0, 2, [socket(FORT, 5), socket(MANA_SHARD, 5)])] }),
    inventory({ loadout: [weapon(0, 5, [null, null])], preparedEquipment: { ...empty(), weaponSlot1: { lootId: 'arming_sword', instance: { instanceId: id(6), modifiers: { gemSocketCount: 1, gems: [socket(FORT, 5)] } } } } }),
    inventory({ stash: [gem(0, FORT, 1)], pendingReservation: { items: [weapon(0, 2, [socket(FORT, 1)])], preparedEquipment: empty() } }),
    inventory({ stash: [weapon(0, 1, [null])], loadout: [gem(0, FORT, 1)] })
  ];
  for (const candidate of collisions) assert.equal(validInventory(candidate), false);
});

test('schema v3 keeps legacy string gems and plain gem stacks readable until the explicit migration', () => {
  const legacy = { inventorySchemaVersion: 3, stash: [{ slot: 0, lootId: 'RES_RUBY_GEM', amount: 3 }, { slot: 1, lootId: FORT, amount: 4 }],
    loadout: [{ ...weapon(0, 1, ['RES_RUBY_GEM', 'RES_ATTUNEMENT_GEM']) }], preparedEquipment: empty(), pendingReservation: null };
  assert.equal(validInventory(legacy), true);
  assert.equal(validInventory({ ...legacy, inventorySchemaVersion: 4 }), false, 'the same document is not a valid v4 inventory');
  assert.equal(validInventory({ ...legacy, loadout: [weapon(0, 1, [socket(), null])] }), false, 'v3 sockets are strings');
  assert.equal(socketedGemSellValue('RES_RUBY_GEM'), 70);
  assert.equal(socketedGemSellValue(socket('GEM_HEALING_GEM')), 450);
});

test('Raid result DTOs stay ID-free: gems are socketable lootIds; elemental, material and instance data are rejected', () => {
  const mods = gems => ({ gemSocketCount: gems.length, gems });
  assert.deepEqual(validateResultItems([{ lootId: FORT, amount: 3 }, { lootId: 'arming_sword', amount: 1, modifiers: mods([FORT, null]) }]),
    [{ lootId: FORT, amount: 3 }, { lootId: 'arming_sword', amount: 1, modifiers: mods([FORT, null]) }]);
  const rejected = { statusCode: 400, errorCode: 'INVALID_INVENTORY' };
  for (const item of [{ lootId: FORT, amount: 1, instance: { instanceId: id(1), origin: 'town' } }, { lootId: FORT, amount: 1, origin: 'town' },
    { lootId: FORT, amount: 1, modifiers: mods([]) }, { lootId: 'arming_sword', amount: 1, modifiers: mods(['GEM_FIRE_GEM']) },
    { lootId: 'arming_sword', amount: 1, modifiers: mods(['RES_ATTUNEMENT_GEM']) }, { lootId: 'arming_sword', amount: 1, modifiers: mods([socket()]) }]) {
    assert.throws(() => validateResultItems([item]), rejected, JSON.stringify(item));
  }
  assert.deepEqual(validateResultEquipment({ weaponSlot1: { lootId: 'arming_sword', modifiers: mods([MANA_SHARD]) } }).weaponSlot1,
    { lootId: 'arming_sword', modifiers: mods([MANA_SHARD]) });
  assert.throws(() => validateResultEquipment({ weaponSlot1: { lootId: 'arming_sword', modifiers: mods([socket()]) } }), rejected);
});

test('createInstance issues a fresh id and Origin per installed gem; legacy v3 keeps string gems', () => {
  const origins = [];
  const created = createInstance('arming_sword', { gemSocketCount: 2, gems: [FORT, null] }, { originFor: (lootId, kind) => { origins.push([lootId, kind]); return 'dungeon'; } });
  assert.deepEqual(origins, [[FORT, 'installed']]);
  assert.match(created.modifiers.gems[0].instanceId, /^[a-f0-9]{24}$/);
  assert.deepEqual({ ...created.modifiers.gems[0], instanceId: 'x' }, { instanceId: 'x', lootId: FORT, origin: 'dungeon' });
  assert.equal(created.modifiers.gems[1], null);
  assert.equal(createInstance('arming_sword', { gemSocketCount: 1, gems: [FORT] }).modifiers.gems[0].origin, 'town', 'Town sources default to town');
  assert.deepEqual(createInstance('arming_sword', { gemSocketCount: 1, gems: [FORT] }, { schema: 3 }).modifiers.gems, [FORT]);
  assert.throws(() => createInstance('arming_sword', { gemSocketCount: 1, gems: ['GEM_FIRE_GEM'] }), { statusCode: 400, errorCode: 'INVALID_INVENTORY' });
  assert.throws(() => createInstance('arming_sword', { gemSocketCount: 1, gems: ['RES_WITHERED_BONE'] }), { statusCode: 400, errorCode: 'INVALID_INVENTORY' });
  const issued = createGem(PERFECT_SWIFT, 'dungeon');
  assert.equal(issued.lootId, PERFECT_SWIFT); assert.equal(issued.instance.origin, 'dungeon');
  assert.match(issued.instance.instanceId, /^[a-f0-9]{24}$/); assert.deepEqual(Object.keys(issued.instance).sort(), ['instanceId', 'origin']);
  assert.throws(() => createGem('RES_WITHERED_BONE', 'town'), { errorCode: 'INVALID_INVENTORY' });
  assert.throws(() => createGem(FORT, 'MAP_7'), { errorCode: 'INVALID_INVENTORY' });
});

test('receiveItem issues one gem instance per unit in the lowest free slots (Town sources: origin town) and never merges', () => {
  assert.equal(usesInstance(4, FORT), true); assert.equal(usesInstance(3, FORT), false); assert.equal(usesInstance(4, 'RES_WITHERED_BONE'), false);
  assert.equal(usesInstance(3, 'arming_sword'), true); assert.equal(usesInstance(4, 'arming_sword'), true); assert.equal(usesInstance(2, 'arming_sword'), false);
  const items = [{ slot: 1, lootId: 'RES_WITHERED_BONE', amount: 2 }, gem(2, FORT, 7)];
  receiveItem(items, 'loadout', { lootId: FORT, amount: 3 }, 4);
  const added = items.slice(2);
  assert.deepEqual(added.map(item => [item.slot, item.lootId, item.amount, item.instance.origin]), [[0, FORT, 1, 'town'], [3, FORT, 1, 'town'], [4, FORT, 1, 'town']]);
  assert.equal(new Set([...added.map(item => item.instance.instanceId), id(7)]).size, 4);
  const full = Array.from({ length: 30 }, (_, slot) => ({ slot, lootId: 'RES_WITHERED_BONE', amount: 1 }));
  assert.throws(() => receiveItem(full, 'loadout', { lootId: FORT, amount: 1 }, 4), { statusCode: 409, errorCode: 'INVENTORY_FULL' });
  const moved = []; receiveItem(moved, 'stash', gem(55, FORT, 9, 'dungeon'), 4);
  assert.deepEqual(moved, [{ ...gem(0, FORT, 9, 'dungeon') }], 'an existing instance travels whole into the lowest free slot');
  const v3 = [{ slot: 0, lootId: FORT, amount: 1 }]; receiveItem(v3, 'loadout', { lootId: FORT, amount: 2 }, 3);
  assert.deepEqual(v3, [{ slot: 0, lootId: FORT, amount: 3 }], 'v3 keeps its aggregate stack behavior');
  const origins = []; const raid = []; receiveItem(raid, 'loadout', { lootId: FORT, amount: 2 }, 4, { originFor: (lootId, kind) => { origins.push([lootId, kind]); return 'dungeon'; } });
  assert.deepEqual(raid.map(item => item.instance.origin), ['dungeon', 'dungeon']); assert.deepEqual(origins, [[FORT, 'loose'], [FORT, 'loose']]);
});

test('extraction Origin: reserved gems of the same lootId are consumed one-to-one; the rest is dungeon', () => {
  const reservation = { items: [gem(5, FORT, 1, 'town'), gem(2, FORT, 2, 'dungeon'), gem(3, MANA_SHARD, 3, 'town'), weapon(1, 4, [socket(FORT, 5, 'town'), null])],
    preparedEquipment: { ...empty(), weaponSlot1: { lootId: 'arming_sword', instance: { instanceId: id(6), modifiers: { gemSocketCount: 1, gems: [socket(MANA_SHARD, 7, 'dungeon')] } } } } };
  // Reserved gems per lootId form a loose pool (entries by slot) and an installed pool (loadout weapons by slot, then
  // prepared equipment). A unit takes from its own kind first, then the other kind, then falls back to dungeon.
  // FORT: loose [dungeon@2, town@5], installed [town@weapon1]; MANA: loose [town@3], installed [dungeon@equipped].
  const originFor = gemOriginResolver(reservation);
  assert.deepEqual([FORT, FORT, FORT, FORT].map(lootId => originFor(lootId, 'loose')), ['dungeon', 'town', 'town', 'dungeon']);
  assert.deepEqual([MANA_SHARD, MANA_SHARD, MANA_SHARD].map(lootId => originFor(lootId, 'installed')), ['dungeon', 'town', 'dungeon']);
  assert.equal(originFor('GEM_HEALING_GEM', 'loose'), 'dungeon');
  const split = gemOriginResolver(reservation);
  assert.deepEqual([split(FORT, 'installed'), split(FORT, 'installed'), split(FORT, 'loose'), split(FORT, 'loose')], ['town', 'dungeon', 'town', 'dungeon']);
  assert.equal(split(MANA_SHARD), 'town', 'the kind defaults to loose');
  assert.equal(gemOriginResolver(null)(FORT, 'loose'), 'dungeon');
  assert.equal(gemOriginResolver(undefined)(FORT, 'installed'), 'dungeon');
  const before = JSON.stringify(reservation); gemOriginResolver(reservation)(FORT); assert.equal(JSON.stringify(reservation), before, 'the reservation is never mutated');
});

test('equipmentToResult strips gem identity back to lootIds and resultEquipmentToInstances re-issues it with reserved origins', () => {
  const prepared = { ...empty(), weaponSlot1: { lootId: 'arming_sword', instance: { instanceId: id(1), modifiers: { gemSocketCount: 2, gems: [socket(FORT, 2, 'dungeon'), null] } } } };
  const asResult = equipmentToResult(prepared);
  assert.deepEqual(asResult.weaponSlot1, { lootId: 'arming_sword', modifiers: { gemSocketCount: 2, gems: [FORT, null] } });
  assert.equal(JSON.stringify(asResult).includes('instanceId'), false);
  const reissued = resultEquipmentToInstances(asResult, { schema: 4, originFor: gemOriginResolver({ items: [], preparedEquipment: prepared }) });
  const [installed] = reissued.weaponSlot1.instance.modifiers.gems;
  assert.equal(installed.origin, 'dungeon'); assert.notEqual(installed.instanceId, id(2)); assert.notEqual(reissued.weaponSlot1.instance.instanceId, id(1));
});

test('Character schema validates v4 gem shapes in every ownership location and keeps the v3 rules', () => {
  const accountId = new mongoose.Types.ObjectId();
  const make = (inv, version = 4) => new Character({ accountId, name: 'Gems', inventory: { inventorySchemaVersion: version, ...inv } });
  assert.equal(make({ stash: [gem(0)], loadout: [weapon(0, 2, [socket(FORT, 3), null])], preparedEquipment: { weaponSlot1: { lootId: 'arming_sword', instance: weapon(0, 4, [socket(MANA_SHARD, 5)]).instance } },
    pendingReservation: { reservationId: 'r', items: [gem(1, MANA_SHARD, 6)], preparedEquipment: { helmet: { lootId: 'placeholder_helmet', instance: { instanceId: id(7) } } } } }).validateSync(), undefined);
  const bad = [{ slot: 0, lootId: FORT, amount: 1 }, { ...gem(0), amount: 2 }, gem(0, 'GEM_FIRE_SHARD', 1, 'MAP_1'), weapon(0, 1, [FORT])];
  for (const item of bad) for (const where of ['stash', 'loadout', 'reservation']) {
    const inv = where === 'reservation' ? { pendingReservation: { reservationId: 'r', items: [item] } } : { [where]: [item] };
    assert.ok(make(inv).validateSync(), `${where}: ${JSON.stringify(item)}`);
  }
  assert.ok(make({ stash: [gem(0, FORT, 1)], loadout: [gem(0, FORT, 1)] }).validateSync(), 'ids are unique across lists');
  assert.equal(make({ stash: [weapon(0, 1, ['RES_RUBY_GEM'])] }, 3).validateSync(), undefined, 'v3 keeps legacy string gems');
  assert.equal(make({ stash: [{ slot: 0, lootId: FORT, amount: 4 }] }, 3).validateSync(), undefined);
});

test('new characters follow the gem cutover gate and prepared equipment defaults to null from schema 3', () => {
  const keys = ['INVENTORY_PROTOCOL_GATE', 'INVENTORY_INSTANCE_PROTOCOL_GATE', 'INVENTORY_GEM_PROTOCOL_GATE'];
  const previous = keys.map(key => process.env[key]);
  try {
    const set = (v2, v3, v4) => { process.env.INVENTORY_PROTOCOL_GATE = v2; process.env.INVENTORY_INSTANCE_PROTOCOL_GATE = v3; process.env.INVENTORY_GEM_PROTOCOL_GATE = v4; };
    set('false', 'false', 'false'); assert.equal(env.newInventorySchemaVersion, 1); assert.equal(env.inventoryGemProtocolGate, false);
    set('true', 'false', 'false'); assert.equal(env.newInventorySchemaVersion, 2);
    set('true', 'true', 'false'); assert.equal(env.newInventorySchemaVersion, 3);
    set('false', 'false', 'true'); assert.equal(env.newInventorySchemaVersion, 4); assert.equal(env.inventoryGemProtocolGate, true);
    set('true', 'true', 'true'); assert.equal(env.newInventorySchemaVersion, 4);
  } finally { keys.forEach((key, index) => { if (previous[index] === undefined) delete process.env[key]; else process.env[key] = previous[index]; }); }
  const accountId = new mongoose.Types.ObjectId();
  assert.equal(new Character({ accountId, name: 'x', inventory: { inventorySchemaVersion: 4 } }).inventory.preparedEquipment.weaponSlot1, null);
  assert.equal(new Character({ accountId, name: 'x', inventory: { inventorySchemaVersion: 2 } }).inventory.preparedEquipment.weaponSlot1, '');
  assert.deepEqual(serializePreparedEquipment({}, 4), empty());
});
