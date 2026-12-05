'use strict';

// TASK-348: the Unity imbuing rules mirror the backend imbuing config (Doc 25 section 10).
// Parses GemImbuingRules.cs (plain `public const T Name = value;` declarations) and checks them against config/gemImbuing.js.
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const imbuing = require('../src/config/gemImbuing');
const { IMBUE_SCHEMA } = require('../src/services/ItemInstances');

const equipmentDir = path.resolve(__dirname, '../../Project Grimhold/Assets/Scripts/Player/Equipment');
const source = fs.readFileSync(path.join(equipmentDir, 'GemImbuingRules.cs'), 'utf8');

// Value of `public const <type> <name> = <literal>;`; the declaration must exist exactly once.
function constant(type, name) {
  const matches = [...source.matchAll(new RegExp(`public const ${type} ${name} = ([^;]+);`, 'g'))];
  assert.equal(matches.length, 1, `GemImbuingRules.cs must declare exactly one "public const ${type} ${name}"`);
  return matches[0][1].trim();
}
const intConstant = name => Number(constant('int', name));
const floatConstant = name => Number(constant('float', name).replace(/f$/i, ''));
const bySize = (read, suffix) => ({
  FRAGMENT: read(`Fragment${suffix}`), SHARD: read(`Shard${suffix}`), GEM: read(`Gem${suffix}`), PERFECT: read(`Perfect${suffix}`)
});
const column = field => Object.fromEntries(Object.entries(imbuing.IMBUE_BY_GEM_SIZE).map(([size, row]) => [size, row[field]]));

test('Gold per imbuing matches the backend table by size of the consumed gem', () => {
  assert.deepEqual(bySize(intConstant, 'ImbueGoldCost'), column('gold'));
  assert.deepEqual(column('gold'), { FRAGMENT: 50, SHARD: 150, GEM: 350, PERFECT: 700 });
});

test('the elemental percentage of each size matches the backend table', () => {
  assert.deepEqual(bySize(floatConstant, 'ImbuePercent'), column('percent'));
  assert.deepEqual(column('percent'), { FRAGMENT: 0.05, SHARD: 0.09, GEM: 0.12, PERFECT: 0.14 });
});

test('the ObjectValue of each imbuing level matches the backend table (provisional weights, FIX-165)', () => {
  assert.deepEqual(bySize(intConstant, 'ImbueObjectValue'), column('objectValue'));
  assert.deepEqual(column('objectValue'), { FRAGMENT: 20, SHARD: 60, GEM: 180, PERFECT: 540 });
});

test('the resistance cap and the PvE affinity multipliers match the backend config', () => {
  assert.equal(floatConstant('ElementalResistanceCap'), imbuing.ELEMENTAL_RESISTANCE_CAP);
  assert.deepEqual({
    vulnerable: floatConstant('VulnerableAffinityMultiplier'),
    normal: floatConstant('NormalAffinityMultiplier'),
    resistant: floatConstant('ResistantAffinityMultiplier'),
    immune: floatConstant('ImmuneAffinityMultiplier')
  }, { ...imbuing.AFFINITY_MULTIPLIER });
  assert.equal(imbuing.ELEMENTAL_RESISTANCE_CAP, 0.75);
});

test('the imbuing schema version matches the backend schema constant', () => {
  assert.equal(intConstant('ImbueSchemaVersion'), IMBUE_SCHEMA);
  assert.equal(intConstant('ImbueSchemaVersion'), imbuing.IMBUE_SCHEMA);
  assert.equal(imbuing.IMBUE_SCHEMA, 6);
});

test('the levels rise by one per size, from Fragment (I) to Perfect (IV), by size of the consumed gem', () => {
  assert.deepEqual(Object.values(column('level')), [1, 2, 3, 4]);
});
