'use strict';
// TASK-350 S3 (Doc 25 section 4.1): the pure rule that resolves a mission or event reward specification into gem instances. A reward
// is a fixed gem (loot id) or a random gem by family and size (type uniform inside the family); its secondary effect is absent,
// guaranteed specific or random by category, and valid only where a secondary is allowed (a conventional Perfect, never equal to its
// primary). The caller gives the Origin (Town for a reward delivered in Town, Dungeon for an event inside an expedition) and the
// randomness. The rule is not called from the mission Claim in this task, so nothing here touches Gold, the loadout or a route.
const test = require('node:test');
const assert = require('node:assert/strict');
const { resolveGemReward, validateGemRewardSpec } = require('../src/services/GemRewards');
const { GEM_FAMILIES, GEM_CATALOG } = require('../src/config/shopCatalog');
const { validGemInstance, validItem } = require('../src/services/ItemInstances');

const sequence = (...values) => { let index = 0; return () => { if (index >= values.length) throw new Error('rng exhausted'); return values[index++]; }; };
// A value that selects slot `index` of `count` uniform choices.
const pick = (index, count) => (index + 0.5) / count;
const lootIds = entries => entries.map(entry => entry.lootId);
const invalid = (spec, options = { origin: 'town', rng: () => 0 }) => assert.throws(() => resolveGemReward(spec, options),
  error => error.statusCode === 400 && error.errorCode === 'INVALID_GEM_REWARD' && typeof error.message === 'string' && error.message.length > 0, JSON.stringify(spec));

test('a fixed gem resolves to one individual instance with the Origin the caller gives', () => {
  for (const origin of ['town', 'dungeon']) {
    const entries = resolveGemReward({ lootId: 'GEM_FIRE_SHARD' }, { origin });
    assert.equal(entries.length, 1);
    const [entry] = entries;
    assert.deepEqual(Object.keys(entry).sort(), ['amount', 'instance', 'lootId']);
    assert.equal(entry.lootId, 'GEM_FIRE_SHARD'); assert.equal(entry.amount, 1);
    assert.deepEqual(Object.keys(entry.instance).sort(), ['instanceId', 'origin']);
    assert.equal(entry.instance.origin, origin); assert.match(entry.instance.instanceId, /^[a-f0-9]{24}$/);
    assert.equal(validGemInstance(entry.lootId, entry.instance), true);
    assert.equal(validItem({ ...entry, slot: 0 }, true, 6), true, 'it is a legal loadout entry');
  }
});

test('an amount issues that many independent units, each with its own id', () => {
  const entries = resolveGemReward({ lootId: 'GEM_MANA_FRAGMENT', amount: 3 }, { origin: 'town' });
  assert.equal(entries.length, 3);
  assert.equal(new Set(entries.map(entry => entry.instance.instanceId)).size, 3);
  assert.ok(entries.every(entry => entry.lootId === 'GEM_MANA_FRAGMENT' && entry.amount === 1));
  assert.equal(resolveGemReward({ lootId: 'GEM_MANA_FRAGMENT', amount: 1 }, { origin: 'town' }).length, 1);
});

test('a random gem is a type chosen uniformly inside the family at the requested size', () => {
  for (const [family, size, count] of [['conventional', 'SHARD', 9], ['elemental', 'FRAGMENT', 4], ['special', 'GEM', 3], ['conventional', 'PERFECT', 9], ['elemental', 'GEM', 4]]) {
    const seen = [];
    for (let index = 0; index < count; index++) {
      const [entry] = resolveGemReward({ family, size }, { origin: 'town', rng: sequence(pick(index, count)) });
      assert.equal(GEM_CATALOG[entry.lootId].family, family); assert.equal(GEM_CATALOG[entry.lootId].size, size);
      seen.push(entry.lootId);
    }
    assert.deepEqual(seen, GEM_FAMILIES[family].map(type => `GEM_${type}_${size}`), `${family} ${size}: every type once, in catalog order`);
  }
  // The edges of the unit interval still land inside the family.
  assert.equal(resolveGemReward({ family: 'special', size: 'GEM' }, { origin: 'town', rng: () => 0 })[0].lootId, 'GEM_STABILITY_GEM');
  assert.equal(resolveGemReward({ family: 'special', size: 'GEM' }, { origin: 'town', rng: () => 0.9999999 })[0].lootId, 'GEM_RECOVERY_GEM');
});

test('each unit of one reward resolves its own type', () => {
  const entries = resolveGemReward({ family: 'elemental', size: 'SHARD', amount: 4 }, { origin: 'dungeon', rng: sequence(pick(0, 4), pick(1, 4), pick(2, 4), pick(3, 4)) });
  assert.deepEqual(lootIds(entries), ['GEM_FIRE_SHARD', 'GEM_ICE_SHARD', 'GEM_LIGHTNING_SHARD', 'GEM_TOXIC_SHARD']);
  assert.ok(entries.every(entry => entry.instance.origin === 'dungeon'));
});

test('secondary absent: no secondary effect, with the mode omitted or explicit none', () => {
  for (const spec of [{ lootId: 'GEM_SWIFTNESS_PERFECT' }, { lootId: 'GEM_SWIFTNESS_PERFECT', secondary: { mode: 'none' } }]) {
    const [entry] = resolveGemReward(spec, { origin: 'town', rng: () => 0 });
    assert.equal(Object.hasOwn(entry.instance, 'secondaryEffect'), false);
  }
});

test('secondary guaranteed specific: a conventional or special effect that is never the primary', () => {
  for (const effect of ['FORTITUDE', 'HEALING', 'STABILITY']) {
    const [entry] = resolveGemReward({ lootId: 'GEM_SWIFTNESS_PERFECT', secondary: { mode: 'fixed', effect } }, { origin: 'town', rng: () => 0 });
    assert.equal(entry.instance.secondaryEffect, effect); assert.equal(validGemInstance(entry.lootId, entry.instance), true);
  }
  // A random primary never takes the guaranteed effect: the type is drawn among the others.
  const types = new Set();
  for (let index = 0; index < 8; index++) {
    const [entry] = resolveGemReward({ family: 'conventional', size: 'PERFECT', secondary: { mode: 'fixed', effect: 'FOCUS' } }, { origin: 'town', rng: sequence(pick(index, 8)) });
    assert.equal(entry.instance.secondaryEffect, 'FOCUS'); assert.notEqual(entry.lootId, 'GEM_FOCUS_PERFECT');
    types.add(entry.lootId);
  }
  assert.equal(types.size, 8, 'the 8 remaining types are all reachable');
});

test('secondary random by category: uniform among the eligible effects, never the primary', () => {
  const conventional = GEM_FAMILIES.conventional.filter(type => type !== 'ENERGY');
  const seen = [];
  for (let index = 0; index < conventional.length; index++) {
    const [entry] = resolveGemReward({ lootId: 'GEM_ENERGY_PERFECT', secondary: { mode: 'random', category: 'conventional' } }, { origin: 'dungeon', rng: sequence(pick(index, conventional.length)) });
    seen.push(entry.instance.secondaryEffect);
    assert.equal(validGemInstance(entry.lootId, entry.instance), true);
  }
  assert.deepEqual(seen, conventional); assert.equal(seen.includes('ENERGY'), false);
  const special = [];
  for (let index = 0; index < 3; index++) {
    special.push(resolveGemReward({ lootId: 'GEM_ENERGY_PERFECT', secondary: { mode: 'random', category: 'special' } }, { origin: 'town', rng: sequence(pick(index, 3)) })[0].instance.secondaryEffect);
  }
  assert.deepEqual(special, GEM_FAMILIES.special);
  // A random gem and a random secondary draw in order: the type first, then the effect (the effect is never the drawn type).
  const [entry] = resolveGemReward({ family: 'conventional', size: 'PERFECT', secondary: { mode: 'random', category: 'conventional' } },
    { origin: 'town', rng: sequence(pick(0, 9), pick(0, 8)) });
  assert.equal(entry.lootId, 'GEM_SWIFTNESS_PERFECT'); assert.equal(entry.instance.secondaryEffect, 'FORTITUDE');
});

test('the Origin is exactly the one given and is required: Town for a Town delivery, Dungeon for an event inside an expedition', () => {
  assert.equal(resolveGemReward({ lootId: 'GEM_FIRE_GEM' }, { origin: 'town' })[0].instance.origin, 'town');
  assert.equal(resolveGemReward({ lootId: 'GEM_FIRE_GEM' }, { origin: 'dungeon' })[0].instance.origin, 'dungeon');
  for (const origin of [undefined, null, '', 'Town', 'raid', 3]) {
    assert.throws(() => resolveGemReward({ lootId: 'GEM_FIRE_GEM' }, { origin }), error => error.statusCode === 400 && error.errorCode === 'INVALID_GEM_REWARD', String(origin));
  }
  assert.throws(() => resolveGemReward({ lootId: 'GEM_FIRE_GEM' }), error => error.errorCode === 'INVALID_GEM_REWARD');
});

test('the same specification and the same randomness resolve to the same gems, and the specification is never changed', () => {
  const spec = Object.freeze({ family: 'conventional', size: 'PERFECT', amount: 2, secondary: Object.freeze({ mode: 'random', category: 'special' }) });
  const run = () => resolveGemReward(spec, { origin: 'town', rng: sequence(0.1, 0.6, 0.3, 0.8) }).map(entry => [entry.lootId, entry.instance.secondaryEffect]);
  assert.deepEqual(run(), run());
  assert.deepEqual(spec, { family: 'conventional', size: 'PERFECT', amount: 2, secondary: { mode: 'random', category: 'special' } });
  // The default randomness is the system generator: a legal gem every time.
  for (let index = 0; index < 20; index++) {
    const [entry] = resolveGemReward({ family: 'conventional', size: 'PERFECT', secondary: { mode: 'random', category: 'conventional' } }, { origin: 'dungeon' });
    assert.equal(validGemInstance(entry.lootId, entry.instance), true);
    assert.ok(GEM_FAMILIES.conventional.includes(entry.instance.secondaryEffect));
  }
});

test('invalid specifications are rejected before anything is issued', () => {
  const invalidSpecs = [
    undefined, null, 'GEM_FIRE_SHARD', [], 42, {},
    { lootId: 'GEM_NOPE_SHARD' }, { lootId: 'RES_RUNE_FRAGMENT' }, { lootId: 'arming_sword' }, { lootId: '' },
    { lootId: 'GEM_FIRE_SHARD', family: 'elemental', size: 'SHARD' }, { lootId: 'GEM_FIRE_SHARD', size: 'SHARD' },
    { family: 'elemental' }, { size: 'SHARD' }, { family: 'arcane', size: 'SHARD' }, { family: 'elemental', size: 'HUGE' },
    { family: 'special', size: 'SHARD' }, { family: 'special', size: 'PERFECT' },
    { lootId: 'GEM_FIRE_SHARD', extra: true }, { lootId: 'GEM_FIRE_SHARD', amount: 0 }, { lootId: 'GEM_FIRE_SHARD', amount: -1 },
    { lootId: 'GEM_FIRE_SHARD', amount: 1.5 }, { lootId: 'GEM_FIRE_SHARD', amount: '2' }, { lootId: 'GEM_FIRE_SHARD', amount: 31 },
    // A secondary only exists where it is allowed: a conventional Perfect.
    { lootId: 'GEM_SWIFTNESS_SHARD', secondary: { mode: 'fixed', effect: 'FORTITUDE' } },
    { lootId: 'GEM_SWIFTNESS_GEM', secondary: { mode: 'random', category: 'conventional' } },
    { lootId: 'GEM_HEALING_GEM', secondary: { mode: 'fixed', effect: 'FORTITUDE' } },
    { lootId: 'GEM_FIRE_PERFECT', secondary: { mode: 'fixed', effect: 'FORTITUDE' } },
    { family: 'elemental', size: 'PERFECT', secondary: { mode: 'random', category: 'conventional' } },
    { family: 'conventional', size: 'GEM', secondary: { mode: 'random', category: 'special' } },
    // The effect is never the primary and is a real effect.
    { lootId: 'GEM_FOCUS_PERFECT', secondary: { mode: 'fixed', effect: 'FOCUS' } },
    { lootId: 'GEM_FOCUS_PERFECT', secondary: { mode: 'fixed', effect: 'FIRE' } },
    { lootId: 'GEM_FOCUS_PERFECT', secondary: { mode: 'fixed', effect: 'NOPE' } },
    { lootId: 'GEM_FOCUS_PERFECT', secondary: { mode: 'fixed' } },
    { lootId: 'GEM_FOCUS_PERFECT', secondary: { mode: 'fixed', effect: 'HEALING', category: 'special' } },
    { lootId: 'GEM_FOCUS_PERFECT', secondary: { mode: 'random' } },
    { lootId: 'GEM_FOCUS_PERFECT', secondary: { mode: 'random', category: 'elemental' } },
    { lootId: 'GEM_FOCUS_PERFECT', secondary: { mode: 'random', category: 'special', effect: 'HEALING' } },
    { lootId: 'GEM_FOCUS_PERFECT', secondary: { mode: 'guaranteed', effect: 'HEALING' } },
    { lootId: 'GEM_FOCUS_PERFECT', secondary: { mode: 'none', effect: 'HEALING' } },
    { lootId: 'GEM_FOCUS_PERFECT', secondary: 'FORTITUDE' }, { lootId: 'GEM_FOCUS_PERFECT', secondary: null }
  ];
  for (const spec of invalidSpecs) {
    invalid(spec);
    assert.throws(() => validateGemRewardSpec(spec), error => error.errorCode === 'INVALID_GEM_REWARD', `validate: ${JSON.stringify(spec)}`);
  }
  // A valid spec validates on its own and a rejected one never consumed any randomness.
  assert.doesNotThrow(() => validateGemRewardSpec({ family: 'conventional', size: 'PERFECT', secondary: { mode: 'random', category: 'special' }, amount: 30 }));
  assert.throws(() => resolveGemReward({ lootId: 'GEM_FOCUS_PERFECT', secondary: { mode: 'fixed', effect: 'FOCUS' } }, { origin: 'town', rng: () => { throw new Error('rng consumed'); } }),
    error => error.errorCode === 'INVALID_GEM_REWARD');
});
