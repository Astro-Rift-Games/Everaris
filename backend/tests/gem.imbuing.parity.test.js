'use strict';

// TASK-348 / TASK-363: the Unity imbuing rules mirror the backend imbuing config (Doc 25 sections 10 and 13): fixed 350 Gold, fixed 180 ObjectValue,
// 15% resistance per defensive piece, the resistance cap, the affinity multipliers and the schema. A weapon imbuing has no damage percent (TASK-367).
// There are no imbuing levels. The Unity side (GemImbuingRules.cs) is updated by TASK-363 T2: until it lands the constants below are missing there and this fails.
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

test('the backend values are the Doc 25 fixed ones', () => {
  assert.equal(imbuing.IMBUE_GOLD_COST, 350);
  assert.equal(imbuing.IMBUE_OBJECT_VALUE, 180);
  assert.equal(imbuing.DEFENSIVE_IMBUE_RESISTANCE, 0.15);
  assert.equal('WEAPON_IMBUE_DAMAGE_PERCENT' in imbuing, false, 'a weapon imbuing adds no damage percent (TASK-367)');
  assert.equal(imbuing.ELEMENTAL_RESISTANCE_CAP, 0.75);
  assert.equal(imbuing.IMBUE_SCHEMA, 6);
});

test('Gold per imbuing, application or replacement, matches the backend constant', () => {
  assert.equal(intConstant('ImbueGoldCost'), imbuing.IMBUE_GOLD_COST);
});

test('the ObjectValue of an imbuing matches the backend constant (provisional weight, FIX-165)', () => {
  assert.equal(intConstant('ImbueObjectValue'), imbuing.IMBUE_OBJECT_VALUE);
});

test('the resistance of one imbued defensive piece matches the backend constant', () => {
  assert.equal(floatConstant('DefensiveImbueResistance'), imbuing.DEFENSIVE_IMBUE_RESISTANCE);
});

test('neither side has a weapon imbuing damage percent: the element is assigned to the whole hit (TASK-367)', () => {
  assert.equal('WEAPON_IMBUE_DAMAGE_PERCENT' in imbuing, false);
  assert.doesNotMatch(source, /WeaponImbueDamagePercent/);
});

test('the resistance cap and the PvE affinity multipliers match the backend config', () => {
  assert.equal(floatConstant('ElementalResistanceCap'), imbuing.ELEMENTAL_RESISTANCE_CAP);
  assert.deepEqual({
    vulnerable: floatConstant('VulnerableAffinityMultiplier'),
    normal: floatConstant('NormalAffinityMultiplier'),
    resistant: floatConstant('ResistantAffinityMultiplier'),
    immune: floatConstant('ImmuneAffinityMultiplier')
  }, { ...imbuing.AFFINITY_MULTIPLIER });
});

test('the imbuing schema version matches the backend schema constant', () => {
  assert.equal(intConstant('ImbueSchemaVersion'), IMBUE_SCHEMA);
  assert.equal(intConstant('ImbueSchemaVersion'), imbuing.IMBUE_SCHEMA);
});

test('Unity keeps no imbuing level table: the per-size constants and level lookups are gone', () => {
  for (const name of ['FragmentImbueGoldCost', 'ShardImbueGoldCost', 'GemImbueGoldCost', 'PerfectImbueGoldCost', 'FragmentImbuePercent', 'GemImbuePercent',
    'FragmentImbueObjectValue', 'GemImbueObjectValue', 'PerfectImbueObjectValue']) {
    assert.equal(new RegExp(`public const \\w+ ${name}\\b`).test(source), false, `${name} must not exist: there are no imbuing levels`);
  }
  assert.equal(/GetLevel\(|GetPercentForLevel|GetGoldCostForLevel|GetObjectValueForLevel/.test(source), false, 'no level lookups remain');
});
