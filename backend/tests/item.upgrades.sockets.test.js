'use strict';
// TASK-344 T4a (S3, S6; Doc 25 section 6): the NPC `unlock_socket` upgrade through the public planUpgrade path.
// Costs, limits and merchants come from config/gemSockets.js; the first_socket alias stays weapon-only.
const test = require('node:test');
const assert = require('node:assert/strict');
const { planUpgrade, objectValue, UPGRADE_OPERATIONS } = require('../src/services/ItemUpgrades');
const { validInstance, SOCKETS_SCHEMA } = require('../src/services/ItemInstances');

const id = n => n.toString(16).padStart(24, '0');
const gem = n => ({ instanceId: id(100 + n), lootId: 'GEM_FORTITUDE_FRAGMENT', origin: 'town' });
const rejects = (fn, errorCode, statusCode) => assert.throws(fn, error => {
  assert.equal(error.errorCode, errorCode);
  if (statusCode !== undefined) assert.equal(error.statusCode, statusCode);
  return true;
});
const unlock = (merchant, lootId, instance, inventorySchemaVersion = SOCKETS_SCHEMA, operation = 'unlock_socket') =>
  planUpgrade({ merchant, operation, lootId, instance, inventorySchemaVersion });
// The stored document must stay valid for the piece at schema 5.
const assertValidAt5 = (lootId, modifiers) =>
  assert.equal(validInstance(lootId, { instanceId: id(1), modifiers }, SOCKETS_SCHEMA), true, `${lootId} ${JSON.stringify(modifiers)}`);

// piece, template, merchant, NPC gold per socket (Doc 25 section 6: 1st 100, 2nd 250; Altar sockets are not NPC business).
const PIECES = [
  ['weapon (physical)', 'arming_sword', 'blacksmith', [100, 250]],
  ['weapon (magic)', 'magic_wand', 'arcanist', [100, 250]],
  ['shield', 'shield', 'blacksmith', [100, 250]],
  ['chest', 'heavy_armor_breastplate', 'blacksmith', [100, 250]],
  ['gloves', 'heavy_armor_gauntlets', 'blacksmith', [100]],
  ['boots', 'heavy_armor_leg_plate', 'blacksmith', [100]],
  ['helmet', 'heavy_armor_helmet', 'blacksmith', []]
];

test('unlock_socket is a wire operation next to the first_socket alias', () => {
  assert.deepEqual([...UPGRADE_OPERATIONS].sort(), ['armor_level', 'first_socket', 'primary_scaling', 'unlock_socket']);
});

test('S3: each piece unlocks its NPC sockets in order for 100 then 250 Gold, no materials, and stops at its NPC limit', () => {
  for (const [name, lootId, merchant, golds] of PIECES) {
    let instance = { instanceId: id(1) };
    golds.forEach((gold, index) => {
      const plan = unlock(merchant, lootId, instance);
      assert.equal(plan.gold, gold, `${name} socket ${index + 1}`);
      assert.deepEqual(plan.materials, {}, `${name} materials`);
      assert.equal(plan.modifiers.gemSocketCount, index + 1, name);
      assert.deepEqual(plan.modifiers.gems, Array(index + 1).fill(null), name);
      assertValidAt5(lootId, plan.modifiers);
      instance = { ...instance, modifiers: plan.modifiers };
    });
    rejects(() => unlock(merchant, lootId, instance), 'UPGRADE_SOCKET_LIMIT', 409);
  }
});

test('S1/S3: the NPC never goes past its own sockets even when the piece maximum is higher (the rest is the Altar)', () => {
  const sockets = count => Array.from({ length: count }, () => null);
  // Weapons and shields carry only the socket fields; armor pieces also carry their upgrade level.
  const cases = [['arming_sword', 'blacksmith', false, [2, 3, 4]], ['magic_wand', 'arcanist', false, [2, 3, 4]],
    ['shield', 'blacksmith', false, [2, 3, 4]], ['heavy_armor_breastplate', 'blacksmith', true, [2, 3, 4, 5]],
    ['heavy_armor_gauntlets', 'blacksmith', true, [1, 2]], ['heavy_armor_leg_plate', 'blacksmith', true, [1, 2]],
    ['heavy_armor_helmet', 'blacksmith', true, [1]]];
  for (const [lootId, merchant, hasLevel, counts] of cases) {
    for (const count of counts) {
      const modifiers = { ...(hasLevel ? { upgradeLevel: 0 } : {}), gemSocketCount: count, gems: sockets(count) };
      assertValidAt5(lootId, modifiers);
      rejects(() => unlock(merchant, lootId, { instanceId: id(1), modifiers }), 'UPGRADE_SOCKET_LIMIT', 409);
    }
  }
});

test('S3: a helmet has no NPC socket: it is always UPGRADE_SOCKET_LIMIT, before the merchant and the schema are considered', () => {
  for (const merchant of ['blacksmith', 'arcanist', 'general']) {
    for (const schema of [3, 4, 5]) {
      rejects(() => unlock(merchant, 'heavy_armor_helmet', { instanceId: id(1) }, schema), 'UPGRADE_SOCKET_LIMIT', 409);
    }
  }
});

test('S3: the unlocked socket is empty and what is already there is untouched (weapon scaling, armor level, gems, no mutation)', () => {
  // Weapon: primary/secondary scaling and installed gems survive.
  const weapon = { instanceId: id(1), modifiers: { primary: { attribute: 'strength', grade: 'E' }, secondary: { attribute: 'luck', grade: 'A' },
    gemSocketCount: 1, gems: [gem(1)] } };
  const before = structuredClone(weapon);
  const plan = unlock('blacksmith', 'arming_sword', weapon);
  assert.equal(JSON.stringify(plan.modifiers), JSON.stringify({ ...before.modifiers, gemSocketCount: 2, gems: [gem(1), null] }));
  assert.deepEqual(weapon, before, 'the input instance is not mutated');
  assertValidAt5('arming_sword', plan.modifiers);
  // Chest with a gem keeps its level and its gem.
  const chest = { instanceId: id(2), modifiers: { upgradeLevel: 2, gemSocketCount: 1, gems: [gem(2)] } };
  const chestPlan = unlock('blacksmith', 'heavy_armor_breastplate', chest);
  assert.equal(JSON.stringify(chestPlan.modifiers), JSON.stringify({ upgradeLevel: 2, gemSocketCount: 2, gems: [gem(2), null] }));
  assertValidAt5('heavy_armor_breastplate', chestPlan.modifiers);
  // Shield with a gem keeps it.
  const shield = { instanceId: id(3), modifiers: { gemSocketCount: 1, gems: [gem(3)] } };
  assert.equal(JSON.stringify(unlock('blacksmith', 'shield', shield).modifiers), JSON.stringify({ gemSocketCount: 2, gems: [gem(3), null] }));
});

test('S3: the first socket of a plain piece has the canonical schema 5 shape (armor level 0, shield sockets only)', () => {
  assert.deepEqual(unlock('blacksmith', 'heavy_armor_breastplate', { instanceId: id(1) }).modifiers, { upgradeLevel: 0, gemSocketCount: 1, gems: [null] });
  assert.deepEqual(unlock('blacksmith', 'heavy_armor_gauntlets', { instanceId: id(1), modifiers: { upgradeLevel: 3 } }).modifiers,
    { upgradeLevel: 3, gemSocketCount: 1, gems: [null] });
  assert.deepEqual(unlock('blacksmith', 'shield', { instanceId: id(1) }).modifiers, { gemSocketCount: 1, gems: [null] });
  assert.deepEqual(unlock('arcanist', 'magic_wand', { instanceId: id(1) }).modifiers, { gemSocketCount: 1, gems: [null] });
});

test('S3: Arcanist for magic weapons, Blacksmith for physical weapons and every other piece (Shield included)', () => {
  for (const [, lootId, merchant] of PIECES.filter(([, , , golds]) => golds.length > 0)) {
    const wrong = merchant === 'blacksmith' ? 'arcanist' : 'blacksmith';
    rejects(() => unlock(wrong, lootId, { instanceId: id(1) }), 'UPGRADE_WRONG_MERCHANT', 422);
    rejects(() => unlock('general', lootId, { instanceId: id(1) }), 'UPGRADE_WRONG_MERCHANT', 422);
  }
});

test('S3: only pieces of the equipment catalog are eligible', () => {
  rejects(() => unlock('blacksmith', 'training_short_sword', { instanceId: id(1) }), 'UPGRADE_NOT_ELIGIBLE');
  rejects(() => unlock('blacksmith', 'RES_RUNE_FRAGMENT', { instanceId: id(1) }), 'UPGRADE_NOT_ELIGIBLE');
});

test('S6: non-weapon pieces can only hold sockets at schema 5; weapons unlock at schema 3, 4 and 5', () => {
  for (const lootId of ['shield', 'heavy_armor_breastplate', 'heavy_armor_gauntlets', 'heavy_armor_leg_plate']) {
    for (const schema of [3, 4]) {
      rejects(() => unlock('blacksmith', lootId, { instanceId: id(1) }, schema), 'INVENTORY_MIGRATION_REQUIRED', 409);
    }
    assert.equal(unlock('blacksmith', lootId, { instanceId: id(1) }, 5).gold, 100);
  }
  for (const [lootId, merchant] of [['arming_sword', 'blacksmith'], ['magic_wand', 'arcanist']]) {
    for (const schema of [3, 4, 5]) assert.equal(unlock(merchant, lootId, { instanceId: id(1) }, schema).gold, 100);
  }
});

test('S3: first_socket is a backward-compatible alias of unlock_socket only for a weapon without sockets', () => {
  for (const [lootId, merchant] of [['arming_sword', 'blacksmith'], ['magic_wand', 'arcanist'], ['zweihander', 'blacksmith']]) {
    const alias = unlock(merchant, lootId, { instanceId: id(1) }, 4, 'first_socket');
    assert.deepEqual(alias, unlock(merchant, lootId, { instanceId: id(1) }, 4));
    assert.equal(alias.gold, 100);
    assert.deepEqual(alias.materials, {});
    assert.deepEqual(alias.modifiers, { gemSocketCount: 1, gems: [null] });
    for (const count of [1, 2]) {
      const modifiers = { gemSocketCount: count, gems: Array(count).fill(null) };
      rejects(() => unlock(merchant, lootId, { instanceId: id(1), modifiers }, 4, 'first_socket'), 'UPGRADE_SOCKET_EXISTS', 409);
    }
  }
  rejects(() => unlock('arcanist', 'arming_sword', { instanceId: id(1) }, 4, 'first_socket'), 'UPGRADE_WRONG_MERCHANT');
  for (const lootId of ['shield', 'heavy_armor_breastplate', 'heavy_armor_helmet']) {
    rejects(() => unlock('blacksmith', lootId, { instanceId: id(1) }, 5, 'first_socket'), 'UPGRADE_NOT_ELIGIBLE');
  }
});

test('S6: a rejected unlock builds no plan; the instance and a replayed plan are unchanged', () => {
  const instance = { instanceId: id(1), modifiers: { gemSocketCount: 2, gems: [gem(1), null] } };
  const before = structuredClone(instance);
  rejects(() => unlock('blacksmith', 'arming_sword', instance), 'UPGRADE_SOCKET_LIMIT');
  assert.deepEqual(instance, before);
  const plain = { instanceId: id(2) };
  assert.deepEqual(unlock('blacksmith', 'shield', plain), unlock('blacksmith', 'shield', plain), 'planning is pure');
  assert.deepEqual(plain, { instanceId: id(2) });
});

test('Doc 25 section 14 leaves socket weights open: ObjectValue keeps the flat weapon +60 once and ignores armor and shield sockets', () => {
  const plainSword = objectValue('arming_sword', { instanceId: id(1) });
  const oneSocket = unlock('blacksmith', 'arming_sword', { instanceId: id(1) });
  const twoSockets = unlock('blacksmith', 'arming_sword', { instanceId: id(1), modifiers: oneSocket.modifiers });
  assert.equal(objectValue('arming_sword', { modifiers: oneSocket.modifiers }) - plainSword, 60);
  assert.equal(objectValue('arming_sword', { modifiers: twoSockets.modifiers }) - plainSword, 60);
  const breastplate = objectValue('heavy_armor_breastplate', { instanceId: id(1) });
  assert.equal(objectValue('heavy_armor_breastplate', { modifiers: { upgradeLevel: 0, gemSocketCount: 2, gems: [null, null] } }), breastplate);
  assert.equal(objectValue('heavy_armor_breastplate', { modifiers: { upgradeLevel: 1, gemSocketCount: 1, gems: [null] } }), breastplate + 15);
  assert.equal(objectValue('shield', { modifiers: { gemSocketCount: 2, gems: [null, null] } }), objectValue('shield', { instanceId: id(1) }));
});

test('S7: no unlock mints gold: a socket never raises ObjectValue by as much as it costs', () => {
  let instance = { instanceId: id(1) };
  for (const gold of [100, 250]) {
    const plan = unlock('blacksmith', 'arming_sword', instance);
    const gain = objectValue('arming_sword', { ...instance, modifiers: plan.modifiers }) - objectValue('arming_sword', instance);
    assert.equal(plan.gold, gold);
    assert.ok(gain >= 0 && gain < plan.gold, `+${gain} ObjectValue for ${plan.gold} Gold`);
    instance = { ...instance, modifiers: plan.modifiers };
  }
});
