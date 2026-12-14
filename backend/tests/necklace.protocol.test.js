'use strict';

// US-95 / TASK-368 T4 (backend), the wire contracts that must know the ninth slot: the canonical string a Host signs for a Raid result (S3,
// "se sincroniza con el backend") and the pre-v3 admission snapshot (hand-listed slots before this change).
// H9, inventory protocol 8: until now protocol N meant inventory schema N (the gate ladder in config/env.js picks the schema new characters
// are created at, and requireMigratedInventory admits stored schemas per gate). The necklace adds a slot key, not a stored schema, so protocol 8
// is "schema 7 plus the necklace slot": its gate refuses older clients and leaves both schema ladders at 7.

const test = require('node:test');
const assert = require('node:assert/strict');
const crypto = require('node:crypto');
const mongoose = require('mongoose');
const env = require('../src/config/env');
const Character = require('../src/models/Character');
const Result = require('../src/models/AuthoritativeExtractionResult');
const Raid = require('../src/services/RaidResultService');
const Session = require('../src/services/SessionTicketService');
const { EQUIPMENT_SLOTS } = require('../src/config/equipmentSlots');
const { buildCanonicalResultString } = require('../src/utils/raidResultCanonicalizer');

const sign = body => crypto.createHmac('sha256', env.webhookSecret).update(buildCanonicalResultString(body)).digest('hex');
const base = (preparedEquipment, extra = {}) => ({ raidId: 'raid-1', resultId: 'res-1', targetAccountId: 'acc-1',
  items: [{ lootId: 'RES_WITHERED_BONE', amount: 2 }], experienceGranted: 40, issuedAt: '2026-12-11T12:00:00.000Z', preparedEquipment, ...extra });
const equipmentFragment = payload => buildCanonicalResultString(payload).split('|')[4];

// ---------------------------------------------------------------------------------------------------------------------
// H7: raidResultCanonicalizer
// ---------------------------------------------------------------------------------------------------------------------

test('H7: the necklace is the last entry of the signed slot order and is serialized like the other slots', () => {
  const payload = base({ weaponSlot1: 'arming_sword', necklace: 'vitality_necklace' });
  assert.equal(equipmentFragment(payload),
    'armor=;boots=;gloves=;helmet=;offHand1=;offHand2=;weaponSlot1=arming_sword;weaponSlot2=;necklace=vitality_necklace');
  assert.equal(buildCanonicalResultString(payload),
    'raid-1|res-1|acc-1|res_withered_bone:2|armor=;boots=;gloves=;helmet=;offHand1=;offHand2=;weaponSlot1=arming_sword;weaponSlot2=;necklace=vitality_necklace|40|2026-12-11T12:00:00.000Z');
  const entries = equipmentFragment(payload).split(';');
  assert.equal(entries.length, 9);
  assert.deepEqual(entries.slice(0, 8).map(entry => entry.split('=')[0]), ['armor', 'boots', 'gloves', 'helmet', 'offHand1', 'offHand2', 'weaponSlot1', 'weaponSlot2'],
    'the eight existing entries keep their order, so a payload without a necklace changes only by its tail');
  assert.equal(entries[8].split('=')[0], 'necklace');
});

test('H7: an absent, null or blank necklace serializes empty; the value is trimmed and lowercased like the other slots', () => {
  for (const necklace of [undefined, null, '', '   ']) {
    assert.ok(equipmentFragment(base({ weaponSlot1: 'arming_sword', necklace })).endsWith(';weaponSlot2=;necklace='), String(necklace));
  }
  assert.ok(equipmentFragment(base({ necklace: '  Vitality_Necklace ' })).endsWith(';necklace=vitality_necklace'));
  assert.equal(equipmentFragment(base({ necklace: ' Vitality_Necklace ', helmet: ' Placeholder_Helmet ' })),
    'armor=;boots=;gloves=;helmet=placeholder_helmet;offHand1=;offHand2=;weaponSlot1=;weaponSlot2=;necklace=vitality_necklace');
});

test('H7: two payloads that differ only in the necklace have different canonical strings, and so does dropping it', () => {
  const equipped = name => base({ weaponSlot1: 'arming_sword', necklace: name });
  const strings = ['vitality_necklace', 'endurance_necklace', 'arcane_necklace', 'protection_necklace', 'mystic_necklace', ''].map(name => buildCanonicalResultString(equipped(name)));
  assert.equal(new Set(strings).size, strings.length, 'every necklace (and none) signs differently');
  assert.equal(buildCanonicalResultString(equipped('Vitality_Necklace')), buildCanonicalResultString(equipped('vitality_necklace')), 'case is not a difference');
});

test('H7: a Host signature no longer verifies when the necklace of the payload is swapped', async t => {
  const originals = { exists: Character.exists, find: Character.findOne, findResult: Result.findOne, create: Result.create };
  t.after(() => { Character.exists = originals.exists; Character.findOne = originals.find; Result.findOne = originals.findResult; Result.create = originals.create; });
  Character.exists = async () => null;
  Character.findOne = async () => null;
  Result.create = async doc => ({ ...doc, _id: 'created' });
  const raidId = 'raid_necklace_sign'; const targetAccountId = 'player_necklace_sign';
  Result.findOne = async () => ({ raidId, accountId: targetAccountId, consumed: false, experienceGranted: 0, items: [],
    preparedEquipment: { weaponSlot1: 'arming_sword', necklace: 'vitality_necklace' } });
  const payload = necklace => ({ raidId, resultId: 'res_necklace_sign', targetAccountId, items: [], experienceGranted: 0, issuedAt: '2026-12-11T12:00:00.000Z',
    preparedEquipment: { weaponSlot1: 'arming_sword', necklace } });

  const signed = payload('vitality_necklace');
  signed.hostSignature = sign(signed);
  assert.equal((await Raid.publishHostResult('host_necklace', signed)).alreadyPublished, true, 'the honest payload verifies');

  for (const swapped of ['endurance_necklace', '']) {
    await assert.rejects(() => Raid.publishHostResult('host_necklace', { ...payload(swapped), hostSignature: signed.hostSignature }),
      { statusCode: 401, errorCode: 'INVALID_HOST_SIGNATURE' }, `necklace swapped for '${swapped}'`);
  }
  const resigned = payload('endurance_necklace');
  resigned.hostSignature = sign(resigned);
  await assert.rejects(() => Raid.publishHostResult('host_necklace', resigned),
    { statusCode: 409, errorCode: 'RESULT_CONFLICT' }, 'a payload signed for the other necklace verifies, and is then a conflicting republish');
});

// ---------------------------------------------------------------------------------------------------------------------
// H8: SessionTicketService, pre-v3 branch
// ---------------------------------------------------------------------------------------------------------------------

for (const schema of [undefined, 1, 2]) {
  test(`H8: the pre-v3 admission snapshot (inventory schema ${schema ?? 'absent'}) lists every equipment slot, derived from EQUIPMENT_SLOTS, in the same order as before`, async t => {
    const original = Character.findOne;
    t.after(() => { Character.findOne = original; });
    const reservation = { reservationId: 'res_pre_v3', raidId: 'raid-ABC123', items: [{ slot: 0, lootId: 'RES_WITHERED_BONE', amount: 2 }],
      preparedEquipment: { weaponSlot1: 'arming_sword', helmet: 'placeholder_helmet', offHand2: 'shield', necklace: 'vitality_necklace' } };
    Character.findOne = async () => ({ _id: new mongoose.Types.ObjectId(), name: 'Old', level: 1, experience: 0, unlockedAbilities: [],
      inventory: { ...(schema === undefined ? {} : { inventorySchemaVersion: schema }), currency: 0, stash: [], loadout: [], pendingReservation: reservation } });
    const { snapshot, ticket } = await Session.issueRaidAdmissionTicket(new mongoose.Types.ObjectId().toString(), 'ABC123', 'res_pre_v3');
    assert.deepEqual(Object.keys(snapshot.preparedEquipment), [...EQUIPMENT_SLOTS], 'one entry per slot, in the slot order');
    assert.deepEqual(snapshot.preparedEquipment, { weaponSlot1: 'arming_sword', weaponSlot2: '', offHand1: '', helmet: 'placeholder_helmet', armor: '', gloves: '', boots: '',
      offHand2: 'shield', necklace: 'vitality_necklace' });
    assert.deepEqual(Session.verifyRaidAdmissionTicket(ticket, 'ABC123').snapshot.preparedEquipment, snapshot.preparedEquipment, 'the signed snapshot carries it');
  });
}

test('H8: a pre-v3 reservation without a necklace signs it as the empty string, like every other empty slot', async t => {
  const original = Character.findOne;
  t.after(() => { Character.findOne = original; });
  Character.findOne = async () => ({ _id: new mongoose.Types.ObjectId(), name: 'Old', level: 1, experience: 0, unlockedAbilities: [],
    inventory: { inventorySchemaVersion: 2, currency: 0, stash: [], loadout: [],
      pendingReservation: { reservationId: 'res_pre_v3', raidId: 'raid-ABC123', items: [], preparedEquipment: { weaponSlot1: 'arming_sword' } } } });
  const { snapshot } = await Session.issueRaidAdmissionTicket(new mongoose.Types.ObjectId().toString(), 'ABC123', 'res_pre_v3');
  assert.equal(snapshot.preparedEquipment.necklace, '');
});

// ---------------------------------------------------------------------------------------------------------------------
// H9: inventory protocol 8 (schema 7 plus the necklace slot)
// ---------------------------------------------------------------------------------------------------------------------

test('H9: protocol 8 refuses clients that do not know the necklace slot, while allowing forward-compatible protocol 9', async t => {
  const inventoryProtocol = require('../src/middleware/inventoryProtocol');
  const { requireMigratedInventory } = require('../src/services/InventoryEntries');
  const SCHEMA_GATES = ['INVENTORY_GEM_PROTOCOL_GATE', 'INVENTORY_SOCKETS_PROTOCOL_GATE', 'INVENTORY_IMBUE_PROTOCOL_GATE', 'INVENTORY_PROVENANCE_PROTOCOL_GATE'];
  const NECKLACE_GATE = 'INVENTORY_NECKLACE_PROTOCOL_GATE';
  const ALL_GATES = ['INVENTORY_PROTOCOL_GATE', 'INVENTORY_INSTANCE_PROTOCOL_GATE', ...SCHEMA_GATES, NECKLACE_GATE, 'INVENTORY_TRACEABILITY_PROTOCOL_GATE'];
  const saved = Object.fromEntries(ALL_GATES.map(name => [name, process.env[name]]));
  const originalFind = Character.findOne;
  t.after(() => {
    Character.findOne = originalFind;
    for (const name of ALL_GATES) { if (saved[name] === undefined) delete process.env[name]; else process.env[name] = saved[name]; }
  });
  const setGates = on => { for (const name of ALL_GATES) process.env[name] = on.includes(name) ? 'true' : 'false'; };
  // No stored character: the header check runs first and the creation path must stay possible.
  Character.findOne = async () => null;
  const send = header => new Promise(resolve => inventoryProtocol(
    { get: name => (name === 'X-Grimhold-Inventory-Protocol' ? header : undefined), body: {}, accountId: 'acc-1' }, {}, error => resolve(error)));
  const inventory = version => ({ inventory: { inventorySchemaVersion: version, currency: 0, stash: [], loadout: [],
    preparedEquipment: Object.fromEntries(EQUIPMENT_SLOTS.map(slot => [slot, null])), pendingReservation: null } });

  await t.test('gate on: header 7 or lower, or none, is 426; header 8 and forward-compatible 9 pass', async () => {
    setGates([...SCHEMA_GATES, NECKLACE_GATE]);
    assert.equal(env.inventoryNecklaceProtocolGate, true);
    for (const header of [undefined, '2', '6', '7', '10', 'eight']) {
      assert.deepEqual(await send(header), { statusCode: 426, errorCode: 'CLIENT_UPGRADE_REQUIRED', message: 'Inventory protocol 8 is required.' }, String(header));
    }
    assert.equal(await send('8'), undefined);
    assert.equal(await send('9'), undefined);
  });

  await t.test('gate on: the stored schema stays 7 for new characters until traceability gate, admitting v7 and v8 documents', () => {
    setGates([...SCHEMA_GATES, NECKLACE_GATE]);
    assert.equal(env.newInventorySchemaVersion, 7, 'new characters stay v7 while traceability gate is off');
    assert.doesNotThrow(() => requireMigratedInventory(inventory(7)));
    assert.doesNotThrow(() => requireMigratedInventory(inventory(8)));
    assert.throws(() => requireMigratedInventory(inventory(6)), { statusCode: 409, errorCode: 'INVENTORY_MIGRATION_REQUIRED' });
    assert.throws(() => requireMigratedInventory(inventory(9)), { statusCode: 409, errorCode: 'INVENTORY_MIGRATION_REQUIRED' });
  });

  await t.test('the flag alone does nothing: it needs the provenance gate, like every later gate needs the earlier one', async () => {
    setGates([NECKLACE_GATE]);
    assert.equal(env.inventoryNecklaceProtocolGate, false);
    assert.equal(await send(undefined), undefined, 'no gate is active, the header is ignored');
    setGates(['INVENTORY_GEM_PROTOCOL_GATE', 'INVENTORY_SOCKETS_PROTOCOL_GATE', 'INVENTORY_IMBUE_PROTOCOL_GATE', NECKLACE_GATE]);
    assert.equal(env.inventoryNecklaceProtocolGate, false);
    assert.equal(await send('6'), undefined, 'the imbue gate still asks for 6 only');
  });

  await t.test('gate off: a client that already sends 8 is accepted wherever 7 is, so the backend can ship first', async () => {
    setGates(SCHEMA_GATES);
    assert.equal(await send('7'), undefined);
    assert.equal(await send('8'), undefined);
    assert.deepEqual(await send('6'), { statusCode: 426, errorCode: 'CLIENT_UPGRADE_REQUIRED', message: 'Inventory protocol 7 is required.' });
    setGates(['INVENTORY_GEM_PROTOCOL_GATE']);
    assert.equal(await send('8'), undefined);
    assert.equal(await send('4'), undefined);
    setGates([]);
    assert.equal(await send(undefined), undefined, 'with every gate off the header is ignored (characterization)');
  });
});
