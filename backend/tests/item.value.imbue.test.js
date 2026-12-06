'use strict';
// TASK-348 S6/S5 (Doc 25 sections 10, 11 and 13): the ObjectValue of an instance adds the value of its imbuing level, independent
// of the element, and every NPC upgrade keeps the imbuing of the piece it improves. That a replacement never accumulates is
// pinned end to end by tests/inventory.gems.imbue.test.js.
const test = require('node:test');
const assert = require('node:assert/strict');
const { objectValue, planUpgrade } = require('../src/services/ItemUpgrades');
const { validModifiers } = require('../src/services/ItemInstances');
const { imbueLevelConfig } = require('../src/config/gemImbuing');

const ELEMENTS = ['FIRE', 'ICE', 'LIGHTNING', 'TOXIC'];
const LEVEL_VALUE = { 1: 20, 2: 60, 3: 180, 4: 540 };
const imbue = (element, level) => ({ element, level });
const instanceOf = modifiers => ({ instanceId: 'a'.repeat(24), ...(modifiers === undefined ? {} : { modifiers }) });

test('S6: the imbuing adds 20, 60, 180 or 540 by level, the same for every element, on every piece kind', () => {
  const pieces = [['arming_sword', { gemSocketCount: 0, gems: [] }, 60], ['shield', {}, 0], ['placeholder_armor', { upgradeLevel: 0 }, 145],
    ['placeholder_gloves', { upgradeLevel: 0 }, 55], ['placeholder_helmet', { upgradeLevel: 0 }, 85], ['placeholder_boots', { upgradeLevel: 0 }, 70]];
  for (const [lootId, base, plain] of pieces) {
    assert.equal(objectValue(lootId, instanceOf(base)), plain, `${lootId} without an imbuing keeps its value`);
    for (const element of ELEMENTS) {
      for (const level of [1, 2, 3, 4]) {
        assert.equal(objectValue(lootId, instanceOf({ ...base, imbue: imbue(element, level) })), plain + LEVEL_VALUE[level], `${lootId} ${element} ${level}`);
      }
    }
  }
  for (const level of [1, 2, 3, 4]) assert.equal(imbueLevelConfig(level).objectValue, LEVEL_VALUE[level]);
});

test('S6: the imbuing adds to the other bonuses of the piece (scaling, sockets, upgrade level) without changing them', () => {
  const weapon = { primary: { attribute: 'strength', grade: 'C' }, gemSocketCount: 2, gems: [null, null] };
  assert.equal(objectValue('arming_sword', instanceOf(weapon)), 60 + 50 + 60);
  assert.equal(objectValue('arming_sword', instanceOf({ ...weapon, imbue: imbue('ICE', 3) })), 60 + 50 + 60 + 180);
  const armor = { upgradeLevel: 3, gemSocketCount: 2, gems: [null, null] };
  assert.equal(objectValue('heavy_armor_breastplate', instanceOf(armor)), 160 + 60);
  assert.equal(objectValue('heavy_armor_breastplate', instanceOf({ ...armor, imbue: imbue('TOXIC', 4) })), 160 + 60 + 540);
  assert.equal(objectValue('shield', instanceOf({ gemSocketCount: 2, gems: [null, null], imbue: imbue('FIRE', 1) })), 20, 'a shield has no base value and no socket value');
});

test('S6 regression: pieces without an imbuing keep exactly the value they had (weapons, armor, shield, missing modifiers)', () => {
  assert.equal(objectValue('arming_sword', undefined), 60);
  assert.equal(objectValue('arming_sword', instanceOf(undefined)), 60);
  assert.equal(objectValue('arming_sword', instanceOf({ primary: { attribute: 'strength', grade: 'E' }, gemSocketCount: 1, gems: [null] })), 60 + 20 + 60);
  assert.equal(objectValue('rapier', instanceOf({ primary: { attribute: 'strength', grade: 'D' }, gemSocketCount: 0, gems: [] })), 85 + 35);
  assert.equal(objectValue('heavy_armor_breastplate', instanceOf(undefined)), 160);
  assert.equal(objectValue('heavy_armor_breastplate', instanceOf({ upgradeLevel: 2 })), 160 + 35);
  assert.equal(objectValue('shield', instanceOf(undefined)), 0);
  assert.equal(objectValue('shield', instanceOf({ gemSocketCount: 1, gems: [null] })), 0);
});

const upgrade = (operation, lootId, modifiers, extra = {}) => planUpgrade({ merchant: 'blacksmith', operation, lootId, instance: instanceOf(modifiers), inventorySchemaVersion: 6, ...extra });

test('S5: every NPC upgrade keeps the imbuing and leaves the result a valid schema 6 piece', () => {
  const fire = imbue('FIRE', 3);
  const weapon = { gemSocketCount: 1, gems: [null], imbue: fire };
  const scaled = upgrade('primary_scaling', 'arming_sword', weapon);
  assert.deepEqual(scaled.modifiers, { primary: { attribute: 'strength', grade: 'E' }, gemSocketCount: 1, gems: [null], imbue: fire });
  assert.equal(validModifiers('arming_sword', scaled.modifiers, 'instance', 6), true);
  const unlocked = upgrade('unlock_socket', 'arming_sword', weapon);
  assert.deepEqual(unlocked.modifiers, { gemSocketCount: 2, gems: [null, null], imbue: fire });
  const first = upgrade('first_socket', 'arming_sword', { gemSocketCount: 0, gems: [], imbue: fire });
  assert.deepEqual(first.modifiers, { gemSocketCount: 1, gems: [null], imbue: fire });
  const armor = upgrade('armor_level', 'heavy_armor_breastplate', { upgradeLevel: 1, gemSocketCount: 1, gems: [null], imbue: imbue('ICE', 2) });
  assert.deepEqual(armor.modifiers, { upgradeLevel: 2, gemSocketCount: 1, gems: [null], imbue: imbue('ICE', 2) });
  assert.equal(validModifiers('heavy_armor_breastplate', armor.modifiers, 'instance', 6), true);
  const armorSocket = upgrade('unlock_socket', 'heavy_armor_breastplate', { upgradeLevel: 0, imbue: imbue('TOXIC', 1) });
  assert.deepEqual(armorSocket.modifiers, { upgradeLevel: 0, gemSocketCount: 1, gems: [null], imbue: imbue('TOXIC', 1) });
  const shieldSocket = upgrade('unlock_socket', 'shield', { imbue: imbue('LIGHTNING', 4) });
  assert.deepEqual(shieldSocket.modifiers, { gemSocketCount: 1, gems: [null], imbue: imbue('LIGHTNING', 4) });
  assert.equal(validModifiers('shield', shieldSocket.modifiers, 'instance', 6), true, 'a shield that only had an imbuing keeps it with its first socket');
});

test('S5 regression: an NPC upgrade of a piece without an imbuing creates none, and the planning does not mutate its input', () => {
  const modifiers = { gemSocketCount: 1, gems: [null] };
  const before = structuredClone(modifiers);
  const scaled = upgrade('primary_scaling', 'arming_sword', modifiers);
  assert.equal(Object.hasOwn(scaled.modifiers, 'imbue'), false);
  assert.equal(Object.hasOwn(upgrade('armor_level', 'heavy_armor_breastplate', { upgradeLevel: 0 }).modifiers, 'imbue'), false);
  assert.equal(Object.hasOwn(upgrade('unlock_socket', 'shield', undefined).modifiers, 'imbue'), false);
  assert.deepEqual(modifiers, before);
  const withImbue = { ...modifiers, imbue: imbue('FIRE', 1) };
  const snapshot = structuredClone(withImbue);
  upgrade('primary_scaling', 'arming_sword', withImbue);
  assert.deepEqual(withImbue, snapshot, 'the input piece keeps its imbuing untouched');
});
