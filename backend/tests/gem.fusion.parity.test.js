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

// TASK-362 S2: elemental and special gems have one size and never fuse. Both sides refuse them with the same rejection: Unity's
// Reason.MaxSize is the backend's 409 GEM_FUSION_MAX_SIZE, decided before any cost or output is derived.
test('elemental and special gems are refused on both sides as the max-size rejection, and the conventional ladder is untouched', () => {
  const guard = source.match(/family == GemFamily\.Elemental \|\| family == GemFamily\.Special[\s\S]*?return new Preview\(Reason\.MaxSize\);/);
  assert.ok(guard, 'GemFusionRules.Evaluate must reject the Elemental and Special families as Reason.MaxSize');
  assert.match(source, /public enum Reason[\s\S]*?\bMaxSize\b/);

  const { planFusion } = require('../src/services/GemOperations');
  const { GEM_CATALOG } = require('../src/config/shopCatalog');
  const entries = lootId => [1, 2, 3].map(n => ({ lootId, instance: { instanceId: n.toString(16).padStart(24, '0'), origin: 'dungeon' } }));
  for (const [lootId, gem] of Object.entries(GEM_CATALOG)) {
    if (gem.family === 'conventional' && gem.size !== 'PERFECT') {
      assert.equal(planFusion(entries(lootId), () => 0.5).gold, fusion.FUSION_GOLD_COST[gem.size], `${lootId} still fuses at its cost`);
      continue;
    }
    assert.throws(() => planFusion(entries(lootId)), { statusCode: 409, errorCode: 'GEM_FUSION_MAX_SIZE' }, lootId);
  }
});
