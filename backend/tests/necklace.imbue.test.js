'use strict';

// US-95 / TASK-369 T7 (backend): the defensive elemental imbuing of the necklace.
// Specs: S12 (imbue or replace for 350 Gold and one elemental gem; no Gold, no gem of the element or no valid necklace is rejected with no change; repeating a
// confirmed operation does not execute it again), S13 (the imbuing adds a fixed 180 to the necklace ObjectValue for the four elements and replacing it never
// accumulates) and the backend half of S14 (the imbuing survives validation, storage, hydration, the admission snapshot and the extraction result).
// Game Design: Doc 25 section 10 (imbuing is compatible with weapons, shields, armor and necklaces), Doc 09 sections 18.1 and 24.
// The resistance itself (S9-S11) is Unity-side; the Unity half of S14 lives in the EditMode and PlayMode fixtures of the same unit.
//
// Batched TDD: tests marked "(guard)" pass before the implementation on purpose (default-deny characterization of what must stay refused or behaviour that must
// not move); each section also holds assertions that fail at RED, so the section as a whole discriminates.

const test = require('node:test');
const assert = require('node:assert/strict');
const mongoose = require('mongoose');
const Character = require('../src/models/Character');
const Inventory = require('../src/services/InventoryService');
const EconomyTelemetry = require('../src/services/EconomyTelemetry');
const Session = require('../src/services/SessionTicketService');
const { EQUIPMENT_SLOTS } = require('../src/config/equipmentSlots');
const { EQUIPMENT_TEMPLATES } = require('../src/config/shopCatalog');
const { IMBUE_SCHEMA, ARMOR_CATEGORIES, PROVENANCE_SCHEMA, isImbuablePiece, validModifiers, validInventory, validateResultItems, validateResultEquipment,
  createInstance, resultEquipmentToInstances, equipmentToResult } = require('../src/services/ItemInstances');
const { planImbue } = require('../src/services/GemOperations');
const { objectValue } = require('../src/services/ItemUpgrades');

const NECKLACES = Object.freeze(['vitality_necklace', 'endurance_necklace', 'arcane_necklace', 'protection_necklace', 'mystic_necklace']);
const NECKLACE = 'vitality_necklace';
const ELEMENTS = Object.freeze(['FIRE', 'ICE', 'LIGHTNING', 'TOXIC']);
const TRAINING = Object.freeze(['training_short_sword', 'training_dagger', 'training_wand']);
const FORT = 'GEM_FORTITUDE_FRAGMENT';
const FORT_GEM = 'GEM_FORTITUDE_GEM';
const GOLD = 350;
const OBJECT_VALUE = 180;

const id = n => n.toString(16).padStart(24, '0');
const accountId = new mongoose.Types.ObjectId().toString();
const emptyEquipment = () => Object.fromEntries(EQUIPMENT_SLOTS.map(slot => [slot, null]));
const elemental = element => `GEM_${element}_GEM`;
const socket = (n, lootId = FORT) => ({ instanceId: id(n), lootId, origin: 'town' });
const oneSocket = gem => ({ gemSocketCount: 1, gems: [gem] });
const imbueOf = element => ({ element });
const bySlot = list => [...list].sort((a, b) => a.slot - b.slot);
const RESPONSE_KEYS = ['alreadySecured', 'consumedGemInstanceId', 'currency', 'goldSpent', 'imbue', 'loadout', 'revision', 'stash'];

// ---------------------------------------------------------------------------------------------------------------------
// M1: eligibility
// ---------------------------------------------------------------------------------------------------------------------

test('M1: every necklace is an imbuable piece, a training weapon is not, and the other pieces keep their verdict', () => {
  for (const lootId of NECKLACES) assert.equal(isImbuablePiece(lootId), true, lootId);
  for (const lootId of TRAINING) assert.equal(isImbuablePiece(lootId), false, lootId);
  for (const [lootId, template] of Object.entries(EQUIPMENT_TEMPLATES)) {
    assert.equal(isImbuablePiece(lootId), !TRAINING.includes(lootId), `${lootId} (${template.category})`);
  }
  for (const lootId of ['GEM_FIRE_GEM', 'RES_WITHERED_BONE', 'unknown_necklace', '', undefined, null]) assert.equal(isImbuablePiece(lootId), false);
});

test('M1 (guard): a necklace is not an armor piece and has no upgrade level, imbued or not', () => {
  assert.equal(ARMOR_CATEGORIES.includes('Necklace'), false);
  for (const schema of [IMBUE_SCHEMA, PROVENANCE_SCHEMA]) {
    for (const lootId of NECKLACES) {
      assert.equal(validModifiers(lootId, { upgradeLevel: 0, imbue: imbueOf('FIRE') }, 'instance', schema), false, `${lootId} v${schema} stored`);
      assert.equal(validModifiers(lootId, { upgradeLevel: 0, imbue: imbueOf('FIRE') }, 'result', schema), false, `${lootId} v${schema} result`);
      assert.equal(validModifiers(lootId, { upgradeLevel: 1, gemSocketCount: 1, gems: [null], imbue: imbueOf('FIRE') }, 'instance', schema), false);
      assert.equal(validModifiers(lootId, { primary: { attribute: 'strength', grade: 'E' }, imbue: imbueOf('FIRE') }, 'instance', schema), false, 'no scaling');
    }
  }
});

// ---------------------------------------------------------------------------------------------------------------------
// Modifier shapes (D-a): absent; { imbue }; one socket; one socket plus imbue. Never upgradeLevel or scaling. `imbue` only from schema 6.
// ---------------------------------------------------------------------------------------------------------------------

for (const schema of [IMBUE_SCHEMA, PROVENANCE_SCHEMA]) {
  test(`schema ${schema}: a necklace carries its imbuing alone (no socket) or with its socket, for every element, in the stored and the Raid result shape`, () => {
    for (const lootId of NECKLACES) {
      for (const element of ELEMENTS) {
        const imbue = imbueOf(element);
        assert.equal(validModifiers(lootId, { imbue }, 'instance', schema), true, `${lootId} ${element} imbue alone, stored`);
        assert.equal(validModifiers(lootId, { imbue }, 'result', schema), true, `${lootId} ${element} imbue alone, result`);
        assert.equal(validModifiers(lootId, { ...oneSocket(null), imbue }, 'instance', schema), true, `${lootId} ${element} empty socket, stored`);
        assert.equal(validModifiers(lootId, { ...oneSocket(null), imbue }, 'result', schema), true, `${lootId} ${element} empty socket, result`);
      }
    }
    for (const element of ELEMENTS) {
      assert.equal(validModifiers(NECKLACE, { ...oneSocket(socket(1)), imbue: imbueOf(element) }, 'instance', schema), true, `${element} with an installed gem`);
      assert.equal(validModifiers(NECKLACE, { ...oneSocket(FORT), imbue: imbueOf(element) }, 'result', schema), true, `${element} with an installed gem, result`);
    }
  });

  test(`schema ${schema} (guard): a necklace without an imbuing validates exactly as before`, () => {
    for (const lootId of NECKLACES) {
      assert.equal(validModifiers(lootId, undefined, 'instance', schema), true);
      assert.equal(validModifiers(lootId, oneSocket(null), 'instance', schema), true);
      assert.equal(validModifiers(lootId, {}, 'instance', schema), false, 'an empty object is not "no modifiers"');
      assert.equal(validModifiers(lootId, { gemSocketCount: 0, gems: [] }, 'instance', schema), false, 'an explicit zero count stays invalid');
    }
  });

  test(`schema ${schema}: a malformed imbuing or a malformed necklace around it is rejected`, () => {
    const element = imbueOf('FIRE');
    const refused = [
      { imbue: imbueOf('WIND') }, { imbue: imbueOf('fire') }, { imbue: imbueOf('GEM_FIRE_GEM') }, { imbue: imbueOf(undefined) }, { imbue: imbueOf(null) },
      { imbue: { element: 'FIRE', level: 1 } }, { imbue: { element: 'FIRE', percent: 0.15 } }, { imbue: { level: 1 } }, { imbue: {} }, { imbue: null },
      { imbue: undefined }, { imbue: [] }, { imbue: 'FIRE' }, { imbue: 1 },
      { ...oneSocket(null), imbue: { element: 'ICE', level: 3 } },
      { gemSocketCount: 0, gems: [], imbue: element }, { gemSocketCount: 2, gems: [null, null], imbue: element },
      { gemSocketCount: 1, gems: [], imbue: element }, { gemSocketCount: 1, imbue: element }, { gems: [null], imbue: element },
      { imbue: element, extra: true }, { ...oneSocket(null), imbue: element, extra: true }
    ];
    for (const modifiers of refused) {
      for (const shape of ['instance', 'result']) assert.equal(validModifiers(NECKLACE, modifiers, shape, schema), false, `${shape} ${JSON.stringify(modifiers)}`);
    }
    assert.equal(validModifiers(NECKLACE, { ...oneSocket(socket(1, elemental('FIRE'))), imbue: element }, 'instance', schema), false, 'an elemental gem is never socketed');
    assert.equal(validModifiers(NECKLACE, { ...oneSocket(elemental('ICE')), imbue: element }, 'result', schema), false);
  });
}

test('the imbuing of a necklace exists only from schema 6: earlier contracts, and a caller that names no schema, reject it', () => {
  const modifiers = { imbue: imbueOf('ICE') };
  const withSocket = { ...oneSocket(null), imbue: imbueOf('ICE') };
  for (const schema of [4, 5]) {
    assert.equal(validModifiers(NECKLACE, modifiers, 'instance', schema), false, `v${schema} alone`);
    assert.equal(validModifiers(NECKLACE, withSocket, 'instance', schema), false, `v${schema} with socket`);
    assert.equal(validModifiers(NECKLACE, withSocket, 'result', schema), false, `v${schema} result`);
  }
  assert.equal(validModifiers(NECKLACE, modifiers, 'instance'), false, 'no schema argument: the strict pre-5 contract');
  assert.equal(validModifiers(NECKLACE, withSocket, 'result'), false);
  assert.throws(() => createInstance(NECKLACE, withSocket, { schema: 5 }), { errorCode: 'INVALID_INVENTORY' });
  assert.throws(() => validateResultItems([{ lootId: NECKLACE, amount: 1, modifiers }], 5), { errorCode: 'INVALID_INVENTORY' });
});

test('the shield, the weapon and the armor pieces keep their canonical imbuing forms (regression)', () => {
  const fire = imbueOf('FIRE');
  assert.equal(validModifiers('shield', { imbue: fire }, 'instance', 6), true);
  assert.equal(validModifiers('placeholder_armor', { imbue: fire }, 'instance', 6), false, 'armor keeps its upgrade level');
  assert.equal(validModifiers('arming_sword', { imbue: fire }, 'instance', 6), false, 'a weapon still declares its sockets');
  assert.equal(validModifiers(TRAINING[0], { gemSocketCount: 0, gems: [], imbue: fire }, 'instance', 6), false, 'a training weapon is still not imbuable');
});

// ---------------------------------------------------------------------------------------------------------------------
// S14 (backend): stored inventories, Raid result, admission snapshot, extraction result and Character hydration
// ---------------------------------------------------------------------------------------------------------------------

test('S14: a stored inventory validates an imbued necklace in the stash, the loadout, the equipped slot and the pending reservation', () => {
  const unit = (slot, n, modifiers) => ({ slot, lootId: NECKLACE, amount: 1, instance: { instanceId: id(n), ...(modifiers === undefined ? {} : { modifiers }) } });
  const worn = (n, modifiers) => ({ lootId: NECKLACE, instance: { instanceId: id(n), ...(modifiers === undefined ? {} : { modifiers }) } });
  const inventory = (version, parts) => ({ inventorySchemaVersion: version, stash: [], loadout: [], preparedEquipment: emptyEquipment(), pendingReservation: null, ...parts });
  for (const version of [IMBUE_SCHEMA, PROVENANCE_SCHEMA]) {
    const alone = { imbue: imbueOf('LIGHTNING') };
    const both = { ...oneSocket(socket(90)), imbue: imbueOf('TOXIC') };
    assert.equal(validInventory(inventory(version, { stash: [unit(0, 1, alone)] })), true, `v${version} stash`);
    assert.equal(validInventory(inventory(version, { loadout: [unit(0, 1, both)] })), true, `v${version} loadout`);
    assert.equal(validInventory(inventory(version, { preparedEquipment: { ...emptyEquipment(), necklace: worn(1, alone) } })), true, `v${version} equipped`);
    assert.equal(validInventory(inventory(version, { preparedEquipment: { ...emptyEquipment(), necklace: worn(1, both) } })), true, `v${version} equipped with a socket`);
    assert.equal(validInventory(inventory(version, { pendingReservation: { reservationId: 'r', items: [unit(0, 2, alone)],
      preparedEquipment: { ...emptyEquipment(), necklace: worn(3, both) } } })), true, `v${version} reservation`);
    assert.equal(validInventory(inventory(version, { stash: [unit(0, 1, { imbue: imbueOf('WIND') })] })), false, `v${version} bad element`);
    assert.equal(validInventory(inventory(version, { preparedEquipment: { ...emptyEquipment(), necklace: worn(1, { upgradeLevel: 0, imbue: imbueOf('FIRE') }) } })), false);
  }
  assert.equal(validInventory(inventory(5, { stash: [unit(0, 1, { imbue: imbueOf('FIRE') })] })), false, 'a v5 document cannot hold it');
});

test('S14: the imbued necklace round-trips through the Raid result shape and back into instances, keeping the element and the socket', () => {
  for (const element of ELEMENTS) {
    const prepared = { ...emptyEquipment(),
      necklace: { lootId: NECKLACE, instance: { instanceId: id(1), modifiers: { ...oneSocket(socket(2, FORT_GEM)), imbue: imbueOf(element) } } } };
    const asResult = equipmentToResult(prepared);
    assert.deepEqual(asResult.necklace, { lootId: NECKLACE, modifiers: { gemSocketCount: 1, gems: [FORT_GEM], imbue: imbueOf(element) } }, element);
    assert.equal(JSON.stringify(asResult).includes('instanceId'), false, 'the Raid result is ID-free');
    assert.deepEqual(validateResultEquipment(asResult, IMBUE_SCHEMA), asResult);
    const issued = resultEquipmentToInstances(asResult, { schema: IMBUE_SCHEMA });
    assert.deepEqual(issued.necklace.instance.modifiers.imbue, imbueOf(element));
    assert.equal(issued.necklace.instance.modifiers.gems[0].lootId, FORT_GEM);
    assert.notEqual(issued.necklace.instance.instanceId, id(1), 'the Raid boundary re-issues identity');
    assert.equal(validInventory({ inventorySchemaVersion: IMBUE_SCHEMA, stash: [], loadout: [], preparedEquipment: issued, pendingReservation: null }), true);
    assert.throws(() => validateResultEquipment(asResult, 5), { errorCode: 'INVALID_INVENTORY' }, 'a v5 owner cannot receive it');
  }
});

test('S14: a socketless imbued necklace is exactly { imbue } on every boundary and never gains upgradeLevel or socket fields', () => {
  const prepared = { ...emptyEquipment(), necklace: { lootId: NECKLACE, instance: { instanceId: id(1), modifiers: { imbue: imbueOf('ICE') } } } };
  const asResult = equipmentToResult(prepared);
  assert.deepEqual(asResult.necklace, { lootId: NECKLACE, modifiers: { imbue: imbueOf('ICE') } });
  const issued = resultEquipmentToInstances(asResult, { schema: IMBUE_SCHEMA });
  assert.deepEqual(issued.necklace.instance.modifiers, { imbue: imbueOf('ICE') });
  assert.deepEqual(Object.keys(createInstance(NECKLACE, { imbue: imbueOf('FIRE') }, { schema: IMBUE_SCHEMA }).modifiers), ['imbue']);
  const items = validateResultItems([{ lootId: NECKLACE, amount: 1, modifiers: { imbue: imbueOf('TOXIC') } }], IMBUE_SCHEMA);
  assert.deepEqual(items[0].modifiers, { imbue: imbueOf('TOXIC') });
  assert.notEqual(items[0].modifiers, undefined);
});

test('S14: createInstance keeps the imbuing of a necklace at schema 6 and never invents one', () => {
  const created = createInstance(NECKLACE, { ...oneSocket(FORT), imbue: imbueOf('LIGHTNING') }, { schema: IMBUE_SCHEMA });
  assert.deepEqual(created.modifiers.imbue, imbueOf('LIGHTNING'));
  assert.equal(created.modifiers.gems[0].lootId, FORT);
  assert.equal(createInstance(NECKLACE, undefined, { schema: IMBUE_SCHEMA }).modifiers, undefined, 'a plain necklace stays plain');
  assert.equal(Object.hasOwn(createInstance(NECKLACE, oneSocket(null), { schema: IMBUE_SCHEMA }).modifiers, 'imbue'), false);
  assert.throws(() => createInstance(NECKLACE, { imbue: { element: 'FIRE', level: 2 } }, { schema: IMBUE_SCHEMA }), { errorCode: 'INVALID_INVENTORY' });
});

test('S14: Character documents hydrate an imbued necklace in every ownership location at schema 6 and 7, and refuse it below', () => {
  const make = (inv, version = IMBUE_SCHEMA) => new Character({ accountId: new mongoose.Types.ObjectId(), name: 'Necklace', inventory: { inventorySchemaVersion: version, ...inv } });
  const unit = (n, modifiers) => ({ slot: 0, lootId: NECKLACE, amount: 1, instance: { instanceId: id(n), modifiers } });
  const owned = {
    stash: [unit(1, { imbue: imbueOf('ICE') })], loadout: [{ ...unit(2, { ...oneSocket(null), imbue: imbueOf('FIRE') }), slot: 1 }],
    preparedEquipment: { necklace: { lootId: NECKLACE, instance: { instanceId: id(3), modifiers: { imbue: imbueOf('TOXIC') } } } },
    pendingReservation: { reservationId: 'r', items: [{ ...unit(4, { imbue: imbueOf('LIGHTNING') }), slot: 2 }] }
  };
  for (const version of [IMBUE_SCHEMA, PROVENANCE_SCHEMA]) assert.equal(make(owned, version).validateSync(), undefined, `v${version}`);
  assert.ok(make(owned, 5).validateSync(), 'the same document is not a v5 document');
  const hydrated = make(owned).toObject();
  assert.deepEqual(hydrated.inventory.preparedEquipment.necklace.instance.modifiers, { imbue: imbueOf('TOXIC') }, 'stored equipment keeps the imbuing');
  assert.deepEqual(hydrated.inventory.stash[0].instance.modifiers, { imbue: imbueOf('ICE') });
  assert.ok(make({ stash: [unit(1, { imbue: { element: 'ICE', level: 2 } })] }).validateSync(), 'a stored level is still invalid');
});

test('S14: the admission ticket of a reservation carries the necklace imbuing ID-free and the Raid result validator accepts that same shape back', async t => {
  const originals = { find: Character.findOne, update: Character.findOneAndUpdate, exists: Character.exists };
  t.after(() => { Character.findOne = originals.find; Character.findOneAndUpdate = originals.update; Character.exists = originals.exists; });
  const worn = { lootId: NECKLACE, instance: { instanceId: id(5), modifiers: { ...oneSocket(socket(6, FORT_GEM)), imbue: imbueOf('ICE') } } };
  const stored = { _id: new mongoose.Types.ObjectId().toString(), accountId, name: 'Necklace', revision: 4, level: 1, experience: 0,
    characterAttributes: { availablePoints: 0 }, appliedShopReceipts: [], appliedProgressionReceipts: [],
    inventory: { inventorySchemaVersion: IMBUE_SCHEMA, currency: 0, stash: [], loadout: [], preparedEquipment: { ...emptyEquipment(), weaponSlot1: { lootId: 'arming_sword', instance: { instanceId: id(4), modifiers: { gemSocketCount: 0, gems: [] } } }, necklace: worn },
      pendingReservation: null, buyback: { sessionEpoch: 'town', entries: [] }, appliedExtractionReceipts: [] } };
  Character.exists = async () => false;
  Character.findOne = async () => structuredClone(stored);
  Character.findOneAndUpdate = async (filter, update) => {
    if (filter.revision !== stored.revision) return null;
    for (const [key, value] of Object.entries(update.$set || {})) {
      const parts = key.split('.'); let object = stored;
      for (const part of parts.slice(0, -1)) object = object[part];
      object[parts.at(-1)] = structuredClone(value);
    }
    stored.revision += update.$inc?.revision ?? 0;
    return structuredClone(stored);
  };
  await Inventory.savePendingReservation(accountId, 'reserve');
  assert.deepEqual(stored.inventory.pendingReservation.preparedEquipment.necklace, worn, 'the reservation keeps the full instance');
  stored.inventory.pendingReservation.raidId = 'raid-ABC123';
  const ticket = await Session.issueRaidAdmissionTicket(accountId, 'ABC123', 'reserve');
  const expected = { lootId: NECKLACE, modifiers: { gemSocketCount: 1, gems: [FORT_GEM], imbue: imbueOf('ICE') } };
  assert.deepEqual(ticket.snapshot.preparedEquipment.necklace, expected);
  assert.deepEqual(Session.verifyRaidAdmissionTicket(ticket.ticket, 'ABC123').snapshot.preparedEquipment.necklace, expected, 'the signed token round-trips it');
  assert.equal(JSON.stringify(ticket.snapshot.preparedEquipment.necklace).includes('instanceId'), false);
  assert.deepEqual(validateResultEquipment({ necklace: ticket.snapshot.preparedEquipment.necklace }, IMBUE_SCHEMA).necklace, expected);
});

test('S14: an extraction commit stores the necklace that came back imbued, socketless as exactly { imbue }, and refuses an upgrade level around it', async t => {
  const AuthoritativeExtractionResult = require('../src/models/AuthoritativeExtractionResult');
  const ExtractionCommitService = require('../src/services/ExtractionCommitService');
  const originals = { findOne: Character.findOne, findOneAndUpdate: Character.findOneAndUpdate,
    authFindOne: AuthoritativeExtractionResult.findOne, authFindOneAndUpdate: AuthoritativeExtractionResult.findOneAndUpdate };
  t.after(() => {
    Character.findOne = originals.findOne; Character.findOneAndUpdate = originals.findOneAndUpdate;
    AuthoritativeExtractionResult.findOne = originals.authFindOne; AuthoritativeExtractionResult.findOneAndUpdate = originals.authFindOneAndUpdate;
  });
  const commit = necklaceModifiers => {
    const doc = {
      accountId: 'acc-necklace-imbue', level: 1, experience: 0, revision: 1, lastAppliedProgressionResultSequence: 0, lastProgressionReceipt: null, appliedProgressionReceipts: [],
      characterAttributes: { vitality: 5, resistance: 5, strength: 5, dexterity: 5, intelligence: 5, luck: 5, availablePoints: 0 },
      inventory: { inventorySchemaVersion: IMBUE_SCHEMA, stash: [], loadout: [], appliedExtractionReceipts: [], preparedEquipment: emptyEquipment(),
        pendingReservation: { reservationId: 'imbue-necklace', raidId: 'imbue-necklace-raid', admittedAt: new Date('2026-12-11T12:00:00.000Z'), items: [],
          preparedEquipment: { ...emptyEquipment(), necklace: { lootId: NECKLACE, instance: { instanceId: id(11) } } } } }
    };
    doc.markModified = () => {}; doc.save = async function save() { return this; };
    let writes = 0;
    const authResult = { raidId: 'imbue-necklace-raid', accountId: 'acc-necklace-imbue', reservationId: 'imbue-necklace', experienceGranted: 0, consumed: false, items: [],
      preparedEquipment: { ...emptyEquipment(), necklace: { lootId: NECKLACE, modifiers: necklaceModifiers } } };
    AuthoritativeExtractionResult.findOne = async () => authResult;
    AuthoritativeExtractionResult.findOneAndUpdate = async (query, update) => Object.assign(authResult, update.$set);
    Character.findOne = async () => doc;
    Character.findOneAndUpdate = async (query, update) => {
      writes++;
      doc.inventory.loadout = update.$set['inventory.loadout'];
      doc.inventory.preparedEquipment = update.$set['inventory.preparedEquipment'];
      doc.inventory.pendingReservation = null;
      doc.inventory.appliedExtractionReceipts.push(...update.$push['inventory.appliedExtractionReceipts'].$each);
      return doc;
    };
    return { doc, writes: () => writes, run: () => ExtractionCommitService.commit('acc-necklace-imbue', { raidId: 'imbue-necklace-raid', resultSequence: 1 }) };
  };
  const socketless = commit({ imbue: imbueOf('LIGHTNING') });
  await socketless.run();
  assert.deepEqual(socketless.doc.inventory.preparedEquipment.necklace.instance.modifiers, { imbue: imbueOf('LIGHTNING') });
  assert.match(socketless.doc.inventory.preparedEquipment.necklace.instance.instanceId, /^[a-f0-9]{24}$/);
  assert.equal(validInventory(socketless.doc.inventory), true);
  const socketed = commit({ ...oneSocket(FORT), imbue: imbueOf('TOXIC') });
  await socketed.run();
  const stored = socketed.doc.inventory.preparedEquipment.necklace.instance.modifiers;
  assert.deepEqual([stored.gemSocketCount, stored.gems[0].lootId, stored.imbue], [1, FORT, imbueOf('TOXIC')]);
  const refused = commit({ upgradeLevel: 0, imbue: imbueOf('FIRE') });
  await assert.rejects(() => refused.run(), { errorCode: 'INVALID_INVENTORY' });
  assert.equal(refused.writes(), 0, 'nothing was written');
});

// ---------------------------------------------------------------------------------------------------------------------
// S13: ObjectValue
// ---------------------------------------------------------------------------------------------------------------------

test('S13: the imbuing adds a fixed 180 to the necklace ObjectValue for the four elements, 60 -> 240, with its socket 300, plus the gem', () => {
  const value = (lootId, modifiers) => objectValue(lootId, { instanceId: id(1), ...(modifiers === undefined ? {} : { modifiers }) });
  for (const lootId of NECKLACES) {
    assert.equal(value(lootId, undefined), 60);
    for (const element of ELEMENTS) {
      assert.equal(value(lootId, { imbue: imbueOf(element) }), 60 + OBJECT_VALUE, `${lootId} ${element}`);
      assert.equal(value(lootId, { ...oneSocket(null), imbue: imbueOf(element) }), 60 + 60 + OBJECT_VALUE, `${lootId} ${element} with its socket`);
    }
  }
  assert.equal(value(NECKLACE, { ...oneSocket(socket(2, FORT_GEM)), imbue: imbueOf('FIRE') }), 60 + 60 + 180 + OBJECT_VALUE, 'base + socket + gem + imbuing');
});

// ---------------------------------------------------------------------------------------------------------------------
// S12: the Blacksmith operation on a necklace
// ---------------------------------------------------------------------------------------------------------------------

test('S12: planImbue accepts a necklace with or without modifiers and keeps its socket, gem and identity', () => {
  const gem = { lootId: elemental('FIRE'), instance: { instanceId: id(2), origin: 'town' } };
  const plain = planImbue({ lootId: NECKLACE, instance: { instanceId: id(1) } }, gem);
  assert.deepEqual(plain.modifiers, { imbue: imbueOf('FIRE') }, 'a plain necklace becomes { imbue } and nothing else');
  assert.equal(plain.gold, GOLD); assert.equal(plain.replacedImbue, undefined); assert.equal(plain.consumedGemInstanceId, id(2));
  const socketed = { lootId: NECKLACE, instance: { instanceId: id(1), modifiers: { ...oneSocket(socket(9, FORT_GEM)), imbue: imbueOf('ICE') } } };
  const replaced = planImbue(socketed, gem);
  assert.deepEqual(replaced.modifiers, { ...oneSocket(socket(9, FORT_GEM)), imbue: imbueOf('FIRE') });
  assert.deepEqual(replaced.replacedImbue, imbueOf('ICE'));
  assert.deepEqual(socketed.instance.modifiers.imbue, imbueOf('ICE'), 'the input piece is not mutated');
  assert.throws(() => planImbue({ lootId: TRAINING[0], instance: { instanceId: id(1) } }, gem), { statusCode: 409, errorCode: 'IMBUE_PIECE_NOT_ELIGIBLE' });
  assert.throws(() => planImbue({ lootId: NECKLACE, instance: { instanceId: id(1) } }, { lootId: FORT, instance: { instanceId: id(2) } }),
    { statusCode: 409, errorCode: 'GEM_NOT_ELEMENTAL' });
});

test('S12: the Blacksmith imbuing of a necklace', async t => {
  let stored, writes, loseWrite, telemetry;
  const originals = { find: Character.findOne, update: Character.findOneAndUpdate, record: EconomyTelemetry.recordGemImbue };
  t.after(() => { Character.findOne = originals.find; Character.findOneAndUpdate = originals.update; EconomyTelemetry.recordGemImbue = originals.record; });
  function reset(schema = IMBUE_SCHEMA) {
    writes = 0; loseWrite = false; telemetry = [];
    stored = { _id: new mongoose.Types.ObjectId().toString(), accountId, name: 'Necklace', revision: 4, level: 1, experience: 0,
      appliedShopReceipts: [], appliedProgressionReceipts: [],
      inventory: { inventorySchemaVersion: schema, currency: 1000, stash: [], loadout: [], preparedEquipment: emptyEquipment(), weeklyStock: {},
        pendingReservation: null, buyback: { sessionEpoch: 'town', entries: [] }, appliedExtractionReceipts: [] } };
  }
  t.beforeEach(() => {
    reset();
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

  const piece = (list, slot, lootId, n, modifiers) => {
    stored.inventory[list].push({ slot, lootId, amount: 1, instance: { instanceId: id(n), ...(modifiers === undefined ? {} : { modifiers }) } });
    return { pieceList: list, pieceSlot: slot, instanceId: id(n) };
  };
  const equipped = (lootId, n, modifiers, equipmentSlot = 'necklace') => {
    stored.inventory.preparedEquipment[equipmentSlot] = { lootId, instance: { instanceId: id(n), ...(modifiers === undefined ? {} : { modifiers }) } };
    return { pieceList: 'equipment', equipmentSlot, instanceId: id(n) };
  };
  const looseGem = (list, slot, lootId, n, origin = 'dungeon') => {
    stored.inventory[list].push({ slot, lootId, amount: 1, instance: { instanceId: id(n), origin } });
    return { list, slot, lootId, instanceId: id(n) };
  };
  const body = (pieceRef, gem, extra = {}) => ({ transactionId: 'imbue-1', expectedRevision: 4, ...pieceRef, gem, ...extra });
  const imbue = request => Inventory.imbueGem(accountId, request);
  async function rejected(code, request, statusCode = 409) {
    const before = structuredClone(stored); const writesBefore = writes; const recorded = telemetry.length;
    await assert.rejects(() => imbue(request), { statusCode, errorCode: code });
    assert.deepEqual(stored, before, `a rejected imbuing (${code}) changes nothing`);
    assert.equal(writes - writesBefore, 0, `a rejected imbuing (${code}) writes nothing`);
    assert.equal(telemetry.length - recorded, 0, `a rejected imbuing (${code}) records no economy telemetry`);
  }

  // Locations the operation supports for a piece: the stash, the loadout and an equipped slot (`pieceList: 'equipment'`).
  for (const location of ['stash', 'loadout', 'equipment']) {
    for (const element of ELEMENTS) {
      await t.test(`S12: a ${element} gem imbues a plain necklace (${location}) for 350 Gold, consumes exactly one gem and stores only { imbue }`, async () => {
        reset();
        const target = location === 'equipment' ? equipped(NECKLACE, 1) : piece(location, 2, NECKLACE, 1);
        const gem = looseGem(location === 'stash' ? 'stash' : 'loadout', 7, elemental(element), 50);
        looseGem(location === 'stash' ? 'stash' : 'loadout', 8, elemental(element), 51);
        const response = await imbue(body(target, gem));
        assert.deepEqual(response.imbue, imbueOf(element));
        assert.equal(response.goldSpent, GOLD); assert.equal(response.currency, 1000 - GOLD); assert.equal(stored.inventory.currency, 1000 - GOLD);
        assert.equal(response.consumedGemInstanceId, id(50));
        assert.equal(response.revision, 5); assert.equal(stored.revision, 5); assert.equal(response.alreadySecured, false);
        assert.equal(writes, 1); assert.equal(stored.appliedShopReceipts.length, 1);
        assert.equal(stored.appliedShopReceipts[0].type, 'imbue_gem'); assert.equal(stored.appliedShopReceipts[0].totalAmount, GOLD);
        const expected = { lootId: NECKLACE, instance: { instanceId: id(1), modifiers: { imbue: imbueOf(element) } } };
        if (location === 'equipment') {
          assert.deepEqual(Object.keys(response).sort(), [...RESPONSE_KEYS, 'preparedEquipment'].sort());
          assert.deepEqual(response.preparedEquipment.necklace, expected); assert.deepEqual(stored.inventory.preparedEquipment.necklace, expected);
          for (const other of EQUIPMENT_SLOTS.filter(name => name !== 'necklace')) assert.equal(response.preparedEquipment[other], null);
        } else {
          assert.deepEqual(Object.keys(response).sort(), RESPONSE_KEYS);
          const entry = bySlot(response[location]).find(item => item.lootId === NECKLACE);
          assert.deepEqual(entry, { slot: 2, lootId: NECKLACE, amount: 1, instance: expected.instance });
        }
        const gems = (location === 'stash' ? stored.inventory.stash : stored.inventory.loadout).filter(item => item.lootId === elemental(element));
        assert.deepEqual(gems.map(item => item.instance.instanceId), [id(51)], 'the identical gem of another instance stays');
        assert.deepEqual(telemetry, [{ balanceAfter: 1000 - GOLD, gemLootId: elemental(element), pieceLootId: NECKLACE, element, gold: GOLD, replaced: false }]);
        assert.ok(validInventory(stored.inventory), 'the stored document stays valid');
        assert.equal(Object.hasOwn(stored.inventory[location === 'equipment' ? 'preparedEquipment' : location], 'upgradeLevel'), false);
      });
    }
  }

  await t.test('S12/D-a: the imbuing is independent of the socket: a socketed necklace keeps its socket and installed gem, with and without an installed gem', async () => {
    for (const modifiers of [oneSocket(null), oneSocket(socket(90, FORT_GEM))]) {
      reset();
      const target = piece('stash', 0, NECKLACE, 1, modifiers);
      const response = await imbue(body(target, looseGem('loadout', 0, elemental('TOXIC'), 50)));
      assert.deepEqual(response.stash[0].instance.modifiers, { ...modifiers, imbue: imbueOf('TOXIC') });
      assert.equal(response.stash[0].instance.instanceId, id(1));
      assert.ok(validInventory(stored.inventory));
    }
  });

  await t.test('S12: replacing an imbuing charges again, consumes the new gem, leaves only the new element and refunds nothing', async () => {
    const modifiers = { ...oneSocket(null), imbue: imbueOf('FIRE') };
    const target = equipped(NECKLACE, 1, modifiers);
    const response = await imbue(body(target, looseGem('loadout', 0, elemental('ICE'), 50)));
    assert.deepEqual(response.imbue, imbueOf('ICE')); assert.deepEqual(response.replacedImbue, imbueOf('FIRE'));
    assert.deepEqual(Object.keys(response).sort(), [...RESPONSE_KEYS, 'preparedEquipment', 'replacedImbue'].sort());
    assert.equal(response.goldSpent, GOLD); assert.equal(response.currency, 1000 - GOLD, 'only the new gem is charged, the old imbuing is not refunded');
    assert.deepEqual(stored.inventory.preparedEquipment.necklace.instance.modifiers, { ...oneSocket(null), imbue: imbueOf('ICE') });
    assert.equal(JSON.stringify(stored.inventory.preparedEquipment.necklace).includes('FIRE'), false, 'nothing of the previous element stays');
    assert.equal(stored.inventory.loadout.length, 0, 'the replacing gem is consumed');
    assert.deepEqual(telemetry, [{ balanceAfter: 1000 - GOLD, gemLootId: elemental('ICE'), pieceLootId: NECKLACE, element: 'ICE', gold: GOLD, replaced: true }]);
    // Replacing with the same element is allowed and costs the same.
    const again = await imbue(body(target, looseGem('loadout', 0, elemental('ICE'), 51), { transactionId: 'imbue-2', expectedRevision: 5 }));
    assert.deepEqual(again.replacedImbue, imbueOf('ICE')); assert.equal(again.currency, 1000 - 2 * GOLD);
  });

  await t.test('S13: through the operation the ObjectValue rises by 180 once and a replacement never accumulates', async () => {
    stored.inventory.currency = 5000;
    const target = piece('stash', 0, NECKLACE, 1);
    const value = () => objectValue(NECKLACE, stored.inventory.stash[0].instance);
    assert.equal(value(), 60);
    for (const [index, element] of ELEMENTS.entries()) {
      await imbue(body(target, looseGem('loadout', index, elemental(element), 50 + index), { transactionId: `imbue-${index}`, expectedRevision: 4 + index }));
      assert.equal(value(), 60 + OBJECT_VALUE, `${element}: the weights never add up`);
    }
    assert.equal(stored.inventory.currency, 5000 - ELEMENTS.length * GOLD);
  });

  await t.test('S12: not enough Gold (349) rejects without any change; exactly 350 spends it all', async () => {
    stored.inventory.currency = GOLD - 1;
    const target = equipped(NECKLACE, 1);
    const gem = looseGem('loadout', 0, elemental('FIRE'), 50);
    await rejected('INSUFFICIENT_FUNDS', body(target, gem));
    stored.inventory.currency = GOLD;
    const response = await imbue(body(target, gem));
    assert.equal(response.currency, 0); assert.equal(stored.inventory.currency, 0);
  });

  await t.test('S12: without a gem of the element no Gold, gem, piece, revision or receipt moves', async () => {
    const target = piece('stash', 0, NECKLACE, 1, { imbue: imbueOf('FIRE') });
    const held = looseGem('loadout', 0, elemental('ICE'), 50);
    await rejected('GEM_NOT_AVAILABLE', body(target, { ...held, lootId: elemental('FIRE') }));
    await rejected('GEM_NOT_AVAILABLE', body(target, { list: 'loadout', slot: 5, lootId: elemental('TOXIC'), instanceId: id(77) }));
    await rejected('GEM_NOT_AVAILABLE', body(target, { ...held, instanceId: id(99) }));
    assert.equal(stored.inventory.currency, 1000); assert.equal(stored.appliedShopReceipts.length, 0); assert.equal(stored.revision, 4);
    assert.deepEqual(stored.inventory.stash[0].instance.modifiers, { imbue: imbueOf('FIRE') });
  });

  await t.test('S12: a gem that is not elemental is GEM_NOT_ELEMENTAL and changes nothing', async () => {
    for (const lootId of [FORT, FORT_GEM, 'GEM_SWIFTNESS_PERFECT', 'GEM_HEALING_GEM']) {
      reset();
      await rejected('GEM_NOT_ELEMENTAL', body(piece('stash', 0, NECKLACE, 1), looseGem('loadout', 0, lootId, 50)));
    }
  });

  await t.test('S12: a target that is not a necklace of that slot is rejected with no change', async () => {
    const target = piece('stash', 0, NECKLACE, 1);
    const gem = looseGem('loadout', 0, elemental('FIRE'), 50);
    await rejected('INSTANCE_MISMATCH', body({ ...target, instanceId: id(99) }, gem));
    await rejected('INSTANCE_MISMATCH', body({ ...target, pieceSlot: 5 }, gem));
    await rejected('INSTANCE_MISMATCH', body({ ...target, pieceList: 'loadout' }, gem));
    await rejected('INSTANCE_MISMATCH', body({ pieceList: 'equipment', equipmentSlot: 'necklace', instanceId: id(1) }, gem), 409);
    await rejected('INSTANCE_MISMATCH', body({ pieceList: 'equipment', equipmentSlot: 'helmet', instanceId: id(1) }, gem), 409);
    await rejected('INSTANCE_MISMATCH', body({ pieceList: 'loadout', pieceSlot: 0, instanceId: id(50) }, gem), 409);
    await rejected('VALIDATION_FAILED', body({ pieceList: 'equipment', equipmentSlot: 'amulet', instanceId: id(1) }, gem), 400);
    // A piece that cannot be imbued is still IMBUE_PIECE_NOT_ELIGIBLE (guard).
    reset();
    const training = piece('stash', 0, TRAINING[0], 1);
    await rejected('IMBUE_PIECE_NOT_ELIGIBLE', body(training, looseGem('loadout', 0, elemental('FIRE'), 50)));
  });

  await t.test('S12: a repeated confirmed operation returns the stored outcome and never charges, consumes, replaces or records again', async () => {
    const target = equipped(NECKLACE, 1, oneSocket(null));
    const request = body(target, looseGem('loadout', 0, elemental('TOXIC'), 50));
    const first = await imbue(request);
    assert.equal(first.alreadySecured, false);
    const after = structuredClone(stored);
    const replay = await imbue(request);
    assert.deepEqual(replay, { ...first, alreadySecured: true });
    assert.ok('preparedEquipment' in replay);
    assert.deepEqual(stored, after); assert.equal(writes, 1); assert.equal(stored.inventory.currency, 1000 - GOLD);
    assert.equal(stored.appliedShopReceipts.length, 1); assert.equal(telemetry.length, 1);
    // The same holds for a confirmed REPLACEMENT after the piece changed again.
    const second = await imbue(body(target, looseGem('loadout', 1, elemental('ICE'), 51), { transactionId: 'imbue-2', expectedRevision: 5 }));
    assert.deepEqual(second.replacedImbue, imbueOf('TOXIC'));
    const settled = structuredClone(stored);
    assert.deepEqual(await imbue(request), { ...first, alreadySecured: true });
    assert.deepEqual(stored, settled); assert.equal(writes, 2); assert.equal(telemetry.length, 2);
    assert.deepEqual(stored.inventory.preparedEquipment.necklace.instance.modifiers.imbue, imbueOf('ICE'), 'the replay did not undo the later replacement');
  });

  await t.test('S12: a reused transaction id with another piece or gem is TRANSACTION_ID_REUSED and changes nothing', async () => {
    const target = equipped(NECKLACE, 1);
    const other = piece('stash', 0, NECKLACE, 2);
    const gem = looseGem('loadout', 0, elemental('FIRE'), 50);
    const spare = looseGem('loadout', 1, elemental('FIRE'), 51);
    await imbue(body(target, gem));
    const before = structuredClone(stored);
    await assert.rejects(() => imbue(body(target, spare)), { statusCode: 409, errorCode: 'TRANSACTION_ID_REUSED' });
    await assert.rejects(() => imbue(body(other, spare)), { errorCode: 'TRANSACTION_ID_REUSED' });
    assert.deepEqual(stored, before); assert.equal(writes, 1);
  });

  await t.test('S12: stale revision, pending reservation, a lost write race and a pre-schema-6 inventory reject without changes', async () => {
    const target = piece('stash', 0, NECKLACE, 1);
    const gem = looseGem('loadout', 0, elemental('FIRE'), 50);
    await rejected('REVISION_CONFLICT', body(target, gem, { expectedRevision: 3 }));
    stored.inventory.pendingReservation = { reservationId: 'r', items: [], preparedEquipment: emptyEquipment() };
    await rejected('RESERVATION_PENDING', body(target, gem));
    stored.inventory.pendingReservation = null;
    loseWrite = true; await rejected('REVISION_CONFLICT', body(target, gem)); loseWrite = false;
    stored.inventory.inventorySchemaVersion = 5;
    await rejected('INVENTORY_MIGRATION_REQUIRED', body(target, gem));
    stored.inventory.inventorySchemaVersion = IMBUE_SCHEMA;
    assert.equal((await imbue(body(target, gem))).alreadySecured, false, 'the very same request commits once the obstacles are gone');
  });

  await t.test('S12 (guard): other pieces are imbued exactly as before', async () => {
    for (const [lootId, base] of [['arming_sword', { gemSocketCount: 0, gems: [] }], ['shield', {}], ['placeholder_armor', { upgradeLevel: 0 }]]) {
      reset();
      const response = await imbue(body(piece('stash', 0, lootId, 1), looseGem('loadout', 0, elemental('FIRE'), 50)));
      assert.deepEqual(response.stash[0].instance.modifiers, { ...base, imbue: imbueOf('FIRE') }, lootId);
    }
  });
});
