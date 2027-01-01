'use strict';
// TASK-347 S1/S2/S3/S4/S7 (Doc 25 sections 5 and 12): Arcanist gem fusion through InventoryService.fuseGems and its route.
// Three identical gems become one of the next size for Gold; the output is a brand-new town instance placed in the loadout.
const test = require('node:test');
const assert = require('node:assert/strict');
const mongoose = require('mongoose');
const Character = require('../src/models/Character');
const Inventory = require('../src/services/InventoryService');
const routes = require('../src/routes/inventory.routes');
const EconomyTelemetry = require('../src/services/EconomyTelemetry');
const { EQUIPMENT_SLOTS } = require('../src/config/equipmentSlots');
const { GEM_FAMILIES, GEM_CATALOG } = require('../src/config/shopCatalog');
const { COMPATIBLE_SECONDARIES } = require('./fixtures/gemSecondaries');
const { FUSION_GOLD_COST, SECONDARY_CHANCE, DIRECTED_SECONDARY_ENABLED, nextGemSize } = require('../src/config/gemFusion');
const { validInventory, INSTANCE_ID } = require('../src/services/ItemInstances');
const { secureRandom } = require('../src/services/GemOperations');

const id = n => n.toString(16).padStart(24, '0');
const accountId = new mongoose.Types.ObjectId().toString();
const emptyEquipment = () => Object.fromEntries(EQUIPMENT_SLOTS.map(slot => [slot, null]));
const gem = (slot, lootId, n, origin = 'dungeon', extra = {}) => ({ slot, lootId, amount: 1, instance: { instanceId: id(n), origin, ...extra } });
const swift = size => `GEM_SWIFTNESS_${size}`;
const input = (list, entry) => ({ list, slot: entry.slot, lootId: entry.lootId, instanceId: entry.instance.instanceId });
const fixed = value => () => value;
const sequence = values => { let at = 0; return () => values[Math.min(at++, values.length - 1)]; };

test('Arcanist gem fusion', async t => {
  let stored, writes, loseWrite, telemetry;
  const originals = { find: Character.findOne, update: Character.findOneAndUpdate, record: EconomyTelemetry.recordGemFusion };
  t.after(() => { Character.findOne = originals.find; Character.findOneAndUpdate = originals.update; EconomyTelemetry.recordGemFusion = originals.record; });
  t.beforeEach(() => {
    writes = 0; loseWrite = false; telemetry = [];
    // The unit tests have no database: the sink is observed instead of written.
    EconomyTelemetry.recordGemFusion = (character, details) => telemetry.push({ balanceAfter: character.inventory.currency, ...details });
    stored = { _id: new mongoose.Types.ObjectId().toString(), accountId, name: 'Fusion', revision: 4, level: 1, experience: 0,
      appliedShopReceipts: [], appliedProgressionReceipts: [],
      inventory: { inventorySchemaVersion: 5, currency: 500, stash: [], loadout: [], preparedEquipment: emptyEquipment(), weeklyStock: {},
        pendingReservation: null, buyback: { sessionEpoch: 'town', entries: [] }, appliedExtractionReceipts: [] } };
    Character.findOne = async () => structuredClone(stored);
    Character.findOneAndUpdate = async (filter, update) => {
      if (loseWrite || filter.revision !== stored.revision) return null;
      if ('inventory.pendingReservation' in filter && (stored.inventory.pendingReservation ?? null) !== filter['inventory.pendingReservation']) return null;
      writes++;
      for (const [path, value] of Object.entries(update.$set || {})) {
        const keys = path.split('.'); let object = stored;
        for (const key of keys.slice(0, -1)) object = object[key];
        object[keys.at(-1)] = structuredClone(value);
      }
      stored.revision += update.$inc.revision;
      if (update.$push) stored.appliedShopReceipts.push(structuredClone(update.$push.appliedShopReceipts.$each?.[0] ?? update.$push.appliedShopReceipts));
      return structuredClone(stored);
    };
  });

  const three = (lootId, first = 1) => [gem(0, lootId, first), gem(1, lootId, first + 1), gem(2, lootId, first + 2)];
  const place = (lootId, list = 'loadout') => { stored.inventory[list] = three(lootId); return stored.inventory[list].map(entry => input(list, entry)); };
  const body = (gems, extra = {}) => ({ transactionId: 'fuse-1', expectedRevision: 4, gems, ...extra });
  async function rejected(code, request, options, statusCode = 409) {
    const before = structuredClone(stored);
    await assert.rejects(() => Inventory.fuseGems(accountId, request, options), { statusCode, errorCode: code });
    assert.deepEqual(stored, before, `a rejected fusion (${code}) changes nothing`);
    assert.equal(writes, 0); assert.deepEqual(telemetry, [], 'a rejected fusion records no economy telemetry');
  }

  await t.test('config: Gold per input size, spontaneous secondary chances, directed secondary off, size ladder from the catalog', () => {
    assert.deepEqual({ ...FUSION_GOLD_COST }, { FRAGMENT: 50, SHARD: 150, GEM: 350 });
    assert.deepEqual({ ...SECONDARY_CHANCE }, { conventional: 0.12, special: 0.03 });
    assert.equal(DIRECTED_SECONDARY_ENABLED, false);
    assert.deepEqual(['FRAGMENT', 'SHARD', 'GEM', 'PERFECT'].map(nextGemSize), ['SHARD', 'GEM', 'PERFECT', null]);
    assert.equal(nextGemSize('HUGE'), null);
  });

  await t.test('the production roll source is a uniform [0, 1) number', () => {
    for (let i = 0; i < 50; i++) { const value = secureRandom(); assert.ok(value >= 0 && value < 1); }
  });

  await t.test('the Character receipt schema accepts each gem operation receipt type, so a later document save does not fail', () => {
    const receiptErrors = type => {
      const doc = new Character({ accountId, name: 'Receipts', appliedShopReceipts: [{ transactionId: 'receipt-1', type, intent: { operation: 'x' }, outcome: {}, totalAmount: 0 }] });
      return Object.keys(doc.validateSync()?.errors ?? {}).filter(path => path.startsWith('appliedShopReceipts'));
    };
    for (const type of ['fuse_gems', 'extract_gems', 'remove_gems']) assert.deepEqual(receiptErrors(type), [], type);
    assert.notDeepEqual(receiptErrors('unknown_gems'), [], 'the check is sensitive: an unknown receipt type is rejected');
    for (const type of ['buy', 'sell', 'buyback', 'ability_purchase', 'install_gem', 'trade', 'upgrade', 'respec', 'mission_claim', 'attribute_spend']) {
      assert.deepEqual(receiptErrors(type), [], `existing receipt type ${type} stays valid`);
    }
  });

  await t.test('the three routes are mounted on the inventory router as POST', () => {
    for (const path of ['/me/inventory/gems/fuse', '/me/inventory/gems/extract', '/me/inventory/gems/remove']) {
      assert.ok(routes.stack.some(layer => layer.route?.path === path && layer.route.methods.post), path);
    }
  });

  for (const [from, to, gold] of [['FRAGMENT', 'SHARD', 50], ['SHARD', 'GEM', 150], ['GEM', 'PERFECT', 350]]) {
    await t.test(`S1: 3 ${from} -> 1 ${to} for ${gold} Gold, inputs consumed, new town instance in the loadout, in one write`, async () => {
      const gems = place(swift(from));
      const response = await Inventory.fuseGems(accountId, body(gems), { rng: fixed(0.5) });
      const fused = response.fusedGem;
      assert.deepEqual(Object.keys(fused).sort(), ['instanceId', 'list', 'lootId', 'origin', 'slot']);
      assert.equal(fused.lootId, swift(to)); assert.equal(fused.list, 'loadout'); assert.equal(fused.origin, 'town');
      assert.match(fused.instanceId, INSTANCE_ID);
      assert.ok(![id(1), id(2), id(3)].includes(fused.instanceId), 'a new identity, never an input one');
      assert.equal(response.goldSpent, gold); assert.equal(response.currency, 500 - gold); assert.equal(stored.inventory.currency, 500 - gold);
      assert.deepEqual(response.loadout, [{ slot: 0, lootId: swift(to), amount: 1, instance: { instanceId: fused.instanceId, origin: 'town' } }]);
      assert.deepEqual(response.stash, []); assert.equal(response.revision, 5); assert.equal(response.alreadySecured, false);
      assert.deepEqual(stored.inventory.loadout, response.loadout);
      assert.equal(writes, 1); assert.equal(stored.revision, 5);
      assert.equal(stored.appliedShopReceipts.length, 1);
      assert.equal(stored.appliedShopReceipts[0].totalAmount, gold); assert.equal(stored.appliedShopReceipts[0].type, 'fuse_gems');
      assert.deepEqual(telemetry, [{ balanceAfter: 500 - gold, inputLootId: swift(from), outputLootId: swift(to), gold }], 'the Gold sink is recorded once');
      assert.deepEqual(stored.appliedShopReceipts[0].intent, { operation: 'fuse', gems });
      assert.ok(validInventory(stored.inventory), 'the stored document stays valid');
    });
  }

  await t.test('S7: inputs may come from the loadout and the stash; the output goes to the loadout, never to the stash', async () => {
    stored.inventory.stash = [gem(5, swift('SHARD'), 1), gem(6, swift('SHARD'), 2)];
    stored.inventory.loadout = [gem(3, swift('SHARD'), 3), { slot: 4, lootId: 'RES_WITHERED_BONE', amount: 2 }];
    const response = await Inventory.fuseGems(accountId, body([input('stash', stored.inventory.stash[0]), input('loadout', stored.inventory.loadout[0]),
      input('stash', stored.inventory.stash[1])]), { rng: fixed(0.5) });
    assert.deepEqual(response.stash, []);
    assert.equal(response.loadout.length, 2);
    assert.equal(response.fusedGem.slot, 0, 'the slot freed by the loadout input is the lowest free one');
    assert.equal(response.currency, 350);
  });

  await t.test('S7: every input in the stash and the loadout full is rejected; one input in the loadout frees the slot it needs', async () => {
    const fill = start => Array.from({ length: 30 - start }, (_, index) => ({ slot: start + index, lootId: 'RES_WITHERED_BONE', amount: 1 }));
    stored.inventory.stash = three(swift('FRAGMENT')); stored.inventory.loadout = fill(0);
    const fromStash = stored.inventory.stash.map(entry => input('stash', entry));
    await rejected('INVENTORY_FULL', body(fromStash), { rng: fixed(0.5) });
    stored.inventory.stash = [gem(0, swift('FRAGMENT'), 1), gem(1, swift('FRAGMENT'), 2)];
    stored.inventory.loadout = [gem(0, swift('FRAGMENT'), 3), ...fill(1)];
    const mixed = [input('stash', stored.inventory.stash[0]), input('stash', stored.inventory.stash[1]), input('loadout', stored.inventory.loadout[0])];
    const response = await Inventory.fuseGems(accountId, body(mixed), { rng: fixed(0.5) });
    assert.equal(response.fusedGem.slot, 0); assert.equal(response.loadout.length, 30);
  });

  await t.test('TASK-362 S2: elemental gems are never fused: an explicit rejection that charges nothing and changes nothing, whatever the Gold', async () => {
    const rng = () => { throw new Error('no roll expected'); };
    for (const type of GEM_FAMILIES.elemental) {
      for (const currency of [0, 5000]) {
        stored.inventory.currency = currency;
        stored.inventory.stash = [];
        // A bystander in the loadout proves the lists stay exactly as they were.
        stored.inventory.loadout = [...three(`GEM_${type}_GEM`), { slot: 5, lootId: 'RES_WITHERED_BONE', amount: 3 }];
        await rejected('GEM_FUSION_MAX_SIZE', body(stored.inventory.loadout.slice(0, 3).map(entry => input('loadout', entry))), { rng });
      }
    }
    stored.inventory.currency = 5000; stored.inventory.loadout = []; stored.inventory.stash = three('GEM_ICE_GEM');
    await rejected('GEM_FUSION_MAX_SIZE', body(stored.inventory.stash.map(entry => input('stash', entry))), { rng });
    assert.deepEqual(stored.appliedShopReceipts, [], 'no receipt is stored for a rejected fusion');
  });

  await t.test('S2: only a conventional Perfect rolls a secondary; Fragment, Shard and Gem outputs consume no roll', async () => {
    const rng = () => { throw new Error('no roll expected'); };
    for (const [size, n] of [['FRAGMENT', 0], ['SHARD', 1]]) {
      stored.inventory.loadout = three(swift(size)); stored.revision = 4 + n; stored.appliedShopReceipts = [];
      const response = await Inventory.fuseGems(accountId, body(stored.inventory.loadout.map(entry => input('loadout', entry)), { expectedRevision: 4 + n }), { rng });
      assert.equal(Object.hasOwn(response.fusedGem, 'secondaryEffect'), false);
    }
  });

  await t.test('S2: roll < 0.12 gives a conventional secondary (never the primary), 0.12 <= roll < 0.15 a special one, otherwise none', async () => {
    const outcome = async roll => {
      stored.inventory.loadout = three(swift('GEM')); stored.revision = 4; stored.appliedShopReceipts = []; stored.inventory.currency = 500;
      const response = await Inventory.fuseGems(accountId, body(stored.inventory.loadout.map(entry => input('loadout', entry))), { rng: fixed(roll) });
      assert.equal(response.fusedGem.lootId, swift('PERFECT'));
      assert.deepEqual(stored.inventory.loadout[0].instance.secondaryEffect, response.fusedGem.secondaryEffect);
      assert.ok(validInventory(stored.inventory), 'the stored Perfect with its secondary is a valid instance');
      return response.fusedGem.secondaryEffect;
    };
    const conventional = await outcome(0.05);
    assert.ok(GEM_FAMILIES.conventional.includes(conventional) && conventional !== 'SWIFTNESS', conventional);
    const lowest = await outcome(0);
    assert.ok(GEM_FAMILIES.conventional.includes(lowest) && lowest !== 'SWIFTNESS', 'the lowest roll is still a conventional secondary');
    assert.ok(GEM_FAMILIES.special.includes(await outcome(0.13)));
    assert.ok(GEM_FAMILIES.special.includes(await outcome(0.12)), '0.12 is outside the conventional band');
    assert.equal(await outcome(0.15), undefined);
    assert.equal(await outcome(0.5), undefined);
    assert.equal(await outcome(0.999), undefined);
  });

  await t.test('Doc 25 section 5: the secondary is uniform among the effects compatible with the primary and never repeats it', async () => {
    const picked = async (roll, pick) => {
      stored.inventory.loadout = three(swift('GEM')); stored.revision = 4; stored.appliedShopReceipts = []; stored.inventory.currency = 500;
      const request = body(stored.inventory.loadout.map(entry => input('loadout', entry)));
      return (await Inventory.fuseGems(accountId, request, { rng: sequence([roll, pick]) })).fusedGem.secondaryEffect;
    };
    const { conventional, special } = COMPATIBLE_SECONDARIES.SWIFTNESS;
    const seenConventional = [];
    for (let index = 0; index < conventional.length; index++) seenConventional.push(await picked(0.01, (index + 0.5) / conventional.length));
    assert.deepEqual(seenConventional, conventional, 'an offensive primary takes every utility effect and no defensive one');
    const seenSpecial = [];
    for (let index = 0; index < 3; index++) seenSpecial.push(await picked(0.13, (index + 0.5) / 3));
    assert.deepEqual([...new Set(seenSpecial)], special, 'the only special effect an offensive primary takes');
  });

  await t.test('S1: three gems of another conventional type keep that type; the secondary excludes it', async () => {
    stored.inventory.loadout = three('GEM_FOCUS_GEM');
    const response = await Inventory.fuseGems(accountId, body(stored.inventory.loadout.map(entry => input('loadout', entry))), { rng: sequence([0.01, 0]) });
    assert.equal(response.fusedGem.lootId, 'GEM_FOCUS_PERFECT');
    assert.notEqual(response.fusedGem.secondaryEffect, 'FOCUS');
  });

  await t.test('S1: the new gem inherits nothing: not the Origin, not a secondary, not an identity of the consumed gems', async () => {
    stored.inventory.loadout = [gem(0, swift('FRAGMENT'), 1, 'dungeon'), gem(1, swift('FRAGMENT'), 2, 'town'), gem(2, swift('FRAGMENT'), 3, 'dungeon')];
    const response = await Inventory.fuseGems(accountId, body(stored.inventory.loadout.map(entry => input('loadout', entry))), { rng: fixed(0.5) });
    assert.equal(response.fusedGem.origin, 'town');
    assert.deepEqual(Object.keys(stored.inventory.loadout[0].instance).sort(), ['instanceId', 'origin']);
  });

  await t.test('S7: replaying the transaction returns the stored outcome with the same gem and secondary, never re-rolls and never charges twice', async () => {
    stored.inventory.loadout = three(swift('GEM'));
    const request = body(stored.inventory.loadout.map(entry => input('loadout', entry)));
    const first = await Inventory.fuseGems(accountId, request, { rng: sequence([0.05, 0.3]) });
    assert.ok(first.fusedGem.secondaryEffect);
    const replay = await Inventory.fuseGems(accountId, request, { rng: fixed(0.5) });
    assert.deepEqual(replay, { ...first, alreadySecured: true });
    assert.equal(writes, 1); assert.equal(stored.inventory.currency, 150); assert.equal(stored.revision, 5);
    assert.equal(stored.appliedShopReceipts.length, 1);
    assert.equal(stored.inventory.loadout.length, 1);
    assert.equal(telemetry.length, 1, 'a replay records no second economy event');
  });

  await t.test('S7: a reused transaction id with another set of gems or another operation is TRANSACTION_ID_REUSED and changes nothing', async () => {
    stored.inventory.loadout = [...three(swift('GEM')), ...three(swift('GEM')).map((entry, index) => ({ ...entry, slot: 3 + index, instance: { ...entry.instance, instanceId: id(11 + index) } }))];
    const request = body(stored.inventory.loadout.slice(0, 3).map(entry => input('loadout', entry)));
    await Inventory.fuseGems(accountId, request, { rng: fixed(0.5) });
    const before = structuredClone(stored);
    const other = body(stored.inventory.loadout.slice(1, 4).map(entry => input('loadout', entry)));
    await assert.rejects(() => Inventory.fuseGems(accountId, other), { statusCode: 409, errorCode: 'TRANSACTION_ID_REUSED' });
    await assert.rejects(() => Inventory.fuseGems(accountId, { ...request, gems: [...request.gems].reverse() }), { errorCode: 'TRANSACTION_ID_REUSED' });
    await assert.rejects(() => Inventory.extractGems(accountId, { transactionId: 'fuse-1', expectedRevision: 5, pieceList: 'loadout', pieceSlot: 0, instanceId: id(1) }),
      { errorCode: 'TRANSACTION_ID_REUSED' });
    assert.deepEqual(stored, before); assert.equal(writes, 1);
  });

  await t.test('S1: with 2 or 4 gems, a duplicated instance or a malformed list the fusion is rejected without changes', async () => {
    const gems = place(swift('FRAGMENT'));
    await rejected('GEM_FUSION_INVALID_INPUT', body(gems.slice(0, 2)), undefined, 400);
    stored.inventory.loadout.push(gem(3, swift('FRAGMENT'), 4));
    await rejected('GEM_FUSION_INVALID_INPUT', body([...gems, input('loadout', stored.inventory.loadout[3])]), undefined, 400);
    await rejected('GEM_FUSION_INVALID_INPUT', body([gems[0], gems[1], { ...gems[1] }]), undefined, 400);
    await rejected('GEM_FUSION_INVALID_INPUT', body([]), undefined, 400);
    for (const bad of [undefined, null, 'gems', {}, [gems[0], gems[1], null], [gems[0], gems[1], { ...gems[2], list: 'preparedEquipment' }],
      [gems[0], gems[1], { ...gems[2], slot: -1 }], [gems[0], gems[1], { ...gems[2], instanceId: 'ABC' }], [gems[0], gems[1], { ...gems[2], lootId: '' }]]) {
      await rejected('VALIDATION_FAILED', body(bad), undefined, 400);
    }
  });

  await t.test('S1: different types or different sizes are GEM_FUSION_MISMATCH', async () => {
    stored.inventory.loadout = [gem(0, swift('FRAGMENT'), 1), gem(1, swift('FRAGMENT'), 2), gem(2, 'GEM_FOCUS_FRAGMENT', 3)];
    await rejected('GEM_FUSION_MISMATCH', body(stored.inventory.loadout.map(entry => input('loadout', entry))));
    stored.inventory.loadout = [gem(0, swift('FRAGMENT'), 1), gem(1, swift('FRAGMENT'), 2), gem(2, swift('SHARD'), 3)];
    await rejected('GEM_FUSION_MISMATCH', body(stored.inventory.loadout.map(entry => input('loadout', entry))));
  });

  await t.test('S4 + TASK-362 S2: Perfect inputs, elemental gems and special gems cannot be fused', async () => {
    for (const lootId of [swift('PERFECT'), 'GEM_FIRE_GEM', 'GEM_TOXIC_GEM', 'GEM_HEALING_GEM', 'GEM_STABILITY_GEM', 'GEM_RECOVERY_GEM']) {
      stored.inventory.loadout = three(lootId);
      await rejected('GEM_FUSION_MAX_SIZE', body(stored.inventory.loadout.map(entry => input('loadout', entry))));
    }
    assert.ok(Object.values(GEM_CATALOG).filter(entry => entry.family === 'special').every(entry => entry.size === 'GEM'));
  });

  await t.test('S1: entries that are not gems or are not where the request says are rejected', async () => {
    stored.inventory.loadout = [{ slot: 0, lootId: 'RES_WITHERED_BONE', amount: 1 }, ...three(swift('FRAGMENT')).slice(1)];
    const gems = [{ list: 'loadout', slot: 0, lootId: 'RES_WITHERED_BONE', instanceId: id(1) }, input('loadout', stored.inventory.loadout[1]), input('loadout', stored.inventory.loadout[2])];
    await rejected('GEM_FUSION_INVALID_INPUT', body(gems));
    const real = place(swift('FRAGMENT'));
    await rejected('GEM_NOT_AVAILABLE', body([real[0], real[1], { ...real[2], slot: 9 }]));
    await rejected('GEM_NOT_AVAILABLE', body([real[0], real[1], { ...real[2], list: 'stash' }]));
    await rejected('GEM_NOT_AVAILABLE', body([real[0], real[1], { ...real[2], instanceId: id(99) }]));
    await rejected('GEM_NOT_AVAILABLE', body([real[0], real[1], { ...real[2], lootId: swift('SHARD') }]));
  });

  await t.test('S7: not enough Gold for the input size rejects without changes', async () => {
    for (const [size, currency] of [['FRAGMENT', 49], ['SHARD', 149], ['GEM', 349]]) {
      stored.inventory.currency = currency;
      await rejected('INSUFFICIENT_FUNDS', body(place(swift(size))));
    }
    stored.inventory.currency = 50;
    const response = await Inventory.fuseGems(accountId, body(place(swift('FRAGMENT'))), { rng: fixed(0.5) });
    assert.equal(response.currency, 0);
  });

  await t.test('S7: stale revision, pending reservation, schema before 4 and a lost write race reject without changes', async () => {
    const gems = place(swift('FRAGMENT'));
    await rejected('REVISION_CONFLICT', body(gems, { expectedRevision: 3 }));
    stored.inventory.pendingReservation = { reservationId: 'r', items: [], preparedEquipment: emptyEquipment() };
    await rejected('RESERVATION_PENDING', body(gems));
    stored.inventory.pendingReservation = null;
    loseWrite = true; await rejected('REVISION_CONFLICT', body(gems)); loseWrite = false;
    stored.inventory.inventorySchemaVersion = 3; stored.inventory.loadout = [{ slot: 0, lootId: swift('FRAGMENT'), amount: 3 }];
    await rejected('INVENTORY_MIGRATION_REQUIRED', body(gems));
    stored.inventory.inventorySchemaVersion = 5; stored.inventory.loadout = three(swift('FRAGMENT'));
    assert.equal((await Inventory.fuseGems(accountId, body(gems), { rng: fixed(0.5) })).alreadySecured, false);
  });

  await t.test('S7: DTO validation of the ticket', async () => {
    const gems = place(swift('FRAGMENT'));
    for (const patch of [{ transactionId: '' }, { transactionId: 7 }, { transactionId: 'x'.repeat(129) }, { expectedRevision: null }, { expectedRevision: -1 }, { expectedRevision: 1.5 }]) {
      await rejected('VALIDATION_FAILED', body(gems, patch), undefined, 400);
    }
    await rejected('VALIDATION_FAILED', undefined, undefined, 400);
  });
});
