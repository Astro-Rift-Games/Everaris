'use strict';

// TASK-347: the Unity gem fusion rules mirror the backend fusion config (Doc 25 section 5).
// Parses GemFusionRules.cs (plain `public const T Name = value;` declarations) and checks them against config/gemFusion.js.
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const fusion = require('../src/config/gemFusion');

const equipmentDir = path.resolve(__dirname, '../../Project Grimhold/Assets/Scripts/Player/Equipment');
const source = fs.readFileSync(path.join(equipmentDir, 'GemFusionRules.cs'), 'utf8');

// Value of `public const <type> <name> = <literal>;`; the declaration must exist exactly once.
function constant(type, name) {
  const matches = [...source.matchAll(new RegExp(`public const ${type} ${name} = ([^;]+);`, 'g'))];
  assert.equal(matches.length, 1, `GemFusionRules.cs must declare exactly one "public const ${type} ${name}"`);
  return matches[0][1].trim();
}
const intConstant = name => Number(constant('int', name));
const floatConstant = name => Number(constant('float', name).replace(/f$/i, ''));

test('Gold per fusion matches the backend table by input size', () => {
  assert.deepEqual({
    FRAGMENT: intConstant('FragmentFusionGoldCost'),
    SHARD: intConstant('ShardFusionGoldCost'),
    GEM: intConstant('GemFusionGoldCost')
  }, { ...fusion.FUSION_GOLD_COST });
});

test('spontaneous secondary chances of a fused Perfect match the backend config', () => {
  assert.deepEqual({
    conventional: floatConstant('ConventionalSecondaryChance'),
    special: floatConstant('SpecialSecondaryChance')
  }, { ...fusion.SECONDARY_CHANCE });
});

test('the directed secondary stays disabled on both sides', () => {
  assert.equal(constant('bool', 'DirectedSecondaryEnabled'), String(fusion.DIRECTED_SECONDARY_ENABLED));
  assert.equal(fusion.DIRECTED_SECONDARY_ENABLED, false);
});

test('the fusion ladder consumes exactly three gems and ends at Perfect', () => {
  assert.equal(intConstant('GemsRequired'), 3);
  assert.deepEqual(['FRAGMENT', 'SHARD', 'GEM'].map(fusion.nextGemSize), ['SHARD', 'GEM', 'PERFECT']);
  assert.equal(fusion.nextGemSize('PERFECT'), null);
});
