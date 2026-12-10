'use strict';
// TASK-347 S5/S6/S7 (Doc 25 sections 11 and 12): Arcanist extraction (every installed gem returns to the loadout, the piece
// is destroyed) and Blacksmith gem removal (every installed gem is destroyed, the piece stays), through InventoryService.
// Pieces are addressed like the install target (pieceList stash|loadout + pieceSlot) or, equipped, with pieceList "equipment" + equipmentSlot
// (the prepared-equipment slot names of upgradeItem).
const test = require('node:test');
const assert = require('node:assert/strict');
const mongoose = require('mongoose');
const Character = require('../src/models/Character');
const Inventory = require('../src/services/InventoryService');
const { EQUIPMENT_SLOTS } = require('../src/config/equipmentSlots');
const { validInventory, socketedGemObjectValue } = require('../src/services/ItemInstances');
const { objectValue } = require('../src/services/ItemUpgrades');

const id = n => n.toString(16).padStart(24, '0');
const accountId = new mongoose.Types.ObjectId().toString();
const emptyEquipment = () => Object.fromEntries(EQUIPMENT_SLOTS.map(slot => [slot, null]));
const SWIFT = 'GEM_SWIFTNESS_FRAGMENT';
const MANA = 'GEM_MANA_SHARD';
const PERFECT = 'GEM_SWIFTNESS_PERFECT';
const socket = (lootId, n, origin = 'town', extra = {}) => ({ instanceId: id(n), lootId, origin, ...extra });
const loose = (slot, lootId, n, origin = 'town', extra = {}) => ({ slot, lootId, amount: 1, instance: { instanceId: id(n), origin, ...extra } });
const filler = slot => ({ slot, lootId: 'RES_WITHERED_BONE', amount: 1 });
const fillLoadout = (from, to = 30) => Array.from({ length: to - from }, (_, index) => filler(from + index));

// Pieces of schema 5 in their canonical stored shapes.
const weapon = (slot, n, gems, lootId = 'arming_sword') => ({ slot, lootId, amount: 1, instance: { instanceId: id(n), modifiers: {
  primary: { attribute: lootId === 'magic_wand' ? 'intelligence' : 'strength', grade: 'D' }, gemSocketCount: gems.length, gems } } });
const armor = (slot, n, gems, lootId = 'placeholder_armor') => ({ slot, lootId, amount: 1, instance: { instanceId: id(n), modifiers: {
  upgradeLevel: 2, gemSocketCount: gems.length, gems } } });
const shield = (slot, n, gems) => ({ slot, lootId: 'shield', amount: 1, instance: { instanceId: id(n), modifiers: { gemSocketCount: gems.length, gems } } });
const plainSword = (slot, n) => ({ slot, lootId: 'arming_sword', amount: 1, instance: { instanceId: id(n), modifiers: { gemSocketCount: 0, gems: [] } } });

test('Arcanist gem extraction and Blacksmith gem removal', async t => {
  let stored, writes, loseWrite;
  const originals = { find: Character.findOne, update: Character.findOneAndUpdate };
  t.after(() => { Character.findOne = originals.find; Character.findOneAndUpdate = originals.update; });
  t.beforeEach(() => {
    writes = 0; loseWrite = false;
    stored = { _id: new mongoose.Types.ObjectId().toString(), accountId, name: 'Extraction', revision: 4, level: 1, experience: 0,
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

  const equippedRequest = (equipmentSlot, piece, extra = {}) => ({ transactionId: 'op-1', expectedRevision: 4, pieceList: 'equipment', equipmentSlot, instanceId: piece.instance.instanceId, ...extra });
  const equip = (equipmentSlot, piece) => { stored.inventory.preparedEquipment[equipmentSlot] = { lootId: piece.lootId, instance: structuredClone(piece.instance) }; };
  const request = (pieceList, piece, extra = {}) => ({ transactionId: 'op-1', expectedRevision: 4, pieceList, pieceSlot: piece.slot, instanceId: piece.instance.instanceId, ...extra });
  const instanceIds = list => list.map(entry => entry.instance?.instanceId).filter(Boolean).sort();
  const bySlot = list => [...list].sort((a, b) => a.slot - b.slot);
  async function rejected(operation, code, body, statusCode = 409) {
    const before = structuredClone(stored);
    const writesBefore = writes; // a scenario may commit a first operation before the rejected one: measure the delta
    await assert.rejects(() => Inventory[operation](accountId, body), { statusCode, errorCode: code });
    assert.deepEqual(stored, before, `a rejected ${operation} (${code}) changes nothing`);
    assert.equal(writes, writesBefore, `a rejected ${operation} (${code}) performs no write`);
  }

  // ---- Arcanist extraction (S5) ----
  const installed = () => [socket(SWIFT, 20, 'dungeon'), socket(PERFECT, 21, 'town', { secondaryEffect: 'FORTITUDE' })];

  await t.test('S5: a loadout piece with 2 gems returns both gems to the loadout with the same identity, Origin and secondary; the piece is gone', async () => {
    const piece = weapon(2, 1, installed());
    stored.inventory.loadout = [piece, loose(5, MANA, 7)];
    const response = await Inventory.extractGems(accountId, request('loadout', piece));
    assert.deepEqual(response.loadout, [loose(0, SWIFT, 20, 'dungeon'), loose(1, PERFECT, 21, 'town', { secondaryEffect: 'FORTITUDE' }), loose(5, MANA, 7)]);
    assert.deepEqual(response.extractedGems, [{ slot: 0, lootId: SWIFT, instanceId: id(20) }, { slot: 1, lootId: PERFECT, instanceId: id(21) }]);
    assert.equal(response.destroyedInstanceId, id(1));
    assert.deepEqual(response.stash, []); assert.equal(response.revision, 5); assert.equal(response.alreadySecured, false);
    // The service stores in receive order and every read sorts by slot: compare slot-keyed, not by array position.
    assert.deepEqual(bySlot(stored.inventory.loadout), bySlot(response.loadout));
    assert.deepEqual(instanceIds(stored.inventory.loadout), [id(20), id(21), id(7)].sort(), 'no new instance is issued and the piece identity is gone');
    assert.equal(stored.inventory.currency, 500, 'extraction is free');
    assert.equal(writes, 1); assert.equal(stored.appliedShopReceipts.length, 1);
    assert.equal(stored.appliedShopReceipts[0].totalAmount, 0); assert.equal(stored.appliedShopReceipts[0].type, 'extract_gems');
    assert.deepEqual(stored.appliedShopReceipts[0].intent, { operation: 'extract', pieceList: 'loadout', pieceSlot: 2, instanceId: id(1) });
    assert.ok(validInventory(stored.inventory));
  });

  await t.test('S5: a stash piece is destroyed in the stash and its gems go to the loadout', async () => {
    const piece = armor(9, 1, [socket(MANA, 20), null, socket(SWIFT, 21)]);
    stored.inventory.stash = [piece, loose(1, SWIFT, 8)];
    const response = await Inventory.extractGems(accountId, request('stash', piece));
    assert.deepEqual(response.stash, [loose(1, SWIFT, 8)]);
    assert.deepEqual(response.loadout, [loose(0, MANA, 20), loose(1, SWIFT, 21)]);
    assert.ok(validInventory(stored.inventory));
  });

  for (const [label, entry] of [['shield', shield(3, 1, [socket(MANA, 20), null])], ['magic weapon', weapon(3, 1, [socket(MANA, 20), null], 'magic_wand')]]) {
    await t.test(`S5: a ${label} is extracted too (the Arcanist is not limited to Blacksmith pieces)`, async () => {
      stored.inventory.loadout = [entry];
      const response = await Inventory.extractGems(accountId, request('loadout', entry));
      assert.deepEqual(response.loadout, [loose(0, MANA, 20)]);
    });
  }

  await t.test('S5: a stash piece with a full loadout is rejected as a whole: nothing is destroyed, nothing moves', async () => {
    const piece = weapon(9, 1, installed());
    stored.inventory.stash = [piece]; stored.inventory.loadout = fillLoadout(0);
    await rejected('extractGems', 'INVENTORY_FULL', request('stash', piece));
  });

  await t.test('S5: a loadout piece frees its own slot: it fits when the loadout is otherwise full by exactly one gem', async () => {
    const piece = weapon(29, 1, [socket(SWIFT, 20)]);
    stored.inventory.loadout = [...fillLoadout(0, 29), piece];
    const response = await Inventory.extractGems(accountId, request('loadout', piece));
    assert.equal(response.loadout.length, 30); assert.deepEqual(response.extractedGems, [{ slot: 29, lootId: SWIFT, instanceId: id(20) }]);
    const two = weapon(29, 1, installed());
    stored.inventory.loadout = [...fillLoadout(0, 29), two]; stored.revision = 5; stored.appliedShopReceipts = [];
    await rejected('extractGems', 'INVENTORY_FULL', request('loadout', two, { expectedRevision: 5, transactionId: 'op-2' }));
  });

  await t.test('A2: a piece without installed gems (empty sockets or none) is rejected NO_GEMS_INSTALLED', async () => {
    const empty = weapon(1, 1, [null, null]);
    stored.inventory.loadout = [empty, plainSword(2, 2)];
    await rejected('extractGems', 'NO_GEMS_INSTALLED', request('loadout', empty));
    await rejected('extractGems', 'NO_GEMS_INSTALLED', request('loadout', plainSword(2, 2)));
  });

  await t.test('S5: the piece must be an equipment instance at the addressed list and slot', async () => {
    const piece = weapon(2, 1, installed());
    stored.inventory.loadout = [piece, loose(3, MANA, 7)];
    await rejected('extractGems', 'INSTANCE_MISMATCH', request('loadout', piece, { pieceSlot: 4 }));
    await rejected('extractGems', 'INSTANCE_MISMATCH', request('loadout', piece, { instanceId: id(99) }));
    await rejected('extractGems', 'INSTANCE_MISMATCH', request('stash', piece));
    await rejected('extractGems', 'INSTANCE_MISMATCH', request('loadout', loose(3, MANA, 7)), 409);
    await rejected('extractGems', 'VALIDATION_FAILED', request('loadout', piece, { pieceList: 'preparedEquipment' }), 400);
    equip('weaponSlot1', weapon(0, 5, [socket(MANA, 30)]));
    await rejected('extractGems', 'INSTANCE_MISMATCH', request('loadout', weapon(2, 5, [])));
  });

  await t.test('S7: replay returns the stored outcome without a second write; a reused id with another piece or operation is rejected', async () => {
    const piece = weapon(2, 1, installed()); const other = weapon(3, 2, [socket(MANA, 22)]);
    stored.inventory.loadout = [piece, other];
    const first = await Inventory.extractGems(accountId, request('loadout', piece));
    const replay = await Inventory.extractGems(accountId, request('loadout', piece));
    assert.deepEqual(replay, { ...first, alreadySecured: true });
    assert.equal(writes, 1); assert.equal(stored.revision, 5); assert.equal(stored.appliedShopReceipts.length, 1);
    const before = structuredClone(stored);
    await assert.rejects(() => Inventory.extractGems(accountId, request('loadout', other)), { statusCode: 409, errorCode: 'TRANSACTION_ID_REUSED' });
    await assert.rejects(() => Inventory.removeGems(accountId, request('loadout', piece)), { statusCode: 409, errorCode: 'TRANSACTION_ID_REUSED' });
    assert.deepEqual(stored, before);
  });

  await t.test('S7: stale revision, pending reservation, schema before 5 for a non-weapon, schema before 4 and a lost race reject without changes', async () => {
    const piece = armor(2, 1, [socket(MANA, 20)]);
    const bare = { slot: 2, lootId: 'placeholder_armor', amount: 1, instance: { instanceId: id(1), modifiers: { upgradeLevel: 2 } } };
    stored.inventory.loadout = [piece];
    await rejected('extractGems', 'REVISION_CONFLICT', request('loadout', piece, { expectedRevision: 3 }));
    stored.inventory.pendingReservation = { reservationId: 'r', items: [], preparedEquipment: emptyEquipment() };
    await rejected('extractGems', 'RESERVATION_PENDING', request('loadout', piece));
    stored.inventory.pendingReservation = null;
    loseWrite = true; await rejected('extractGems', 'REVISION_CONFLICT', request('loadout', piece)); loseWrite = false;
    // Sockets on armor exist from schema 5: an older document can only hold a bare armor piece, which is not addressable.
    stored.inventory.loadout = [bare]; stored.inventory.inventorySchemaVersion = 4;
    await rejected('extractGems', 'INVENTORY_MIGRATION_REQUIRED', request('loadout', bare));
    stored.inventory.inventorySchemaVersion = 3;
    await rejected('extractGems', 'INVENTORY_MIGRATION_REQUIRED', request('loadout', bare));
  });

  await t.test('S5: a schema 4 weapon is extracted like at schema 5', async () => {
    stored.inventory.inventorySchemaVersion = 4;
    const piece = weapon(2, 1, [socket(SWIFT, 20)]);
    stored.inventory.loadout = [piece];
    assert.deepEqual((await Inventory.extractGems(accountId, request('loadout', piece))).loadout, [loose(0, SWIFT, 20)]);
  });

  for (const operation of ['extractGems', 'removeGems']) {
    await t.test(`S7: ${operation} validates its DTO`, async () => {
      const piece = weapon(2, 1, installed()); stored.inventory.loadout = [piece];
      for (const patch of [{ transactionId: '' }, { transactionId: 'x'.repeat(129) }, { expectedRevision: -1 }, { expectedRevision: '4' }, { pieceList: 'equipment' },
        { pieceList: undefined }, { pieceSlot: -1 }, { pieceSlot: '2' }, { pieceSlot: undefined }, { instanceId: 'ABC' }, { instanceId: undefined }]) {
        await rejected(operation, 'VALIDATION_FAILED', request('loadout', piece, patch), 400);
      }
      await assert.rejects(() => Inventory[operation](accountId, undefined), { statusCode: 400, errorCode: 'VALIDATION_FAILED' });
    });
  }


  // ---- Equipped pieces (Doc 25 section 11): addressed by pieceList "equipment" + equipmentSlot ----
  await t.test('S5: an equipped piece is destroyed, its equipment slot is freed and its gems go to the loadout with the same identity', async () => {
    const piece = weapon(0, 1, installed());
    equip('weaponSlot1', piece); stored.inventory.loadout = [loose(3, MANA, 7)];
    const response = await Inventory.extractGems(accountId, equippedRequest('weaponSlot1', piece, { pieceSlot: 99 }));
    assert.deepEqual(response.loadout, [loose(0, SWIFT, 20, 'dungeon'), loose(1, PERFECT, 21, 'town', { secondaryEffect: 'FORTITUDE' }), loose(3, MANA, 7)]);
    assert.equal(response.preparedEquipment.weaponSlot1, null); assert.equal(stored.inventory.preparedEquipment.weaponSlot1, null);
    assert.deepEqual(response.extractedGems, [{ slot: 0, lootId: SWIFT, instanceId: id(20) }, { slot: 1, lootId: PERFECT, instanceId: id(21) }]);
    assert.equal(response.destroyedInstanceId, id(1)); assert.equal(response.revision, 5);
    assert.equal(stored.appliedShopReceipts[0].type, 'extract_gems');
    assert.deepEqual(stored.appliedShopReceipts[0].intent, { operation: 'extract', pieceList: 'equipment', equipmentSlot: 'weaponSlot1', instanceId: id(1) },
      'the ignored pieceSlot is not part of the intent');
    assert.equal(stored.inventory.currency, 500); assert.ok(validInventory(stored.inventory));
  });

  await t.test('S5: destroying an equipped piece frees no loadout slot: two gems do not fit in a loadout with one free slot', async () => {
    const piece = weapon(0, 1, installed());
    equip('weaponSlot1', piece); stored.inventory.loadout = fillLoadout(0, 29);
    await rejected('extractGems', 'INVENTORY_FULL', equippedRequest('weaponSlot1', piece));
    stored.inventory.loadout = fillLoadout(0, 28);
    const response = await Inventory.extractGems(accountId, equippedRequest('weaponSlot1', piece));
    assert.equal(response.loadout.length, 30); assert.equal(response.preparedEquipment.weaponSlot1, null);
  });

  await t.test('S5: an equipped armor piece is extracted from its own slot; the other equipped pieces stay', async () => {
    const chest = armor(0, 2, [socket(MANA, 22)]); const sword = weapon(0, 1, [socket(SWIFT, 20)]);
    equip('armor', chest); equip('weaponSlot1', sword);
    const response = await Inventory.extractGems(accountId, equippedRequest('armor', chest));
    assert.equal(response.preparedEquipment.armor, null);
    assert.equal(response.preparedEquipment.weaponSlot1.instance.instanceId, id(1));
    assert.deepEqual(response.loadout, [loose(0, MANA, 22)]);
  });

  await t.test('S6: removing the gems of an equipped piece keeps it equipped with every socket nulled and its upgrades', async () => {
    const piece = armor(0, 1, [socket(MANA, 20), socket(SWIFT, 21), null]);
    equip('armor', piece); stored.inventory.loadout = [loose(2, MANA, 7)];
    const response = await Inventory.removeGems(accountId, equippedRequest('armor', piece));
    assert.deepEqual(response.preparedEquipment.armor, { lootId: 'placeholder_armor', instance: { instanceId: id(1), modifiers: { upgradeLevel: 2, gemSocketCount: 3, gems: [null, null, null] } } });
    assert.deepEqual(stored.inventory.preparedEquipment.armor, response.preparedEquipment.armor);
    assert.equal(response.destroyedGemCount, 2); assert.deepEqual(response.loadout, [loose(2, MANA, 7)]); assert.deepEqual(response.stash, []);
    assert.equal(stored.appliedShopReceipts[0].type, 'remove_gems');
    assert.deepEqual(stored.appliedShopReceipts[0].intent, { operation: 'remove', pieceList: 'equipment', equipmentSlot: 'armor', instanceId: id(1) });
    assert.ok(validInventory(stored.inventory));
  });

  await t.test('S6 (TASK-366): an equipped magic weapon loses every gem at the Blacksmith and stays equipped with its sockets, scaling and imbue', async () => {
    const wand = weapon(0, 1, [socket(MANA, 20), null], 'magic_wand');
    wand.instance.modifiers.imbue = { element: 'FIRE' };
    stored.inventory.inventorySchemaVersion = 6; // an imbuing is valid from schema 6 (IMBUE_SCHEMA)
    equip('weaponSlot1', wand);
    const response = await Inventory.removeGems(accountId, equippedRequest('weaponSlot1', wand));
    assert.equal(response.destroyedGemCount, 1);
    assert.deepEqual(response.preparedEquipment.weaponSlot1, { lootId: 'magic_wand', instance: { instanceId: id(1), modifiers: {
      primary: { attribute: 'intelligence', grade: 'D' }, gemSocketCount: 2, gems: [null, null], imbue: { element: 'FIRE' } } } });
    assert.deepEqual(stored.inventory.preparedEquipment.weaponSlot1, response.preparedEquipment.weaponSlot1);
    assert.ok(validInventory(stored.inventory));
  });

  await t.test('S5/S6: an equipment slot that is empty, holds another instance or is not a slot name is rejected without changes', async () => {
    const piece = weapon(0, 1, installed()); equip('weaponSlot1', piece);
    for (const operation of ['extractGems', 'removeGems']) {
      await rejected(operation, 'INSTANCE_MISMATCH', equippedRequest('weaponSlot2', piece));
      await rejected(operation, 'INSTANCE_MISMATCH', equippedRequest('weaponSlot1', piece, { instanceId: id(99) }));
      await rejected(operation, 'VALIDATION_FAILED', equippedRequest('weaponSlot9', piece), 400);
      await rejected(operation, 'VALIDATION_FAILED', equippedRequest(undefined, piece), 400);
      await rejected(operation, 'VALIDATION_FAILED', equippedRequest('loadout', piece), 400);
    }
    await rejected('extractGems', 'INSTANCE_MISMATCH', { ...request('loadout', piece), pieceList: 'loadout', pieceSlot: 0 });
  });

  await t.test('S7: an equipped extraction is idempotent and a reused id on another equipped slot is TRANSACTION_ID_REUSED', async () => {
    const piece = weapon(0, 1, installed()); equip('weaponSlot1', piece);
    const first = await Inventory.extractGems(accountId, equippedRequest('weaponSlot1', piece));
    const replay = await Inventory.extractGems(accountId, equippedRequest('weaponSlot1', piece));
    assert.deepEqual(replay, { ...first, alreadySecured: true }); assert.equal(writes, 1);
    await assert.rejects(() => Inventory.extractGems(accountId, equippedRequest('weaponSlot2', piece)), { errorCode: 'TRANSACTION_ID_REUSED' });
  });

  await t.test('S7: a pending reservation blocks equipped operations too', async () => {
    const piece = weapon(0, 1, installed()); equip('weaponSlot1', piece);
    stored.inventory.pendingReservation = { reservationId: 'r', items: [], preparedEquipment: emptyEquipment() };
    await rejected('extractGems', 'RESERVATION_PENDING', equippedRequest('weaponSlot1', piece));
    await rejected('removeGems', 'RESERVATION_PENDING', equippedRequest('weaponSlot1', piece));
  });

  // ---- Blacksmith gem removal (S6) ----
  await t.test('S6: a physical weapon loses every gem, keeps its sockets, upgrades and place', async () => {
    const piece = weapon(2, 1, [socket(SWIFT, 20), null, socket(PERFECT, 21, 'dungeon', { secondaryEffect: 'MANA' })]);
    const neighbour = loose(3, MANA, 7);
    stored.inventory.loadout = [piece, neighbour];
    const response = await Inventory.removeGems(accountId, request('loadout', piece));
    assert.equal(response.destroyedGemCount, 2);
    assert.deepEqual(response.loadout, [{ ...piece, instance: { instanceId: id(1), modifiers: { primary: { attribute: 'strength', grade: 'D' }, gemSocketCount: 3, gems: [null, null, null] } } }, neighbour]);
    assert.deepEqual(response.stash, []); assert.equal(response.revision, 5); assert.equal(response.alreadySecured, false);
    assert.equal(stored.inventory.currency, 500, 'removal is free');
    assert.equal(writes, 1); assert.equal(stored.appliedShopReceipts[0].totalAmount, 0); assert.equal(stored.appliedShopReceipts[0].type, 'remove_gems');
    assert.deepEqual(stored.appliedShopReceipts[0].intent, { operation: 'remove', pieceList: 'loadout', pieceSlot: 2, instanceId: id(1) });
    assert.ok(validInventory(stored.inventory));
    assert.equal(JSON.stringify(stored.inventory).includes(id(20)), false, 'a removed gem is destroyed, not returned');
  });

  await t.test('S6: armor and shield (stash) keep upgrade level and socket count; only the gems are nulled', async () => {
    stored.inventory.stash = [armor(1, 1, [socket(MANA, 20), socket(SWIFT, 21), null]), shield(2, 2, [socket(MANA, 22)])];
    const first = await Inventory.removeGems(accountId, request('stash', stored.inventory.stash[0], { transactionId: 'r-1' }));
    assert.deepEqual(first.stash[0].instance.modifiers, { upgradeLevel: 2, gemSocketCount: 3, gems: [null, null, null] });
    assert.equal(first.destroyedGemCount, 2);
    const second = await Inventory.removeGems(accountId, request('stash', stored.inventory.stash[1], { transactionId: 'r-2', expectedRevision: first.revision }));
    assert.deepEqual(second.stash[1].instance.modifiers, { gemSocketCount: 1, gems: [null] });
    assert.equal(second.stash[1].slot, 2); assert.equal(second.stash[0].instance.instanceId, id(1));
    assert.ok(validInventory(stored.inventory));
  });

  // TASK-366 (Doc 23 section 9, Doc 25 section 11): the Blacksmith destroys the gems of any compatible piece, physical or magic.
  for (const pieceList of ['loadout', 'stash']) {
    await t.test(`S6 (TASK-366): a magic weapon in the ${pieceList} loses every gem, keeps sockets, scaling, imbue and slot; its ObjectValue drops by the gems`, async () => {
      const piece = weapon(2, 1, [socket(MANA, 20), null, socket(PERFECT, 21, 'dungeon', { secondaryEffect: 'MANA' })], 'magic_wand');
      piece.instance.modifiers.imbue = { element: 'ICE' };
      stored.inventory.inventorySchemaVersion = 6; // an imbuing is valid from schema 6 (IMBUE_SCHEMA)
      stored.inventory[pieceList] = [piece];
      const valueBefore = objectValue('magic_wand', piece.instance);
      const gemsValue = piece.instance.modifiers.gems.reduce((sum, gem) => sum + socketedGemObjectValue(gem), 0);
      const response = await Inventory.removeGems(accountId, request(pieceList, piece));
      assert.equal(response.destroyedGemCount, 2);
      const kept = response[pieceList][0];
      assert.deepEqual(kept, { slot: 2, lootId: 'magic_wand', amount: 1, instance: { instanceId: id(1), modifiers: {
        primary: { attribute: 'intelligence', grade: 'D' }, gemSocketCount: 3, gems: [null, null, null], imbue: { element: 'ICE' } } } });
      assert.ok(gemsValue > 0);
      assert.equal(objectValue('magic_wand', kept.instance), valueBefore - gemsValue, 'the ObjectValue loses exactly the destroyed gems');
      assert.equal(stored.inventory.currency, 500, 'removal is free');
      assert.equal(writes, 1); assert.equal(stored.appliedShopReceipts[0].type, 'remove_gems');
      assert.ok(validInventory(stored.inventory));
      assert.equal(JSON.stringify(stored.inventory).includes(id(20)), false, 'a removed gem is destroyed, not returned');
    });
  }

  await t.test('S6 (TASK-366): a magic weapon removal replay changes nothing; a gemless magic weapon is still NO_GEMS_INSTALLED', async () => {
    const piece = weapon(2, 1, [socket(MANA, 20)], 'magic_wand'); const empty = weapon(3, 2, [null], 'magic_wand');
    stored.inventory.loadout = [piece, empty];
    const first = await Inventory.removeGems(accountId, request('loadout', piece));
    const replay = await Inventory.removeGems(accountId, request('loadout', piece));
    assert.deepEqual(replay, { ...first, alreadySecured: true }); assert.equal(writes, 1);
    await rejected('removeGems', 'NO_GEMS_INSTALLED', request('loadout', empty, { transactionId: 'r-2', expectedRevision: first.revision }));
  });

  await t.test('S6: a piece without installed gems is rejected NO_GEMS_INSTALLED', async () => {
    const empty = weapon(1, 1, [null, null]);
    stored.inventory.loadout = [empty, plainSword(2, 2)];
    await rejected('removeGems', 'NO_GEMS_INSTALLED', request('loadout', empty));
    await rejected('removeGems', 'NO_GEMS_INSTALLED', request('loadout', plainSword(2, 2)));
  });

  await t.test('S6: replay is idempotent; a piece that is not where the request says is INSTANCE_MISMATCH', async () => {
    const piece = weapon(2, 1, installed()); stored.inventory.loadout = [piece];
    const first = await Inventory.removeGems(accountId, request('loadout', piece));
    const replay = await Inventory.removeGems(accountId, request('loadout', piece));
    assert.deepEqual(replay, { ...first, alreadySecured: true }); assert.equal(writes, 1);
    await assert.rejects(() => Inventory.removeGems(accountId, request('stash', piece, { transactionId: 'r-9', expectedRevision: 5 })), { errorCode: 'INSTANCE_MISMATCH' });
  });

  await t.test('S6: stale revision, pending reservation, lost race and schema gates reject without changes', async () => {
    const piece = weapon(2, 1, installed()); stored.inventory.loadout = [piece];
    await rejected('removeGems', 'REVISION_CONFLICT', request('loadout', piece, { expectedRevision: 3 }));
    stored.inventory.pendingReservation = { reservationId: 'r', items: [], preparedEquipment: emptyEquipment() };
    await rejected('removeGems', 'RESERVATION_PENDING', request('loadout', piece));
    stored.inventory.pendingReservation = null;
    loseWrite = true; await rejected('removeGems', 'REVISION_CONFLICT', request('loadout', piece)); loseWrite = false;
    const chest = { slot: 3, lootId: 'placeholder_armor', amount: 1, instance: { instanceId: id(3), modifiers: { upgradeLevel: 1 } } };
    stored.inventory.loadout = [chest]; stored.inventory.inventorySchemaVersion = 4;
    await rejected('removeGems', 'INVENTORY_MIGRATION_REQUIRED', request('loadout', chest));
  });
});
