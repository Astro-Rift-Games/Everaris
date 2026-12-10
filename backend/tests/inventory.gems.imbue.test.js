'use strict';
// TASK-348 S1/S2/S5/S6 and TASK-363 S1/S2/S3/S5/S6 (Doc 25 sections 10 to 13): Blacksmith elemental imbuing through InventoryService.imbueGem and its route.
// One elemental gem is consumed for a fixed 350 Gold and the piece gets `modifiers.imbue` { element } (schema 6, no level); replacing an
// imbuing costs the same and leaves only the new element, with no refund; every rejection changes nothing and charges nothing.
const test = require('node:test');
const assert = require('node:assert/strict');
const mongoose = require('mongoose');
const Character = require('../src/models/Character');
const Inventory = require('../src/services/InventoryService');
const routes = require('../src/routes/inventory.routes');
const EconomyTelemetry = require('../src/services/EconomyTelemetry');
const { EQUIPMENT_SLOTS } = require('../src/config/equipmentSlots');
const { validInventory } = require('../src/services/ItemInstances');
const { objectValue } = require('../src/services/ItemUpgrades');

const id = n => n.toString(16).padStart(24, '0');
const accountId = new mongoose.Types.ObjectId().toString();
const emptyEquipment = () => Object.fromEntries(EQUIPMENT_SLOTS.map(slot => [slot, null]));
const SWORD = 'arming_sword';
const SWIFT = 'GEM_SWIFTNESS_FRAGMENT';
const MANA = 'GEM_MANA_SHARD';
const ELEMENTS = ['FIRE', 'ICE', 'LIGHTNING', 'TOXIC'];
// Fixed Gold and ObjectValue of every imbuing (Doc 25 sections 10 and 13; the ObjectValue weight is provisional, FIX-165). The elemental gems have
// one size (TASK-362), so every gem an imbuing can consume is GEM_<ELEMENT>_GEM.
const GOLD = 350;
const OBJECT_VALUE = 180;
const elemental = (element, size = 'GEM') => `GEM_${element}_${size}`;
const socket = (n, lootId = SWIFT) => ({ instanceId: id(n), lootId, origin: 'town' });
const bySlot = list => [...list].sort((a, b) => a.slot - b.slot);
const RESPONSE_KEYS = ['alreadySecured', 'consumedGemInstanceId', 'currency', 'goldSpent', 'imbue', 'loadout', 'revision', 'stash'];

// One piece per kind, with its stored modifiers when it carries none (the canonical shape the imbuing starts from).
const KINDS = [
  { kind: 'weapon', lootId: SWORD, slot: 'weaponSlot1', base: { gemSocketCount: 0, gems: [] } },
  { kind: 'upgrade-only physical weapon', lootId: 'zweihander', slot: 'weaponSlot1', base: { gemSocketCount: 0, gems: [] } },
  { kind: 'shield', lootId: 'shield', slot: 'weaponSlot2', base: {} },
  { kind: 'chest', lootId: 'placeholder_armor', slot: 'armor', base: { upgradeLevel: 0 } },
  { kind: 'gloves', lootId: 'placeholder_gloves', slot: 'gloves', base: { upgradeLevel: 0 } },
  { kind: 'helmet', lootId: 'placeholder_helmet', slot: 'helmet', base: { upgradeLevel: 0 } },
  { kind: 'boots', lootId: 'placeholder_boots', slot: 'boots', base: { upgradeLevel: 0 } }
];

test('Blacksmith elemental imbuing', async t => {
  let stored, writes, loseWrite, telemetry;
  const originals = { find: Character.findOne, update: Character.findOneAndUpdate, record: EconomyTelemetry.recordGemImbue };
  t.after(() => { Character.findOne = originals.find; Character.findOneAndUpdate = originals.update; EconomyTelemetry.recordGemImbue = originals.record; });
  function reset(schema = 6) {
    writes = 0; loseWrite = false; telemetry = [];
    stored = { _id: new mongoose.Types.ObjectId().toString(), accountId, name: 'Imbue', revision: 4, level: 1, experience: 0,
      appliedShopReceipts: [], appliedProgressionReceipts: [],
      inventory: { inventorySchemaVersion: schema, currency: 1000, stash: [], loadout: [], preparedEquipment: emptyEquipment(), weeklyStock: {},
        pendingReservation: null, buyback: { sessionEpoch: 'town', entries: [] }, appliedExtractionReceipts: [] } };
  }
  t.beforeEach(() => {
    reset();
    // The unit tests have no database: the sink is observed instead of written.
    EconomyTelemetry.recordGemImbue = (character, details) => telemetry.push({ balanceAfter: character.inventory.currency, ...details });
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

  // A piece of the stash or loadout (modifiers omitted = the piece carries none) and its request reference.
  const piece = (list, slot, lootId, n, modifiers) => {
    stored.inventory[list].push({ slot, lootId, amount: 1, instance: { instanceId: id(n), ...(modifiers === undefined ? {} : { modifiers }) } });
    return { pieceList: list, pieceSlot: slot, instanceId: id(n) };
  };
  const equipped = (equipmentSlot, lootId, n, modifiers) => {
    stored.inventory.preparedEquipment[equipmentSlot] = { lootId, instance: { instanceId: id(n), ...(modifiers === undefined ? {} : { modifiers }) } };
    return { pieceList: 'equipment', equipmentSlot, instanceId: id(n) };
  };
  const looseGem = (list, slot, lootId, n, origin = 'dungeon') => {
    stored.inventory[list].push({ slot, lootId, amount: 1, instance: { instanceId: id(n), origin } });
    return { list, slot, lootId, instanceId: id(n) };
  };
  const body = (pieceRef, gem, extra = {}) => ({ transactionId: 'imbue-1', expectedRevision: 4, ...pieceRef, gem, ...extra });
  const imbue = (request, options) => Inventory.imbueGem(accountId, request, options);
  async function rejected(code, request, statusCode = 409) {
    const before = structuredClone(stored); const writesBefore = writes; const recorded = telemetry.length;
    await assert.rejects(() => imbue(request), { statusCode, errorCode: code });
    assert.deepEqual(stored, before, `a rejected imbuing (${code}) changes nothing`);
    assert.equal(writes - writesBefore, 0, `a rejected imbuing (${code}) writes nothing`);
    assert.equal(telemetry.length - recorded, 0, `a rejected imbuing (${code}) records no economy telemetry`);
  }

  await t.test('the imbue receipt type is accepted by the Character receipt schema, so a later document save does not fail', () => {
    const errors = type => Object.keys(new Character({ accountId, name: 'Receipts',
      appliedShopReceipts: [{ transactionId: 'receipt-1', type, intent: { operation: 'imbue' }, outcome: {}, totalAmount: 0 }] }).validateSync()?.errors ?? {})
      .filter(path => path.startsWith('appliedShopReceipts'));
    assert.deepEqual(errors('imbue_gem'), []);
    assert.notDeepEqual(errors('imbue_gems'), [], 'the check is sensitive: an unknown receipt type is rejected');
    for (const type of ['fuse_gems', 'extract_gems', 'remove_gems', 'install_gem', 'upgrade']) assert.deepEqual(errors(type), [], `existing receipt type ${type} stays valid`);
  });

  await t.test('the route is mounted on the inventory router as POST, next to the other gem operations', () => {
    for (const path of ['/me/inventory/gems/imbue', '/me/inventory/gems/remove', '/me/inventory/gems/extract', '/me/inventory/gems/fuse']) {
      assert.ok(routes.stack.some(layer => layer.route?.path === path && layer.route.methods.post), path);
    }
  });

  {
    const gold = GOLD; const size = 'GEM';
    await t.test(`S1: one gem of each element gives that element for ${gold} Gold, consumes the gem and keeps the piece, in one write`, async () => {
      for (const element of ELEMENTS) {
        reset();
        const modifiers = { gemSocketCount: 2, gems: [socket(90), null] };
        const target = piece('stash', 0, SWORD, 1, modifiers);
        const gem = looseGem('loadout', 3, elemental(element, size), 50);
        looseGem('loadout', 4, elemental(element, size), 51);
        const response = await imbue(body(target, gem));
        assert.deepEqual(Object.keys(response).sort(), RESPONSE_KEYS, 'no replacedImbue without a previous one, no preparedEquipment for an unequipped piece');
        assert.deepEqual(response.imbue, { element }, 'S2: the answer carries no level');
        assert.equal(response.consumedGemInstanceId, id(50));
        assert.equal(response.goldSpent, gold); assert.equal(response.currency, 1000 - gold); assert.equal(stored.inventory.currency, 1000 - gold);
        assert.equal(response.revision, 5); assert.equal(stored.revision, 5); assert.equal(response.alreadySecured, false);
        const expectedPiece = { slot: 0, lootId: SWORD, amount: 1, instance: { instanceId: id(1), modifiers: { ...modifiers, imbue: { element } } } };
        assert.deepEqual(bySlot(response.stash), [expectedPiece]); assert.deepEqual(bySlot(stored.inventory.stash), [expectedPiece]);
        const remaining = [{ slot: 4, lootId: elemental(element, size), amount: 1, instance: { instanceId: id(51), origin: 'dungeon' } }];
        assert.deepEqual(bySlot(response.loadout), remaining, 'exactly one gem is consumed: an identical gem of another instance stays');
        assert.deepEqual(bySlot(stored.inventory.loadout), remaining);
        assert.equal(writes, 1);
        assert.equal(stored.appliedShopReceipts.length, 1);
        const [receipt] = stored.appliedShopReceipts;
        assert.equal(receipt.type, 'imbue_gem'); assert.equal(receipt.totalAmount, gold);
        assert.deepEqual(receipt.intent, { operation: 'imbue', pieceList: 'stash', pieceSlot: 0, instanceId: id(1), gem });
        const { alreadySecured, ...outcome } = response;
        assert.deepEqual(receipt.outcome, outcome, 'the receipt stores the whole outcome');
        assert.deepEqual(telemetry, [{ balanceAfter: 1000 - gold, gemLootId: elemental(element, size), pieceLootId: SWORD, element, gold, replaced: false }],
          'the Gold sink is recorded once');
        assert.ok(validInventory(stored.inventory), 'the stored document stays valid at schema 6');
      }
    });
  }

  for (const { kind, lootId, slot, base } of KINDS) {
    for (const location of ['stash', 'loadout', 'equipment']) {
      await t.test(`S2: a ${kind} ${location === 'equipment' ? 'equipped' : `in the ${location}`} without modifiers takes its canonical imbuing shape and keeps its identity`, async () => {
        const target = location === 'equipment' ? equipped(slot, lootId, 1) : piece(location, 2, lootId, 1);
        const gem = looseGem(location === 'stash' ? 'stash' : 'loadout', 7, elemental('ICE', 'GEM'), 50);
        const response = await imbue(body(target, gem));
        const expectedModifiers = { ...base, imbue: { element: 'ICE' } };
        if (location === 'equipment') {
          assert.deepEqual(Object.keys(response).sort(), [...RESPONSE_KEYS, 'preparedEquipment'].sort());
          const expected = { lootId, instance: { instanceId: id(1), modifiers: expectedModifiers } };
          assert.deepEqual(response.preparedEquipment[slot], expected); assert.deepEqual(stored.inventory.preparedEquipment[slot], expected);
          for (const other of EQUIPMENT_SLOTS.filter(name => name !== slot)) assert.equal(response.preparedEquipment[other], null);
          assert.deepEqual(response.stash, []); assert.deepEqual(response.loadout, [], 'the consumed gem leaves the loadout');
        } else {
          assert.deepEqual(Object.keys(response).sort(), RESPONSE_KEYS, 'an unequipped piece answers without preparedEquipment');
          const entry = bySlot(response[location]).find(item => item.lootId === lootId);
          assert.deepEqual(entry, { slot: 2, lootId, amount: 1, instance: { instanceId: id(1), modifiers: expectedModifiers } });
          assert.deepEqual(bySlot(stored.inventory[location]), bySlot(response[location]));
          assert.equal(response[location].some(item => item.instance?.instanceId === id(50)), false, 'the gem entry is gone');
        }
        assert.deepEqual(response.imbue, { element: 'ICE' }); assert.equal(response.goldSpent, 350); assert.equal(response.currency, 650);
        assert.equal(writes, 1); assert.ok(validInventory(stored.inventory));
      });
    }
  }

  await t.test('S2: the imbuing changes only `imbue`: sockets, installed gems, upgrade level and scaling stay on every piece kind', async () => {
    const cases = [
      [SWORD, { primary: { attribute: 'strength', grade: 'D' }, gemSocketCount: 3, gems: [socket(90), null, socket(91, MANA)] }],
      ['placeholder_armor', { upgradeLevel: 2, gemSocketCount: 2, gems: [socket(92, 'GEM_FORTITUDE_FRAGMENT'), null] }],
      ['shield', { gemSocketCount: 1, gems: [socket(93)] }],
      ['placeholder_boots', { upgradeLevel: 3 }]
    ];
    for (const [lootId, modifiers] of cases) {
      reset();
      const target = piece('stash', 0, lootId, 1, modifiers);
      const response = await imbue(body(target, looseGem('stash', 1, elemental('TOXIC', 'GEM'), 50)));
      const after = response.stash.find(item => item.slot === 0).instance;
      assert.equal(after.instanceId, id(1), 'the same identity');
      assert.deepEqual(after.modifiers, { ...modifiers, imbue: { element: 'TOXIC' } }, lootId);
      assert.ok(validInventory(stored.inventory), lootId);
    }
  });

  await t.test('S1: replacing an imbuing leaves only the new element for the same 350 Gold and gem, reports the replaced one and refunds nothing', async () => {
    const modifiers = { gemSocketCount: 1, gems: [null], imbue: { element: 'FIRE' } };
    const target = piece('stash', 0, SWORD, 1, modifiers);
    const response = await imbue(body(target, looseGem('loadout', 0, elemental('ICE', 'GEM'), 50)));
    assert.deepEqual(response.imbue, { element: 'ICE' });
    assert.deepEqual(response.replacedImbue, { element: 'FIRE' });
    assert.deepEqual(Object.keys(response).sort(), [...RESPONSE_KEYS, 'replacedImbue'].sort());
    assert.equal(response.goldSpent, 350); assert.equal(response.currency, 650, 'only the new gem is charged, the old imbuing is not refunded');
    assert.deepEqual(stored.inventory.stash[0].instance.modifiers, { gemSocketCount: 1, gems: [null], imbue: { element: 'ICE' } }, 'only the new element remains');
    assert.equal(JSON.stringify(stored.inventory.stash[0]).includes('FIRE'), false, 'nothing of the previous element stays on the piece');
    assert.equal(stored.inventory.loadout.length, 0, 'the replacing gem is consumed');
    assert.equal(stored.inventory.stash[0].instance.instanceId, id(1));
    assert.deepEqual(stored.appliedShopReceipts[0].outcome.replacedImbue, { element: 'FIRE' });
    assert.deepEqual(telemetry, [{ balanceAfter: 650, gemLootId: elemental('ICE', 'GEM'), pieceLootId: SWORD, element: 'ICE', gold: 350, replaced: true }]);
    assert.ok(validInventory(stored.inventory));
  });

  await t.test('S1: replacing with the same element is allowed and still consumes the gem and the Gold', async () => {
    const target = piece('loadout', 0, 'placeholder_armor', 1, { upgradeLevel: 1, imbue: { element: 'LIGHTNING' } });
    const response = await imbue(body(target, looseGem('loadout', 1, elemental('LIGHTNING', 'GEM'), 50)));
    assert.deepEqual(response.imbue, { element: 'LIGHTNING' }); assert.deepEqual(response.replacedImbue, { element: 'LIGHTNING' });
    assert.equal(response.currency, 650); assert.deepEqual(response.loadout.map(item => item.lootId), ['placeholder_armor']);
  });

  await t.test('S3: the imbuing is worth a fixed 180 ObjectValue for the four elements and a replacement never accumulates', async () => {
    stored.inventory.currency = 5000; // several imbuings of 350 Gold
    const target = piece('stash', 0, SWORD, 1, { gemSocketCount: 0, gems: [] });
    const value = () => objectValue(SWORD, stored.inventory.stash[0].instance);
    assert.equal(value(), 60);
    await imbue(body(target, looseGem('loadout', 0, elemental('FIRE', 'GEM'), 50)));
    assert.equal(value(), 60 + 180);
    await imbue(body(target, looseGem('loadout', 0, elemental('ICE', 'GEM'), 51), { transactionId: 'imbue-2', expectedRevision: 5 }));
    assert.equal(value(), 60 + 180, 'an imbuing replaced another one: the weights do not add up');
    await imbue(body(target, looseGem('loadout', 0, elemental('TOXIC', 'GEM'), 52), { transactionId: 'imbue-3', expectedRevision: 6 }));
    assert.equal(value(), 60 + 180, 'the new element replaces the old one');
    await imbue(body(target, looseGem('loadout', 0, elemental('LIGHTNING', 'GEM'), 53), { transactionId: 'imbue-4', expectedRevision: 7 }));
    assert.equal(value(), 60 + 180, 'every element weighs the same');
    assert.equal(stored.inventory.currency, 5000 - 4 * GOLD);
  });

  await t.test('S5: a replay returns the stored outcome with alreadySecured and never charges, consumes or records again', async () => {
    const target = equipped('armor', 'placeholder_armor', 1, { upgradeLevel: 1 });
    const request = body(target, looseGem('loadout', 0, elemental('TOXIC', 'GEM'), 50));
    const first = await imbue(request);
    assert.equal(first.alreadySecured, false);
    const after = structuredClone(stored);
    const replay = await imbue(request);
    assert.deepEqual(replay, { ...first, alreadySecured: true });
    assert.ok('preparedEquipment' in replay, 'the replay of an equipped piece carries the stored equipment');
    assert.deepEqual(stored, after); assert.equal(writes, 1); assert.equal(stored.inventory.currency, 650); assert.equal(stored.revision, 5);
    assert.equal(stored.appliedShopReceipts.length, 1); assert.equal(telemetry.length, 1, 'a replay records no second economy event');
  });

  await t.test('S5: a reused transaction id with another gem, another piece or another operation is TRANSACTION_ID_REUSED and changes nothing', async () => {
    const target = piece('stash', 0, SWORD, 1, { gemSocketCount: 0, gems: [] });
    const second = piece('stash', 1, SWORD, 2, { gemSocketCount: 0, gems: [] });
    const gem = looseGem('loadout', 0, elemental('FIRE', 'GEM'), 50);
    const other = looseGem('loadout', 1, elemental('FIRE', 'GEM'), 51);
    await imbue(body(target, gem));
    const before = structuredClone(stored);
    await assert.rejects(() => imbue(body(target, other)), { statusCode: 409, errorCode: 'TRANSACTION_ID_REUSED' });
    await assert.rejects(() => imbue(body(second, other)), { errorCode: 'TRANSACTION_ID_REUSED' });
    await assert.rejects(() => Inventory.removeGems(accountId, { transactionId: 'imbue-1', expectedRevision: 5, ...target }), { errorCode: 'TRANSACTION_ID_REUSED' });
    await assert.rejects(() => Inventory.extractGems(accountId, { transactionId: 'imbue-1', expectedRevision: 5, ...target }), { errorCode: 'TRANSACTION_ID_REUSED' });
    assert.deepEqual(stored, before); assert.equal(writes, 1);
    // The other way round: an id already used by another gem operation is not an imbuing either.
    reset();
    stored.appliedShopReceipts.push({ transactionId: 'imbue-1', type: 'fuse_gems', intent: { operation: 'fuse', gems: [] }, outcome: {}, totalAmount: 0 });
    const piece2 = piece('stash', 0, SWORD, 1, { gemSocketCount: 0, gems: [] });
    await rejected('TRANSACTION_ID_REUSED', body(piece2, looseGem('loadout', 0, elemental('FIRE', 'GEM'), 50)));
  });

  await t.test('S1: a gem that is not elemental is GEM_NOT_ELEMENTAL: conventional, special and Perfect conventional', async () => {
    for (const lootId of [SWIFT, MANA, 'GEM_SWIFTNESS_PERFECT', 'GEM_HEALING_GEM', 'GEM_STABILITY_GEM', 'GEM_RECOVERY_GEM']) {
      reset();
      const target = piece('stash', 0, SWORD, 1, { gemSocketCount: 0, gems: [] });
      await rejected('GEM_NOT_ELEMENTAL', body(target, looseGem('loadout', 0, lootId, 50)));
    }
  });

  await t.test('S6: a magic weapon is imbued at the Blacksmith like any other weapon, with or without stored modifiers, equipped or not', async () => {
    for (const lootId of ['magic_staff', 'magic_wand', 'magic_sword', 'magic_cinquedea', 'spell_book']) {
      for (const [place, modifiers] of [['stash', { gemSocketCount: 0, gems: [] }], ['stash', undefined], ['equipment', { gemSocketCount: 1, gems: [null] }], ['equipment', undefined]]) {
        reset();
        const target = place === 'equipment' ? equipped('weaponSlot1', lootId, 1, modifiers) : piece('stash', 0, lootId, 1, modifiers);
        const response = await imbue(body(target, looseGem('loadout', 0, elemental('TOXIC'), 50)));
        assert.deepEqual(response.imbue, { element: 'TOXIC' }, lootId);
        assert.equal(response.goldSpent, GOLD); assert.equal(response.currency, 1000 - GOLD);
        const stored1 = place === 'equipment' ? stored.inventory.preparedEquipment.weaponSlot1 : stored.inventory.stash[0];
        assert.deepEqual(stored1.instance.modifiers, { ...(modifiers ?? { gemSocketCount: 0, gems: [] }), imbue: { element: 'TOXIC' } }, `${lootId}: the canonical modifiers of a weapon plus the imbuing`);
        assert.equal(stored1.instance.instanceId, id(1));
        assert.ok(validInventory(stored.inventory), lootId);
        assert.equal(objectValue(lootId, stored1.instance) - objectValue(lootId, { instanceId: id(1), modifiers }), OBJECT_VALUE, `${lootId} gains the fixed 180`);
      }
    }
  });

  await t.test('S6: training weapons stay IMBUE_PIECE_NOT_ELIGIBLE, equipped or not', async () => {
    for (const lootId of ['training_short_sword', 'training_dagger', 'training_wand']) {
      reset();
      const gem = looseGem('loadout', 0, elemental('FIRE', 'GEM'), 50);
      await rejected('IMBUE_PIECE_NOT_ELIGIBLE', body(piece('stash', 0, lootId, 1), gem));
      reset();
      const gem2 = looseGem('loadout', 0, elemental('FIRE', 'GEM'), 50);
      await rejected('IMBUE_PIECE_NOT_ELIGIBLE', body(equipped('weaponSlot1', lootId, 1), gem2));
    }
  });

  await t.test('S5: a slot that does not hold that equipment instance is INSTANCE_MISMATCH', async () => {
    const target = piece('stash', 0, SWORD, 1, { gemSocketCount: 0, gems: [] });
    const gem = looseGem('loadout', 0, elemental('FIRE', 'GEM'), 50);
    await rejected('INSTANCE_MISMATCH', body({ ...target, instanceId: id(99) }, gem));
    await rejected('INSTANCE_MISMATCH', body({ ...target, pieceSlot: 5 }, gem));
    await rejected('INSTANCE_MISMATCH', body({ ...target, pieceList: 'loadout' }, gem));
    await rejected('INSTANCE_MISMATCH', body({ pieceList: 'equipment', equipmentSlot: 'helmet', instanceId: id(1) }, gem), 409);
    await rejected('INSTANCE_MISMATCH', body({ pieceList: 'loadout', pieceSlot: 0, instanceId: id(50) }, gem));
  });

  await t.test('S1: a gem that is not where the request says is GEM_NOT_AVAILABLE', async () => {
    const target = piece('stash', 0, SWORD, 1, { gemSocketCount: 0, gems: [] });
    const gem = looseGem('loadout', 3, elemental('FIRE', 'GEM'), 50);
    await rejected('GEM_NOT_AVAILABLE', body(target, { ...gem, slot: 9 }));
    await rejected('GEM_NOT_AVAILABLE', body(target, { ...gem, list: 'stash' }));
    await rejected('GEM_NOT_AVAILABLE', body(target, { ...gem, instanceId: id(99) }));
    await rejected('GEM_NOT_AVAILABLE', body(target, { ...gem, lootId: elemental('ICE', 'GEM') }));
    await rejected('GEM_NOT_AVAILABLE', body(target, { ...gem, lootId: 'GEM_FIRE_HUGE' }));
    stored.inventory.loadout.push({ slot: 8, lootId: 'RES_WITHERED_BONE', amount: 2 });
    await rejected('GEM_NOT_AVAILABLE', body(target, { list: 'loadout', slot: 8, lootId: 'RES_WITHERED_BONE', instanceId: id(50) }));
  });

  await t.test('S5: not enough Gold (349) rejects without changes; exactly 350 spends it all', async () => {
    for (const [size, gold] of [['GEM', GOLD]]) {
      reset();
      stored.inventory.currency = gold - 1;
      const target = piece('stash', 0, SWORD, 1, { gemSocketCount: 0, gems: [] });
      await rejected('INSUFFICIENT_FUNDS', body(target, looseGem('loadout', 0, elemental('FIRE', size), 50)));
      stored.inventory.currency = gold;
      const response = await imbue(body(target, { list: 'loadout', slot: 0, lootId: elemental('FIRE', size), instanceId: id(50) }));
      assert.equal(response.currency, 0); assert.equal(stored.inventory.currency, 0);
    }
  });

  await t.test('S5: holding gems of other elements only (or none) rejects the chosen element without changes: no Gold, gem, piece or receipt moves', async () => {
    const target = piece('stash', 0, SWORD, 1, { gemSocketCount: 0, gems: [], imbue: { element: 'FIRE' } });
    const held = looseGem('loadout', 0, elemental('ICE'), 50);
    await rejected('GEM_NOT_AVAILABLE', body(target, { ...held, lootId: elemental('FIRE') }));
    await rejected('GEM_NOT_AVAILABLE', body(target, { list: 'loadout', slot: 5, lootId: elemental('TOXIC'), instanceId: id(77) }));
    assert.equal(stored.inventory.currency, 1000); assert.equal(stored.appliedShopReceipts.length, 0);
    assert.deepEqual(stored.inventory.stash[0].instance.modifiers.imbue, { element: 'FIRE' });
  });

  await t.test('S5: replaying a confirmed REPLACEMENT returns the stored outcome and never charges, consumes or replaces again', async () => {
    const target = piece('stash', 0, SWORD, 1, { gemSocketCount: 0, gems: [], imbue: { element: 'FIRE' } });
    const request = body(target, looseGem('loadout', 0, elemental('ICE'), 50));
    const first = await imbue(request);
    assert.equal(first.alreadySecured, false); assert.deepEqual(first.replacedImbue, { element: 'FIRE' });
    // Another imbuing changes the piece afterwards; the replay of the first one must not undo or repeat anything.
    await imbue(body(target, looseGem('loadout', 1, elemental('TOXIC'), 51), { transactionId: 'imbue-2', expectedRevision: 5 }));
    const after = structuredClone(stored);
    const replay = await imbue(request);
    assert.deepEqual(replay, { ...first, alreadySecured: true });
    assert.deepEqual(stored, after); assert.equal(writes, 2); assert.equal(telemetry.length, 2, 'a replay records no economy event');
    assert.equal(stored.inventory.currency, 1000 - 2 * GOLD);
    assert.deepEqual(stored.inventory.stash[0].instance.modifiers.imbue, { element: 'TOXIC' });
  });

  await t.test('S5: stale revision, pending reservation and a lost write race reject without changes', async () => {
    const target = piece('stash', 0, SWORD, 1, { gemSocketCount: 0, gems: [] });
    const gem = looseGem('loadout', 0, elemental('FIRE', 'GEM'), 50);
    await rejected('REVISION_CONFLICT', body(target, gem, { expectedRevision: 3 }));
    stored.inventory.pendingReservation = { reservationId: 'r', items: [], preparedEquipment: emptyEquipment() };
    await rejected('RESERVATION_PENDING', body(target, gem));
    stored.inventory.pendingReservation = null;
    loseWrite = true; await rejected('REVISION_CONFLICT', body(target, gem)); loseWrite = false;
    assert.equal((await imbue(body(target, gem))).alreadySecured, false, 'the very same request commits once the obstacles are gone');
  });

  await t.test('S5: before schema 6 the imbuing is INVENTORY_MIGRATION_REQUIRED, whatever the piece and the gem', async () => {
    for (const version of [4, 5]) {
      reset(version);
      const target = piece('stash', 0, SWORD, 1, { gemSocketCount: 1, gems: [null] });
      await rejected('INVENTORY_MIGRATION_REQUIRED', body(target, looseGem('loadout', 0, elemental('FIRE', 'GEM'), 50)));
    }
    reset(3);
    stored.inventory.loadout = [{ slot: 0, lootId: elemental('FIRE', 'GEM'), amount: 1 }];
    stored.inventory.stash = [{ slot: 0, lootId: SWORD, amount: 1, instance: { instanceId: id(1) } }];
    await rejected('INVENTORY_MIGRATION_REQUIRED', body({ pieceList: 'stash', pieceSlot: 0, instanceId: id(1) }, { list: 'loadout', slot: 0, lootId: elemental('FIRE', 'GEM'), instanceId: id(50) }));
    reset();
    const target = piece('stash', 0, SWORD, 1, { gemSocketCount: 1, gems: [null] });
    assert.equal((await imbue(body(target, looseGem('loadout', 0, elemental('FIRE', 'GEM'), 50)))).alreadySecured, false, 'schema 6 imbues');
  });

  await t.test('S5: DTO validation of the ticket, the piece and the gem', async () => {
    const target = piece('stash', 0, SWORD, 1, { gemSocketCount: 0, gems: [] });
    const gem = looseGem('loadout', 0, elemental('FIRE', 'GEM'), 50);
    const valid = body(target, gem);
    const patches = [{ transactionId: '' }, { transactionId: 7 }, { transactionId: 'x'.repeat(129) }, { expectedRevision: null }, { expectedRevision: -1 }, { expectedRevision: 1.5 },
      { pieceList: 'bag' }, { pieceList: undefined }, { instanceId: 'ABC' }, { instanceId: undefined }, { pieceSlot: -1 }, { pieceSlot: '0' }, { pieceSlot: undefined },
      { pieceList: 'equipment', equipmentSlot: 'cape' }, { pieceList: 'equipment', equipmentSlot: undefined },
      { gem: undefined }, { gem: null }, { gem: 'gem' }, { gem: [] }, { gem: {} },
      { gem: { ...gem, list: 'equipment' } }, { gem: { ...gem, list: 'preparedEquipment' } }, { gem: { ...gem, list: undefined } },
      { gem: { ...gem, slot: -1 } }, { gem: { ...gem, slot: '0' } }, { gem: { ...gem, slot: undefined } },
      { gem: { ...gem, instanceId: 'ABC' } }, { gem: { ...gem, instanceId: undefined } }, { gem: { ...gem, lootId: '' } }, { gem: { ...gem, lootId: 7 } }];
    for (const patch of patches) await rejected('VALIDATION_FAILED', { ...valid, ...patch }, 400);
    await rejected('VALIDATION_FAILED', undefined, 400);
    await rejected('VALIDATION_FAILED', null, 400);
  });

  await t.test('S5 regression: the Blacksmith gem removal keeps the imbuing, equipped or not', async () => {
    const modifiers = { gemSocketCount: 2, gems: [socket(90), socket(91, MANA)], imbue: { element: 'ICE' } };
    const stashed = piece('stash', 0, SWORD, 1, modifiers);
    const worn = equipped('weaponSlot1', SWORD, 2, { gemSocketCount: 1, gems: [socket(92)], imbue: { element: 'TOXIC' } });
    const first = await Inventory.removeGems(accountId, { transactionId: 'rm-1', expectedRevision: 4, ...stashed });
    assert.equal(first.destroyedGemCount, 2);
    assert.deepEqual(stored.inventory.stash[0].instance.modifiers, { gemSocketCount: 2, gems: [null, null], imbue: { element: 'ICE' } });
    const second = await Inventory.removeGems(accountId, { transactionId: 'rm-2', expectedRevision: 5, ...worn });
    assert.equal(second.destroyedGemCount, 1);
    assert.deepEqual(stored.inventory.preparedEquipment.weaponSlot1.instance.modifiers, { gemSocketCount: 1, gems: [null], imbue: { element: 'TOXIC' } });
    assert.ok(validInventory(stored.inventory));
  });

  await t.test('S5 regression: the Arcanist extraction destroys the piece with its imbuing and returns the installed gems intact', async () => {
    const stashed = piece('stash', 0, SWORD, 1, { gemSocketCount: 2, gems: [socket(90), null], imbue: { element: 'LIGHTNING' } });
    const worn = equipped('armor', 'placeholder_armor', 2, { upgradeLevel: 2, gemSocketCount: 1, gems: [socket(91, 'GEM_FORTITUDE_FRAGMENT')], imbue: { element: 'FIRE' } });
    const first = await Inventory.extractGems(accountId, { transactionId: 'ex-1', expectedRevision: 4, ...stashed });
    assert.equal(first.destroyedInstanceId, id(1)); assert.deepEqual(stored.inventory.stash, []);
    const second = await Inventory.extractGems(accountId, { transactionId: 'ex-2', expectedRevision: 5, ...worn });
    assert.equal(second.destroyedInstanceId, id(2)); assert.equal(stored.inventory.preparedEquipment.armor, null);
    assert.deepEqual(bySlot(stored.inventory.loadout).map(item => [item.lootId, item.instance.instanceId]), [[SWIFT, id(90)], ['GEM_FORTITUDE_FRAGMENT', id(91)]]);
    assert.equal(JSON.stringify(stored.inventory).includes('imbue'), false, 'the imbuing is destroyed with the piece and never reaches a returned gem');
    assert.ok(validInventory(stored.inventory));
  });

  await t.test('S5 regression: installing a gem into an imbued piece keeps the imbuing', async () => {
    const target = piece('stash', 0, SWORD, 1, { gemSocketCount: 1, gems: [null], imbue: { element: 'FIRE' } });
    looseGem('loadout', 0, SWIFT, 60);
    const response = await Inventory.installGem(accountId, { transactionId: 'in-1', weaponList: 'stash', weaponSlot: 0, instanceId: target.instanceId,
      gemList: 'loadout', gemSlot: 0, gemLootId: SWIFT, gemInstanceId: id(60), expectedRevision: 4 });
    assert.equal(response.revision, 5);
    assert.deepEqual(stored.inventory.stash[0].instance.modifiers, { gemSocketCount: 1, gems: [{ instanceId: id(60), lootId: SWIFT, origin: 'dungeon' }], imbue: { element: 'FIRE' } });
  });

  await t.test('S5 regression: fusion keeps working from schema 4 on, the imbuing is the only operation that needs schema 6', async () => {
    for (const version of [4, 5, 6]) {
      reset(version);
      const gems = [60, 61, 62].map((n, index) => looseGem('loadout', index, SWIFT, n));
      const response = await Inventory.fuseGems(accountId, { transactionId: 'fuse-1', expectedRevision: 4, gems }, { rng: () => 0.5 });
      assert.equal(response.fusedGem.lootId, 'GEM_SWIFTNESS_SHARD', `schema ${version}`);
    }
  });
});
