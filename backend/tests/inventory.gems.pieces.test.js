'use strict';
// TASK-344 T5a S2/S5: gem installation into any equipment piece (Doc 25 section 6) through InventoryService.installGem.
// Compatibility comes from the effect type of the gem (gemSockets.js); the request fields weaponList/weaponSlot keep
// their names for compatibility and address the TARGET piece.
const test = require('node:test');
const assert = require('node:assert/strict');
const mongoose = require('mongoose');
const Character = require('../src/models/Character');
const Inventory = require('../src/services/InventoryService');
const { EQUIPMENT_SLOTS } = require('../src/config/equipmentSlots');
const { validInventory } = require('../src/services/ItemInstances');

const id = n => n.toString(16).padStart(24, '0');
const SWIFT = 'GEM_SWIFTNESS_FRAGMENT'; // offensive
const FORT = 'GEM_FORTITUDE_FRAGMENT'; // defensive
const GUARDIAN = 'GEM_GUARDIAN_SHARD'; // defensive
const FOCUS = 'GEM_FOCUS_FRAGMENT'; // utility
const ENERGY = 'GEM_ENERGY_SHARD'; // utility
const FIRE = 'GEM_FIRE_SHARD'; // elemental
const PERFECT = 'GEM_SWIFTNESS_PERFECT'; // offensive, may carry a secondary effect
const accountId = new mongoose.Types.ObjectId().toString();
const emptyEquipment = () => Object.fromEntries(EQUIPMENT_SLOTS.map(slot => [slot, null]));
const socket = (lootId, n) => ({ instanceId: id(n), lootId, origin: 'town' });

// kind -> template and the stored modifiers of a piece with `gems` sockets (canonical shapes of schema 5).
const PIECES = Object.freeze({
  weapon: { lootId: 'arming_sword', modifiers: gems => ({ primary: { attribute: 'strength', grade: 'E' }, gemSocketCount: gems.length, gems }) },
  shield: { lootId: 'shield', modifiers: gems => ({ gemSocketCount: gems.length, gems }) },
  chest: { lootId: 'placeholder_armor', modifiers: gems => ({ upgradeLevel: 2, gemSocketCount: gems.length, gems }) },
  gloves: { lootId: 'placeholder_gloves', modifiers: gems => ({ upgradeLevel: 1, gemSocketCount: gems.length, gems }) },
  helmet: { lootId: 'placeholder_helmet', modifiers: gems => ({ upgradeLevel: 0, gemSocketCount: gems.length, gems }) },
  boots: { lootId: 'placeholder_boots', modifiers: gems => ({ upgradeLevel: 3, gemSocketCount: gems.length, gems }) }
});
const target = (kind, gems, slot = 9, n = 1) => ({ slot, lootId: PIECES[kind].lootId, amount: 1,
  instance: { instanceId: id(n), modifiers: PIECES[kind].modifiers(gems) } });
const gemEntry = (slot, lootId, n = 7, extra = {}) => ({ slot, lootId, amount: 1, instance: { instanceId: id(n), origin: 'dungeon', ...extra } });

test('gem installation into any equipment piece', async t => {
  let stored, writes;
  const originals = { find: Character.findOne, update: Character.findOneAndUpdate };
  t.after(() => { Character.findOne = originals.find; Character.findOneAndUpdate = originals.update; });
  t.beforeEach(() => {
    writes = 0;
    stored = { _id: new mongoose.Types.ObjectId().toString(), accountId, name: 'Pieces', revision: 4, level: 1, experience: 0,
      appliedShopReceipts: [], appliedProgressionReceipts: [],
      inventory: { inventorySchemaVersion: 5, currency: 500, stash: [], loadout: [], preparedEquipment: emptyEquipment(), weeklyStock: {},
        pendingReservation: null, buyback: { sessionEpoch: 'town', entries: [] }, appliedExtractionReceipts: [] } };
    Character.findOne = async () => structuredClone(stored);
    Character.findOneAndUpdate = async (filter, update) => {
      if (filter.revision !== stored.revision) return null;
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
  const body = (extra = {}) => ({ transactionId: 'install', weaponList: 'stash', weaponSlot: 9, instanceId: id(1),
    gemList: 'loadout', gemSlot: 3, gemLootId: SWIFT, gemInstanceId: id(7), expectedRevision: 4, ...extra });
  const setup = (kind, gems, gem = gemEntry(3, SWIFT), version = 5) => {
    stored.inventory.inventorySchemaVersion = version;
    stored.inventory.stash = [target(kind, gems)]; stored.inventory.loadout = [gem];
  };
  async function rejected(code, request = body()) {
    const before = structuredClone(stored);
    await assert.rejects(() => Inventory.installGem(accountId, request), { statusCode: 409, errorCode: code });
    assert.deepEqual(stored, before, 'a rejected install changes neither the equipment nor the inventory');
    assert.equal(writes, 0);
  }

  // [kind, a compatible gem, the lowest-empty-socket scenario]
  for (const [kind, lootId] of [['shield', FORT], ['shield', SWIFT], ['chest', FORT], ['gloves', SWIFT], ['gloves', FORT], ['helmet', FORT], ['boots', FORT]]) {
    await t.test(`schema 5: ${lootId} installs into the lowest empty socket of a ${kind}, keeping identity and the rest of the piece`, async () => {
      const gems = kind === 'helmet' ? [null] : [socket(ENERGY, 20), null];
      setup(kind, gems, gemEntry(3, lootId));
      const response = await Inventory.installGem(accountId, body({ gemLootId: lootId }));
      const expected = kind === 'helmet' ? [{ instanceId: id(7), lootId, origin: 'dungeon' }]
        : [socket(ENERGY, 20), { instanceId: id(7), lootId, origin: 'dungeon' }];
      assert.deepEqual(response.stash, [{ ...target(kind, expected) }]);
      assert.deepEqual(response.loadout, []); assert.equal(response.revision, 5); assert.equal(writes, 1);
      assert.equal(stored.appliedShopReceipts.length, 1); assert.equal(stored.appliedShopReceipts[0].type, 'install_gem');
      assert.ok(validInventory(stored.inventory), 'the stored document stays valid under the schema 5 validators');
    });
  }
  for (const kind of ['shield', 'gloves']) {
    await t.test(`schema 5: a Perfect gem keeps its Origin and secondary effect when installed into a ${kind}`, async () => {
      setup(kind, [null, null], gemEntry(3, PERFECT, 7, { secondaryEffect: 'FORTITUDE' }));
      const response = await Inventory.installGem(accountId, body({ gemLootId: PERFECT }));
      assert.deepEqual(response.stash[0].instance.modifiers.gems, [{ instanceId: id(7), lootId: PERFECT, origin: 'dungeon', secondaryEffect: 'FORTITUDE' }, null]);
      assert.ok(validInventory(stored.inventory));
    });
  }
  await t.test('schema 5: the gem fills the first empty socket even when a later one is empty too, on a five-socket chest', async () => {
    setup('chest', [socket(ENERGY, 20), null, socket(FOCUS, 21), null, null], gemEntry(3, FORT));
    const response = await Inventory.installGem(accountId, body({ gemLootId: FORT, gemInstanceId: id(7) }) );
    assert.deepEqual(response.stash[0].instance.modifiers.gems.map(gem => gem?.instanceId ?? null), [id(20), id(7), id(21), null, null]);
  });
  await t.test('schema 5: utility gems (Focus, Energy) fit every piece', async () => {
    for (const kind of Object.keys(PIECES)) for (const lootId of [FOCUS, ENERGY]) {
      setup(kind, [null], gemEntry(3, lootId)); stored.revision = 4; stored.appliedShopReceipts = [];
      const response = await Inventory.installGem(accountId, body({ gemLootId: lootId }));
      assert.equal(response.stash[0].instance.modifiers.gems[0].lootId, lootId, `${lootId} into ${kind}`);
    }
  });
  await t.test('schema 5: an idempotent replay of a non-weapon install returns the stored outcome without a second write', async () => {
    setup('chest', [null, null], gemEntry(3, FORT));
    const first = await Inventory.installGem(accountId, body({ gemLootId: FORT }));
    const replay = await Inventory.installGem(accountId, body({ gemLootId: FORT }));
    assert.deepEqual(replay, { ...first, alreadySecured: true }); assert.equal(writes, 1); assert.equal(stored.revision, 5);
    await assert.rejects(() => Inventory.installGem(accountId, body({ gemLootId: FORT, gemInstanceId: id(8) })), { errorCode: 'TRANSACTION_ID_REUSED' });
  });

  // S2: an incompatible gem is rejected without changing the equipment or the inventory.
  for (const [kind, lootId] of [['chest', SWIFT], ['helmet', SWIFT], ['boots', SWIFT], ['weapon', FORT], ['weapon', GUARDIAN]]) {
    await t.test(`S2: ${lootId} into a ${kind} is GEM_INCOMPATIBLE and leaves the stored document byte-for-byte unchanged`, async () => {
      setup(kind, kind === 'helmet' ? [null] : [null, null], gemEntry(3, lootId));
      await rejected('GEM_INCOMPATIBLE', body({ gemLootId: lootId }));
    });
  }
  await t.test('S2: the weapon rule also applies at schema 4 (a defensive gem into a weapon)', async () => {
    setup('weapon', [null, null], gemEntry(3, FORT), 4);
    await rejected('GEM_INCOMPATIBLE', body({ gemLootId: FORT }));
  });
  await t.test('S2: compatibility is checked before the socket checks (no sockets, no empty socket)', async () => {
    setup('boots', [socket(ENERGY, 20), socket(ENERGY, 21)], gemEntry(3, SWIFT));
    await rejected('GEM_INCOMPATIBLE', body({ gemLootId: SWIFT }));
    setup('weapon', [], gemEntry(3, FORT));
    await rejected('GEM_INCOMPATIBLE', body({ gemLootId: FORT }));
  });
  await t.test('S2: the earlier checks keep their order: an elemental gem is GEM_NOT_SOCKETABLE and a missing gem GEM_NOT_AVAILABLE', async () => {
    setup('helmet', [null], gemEntry(3, FIRE));
    await rejected('GEM_NOT_SOCKETABLE', body({ gemLootId: FIRE }));
    setup('helmet', [null], gemEntry(3, SWIFT));
    await rejected('GEM_NOT_AVAILABLE', body({ gemLootId: SWIFT, gemSlot: 4 }));
  });
  await t.test('a piece without sockets or with all of them occupied keeps its own rejection', async () => {
    setup('chest', [], gemEntry(3, FORT));
    stored.inventory.stash = [{ slot: 9, lootId: 'placeholder_armor', amount: 1, instance: { instanceId: id(1), modifiers: { upgradeLevel: 0 } } }];
    await rejected('GEM_NO_SOCKETS', body({ gemLootId: FORT }));
    setup('shield', [socket(ENERGY, 20)], gemEntry(3, FORT));
    await rejected('GEM_NO_EMPTY_SOCKET', body({ gemLootId: FORT }));
  });

  // Schema gate: a non-weapon target needs inventory schema 5; weapons keep working at 4 and 5.
  for (const kind of ['shield', 'chest', 'gloves', 'helmet', 'boots']) {
    await t.test(`a ${kind} target at schema 4 is INVENTORY_MIGRATION_REQUIRED and changes nothing`, async () => {
      setup(kind, [null], gemEntry(3, FORT), 4);
      stored.inventory.stash = [{ slot: 9, lootId: PIECES[kind].lootId, amount: 1, instance: { instanceId: id(1),
        ...(kind === 'shield' ? {} : { modifiers: { upgradeLevel: 0 } }) } }];
      await rejected('INVENTORY_MIGRATION_REQUIRED', body({ gemLootId: FORT }));
    });
  }
  for (const version of [4, 5]) {
    await t.test(`S5: a weapon install keeps working at schema ${version} (compatible gem, lowest empty socket, one write)`, async () => {
      setup('weapon', [null, null], gemEntry(3, PERFECT, 7, { secondaryEffect: 'FORTITUDE' }), version);
      const response = await Inventory.installGem(accountId, body({ gemLootId: PERFECT }));
      assert.deepEqual(response.stash[0].instance.modifiers.gems, [{ instanceId: id(7), lootId: PERFECT, origin: 'dungeon', secondaryEffect: 'FORTITUDE' }, null]);
      assert.equal(response.revision, 5); assert.equal(writes, 1); assert.equal(stored.inventory.inventorySchemaVersion, version);
    });
  }
  await t.test('S5: a weapon accepts utility gems too', async () => {
    setup('weapon', [null, null], gemEntry(3, FOCUS), 4);
    const response = await Inventory.installGem(accountId, body({ gemLootId: FOCUS }));
    assert.equal(response.stash[0].instance.modifiers.gems[0].lootId, FOCUS);
  });

  // Targets that are not equipment pieces are still rejected as before.
  await t.test('a target that is not an equipment instance is INSTANCE_MISMATCH', async () => {
    setup('helmet', [null]);
    stored.inventory.stash = [{ slot: 9, lootId: 'RES_WITHERED_BONE', amount: 3 }];
    await rejected('INSTANCE_MISMATCH', body());
    stored.inventory.stash = [gemEntry(9, FORT, 1)];
    await rejected('INSTANCE_MISMATCH', body());
    setup('helmet', [null]);
    await rejected('INSTANCE_MISMATCH', body({ instanceId: id(2) }));
    await rejected('INSTANCE_MISMATCH', body({ weaponSlot: 8 }));
  });
});
