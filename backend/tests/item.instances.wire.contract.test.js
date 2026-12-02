'use strict';
// TASK-344 T3 wire contract: the stored inventory documents the backend accepts or rejects at schema 4 and 5. The same table
// is published as tests/fixtures/socket-wire-contract.json so the Unity codec test loads the very same documents and must
// give the same verdict (the backend must never accept a document Unity cannot load, and the reverse).
// Canonical form (L8): a piece with 0 sockets omits both gemSocketCount and gems; an explicit count 0 is invalid.
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { validInventory } = require('../src/services/ItemInstances');

const FIXTURE = path.join(__dirname, 'fixtures', 'socket-wire-contract.json');
// 24 hex characters, distinct from every gem id below (id(1) is the instance id of the one stored piece).
const id = n => n.toString(16).padStart(24, 'a');
const g = (n, lootId = 'GEM_FORTITUDE_FRAGMENT') => ({ instanceId: id(n), lootId, origin: 'town' });
const nulls = count => Array(count).fill(null);

// [name, schema, lootId, modifiers (stored shape; undefined = no modifiers), expected verdict of validInventory]
const TABLE = [
  // valid
  ['weapon4', 5, 'arming_sword', { gemSocketCount: 4, gems: [g(101), null, g(102, 'GEM_SWIFTNESS_PERFECT'), null] }, true],
  ['armorLvlSockets', 5, 'placeholder_armor', { upgradeLevel: 2, gemSocketCount: 5, gems: [g(111), null, g(112), null, null] }, true],
  ['armorNoSockets', 5, 'placeholder_helmet', { upgradeLevel: 1 }, true],
  ['shield3', 5, 'shield', { gemSocketCount: 3, gems: [null, g(121), null] }, true],
  ['shield4', 5, 'shield', { gemSocketCount: 4, gems: [g(201), null, g(202), g(203)] }, true],
  ['chest5Empty', 5, 'placeholder_armor', { upgradeLevel: 3, gemSocketCount: 5, gems: nulls(5) }, true],
  ['shieldNoMods', 5, 'shield', undefined, true],
  ['gloves2', 5, 'placeholder_gloves', { upgradeLevel: 0, gemSocketCount: 2, gems: nulls(2) }, true],
  ['helmet1', 5, 'placeholder_helmet', { upgradeLevel: 3, gemSocketCount: 1, gems: [g(131)] }, true],
  ['boots2', 5, 'placeholder_boots', { upgradeLevel: 0, gemSocketCount: 2, gems: [g(141), g(142)] }, true],
  ['weapon0', 5, 'arming_sword', { gemSocketCount: 0, gems: [] }, true],
  ['v4armor', 4, 'placeholder_armor', { upgradeLevel: 2 }, true],
  ['v4weapon2', 4, 'arming_sword', { gemSocketCount: 2, gems: [g(151), null] }, true],
  // max + 1 at schema 5
  ['weapon5', 5, 'arming_sword', { gemSocketCount: 5, gems: nulls(5) }, false],
  ['shield5', 5, 'shield', { gemSocketCount: 5, gems: nulls(5) }, false],
  ['chest6', 5, 'placeholder_armor', { upgradeLevel: 0, gemSocketCount: 6, gems: nulls(6) }, false],
  ['gloves3', 5, 'placeholder_gloves', { upgradeLevel: 0, gemSocketCount: 3, gems: nulls(3) }, false],
  ['helmet2', 5, 'placeholder_helmet', { upgradeLevel: 0, gemSocketCount: 2, gems: nulls(2) }, false],
  ['boots3', 5, 'placeholder_boots', { upgradeLevel: 0, gemSocketCount: 3, gems: nulls(3) }, false],
  // invalid: the canonical form of a piece with no sockets omits both fields
  ['armorCount0', 5, 'placeholder_armor', { upgradeLevel: 0, gemSocketCount: 0, gems: [] }, false],
  ['helmetCount0', 5, 'placeholder_helmet', { upgradeLevel: 1, gemSocketCount: 0, gems: [] }, false],
  ['glovesCount0', 5, 'placeholder_gloves', { upgradeLevel: 0, gemSocketCount: 0, gems: [] }, false],
  ['bootsCount0', 5, 'placeholder_boots', { upgradeLevel: 0, gemSocketCount: 0, gems: [] }, false],
  ['armorCount0Only', 5, 'placeholder_armor', { upgradeLevel: 0, gemSocketCount: 0 }, false],
  ['armorCount0Gems', 5, 'placeholder_armor', { upgradeLevel: 0, gemSocketCount: 0, gems: [null] }, false],
  ['armorGemsNull', 5, 'placeholder_armor', { upgradeLevel: 0, gems: null }, false],
  ['armorGemsEmpty', 5, 'placeholder_armor', { upgradeLevel: 0, gems: [] }, false],
  ['shieldCount0', 5, 'shield', { gemSocketCount: 0, gems: [] }, false],
  // invalid: either socket field without the other, bad shapes, and the pre-5 contract
  ['armorCountNoGems', 5, 'placeholder_armor', { upgradeLevel: 0, gemSocketCount: 1 }, false],
  ['armorGemsNoCount', 5, 'placeholder_armor', { upgradeLevel: 0, gems: [null] }, false],
  ['shieldWithLevel', 5, 'shield', { upgradeLevel: 0, gemSocketCount: 1, gems: [null] }, false],
  ['armorNoLevelSockets', 5, 'placeholder_armor', { gemSocketCount: 1, gems: [null] }, false],
  ['countMismatch', 5, 'placeholder_armor', { upgradeLevel: 0, gemSocketCount: 2, gems: [null] }, false],
  ['weaponShapeOnArmor', 5, 'placeholder_armor', { gemSocketCount: 1, gems: [null], primary: { attribute: 'strength', grade: 'E' } }, false],
  ['armorSocketsV4', 4, 'placeholder_armor', { upgradeLevel: 0, gemSocketCount: 1, gems: [null] }, false],
  ['weapon3V4', 4, 'arming_sword', { gemSocketCount: 3, gems: nulls(3) }, false],
  ['shieldSocketsV4', 4, 'shield', { gemSocketCount: 1, gems: [null] }, false]
];

const inventoryOf = (schema, lootId, modifiers) => ({
  inventorySchemaVersion: schema, currency: 0,
  stash: [{ slot: 0, lootId, amount: 1, instance: { instanceId: id(1), ...(modifiers === undefined ? {} : { modifiers }) } }],
  loadout: [], preparedEquipment: {}, pendingReservation: null
});
const entries = () => TABLE.map(([name, schema, lootId, modifiers, expected]) => ({ name, schema, lootId, expected, inventory: inventoryOf(schema, lootId, modifiers) }));

for (const [name, schema, lootId, modifiers, expected] of TABLE) {
  test(`wire contract ${name}: schema ${schema} ${lootId} is ${expected ? 'valid' : 'invalid'}`, () => {
    assert.equal(validInventory(inventoryOf(schema, lootId, modifiers)), expected);
  });
}

test('the published fixture is exactly this table (the Unity test loads the same documents)', () => {
  // Maintainers regenerate the fixture with: WRITE_SOCKET_WIRE_FIXTURE=1 node --require ./tests/setup.js --test tests/item.instances.wire.contract.test.js
  if (process.env.WRITE_SOCKET_WIRE_FIXTURE === '1') {
    fs.mkdirSync(path.dirname(FIXTURE), { recursive: true });
    fs.writeFileSync(FIXTURE, `${JSON.stringify(entries(), null, 2)}
`);
  }
  const published = JSON.parse(fs.readFileSync(FIXTURE, 'utf8'));
  assert.deepEqual(published, JSON.parse(JSON.stringify(entries())), 'regenerate tests/fixtures/socket-wire-contract.json from the table');
  assert.equal(new Set(published.map(entry => entry.name)).size, published.length, 'names are unique');
  for (const entry of published) assert.equal(validInventory(entry.inventory), entry.expected, entry.name);
});
