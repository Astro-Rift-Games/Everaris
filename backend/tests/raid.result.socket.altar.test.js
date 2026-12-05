'use strict';
// TASK-349 (Doc 25 section 7): the Dungeon Altar unlocks sockets beyond the NPC-unlockable count, spends materials and can
// destroy a sacrificed backpack piece, all inside the Raid. This file PINS the extraction behavior that relies on (no backend
// change): a returned piece is validated per piece against its maximum and its owner schema, and a result is never compared
// with what the Raid admitted (the host is trusted). Nothing here is new behavior, so there is no RED.
//
// Already pinned elsewhere and not repeated: the per-kind maximum accepted and maximum + 1 rejected at schema 5, in the Raid result
// shape, for items and equipment (item.instances.sockets.test.js); a legacy-format commit that returns fewer items than the
// reservation held (extraction.commit.test.js, "admitted reservation is consumed by authoritative extraction"). What is added
// here: the same contract at the live schema 6, stated against the NPC-unlockable count, and the missing instance-format commit.
const test = require('node:test');
const assert = require('node:assert/strict');
const Character = require('../src/models/Character');
const AuthoritativeExtractionResult = require('../src/models/AuthoritativeExtractionResult');
const ExtractionCommitService = require('../src/services/ExtractionCommitService');
const sockets = require('../src/config/gemSockets');
const { SOCKETS_SCHEMA, IMBUE_SCHEMA, validateResultItems, validateResultEquipment, validInventory } = require('../src/services/ItemInstances');
const { EQUIPMENT_SLOTS } = require('../src/config/equipmentSlots');

const FRAGMENT = 'RES_RUNE_FRAGMENT';
const ATTUNEMENT = 'RES_ATTUNEMENT_GEM';
const id = n => n.toString(16).padStart(24, '0');
const rejected = { errorCode: 'INVALID_INVENTORY' };
const noEquipment = () => Object.fromEntries(EQUIPMENT_SLOTS.map(slot => [slot, null]));

// One piece per kind: its LOOT id, the result-shape modifiers for `count` sockets and the equipment slot that accepts it.
const PIECES = Object.freeze([
  { kind: 'weapon', lootId: 'arming_sword', slot: 'weaponSlot1', modifiers: count => ({ gemSocketCount: count, gems: Array(count).fill(null) }) },
  { kind: 'shield', lootId: 'shield', slot: 'offHand1', modifiers: count => ({ gemSocketCount: count, gems: Array(count).fill(null) }) },
  { kind: 'chest', lootId: 'placeholder_armor', slot: 'armor', modifiers: count => ({ upgradeLevel: 0, gemSocketCount: count, gems: Array(count).fill(null) }) },
  { kind: 'gloves', lootId: 'placeholder_gloves', slot: 'gloves', modifiers: count => ({ upgradeLevel: 0, gemSocketCount: count, gems: Array(count).fill(null) }) },
  { kind: 'helmet', lootId: 'placeholder_helmet', slot: 'helmet', modifiers: count => ({ upgradeLevel: 0, gemSocketCount: count, gems: Array(count).fill(null) }) },
  { kind: 'boots', lootId: 'placeholder_boots', slot: 'boots', modifiers: count => ({ upgradeLevel: 0, gemSocketCount: count, gems: Array(count).fill(null) }) }
]);
const byKind = kind => PIECES.find(piece => piece.kind === kind);
const itemOf = (piece, count) => [{ lootId: piece.lootId, amount: 1, modifiers: piece.modifiers(count) }];
const equipmentOf = (piece, count) => ({ ...noEquipment(), [piece.slot]: { lootId: piece.lootId, modifiers: piece.modifiers(count) } });

for (const schema of [SOCKETS_SCHEMA, IMBUE_SCHEMA]) {
  test(`schema ${schema}: a returned piece with an Altar-unlocked socket count (above the NPC count, within the maximum) is accepted`, () => {
    // The Altar unlocks the sockets the NPCs do not: weapon 3 and 4, shield 3 and 4, chest 3 to 5, gloves and boots 2, helmet 1.
    for (const piece of PIECES) {
      const npc = sockets.npcUnlockableSocketCount(piece.kind);
      const max = sockets.maxSockets(piece.kind);
      for (let count = npc + 1; count <= max; count++) {
        assert.deepEqual(validateResultItems(itemOf(piece, count), schema), itemOf(piece, count), `${piece.kind} item with ${count} sockets`);
        assert.deepEqual(validateResultEquipment(equipmentOf(piece, count), schema), equipmentOf(piece, count), `${piece.kind} equipped with ${count} sockets`);
      }
    }
    // The three counts named by the task, spelled out so a change of a table cannot silently weaken them.
    assert.equal(validateResultItems(itemOf(byKind('weapon'), 4), schema)[0].modifiers.gemSocketCount, 4);
    assert.equal(validateResultItems(itemOf(byKind('chest'), 5), schema)[0].modifiers.gemSocketCount, 5);
    assert.equal(validateResultItems(itemOf(byKind('helmet'), 1), schema)[0].modifiers.gemSocketCount, 1);
  });

  test(`schema ${schema}: a returned piece with one socket more than its maximum is rejected, as an item and as equipment`, () => {
    for (const piece of PIECES) {
      const over = sockets.maxSockets(piece.kind) + 1;
      assert.throws(() => validateResultItems(itemOf(piece, over), schema), rejected, `${piece.kind} item with ${over} sockets`);
      assert.throws(() => validateResultEquipment(equipmentOf(piece, over), schema), rejected, `${piece.kind} equipped with ${over} sockets`);
    }
  });
}

// Instance-format commit: the Raid admitted materials, a piece to sacrifice and two equipped pieces; the Altar spent two
// Rune Fragments and the Attunement Gem, destroyed the sacrificed piece and the host returns the target with one socket more.
function altarCharacter(version) {
  const reservation = {
    reservationId: 'altar-reservation', raidId: 'altar-raid', admittedAt: new Date('2026-12-05T12:00:00.000Z'),
    items: [
      { slot: 0, lootId: FRAGMENT, amount: 3 },
      { slot: 1, lootId: ATTUNEMENT, amount: 1 },
      { slot: 2, lootId: 'placeholder_boots', amount: 1, instance: { instanceId: id(10), modifiers: { upgradeLevel: 0 } } }
    ],
    preparedEquipment: {
      ...noEquipment(),
      weaponSlot1: { lootId: 'arming_sword', instance: { instanceId: id(11), modifiers: { gemSocketCount: 3, gems: [null, null, null] } } },
      helmet: { lootId: 'placeholder_helmet', instance: { instanceId: id(12), modifiers: { upgradeLevel: 0 } } }
    }
  };
  const inventory = { inventorySchemaVersion: version, stash: [], loadout: [], preparedEquipment: noEquipment(), pendingReservation: reservation, appliedExtractionReceipts: [] };
  assert.equal(validInventory(inventory), true, 'the admitted inventory is itself valid');
  const doc = {
    accountId: 'acc-altar', level: 1, experience: 0, revision: 1, lastAppliedProgressionResultSequence: 0, lastProgressionReceipt: null, appliedProgressionReceipts: [],
    characterAttributes: { vitality: 5, resistance: 5, strength: 5, dexterity: 5, intelligence: 5, luck: 5, availablePoints: 0 },
    inventory
  };
  doc.markModified = () => {};
  doc.save = async function () { return this; };
  return doc;
}

for (const schema of [SOCKETS_SCHEMA, IMBUE_SCHEMA]) {
  test(`schema ${schema} extraction: socket count above the NPC count, materials spent, a sacrificed piece and an equipped piece that do not come back are all committed`, async t => {
    const originals = {
      findOne: Character.findOne, findOneAndUpdate: Character.findOneAndUpdate,
      authFindOne: AuthoritativeExtractionResult.findOne, authFindOneAndUpdate: AuthoritativeExtractionResult.findOneAndUpdate
    };
    t.after(() => {
      Character.findOne = originals.findOne; Character.findOneAndUpdate = originals.findOneAndUpdate;
      AuthoritativeExtractionResult.findOne = originals.authFindOne; AuthoritativeExtractionResult.findOneAndUpdate = originals.authFindOneAndUpdate;
    });
    const character = altarCharacter(schema);
    // Returned: one of the three Rune Fragments (two spent), no Attunement Gem (spent), the sacrificed boots gone, the weapon with a
    // fourth socket (Altar), a chest piece with five (Altar) and the equipped helmet missing.
    const authResult = {
      raidId: 'altar-raid', accountId: 'acc-altar', reservationId: 'altar-reservation', experienceGranted: 0, consumed: false,
      items: [{ lootId: FRAGMENT, amount: 1 }, ...itemOf(byKind('chest'), 5)],
      preparedEquipment: { ...noEquipment(), weaponSlot1: { lootId: 'arming_sword', modifiers: byKind('weapon').modifiers(4) } }
    };
    AuthoritativeExtractionResult.findOne = async () => authResult;
    AuthoritativeExtractionResult.findOneAndUpdate = async (query, update) => Object.assign(authResult, update.$set);
    Character.findOne = async () => character;
    let written;
    Character.findOneAndUpdate = async (query, update) => {
      written = update;
      character.inventory.loadout = update.$set['inventory.loadout'];
      character.inventory.preparedEquipment = update.$set['inventory.preparedEquipment'];
      character.inventory.pendingReservation = null;
      character.inventory.appliedExtractionReceipts.push(...update.$push['inventory.appliedExtractionReceipts'].$each);
      return character;
    };

    const result = await ExtractionCommitService.commit('acc-altar', { raidId: 'altar-raid', resultSequence: 1 });

    assert.equal(result.alreadySecured, false);
    assert.ok(written, 'the character write happened');
    const loadout = result.loadout;
    assert.deepEqual(loadout.map(entry => entry.lootId).sort(), [FRAGMENT, 'placeholder_armor'].sort(), 'only what the host returned is stored');
    assert.equal(loadout.find(entry => entry.lootId === FRAGMENT).amount, 1, 'fewer materials than were admitted');
    assert.equal(loadout.find(entry => entry.lootId === 'placeholder_armor').instance.modifiers.gemSocketCount, 5, 'five sockets on a chest piece');
    const equipped = character.inventory.preparedEquipment;
    assert.equal(equipped.weaponSlot1.lootId, 'arming_sword');
    assert.equal(equipped.weaponSlot1.instance.modifiers.gemSocketCount, 4, 'four sockets on the weapon');
    assert.equal(equipped.helmet, null, 'an equipped piece that does not come back is not restored from the reservation');
    assert.equal(character.inventory.pendingReservation, null);
    assert.equal(character.inventory.appliedExtractionReceipts.length, 1);
    assert.equal(validInventory(character.inventory), true, 'the committed inventory is valid');
  });
}
