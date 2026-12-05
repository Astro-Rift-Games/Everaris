'use strict';
// TASK-350 S1 (Doc 25 section 4, Contract): a conventional Perfect gem that comes out of a Raid receives its instance (Origin dungeon)
// at the extraction commit and, there, a 10% chance of a secondary effect (8% conventional, 2% special, uniform among the eligible
// effects, never the primary). The roll is part of the commit that stores the instance, so a replay returns the stored result and never
// rolls again. Gems the player took into the Raid (a reserved equivalent) keep their reserved Origin and never roll; elemental Perfects
// and every other size never roll. Both mint paths are covered: the unified commit and the direct commit.
const test = require('node:test');
const assert = require('node:assert/strict');
const mongoose = require('mongoose');
const Character = require('../src/models/Character');
const Result = require('../src/models/AuthoritativeExtractionResult');
const EconomyTelemetryEvent = require('../src/models/EconomyTelemetryEvent');
const Inventory = require('../src/services/InventoryService');
const Extraction = require('../src/services/ExtractionCommitService');
const { rollSecondary, rollLootSecondary } = require('../src/services/GemOperations');
const { LOOT_SECONDARY_CHANCE } = require('../src/config/gemRewards');
const { SECONDARY_CHANCE } = require('../src/config/gemFusion');
const { GEM_FAMILIES } = require('../src/config/shopCatalog');
const { validInventory } = require('../src/services/ItemInstances');
const { EQUIPMENT_SLOTS } = require('../src/config/equipmentSlots');

const id = n => n.toString(16).padStart(24, '0');
const accountId = new mongoose.Types.ObjectId().toString();
const emptyEquipment = () => Object.fromEntries(EQUIPMENT_SLOTS.map(slot => [slot, null]));
const PERFECT = 'GEM_SWIFTNESS_PERFECT';
const mods = gems => ({ primary: { attribute: 'strength', grade: 'E' }, gemSocketCount: gems.length, gems });
const reservedGem = (slot, n, lootId, origin, extra = {}) => ({ slot, lootId, amount: 1, instance: { instanceId: id(n), origin, ...extra } });
// A scripted source of randomness: drawing past the script is a failure, so an unexpected roll cannot go unnoticed.
function script(...values) {
  let index = 0;
  const rng = () => { if (index >= values.length) throw new Error('unexpected random draw'); return values[index++]; };
  rng.drawn = () => index;
  return rng;
}
const pick = (index, count) => (index + 0.5) / count;
const NONE = 0.5; const CONVENTIONAL = 0.01; const SPECIAL = 0.09;

test('the loot secondary chance is 8% conventional and 2% special, and the fusion chance is untouched', () => {
  assert.deepEqual({ ...LOOT_SECONDARY_CHANCE }, { conventional: 0.08, special: 0.02 });
  assert.deepEqual({ ...SECONDARY_CHANCE }, { conventional: 0.12, special: 0.03 });
  // The fusion roll keeps its 12% / 3% by default; the loot table shifts the same helper to 8% / 2%.
  assert.equal(rollSecondary('SWIFTNESS', script(0.11, pick(0, 8))), 'FORTITUDE');
  assert.equal(rollSecondary('SWIFTNESS', script(0.13, pick(0, 3))), 'STABILITY');
  assert.equal(rollSecondary('SWIFTNESS', script(0.16)), undefined);
  assert.equal(rollLootSecondary('SWIFTNESS', script(0.11)), undefined);
  assert.equal(rollLootSecondary('SWIFTNESS', script(0.0799999, pick(0, 8))), 'FORTITUDE');
  assert.equal(rollLootSecondary('SWIFTNESS', script(0.08, pick(0, 3))), 'STABILITY');
  assert.equal(rollLootSecondary('SWIFTNESS', script(0.0999999, pick(2, 3))), 'RECOVERY');
  assert.equal(rollLootSecondary('SWIFTNESS', script(0.1)), undefined);
});

test('over a uniform grid of rolls the proportions are 8% conventional, 2% special and 90% none; the effect is uniform and never the primary', () => {
  const total = 10000; const counts = { conventional: 0, special: 0, none: 0 };
  for (let index = 0; index < total; index++) {
    const roll = index / total; let draws = 0;
    const effect = rollLootSecondary('GUARDIAN', () => { draws++; return draws === 1 ? roll : 0; });
    if (effect === undefined) { counts.none++; assert.equal(draws, 1, 'a failed roll draws once'); continue; }
    counts[GEM_FAMILIES.special.includes(effect) ? 'special' : 'conventional']++;
    assert.equal(draws, 2, 'a successful roll draws the effect once');
    assert.notEqual(effect, 'GUARDIAN');
  }
  assert.deepEqual(counts, { conventional: 800, special: 200, none: 9000 });
  for (const primary of GEM_FAMILIES.conventional) {
    const conventional = []; const special = [];
    for (let index = 0; index < 8; index++) conventional.push(rollLootSecondary(primary, script(CONVENTIONAL, pick(index, 8))));
    for (let index = 0; index < 3; index++) special.push(rollLootSecondary(primary, script(SPECIAL, pick(index, 3))));
    assert.deepEqual(conventional, GEM_FAMILIES.conventional.filter(type => type !== primary), `${primary}: the 8 other conventional effects, uniformly`);
    assert.deepEqual(special, GEM_FAMILIES.special, `${primary}: the 3 special effects, uniformly`);
  }
});

test('the extraction commit rolls the loot secondary of a Raid Perfect and persists it with the instance', async t => {
  let stored, result, writes, claims, loseWrite;
  const originals = { find: Character.findOne, update: Character.findOneAndUpdate, result: Result.findOne, claim: Result.findOneAndUpdate, event: EconomyTelemetryEvent.create };
  t.after(() => {
    Character.findOne = originals.find; Character.findOneAndUpdate = originals.update; Result.findOne = originals.result;
    Result.findOneAndUpdate = originals.claim; EconomyTelemetryEvent.create = originals.event;
  });
  t.beforeEach(() => {
    writes = 0; claims = 0; loseWrite = false;
    stored = { _id: new mongoose.Types.ObjectId().toString(), accountId, name: 'Raider', revision: 4, level: 1, experience: 0,
      characterAttributes: { availablePoints: 0 }, appliedShopReceipts: [], appliedProgressionReceipts: [],
      inventory: { inventorySchemaVersion: 6, currency: 500, stash: [], loadout: [], preparedEquipment: emptyEquipment(), weeklyStock: {},
        pendingReservation: { reservationId: 'reserve', raidId: 'raid', items: [], preparedEquipment: emptyEquipment() },
        buyback: { sessionEpoch: 'town', entries: [] }, appliedExtractionReceipts: [] } };
    result = { _id: 'result', raidId: 'raid', accountId, items: [], experienceGranted: 0, consumed: false };
    EconomyTelemetryEvent.create = async () => {};
    Character.findOne = async () => structuredClone(stored);
    Character.findOneAndUpdate = async (filter, update) => {
      if (loseWrite || filter.revision !== stored.revision) return null;
      writes++;
      const get = path => path.split('.').reduce((object, key) => object[key], stored);
      const put = (path, value) => {
        const keys = path.split('.'); let object = stored;
        for (const key of keys.slice(0, -1)) object = object[key];
        object[keys.at(-1)] = structuredClone(value);
      };
      for (const [path, value] of Object.entries(update.$set || {})) put(path, value);
      for (const path of Object.keys(update.$unset || {})) put(path, null);
      for (const [path, amount] of Object.entries(update.$inc || {})) put(path, get(path) + amount);
      for (const [path, value] of Object.entries(update.$push || {})) {
        const values = (get(path) || []).concat(value.$each || [value]);
        put(path, value.$slice ? values.slice(value.$slice) : values);
      }
      return structuredClone(stored);
    };
    Result.findOne = async () => structuredClone(result);
    Result.findOneAndUpdate = async (filter, update) => { claims++; Object.assign(result, update.$set); return structuredClone(result); };
  });

  const unified = (rng, sequence = 1) => Extraction.commit(accountId, { raidId: 'raid', resultSequence: sequence }, { rng });
  const direct = (items, rng) => Inventory.commitExtraction(accountId, 'raid', 1, items, { rng });
  const secondaries = loadout => loadout.map(entry => entry.instance?.secondaryEffect);

  await t.test('three Raid Perfects roll independently: none, conventional (8%), special (2%), each stored with its own instance', async () => {
    result.items = [{ lootId: PERFECT, amount: 3 }];
    const rng = script(NONE, CONVENTIONAL, pick(1, 8), SPECIAL, pick(1, 3));
    const committed = await unified(rng);
    assert.equal(committed.alreadySecured, false); assert.equal(writes, 1); assert.equal(rng.drawn(), 5);
    assert.deepEqual(committed.loadout.map(entry => entry.lootId), [PERFECT, PERFECT, PERFECT]);
    assert.deepEqual(secondaries(committed.loadout), [undefined, 'PHYSICAL_PROTECTION', 'HEALING']);
    for (const entry of committed.loadout) {
      assert.equal(entry.instance.origin, 'dungeon'); assert.equal(entry.amount, 1);
      assert.match(entry.instance.instanceId, /^[a-f0-9]{24}$/);
      assert.notEqual(entry.instance.secondaryEffect, 'SWIFTNESS', 'never its primary');
    }
    assert.equal(new Set(committed.loadout.map(entry => entry.instance.instanceId)).size, 3);
    assert.deepEqual(stored.inventory.loadout, committed.loadout, 'the stored loadout is exactly what was returned');
    assert.ok(validInventory(stored.inventory));
  });

  await t.test('a replayed commit returns the stored result and never rolls again', async () => {
    result.items = [{ lootId: PERFECT, amount: 2 }];
    const committed = await unified(script(CONVENTIONAL, pick(0, 8), NONE));
    assert.deepEqual(secondaries(committed.loadout), ['FORTITUDE', undefined]);
    const noRoll = script();
    const replay = await unified(noRoll);
    assert.deepEqual(replay, { ...committed, alreadySecured: true }); assert.equal(noRoll.drawn(), 0);
    assert.equal(writes, 1); assert.equal(claims, 1);
    assert.deepEqual(secondaries(stored.inventory.loadout), ['FORTITUDE', undefined], 'the stored secondary is unchanged');
    // The result is consumed: even a replay through a freshly published copy of it cannot re-roll.
    result.consumed = false;
    assert.equal((await unified(noRoll)).alreadySecured, true); assert.equal(writes, 1);
  });

  await t.test('a commit that loses its write persists nothing and releases the claim, so no roll was ever stored', async () => {
    result.items = [{ lootId: PERFECT, amount: 1 }];
    loseWrite = true;
    await assert.rejects(() => unified(script(CONVENTIONAL, pick(0, 8))), { errorCode: 'REVISION_CONFLICT' });
    assert.deepEqual(stored.inventory.loadout, []); assert.equal(writes, 0); assert.equal(result.consumed, false);
    loseWrite = false;
    const retried = await unified(script(NONE));
    assert.deepEqual(secondaries(retried.loadout), [undefined]); assert.equal(writes, 1);
  });

  await t.test('a Perfect the player took into the Raid keeps its reserved Origin and never rolls, even when its Origin is dungeon', async () => {
    stored.inventory.pendingReservation.items = [reservedGem(0, 21, PERFECT, 'dungeon'), reservedGem(1, 22, 'GEM_ENERGY_PERFECT', 'town')];
    result.items = [{ lootId: PERFECT, amount: 1 }, { lootId: 'GEM_ENERGY_PERFECT', amount: 1 }];
    const rng = script();
    const committed = await unified(rng);
    assert.equal(rng.drawn(), 0, 'a reserved gem is never rolled');
    assert.deepEqual(committed.loadout.map(entry => [entry.lootId, entry.instance.origin, entry.instance.secondaryEffect]),
      [[PERFECT, 'dungeon', undefined], ['GEM_ENERGY_PERFECT', 'town', undefined]]);
  });

  await t.test('one reserved Perfect and two returning: the matched unit is untouched, the extra unit is Raid loot and rolls once', async () => {
    stored.inventory.pendingReservation.items = [reservedGem(0, 21, PERFECT, 'dungeon')];
    result.items = [{ lootId: PERFECT, amount: 2 }];
    const rng = script(SPECIAL, pick(2, 3));
    const committed = await unified(rng);
    assert.equal(rng.drawn(), 2);
    assert.deepEqual(secondaries(committed.loadout), [undefined, 'RECOVERY']);
  });

  await t.test('elemental Perfects, special gems and every smaller size never roll, whatever the randomness', async () => {
    result.items = ['GEM_FIRE_PERFECT', 'GEM_TOXIC_PERFECT', 'GEM_HEALING_GEM', PERFECT.replace('PERFECT', 'GEM'), PERFECT.replace('PERFECT', 'SHARD'), PERFECT.replace('PERFECT', 'FRAGMENT')]
      .map(lootId => ({ lootId, amount: 1 }));
    const rng = script();
    const committed = await unified(rng);
    assert.equal(rng.drawn(), 0);
    assert.equal(committed.loadout.length, 6);
    for (const entry of committed.loadout) { assert.equal(entry.instance.origin, 'dungeon'); assert.equal(Object.hasOwn(entry.instance, 'secondaryEffect'), false, entry.lootId); }
  });

  await t.test('a Perfect socketed into a piece that returns from the Raid follows the same rule: reserved is untouched, new rolls', async () => {
    result.items = [{ lootId: 'arming_sword', amount: 1, modifiers: mods([PERFECT, null]) }];
    result.preparedEquipment = { weaponSlot1: { lootId: 'arming_sword', modifiers: mods([PERFECT, null]) } };
    const rng = script(CONVENTIONAL, pick(3, 8), NONE);
    const committed = await unified(rng);
    assert.equal(rng.drawn(), 3);
    const loose = committed.loadout[0].instance.modifiers.gems[0];
    const equipped = stored.inventory.preparedEquipment.weaponSlot1.instance.modifiers.gems[0];
    assert.deepEqual([loose.origin, loose.secondaryEffect], ['dungeon', 'GUARDIAN']);
    assert.deepEqual([equipped.origin, equipped.secondaryEffect], ['dungeon', undefined]);
    assert.ok(validInventory(stored.inventory));
  });

  await t.test('a reserved socketed Perfect keeps its reserved Origin and rolls nothing', async () => {
    stored.inventory.pendingReservation.preparedEquipment = { ...emptyEquipment(),
      weaponSlot1: { lootId: 'arming_sword', instance: { instanceId: id(30), modifiers: mods([{ instanceId: id(31), lootId: PERFECT, origin: 'dungeon' }, null]) } } };
    result.items = [];
    result.preparedEquipment = { weaponSlot1: { lootId: 'arming_sword', modifiers: mods([PERFECT, null]) } };
    const rng = script();
    await unified(rng);
    assert.equal(rng.drawn(), 0);
    const gem = stored.inventory.preparedEquipment.weaponSlot1.instance.modifiers.gems[0];
    assert.deepEqual([gem.origin, gem.secondaryEffect], ['dungeon', undefined]);
  });

  await t.test('the direct extraction commit applies the same rule, persists the roll and replays read-only', async () => {
    const items = [{ lootId: PERFECT, amount: 2 }, { lootId: 'RES_WITHERED_BONE', amount: 2 }];
    const rng = script(SPECIAL, pick(0, 3), NONE);
    const committed = await direct(items, rng);
    assert.equal(committed.alreadySecured, false); assert.equal(writes, 1); assert.equal(rng.drawn(), 3);
    assert.deepEqual(secondaries(committed.loadout.slice(0, 2)), ['STABILITY', undefined]);
    assert.deepEqual(committed.loadout[2], { slot: 2, lootId: 'RES_WITHERED_BONE', amount: 2 });
    assert.deepEqual(secondaries(stored.inventory.loadout.slice(0, 2)), ['STABILITY', undefined]);
    const noRoll = script();
    const replay = await direct(items, noRoll);
    assert.equal(replay.alreadySecured, true); assert.equal(noRoll.drawn(), 0); assert.equal(writes, 1);
    assert.deepEqual(secondaries(replay.loadout.slice(0, 2)), ['STABILITY', undefined]);
  });

  await t.test('the production randomness is the system generator: a Raid Perfect always comes back as a legal instance', async () => {
    for (let round = 0; round < 25; round++) {
      stored.inventory.loadout = []; stored.inventory.appliedExtractionReceipts = [];
      stored.inventory.pendingReservation = { reservationId: `reserve-${round}`, raidId: 'raid', items: [], preparedEquipment: emptyEquipment() };
      result = { _id: 'result', raidId: 'raid', accountId, items: [{ lootId: PERFECT, amount: 1 }], experienceGranted: 0, consumed: false };
      const committed = await Extraction.commit(accountId, { raidId: 'raid', resultSequence: 1 });
      const effect = committed.loadout[0].instance.secondaryEffect;
      assert.ok(effect === undefined || (effect !== 'SWIFTNESS' && [...GEM_FAMILIES.conventional, ...GEM_FAMILIES.special].includes(effect)));
      assert.ok(validInventory(stored.inventory));
    }
  });
});
