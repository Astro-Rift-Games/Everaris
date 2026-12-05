'use strict';
// TASK-350 S5 (Doc 25 section 13): the ObjectValue of an equipment piece adds 100% of the ObjectValue of every installed gem to
// the terms it already had (template value, scaling grade, first-socket bonus, armor upgrade bonus, imbuing). The socket and
// imbuing weights stay provisional (FIX-165) and are not touched here.
const test = require('node:test');
const assert = require('node:assert/strict');
const { objectValue } = require('../src/services/ItemUpgrades');

const id = n => n.toString(16).padStart(24, 'a');
const socket = (n, lootId, secondaryEffect) => ({ instanceId: id(n), lootId, origin: 'dungeon', ...(secondaryEffect === undefined ? {} : { secondaryEffect }) });
const instanceOf = modifiers => ({ instanceId: id(1), ...(modifiers === undefined ? {} : { modifiers }) });
const value = (lootId, modifiers) => objectValue(lootId, instanceOf(modifiers));

// Gem ObjectValues (Doc 25 section 13): Fragmento 20, Esquirla 60, Gema 180, Perfecta 540 (+secondary 675 / 840), special 300.
const SWIFT_FRAGMENT = 'GEM_SWIFTNESS_FRAGMENT';
const SWIFT_SHARD = 'GEM_SWIFTNESS_SHARD';
const SWIFT_GEM = 'GEM_SWIFTNESS_GEM';
const SWIFT_PERFECT = 'GEM_SWIFTNESS_PERFECT';
const FORT_GEM = 'GEM_FORTITUDE_GEM';
const HEALING = 'GEM_HEALING_GEM';

const scaledWeapon = gems => ({ primary: { attribute: 'strength', grade: 'C' }, gemSocketCount: gems.length, gems });

test('S5 regression: pieces without installed gems keep exactly the value they had before the change', () => {
  // arming_sword 60 + scaling C 50 + first socket 60
  assert.equal(value('arming_sword', scaledWeapon([null, null])), 170);
  assert.equal(value('arming_sword', undefined), 60);
  assert.equal(value('arming_sword', { gemSocketCount: 0, gems: [] }), 60);
  assert.equal(value('rapier', { primary: { attribute: 'strength', grade: 'D' }, gemSocketCount: 0, gems: [] }), 85 + 35);
  // heavy_armor_breastplate 160 + upgrade level 2 (35)
  assert.equal(value('heavy_armor_breastplate', { upgradeLevel: 2 }), 195);
  assert.equal(value('heavy_armor_breastplate', { upgradeLevel: 2, gemSocketCount: 2, gems: [null, null] }), 195);
  // imbued: placeholder_armor 145 + level 1 (15) + FIRE level 3 (180)
  assert.equal(value('placeholder_armor', { upgradeLevel: 1, gemSocketCount: 1, gems: [null], imbue: { element: 'FIRE', level: 3 } }), 340);
  assert.equal(value('shield', undefined), 0);
  assert.equal(value('shield', { gemSocketCount: 1, gems: [null] }), 0);
});

test('S5: one installed gem adds exactly its ObjectValue, whatever its size', () => {
  const base = 170;
  const cases = [[SWIFT_FRAGMENT, 20], [SWIFT_SHARD, 60], [SWIFT_GEM, 180], [SWIFT_PERFECT, 540]];
  for (const [lootId, gemValue] of cases) {
    assert.equal(value('arming_sword', scaledWeapon([socket(2, lootId), null])), base + gemValue, lootId);
    assert.equal(value('arming_sword', scaledWeapon([null, socket(2, lootId)])), base + gemValue, `${lootId} in the second socket`);
  }
  assert.equal(value('placeholder_armor', { upgradeLevel: 0, gemSocketCount: 1, gems: [socket(2, FORT_GEM)] }), 145 + 180);
});

test('S5: several installed gems add their sum, in a weapon, an armor piece and a shield', () => {
  assert.equal(value('arming_sword', scaledWeapon([socket(2, SWIFT_FRAGMENT), socket(3, SWIFT_SHARD)])), 170 + 20 + 60);
  assert.equal(value('arming_sword', { gemSocketCount: 4, gems: [socket(2, SWIFT_GEM), socket(3, SWIFT_GEM), socket(4, SWIFT_SHARD), socket(5, SWIFT_FRAGMENT)] }), 60 + 60 + 180 + 180 + 60 + 20);
  assert.equal(value('heavy_armor_breastplate', { upgradeLevel: 2, gemSocketCount: 2, gems: [socket(2, FORT_GEM), socket(3, 'GEM_FORTITUDE_SHARD')] }), 195 + 180 + 60);
  assert.equal(value('shield', { gemSocketCount: 2, gems: [socket(2, SWIFT_GEM), null] }), 0 + 180);
});

test('S5: a Perfecta adds 540, 675 with a conventional secondary and 840 with a special secondary; a special gem adds 300', () => {
  const wearing = gem => value('arming_sword', { gemSocketCount: 1, gems: [gem] }) - value('arming_sword', { gemSocketCount: 1, gems: [null] });
  assert.equal(wearing(socket(2, SWIFT_PERFECT)), 540);
  assert.equal(wearing(socket(2, SWIFT_PERFECT, 'FOCUS')), 675);
  assert.equal(wearing(socket(2, SWIFT_PERFECT, 'RECOVERY')), 840);
  assert.equal(value('arming_sword', { gemSocketCount: 1, gems: [socket(2, SWIFT_PERFECT, 'RECOVERY')] }), 60 + 60 + 840);
  assert.equal(value('placeholder_armor', { upgradeLevel: 0, gemSocketCount: 1, gems: [socket(2, HEALING)] }), 145 + 300);
});

test('S5: removing the gems returns the piece to the value it had without them', () => {
  const without = scaledWeapon([null, null]);
  const withGems = scaledWeapon([socket(2, SWIFT_GEM), socket(3, SWIFT_PERFECT, 'RECOVERY')]);
  assert.equal(value('arming_sword', withGems) - value('arming_sword', without), 180 + 840);
  assert.equal(value('arming_sword', { ...withGems, gems: [null, null] }), value('arming_sword', without));
  assert.equal(value('arming_sword', { ...withGems, gems: [socket(2, SWIFT_GEM), null] }), 170 + 180);
});

test('S5: an imbued piece counts the imbuing and its gems together; replacing the imbuing never accumulates', () => {
  const armor = imbue => ({ upgradeLevel: 1, gemSocketCount: 2, gems: [socket(2, FORT_GEM), socket(3, 'GEM_FORTITUDE_FRAGMENT')], imbue });
  // 145 + 15 + imbuing + 180 + 20
  assert.equal(value('placeholder_armor', armor({ element: 'FIRE', level: 3 })), 145 + 15 + 180 + 180 + 20);
  assert.equal(value('placeholder_armor', armor({ element: 'ICE', level: 3 })), 145 + 15 + 180 + 180 + 20);
  assert.equal(value('placeholder_armor', armor({ element: 'TOXIC', level: 1 })), 145 + 15 + 20 + 180 + 20);
  assert.equal(value('placeholder_armor', armor(undefined)), 145 + 15 + 180 + 20);
});

test('S5: the other terms keep their weights: the first socket counts once for a weapon and never for armor, whatever the gems', () => {
  const gems = [socket(2, SWIFT_SHARD), socket(3, SWIFT_SHARD)];
  assert.equal(value('arming_sword', { gemSocketCount: 2, gems }), 60 + 60 + 60 + 60);
  assert.equal(value('placeholder_helmet', { upgradeLevel: 0, gemSocketCount: 1, gems: [socket(2, FORT_GEM)] }), 85 + 180);
});

test('S5: legacy v3 installed strings add the flat 70 they always had; a catalog id string adds its ObjectValue; an empty socket adds nothing', () => {
  assert.equal(value('arming_sword', { gemSocketCount: 2, gems: ['RES_RUBY_GEM', 'RES_ATTUNEMENT_GEM'] }), 60 + 60 + 70 + 70);
  assert.equal(value('arming_sword', { gemSocketCount: 1, gems: ['GEM_SWIFTNESS_SHARD'] }), 60 + 60 + 60);
  assert.equal(value('arming_sword', { gemSocketCount: 2, gems: [null, null] }), 60 + 60);
});

test('S5: the value never mutates the instance it reads', () => {
  const modifiers = scaledWeapon([socket(2, SWIFT_PERFECT, 'FOCUS'), null]);
  const snapshot = structuredClone(modifiers);
  value('arming_sword', modifiers);
  assert.deepEqual(modifiers, snapshot);
});
