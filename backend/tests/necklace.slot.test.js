'use strict';

// US-95 / TASK-368 T1 (backend): the independent `necklace` equipment slot and its five-item catalog.
// Specs: S1 (one necklace, replacing, unequipping), S3 (persists and syncs through the same wire as every slot),
// S4 (a profile saved before the slot loads without error and without necklace), S5 (necklace follows the reservation:
// kept on extraction, discarded with the reservation on definitive defeat).
// Not here: the weekly Arcanist offer (T5), sockets and imbuing (T6/T7), the Unity side and the client protocol gate (T4).

const test = require('node:test');
const assert = require('node:assert/strict');
const crypto = require('node:crypto');
const fs = require('node:fs');
const path = require('node:path');
const mongoose = require('mongoose');
const request = require('supertest');
const jwt = require('jsonwebtoken');
const app = require('../src/app');
const env = require('../src/config/env');
const Character = require('../src/models/Character');
const Result = require('../src/models/AuthoritativeExtractionResult');
const Revoked = require('../src/models/RevokedToken');
const Inventory = require('../src/services/InventoryService');
const Extraction = require('../src/services/ExtractionCommitService');
const Session = require('../src/services/SessionTicketService');
const Raid = require('../src/services/RaidResultService');
const DefeatCommitService = require('../src/services/DefeatCommitService');
const { EQUIPMENT_SLOTS } = require('../src/config/equipmentSlots');
const { EQUIPMENT_TEMPLATES, BUY_CATALOG, SELL_CATALOG, BUYBACK_ELIGIBLE_IDS, getEquipmentTemplate, isBuybackEligible } = require('../src/config/shopCatalog');
const { isKnownLootId } = require('../src/config/itemCatalog');
const {
  SLOT_ALLOWED_CATEGORIES, isItemCompatibleWithSlot, assertSlotCompatible, assertPreparedEquipmentCategories
} = require('../src/services/PreparedEquipmentValidation');
const { validInventory, validateResultEquipment, createInstance, validModifiers } = require('../src/services/ItemInstances');
const { buildCanonicalResultString } = require('../src/utils/raidResultCanonicalizer');

const NECKLACES = Object.freeze(['vitality_necklace', 'endurance_necklace', 'arcane_necklace', 'protection_necklace', 'mystic_necklace']);
// The eight slots a profile saved before this change knows, in their order.
const SLOTS_BEFORE_NECKLACE = Object.freeze(['weaponSlot1', 'weaponSlot2', 'offHand1', 'helmet', 'armor', 'gloves', 'boots', 'offHand2']);

const id = n => n.toString(16).padStart(24, '0');
const equipment = (lootId, n) => ({ lootId, instance: { instanceId: id(n) } });
const unit = (slot, lootId, n) => ({ slot, amount: 1, ...equipment(lootId, n) });
const emptyEquipment = () => Object.fromEntries(EQUIPMENT_SLOTS.map(slot => [slot, null]));
const oldEquipment = () => Object.fromEntries(SLOTS_BEFORE_NECKLACE.map(slot => [slot, null]));
const intent = (lootId, n) => ({ lootId, instanceId: id(n) });
const accountId = new mongoose.Types.ObjectId().toString();
const token = jwt.sign({ sub: accountId }, env.jwtSecret);

// ---------------------------------------------------------------------------------------------------------------------
// A1, A2, A3: slot list, slot/category rule, catalog
// ---------------------------------------------------------------------------------------------------------------------

test('A1: the slot list appends necklace last, keeps the existing order and its header comment lists the real slots', () => {
  assert.deepEqual([...EQUIPMENT_SLOTS], [...SLOTS_BEFORE_NECKLACE, 'necklace']);
  const source = fs.readFileSync(path.join(__dirname, '../src/config/equipmentSlots.js'), 'utf8');
  const header = source.slice(0, source.indexOf('const EQUIPMENT_SLOTS'));
  for (const slot of EQUIPMENT_SLOTS) assert.ok(header.includes(slot), `header comment names ${slot}`);
  assert.ok(header.includes(`(${EQUIPMENT_SLOTS.length})`), 'header comment states the real slot count');
});

test('A2: SLOT_ALLOWED_CATEGORIES maps necklace to Necklace only, in both directions', () => {
  assert.deepEqual([...SLOT_ALLOWED_CATEGORIES.necklace], ['Necklace']);
  for (const lootId of NECKLACES) {
    assert.equal(isItemCompatibleWithSlot('necklace', lootId), true, `${lootId} in necklace`);
    assert.doesNotThrow(() => assertSlotCompatible('necklace', lootId));
    for (const slot of EQUIPMENT_SLOTS.filter(slot => slot !== 'necklace')) {
      assert.throws(() => assertSlotCompatible(slot, lootId),
        { statusCode: 422, errorCode: 'INVALID_EQUIPMENT_SLOT' }, `${lootId} in ${slot}`);
    }
  }
  for (const lootId of ['arming_sword', 'shield', 'placeholder_helmet', 'placeholder_armor', 'placeholder_gloves', 'placeholder_boots', 'RES_WITHERED_BONE', 'GEM_FIRE_GEM', 'unknown_necklace']) {
    assert.throws(() => assertSlotCompatible('necklace', lootId),
      { statusCode: 422, errorCode: 'INVALID_EQUIPMENT_SLOT' }, `${lootId} in necklace`);
  }
  // Pre-v3 string equipment goes through the same rule.
  assert.doesNotThrow(() => assertPreparedEquipmentCategories({ necklace: 'vitality_necklace' }));
  assert.throws(() => assertPreparedEquipmentCategories({ necklace: 'placeholder_helmet' }), { errorCode: 'INVALID_EQUIPMENT_SLOT' });
  assert.throws(() => assertPreparedEquipmentCategories({ helmet: 'vitality_necklace' }), { errorCode: 'INVALID_EQUIPMENT_SLOT' });
});

test('A3: five Necklace templates worth 60, known to the backend, priced 120 to buy and 60 to sell like their Unity definitions', () => {
  for (const lootId of NECKLACES) {
    assert.deepEqual({ ...getEquipmentTemplate(lootId) }, { category: 'Necklace', sellValue: 60 }, lootId);
    assert.equal(isKnownLootId(lootId), true, `${lootId} is a known loot id`);
    assert.equal(BUYBACK_ELIGIBLE_IDS.includes(lootId), true, `${lootId} is classified as equipment for buyback`);
    assert.equal(isBuybackEligible(lootId), true, `${lootId} can be bought back after a sale`);
    // Doc 23 section 5.4.1: "Cada collar base OV 60, compra 120, venta normal 60." The catalogs mirror the Unity LootDefinitions.
    assert.deepEqual(BUY_CATALOG[lootId], { buyPrice: 120, isFree: false }, `${lootId} buy price`);
    assert.deepEqual(SELL_CATALOG[lootId], { sellValue: 60 }, `${lootId} sell value`);
  }
  assert.deepEqual(Object.keys(EQUIPMENT_TEMPLATES).filter(lootId => EQUIPMENT_TEMPLATES[lootId].category === 'Necklace'), [...NECKLACES]);
});

test('A3: a plain necklace instance validates, with no upgrade levels', () => {
  for (const lootId of NECKLACES) {
    const instance = createInstance(lootId);
    assert.match(instance.instanceId, /^[a-f0-9]{24}$/);
    assert.equal(instance.modifiers, undefined, 'a plain necklace carries no modifiers');
    assert.equal(validModifiers(lootId, { upgradeLevel: 1 }), false, 'necklaces admit no +1/+2/+3 upgrades (Doc 09 section 18.1)');
  }
});

// ---------------------------------------------------------------------------------------------------------------------
// A4: a profile saved before the slot existed
// ---------------------------------------------------------------------------------------------------------------------

test('A4: a v3 inventory saved before the necklace slot validates, reads back with necklace null, and pre-v3 keeps its empty string default', () => {
  const sword = equipment('arming_sword', 1);
  const helmet = equipment('placeholder_helmet', 2);
  const saved = {
    inventorySchemaVersion: 3, currency: 10,
    stash: [unit(0, 'arming_sword', 7)], loadout: [],
    preparedEquipment: { ...oldEquipment(), weaponSlot1: sword, helmet },
    pendingReservation: { reservationId: 'r', items: [], preparedEquipment: { ...oldEquipment(), weaponSlot1: equipment('arming_sword', 3) } }
  };
  assert.equal(Object.hasOwn(saved.preparedEquipment, 'necklace'), false, 'fixture models a document that never knew the slot');
  assert.equal(validInventory(saved), true);

  const hydrated = Character.hydrate({ accountId, name: 'Old', inventory: structuredClone(saved) });
  assert.equal(hydrated.inventory.preparedEquipment.necklace, null);
  assert.equal(hydrated.inventory.pendingReservation.preparedEquipment.necklace, null);
  assert.equal(hydrated.inventory.preparedEquipment.weaponSlot1.lootId, 'arming_sword', 'saved slots are untouched');

  const legacy = new Character({ accountId, name: 'Legacy', inventory: { inventorySchemaVersion: 2, preparedEquipment: { weaponSlot1: 'arming_sword' } } });
  assert.equal(legacy.inventory.preparedEquipment.necklace, '');
  const fresh = new Character({ accountId, name: 'Fresh', inventory: { inventorySchemaVersion: 3, preparedEquipment: { weaponSlot1: sword } } });
  assert.equal(fresh.inventory.preparedEquipment.necklace, null);
  assert.equal(fresh.validateSync(), undefined);

  const published = new Result({ raidId: 'raid', accountId, preparedEquipment: { weaponSlot1: { lootId: 'arming_sword' } } });
  assert.equal(published.preparedEquipment.necklace, null, 'AuthoritativeExtractionResult default');
});

test('A4: a v3 profile whose schema version is stored after its equipment still reads the missing necklace as null', () => {
  // A raw or migrated document can hold `inventorySchemaVersion` after `preparedEquipment` (a `$set` of a new key appends it).
  // The embedded equipment is cast, and its missing slot defaulted, before that later key is applied.
  const inventory = {
    currency: 10, stash: [unit(0, 'arming_sword', 7)], loadout: [],
    preparedEquipment: { ...oldEquipment(), weaponSlot1: equipment('arming_sword', 1) },
    pendingReservation: { reservationId: 'r', items: [], preparedEquipment: { ...oldEquipment(), weaponSlot1: equipment('arming_sword', 3) } },
    inventorySchemaVersion: 3
  };
  assert.deepEqual(Object.keys(inventory).at(-1), 'inventorySchemaVersion', 'fixture stores the version last');

  const hydrated = Character.hydrate({ accountId, name: 'Reordered', inventory });
  assert.equal(hydrated.inventory.preparedEquipment.necklace, null);
  assert.equal(hydrated.inventory.pendingReservation.preparedEquipment.necklace, null);
  assert.equal(validInventory(hydrated.inventory), true, 'the loaded profile satisfies the inventory invariant');
  assert.equal(hydrated.inventory.preparedEquipment.weaponSlot1.lootId, 'arming_sword', 'saved slots are untouched');

  const legacy = Character.hydrate({ accountId, name: 'LegacyReordered', inventory: { preparedEquipment: { weaponSlot1: 'arming_sword' }, inventorySchemaVersion: 2 } });
  assert.equal(legacy.inventory.preparedEquipment.necklace, '', 'a pre-v3 profile keeps its empty string');
});

// ---------------------------------------------------------------------------------------------------------------------
// A5, A6 (v3 inventory through the real services): equip, replace, unequip, reservation, admission, extraction
// ---------------------------------------------------------------------------------------------------------------------

test('necklace slot in a v3 inventory', async t => {
  let stored, result, writes, publications;
  const originals = { find: Character.findOne, update: Character.findOneAndUpdate, exists: Character.exists,
    result: Result.findOne, claim: Result.findOneAndUpdate, create: Result.create, pending: Result.exists, revoked: Revoked.exists };
  t.after(() => {
    Character.findOne = originals.find; Character.findOneAndUpdate = originals.update; Character.exists = originals.exists;
    Result.findOne = originals.result; Result.findOneAndUpdate = originals.claim; Result.create = originals.create;
    Result.exists = originals.pending; Revoked.exists = originals.revoked;
  });
  t.beforeEach(() => {
    writes = 0; publications = 0;
    stored = { _id: new mongoose.Types.ObjectId().toString(), accountId, name: 'Necklace', revision: 4, level: 1, experience: 0,
      characterAttributes: { availablePoints: 0 }, appliedShopReceipts: [], appliedProgressionReceipts: [],
      inventory: { inventorySchemaVersion: 3, currency: 500, stash: [], loadout: [], preparedEquipment: emptyEquipment(),
        pendingReservation: null, buyback: { sessionEpoch: 'town', entries: [] }, appliedExtractionReceipts: [] } };
    result = { _id: 'result', raidId: 'raid', accountId, items: [], experienceGranted: 0, consumed: false };
    Character.findOne = async () => structuredClone(stored);
    Character.exists = async () => false;
    Character.findOneAndUpdate = async (filter, update) => {
      if (filter.revision !== stored.revision) return null;
      writes++;
      const get = key => key.split('.').reduce((object, part) => object[part], stored);
      const put = (key, value) => {
        const parts = key.split('.'); let object = stored;
        for (const part of parts.slice(0, -1)) object = object[part];
        object[parts.at(-1)] = structuredClone(value);
      };
      for (const [key, value] of Object.entries(update.$set || {})) put(key, value);
      for (const key of Object.keys(update.$unset || {})) put(key, null);
      for (const [key, amount] of Object.entries(update.$inc || {})) put(key, get(key) + amount);
      for (const [key, value] of Object.entries(update.$push || {})) {
        const values = (get(key) || []).concat(value.$each || [value]);
        put(key, value.$slice ? values.slice(value.$slice) : values);
      }
      return structuredClone(stored);
    };
    Result.findOne = async () => structuredClone(result);
    Result.findOneAndUpdate = async () => { result.consumed = true; return structuredClone(result); };
    Result.create = async value => { publications++; result = structuredClone(value); return result; };
    Result.exists = async () => false; Revoked.exists = async () => false;
  });
  const put = body => request(app).put('/character/me/inventory/prepared-equipment')
    .set('Authorization', `Bearer ${token}`).send(body);

  await t.test('A5/S1: a necklace moves from the loadout into the slot, a second one replaces it, clearing returns it', async () => {
    stored.inventory.loadout = [unit(0, 'vitality_necklace', 1), unit(1, 'mystic_necklace', 2)];

    const first = await Inventory.updatePreparedEquipment(accountId, { necklace: intent('vitality_necklace', 1) }, 4);
    assert.deepEqual(first.preparedEquipment, { ...emptyEquipment(), necklace: equipment('vitality_necklace', 1) });
    assert.deepEqual(first.loadout, [unit(1, 'mystic_necklace', 2)]);
    assert.equal(first.revision, 5);

    const replaced = await Inventory.updatePreparedEquipment(accountId, { necklace: intent('mystic_necklace', 2) }, 5);
    assert.deepEqual(replaced.preparedEquipment, { ...emptyEquipment(), necklace: equipment('mystic_necklace', 2) });
    assert.deepEqual(replaced.loadout.map(entry => [entry.lootId, entry.instance.instanceId]), [['vitality_necklace', id(1)]],
      'the replaced necklace returns to the loadout');

    const cleared = await Inventory.updatePreparedEquipment(accountId, {}, 6);
    assert.deepEqual(cleared.preparedEquipment, emptyEquipment());
    assert.deepEqual(cleared.loadout.map(entry => entry.instance.instanceId).sort(), [id(1), id(2)]);
    assert.equal(writes, 3);
  });

  await t.test('A5: the necklace slot is independent of every other slot', async () => {
    stored.inventory.loadout = [unit(0, 'vitality_necklace', 1), unit(1, 'arming_sword', 2), unit(2, 'placeholder_helmet', 3)];
    const equipped = await Inventory.updatePreparedEquipment(accountId, {
      weaponSlot1: intent('arming_sword', 2), helmet: intent('placeholder_helmet', 3), necklace: intent('vitality_necklace', 1)
    }, 4);
    assert.deepEqual(equipped.preparedEquipment, { ...emptyEquipment(),
      weaponSlot1: equipment('arming_sword', 2), helmet: equipment('placeholder_helmet', 3), necklace: equipment('vitality_necklace', 1) });
    assert.deepEqual(equipped.loadout, []);
    const swapped = await Inventory.updatePreparedEquipment(accountId, {
      weaponSlot1: intent('arming_sword', 2), helmet: intent('placeholder_helmet', 3)
    }, 5);
    assert.equal(swapped.preparedEquipment.necklace, null, 'dropping only the necklace leaves the other slots');
    assert.equal(swapped.preparedEquipment.helmet.lootId, 'placeholder_helmet');
    assert.deepEqual(swapped.loadout.map(entry => entry.lootId), ['vitality_necklace']);
  });

  await t.test('A2/A5: an incompatible item in the necklace slot, or a necklace elsewhere, is a 422 without writes', async () => {
    stored.inventory.loadout = [unit(0, 'vitality_necklace', 1), unit(1, 'placeholder_helmet', 2)];
    const before = structuredClone(stored);
    for (const body of [
      { necklace: intent('placeholder_helmet', 2) },
      { helmet: intent('vitality_necklace', 1) },
      { weaponSlot1: intent('vitality_necklace', 1) },
      { offHand2: intent('vitality_necklace', 1) }
    ]) {
      await assert.rejects(() => Inventory.updatePreparedEquipment(accountId, body, 4),
        { statusCode: 422, errorCode: 'INVALID_EQUIPMENT_SLOT' }, JSON.stringify(body));
    }
    const res = await put({ necklace: intent('placeholder_helmet', 2), expectedRevision: 4 });
    assert.equal(res.status, 422); assert.equal(res.body.error, 'INVALID_EQUIPMENT_SLOT');
    assert.equal(writes, 0); assert.deepEqual(stored, before);
  });

  await t.test('A5 characterization: PUT replaces every slot, so a body that omits necklace unequips it into the loadout (T4 gates old clients)', async () => {
    stored.inventory.preparedEquipment = { ...emptyEquipment(), weaponSlot1: equipment('arming_sword', 2), necklace: equipment('vitality_necklace', 1) };
    const res = await put({ weaponSlot1: intent('arming_sword', 2), expectedRevision: 4 });
    assert.equal(res.status, 200, JSON.stringify(res.body));
    assert.equal(res.body.preparedEquipment.necklace, null);
    assert.equal(res.body.preparedEquipment.weaponSlot1.lootId, 'arming_sword');
    assert.deepEqual(res.body.loadout.map(entry => entry.lootId), ['vitality_necklace']);
    assert.equal(stored.inventory.preparedEquipment.necklace, null);
  });

  await t.test('S6 guard: the single-item purchase never sells a necklace; the weekly Arcanist offer (T5) is the only way to buy one', async () => {
    // `shopBuy` checks neither the merchant nor the weekly rotation, so a priced necklace would be unlimited there (stock 1 per player, Doc 23 section 5.4.1).
    const before = structuredClone(stored);
    for (const lootId of NECKLACES) {
      await assert.rejects(() => Inventory.shopBuy(accountId, lootId, 1, 120, 4, `${Date.now()}-${lootId}`),
        { statusCode: 404, errorCode: 'ITEM_NOT_OFFERED', message: `Item '${lootId}' is not offered in the shop.` }, lootId);
    }
    assert.equal(writes, 0); assert.deepEqual(stored, before);
  });

  await t.test('A5/S3: the route accepts a necklace in the body and returns it equipped', async () => {
    stored.inventory.loadout = [unit(0, 'arcane_necklace', 5)];
    const res = await put({ necklace: intent('arcane_necklace', 5), expectedRevision: 4 });
    assert.equal(res.status, 200, JSON.stringify(res.body));
    assert.deepEqual(res.body.preparedEquipment.necklace, equipment('arcane_necklace', 5));
    assert.deepEqual(res.body.loadout, []);
    assert.deepEqual(stored.inventory.preparedEquipment.necklace, equipment('arcane_necklace', 5), 'persisted in the stored document');
    assert.equal(validInventory(stored.inventory), true);
  });

  await t.test('A4: a stored profile without the necklace key reads back with necklace null and can still equip', async () => {
    stored.inventory.preparedEquipment = { ...oldEquipment(), weaponSlot1: equipment('arming_sword', 1) };
    stored.inventory.loadout = [unit(0, 'protection_necklace', 2)];
    Character.findOne = async () => Character.hydrate(structuredClone(stored));
    const snapshot = await Inventory.getInventory(accountId);
    assert.equal(snapshot.preparedEquipment.necklace, null);
    assert.equal(snapshot.preparedEquipment.weaponSlot1.lootId, 'arming_sword');
    Character.findOne = async () => structuredClone(stored);
    const equipped = await Inventory.updatePreparedEquipment(accountId, { weaponSlot1: intent('arming_sword', 1), necklace: intent('protection_necklace', 2) }, 4);
    assert.deepEqual(equipped.preparedEquipment.necklace, equipment('protection_necklace', 2));
  });

  await t.test('S3/S5: reservation and admission carry the equipped necklace, ID-free in the signed snapshot', async () => {
    stored.inventory.preparedEquipment = { ...emptyEquipment(), weaponSlot1: equipment('arming_sword', 1), necklace: equipment('endurance_necklace', 2) };
    const reserved = await Inventory.savePendingReservation(accountId, 'reserve');
    assert.deepEqual(reserved.pendingReservation.preparedEquipment.necklace, equipment('endurance_necklace', 2));
    stored.inventory.pendingReservation.raidId = 'raid-ABC123';
    const ticket = await Session.issueRaidAdmissionTicket(accountId, 'ABC123', 'reserve');
    assert.deepEqual(ticket.snapshot.preparedEquipment.necklace, { lootId: 'endurance_necklace' });
    assert.deepEqual(Session.verifyRaidAdmissionTicket(ticket.ticket, 'ABC123').snapshot.preparedEquipment.necklace, { lootId: 'endurance_necklace' });
  });

  await t.test('A6/S5: validateResultEquipment accepts a necklace and rejects one that is not a plain necklace', () => {
    assert.deepEqual(Object.keys(validateResultEquipment({})), [...EQUIPMENT_SLOTS]);
    const accepted = validateResultEquipment({ necklace: { lootId: 'vitality_necklace' } });
    assert.deepEqual(accepted.necklace, { lootId: 'vitality_necklace' });
    assert.equal(accepted.weaponSlot1, null);
    assert.throws(() => validateResultEquipment({ necklace: { lootId: 'vitality_necklace', modifiers: { upgradeLevel: 1 } } }), { errorCode: 'INVALID_INVENTORY' });
    assert.throws(() => validateResultEquipment({ necklace: { lootId: 'RES_WITHERED_BONE' } }), { errorCode: 'INVALID_INVENTORY' });
    assert.throws(() => validateResultEquipment({ necklace: { lootId: 'vitality_necklace', instance: { instanceId: id(1) } } }), { errorCode: 'INVALID_INVENTORY' });
  });

  await t.test('A6/S5: an extraction result keeps the equipped necklace with a fresh instance id', async () => {
    result.preparedEquipment = { weaponSlot1: { lootId: 'arming_sword' }, necklace: { lootId: 'mystic_necklace' } };
    const committed = await Extraction.commit(accountId, { raidId: 'raid', resultSequence: 1 });
    assert.equal(committed.alreadySecured, false);
    const after = await Inventory.getInventory(accountId);
    assert.equal(after.preparedEquipment.necklace.lootId, 'mystic_necklace');
    assert.match(after.preparedEquipment.necklace.instance.instanceId, /^[a-f0-9]{24}$/);
    assert.equal(after.preparedEquipment.weaponSlot1.lootId, 'arming_sword');
    assert.equal(validInventory(stored.inventory), true);
  });

  await t.test('A6: a published result carries the necklace through publishHostResult', async () => {
    stored.inventory.pendingReservation = { reservationId: 'reserve', raidId: 'raid', items: [], preparedEquipment: { ...emptyEquipment(), necklace: equipment('vitality_necklace', 1) } };
    Result.findOne = async () => null;
    const payload = { raidId: 'raid', resultSequence: 1, items: [], preparedEquipment: { necklace: { lootId: 'vitality_necklace' } }, experienceGranted: 0 };
    const published = await Raid.publishHostResult(accountId, payload);
    assert.equal(published.alreadyPublished, false); assert.equal(publications, 1);
    assert.deepEqual(result.preparedEquipment.necklace, { lootId: 'vitality_necklace' });
    Result.findOne = async () => structuredClone(result);
    assert.equal((await Raid.publishHostResult(accountId, payload)).alreadyPublished, true);
    await assert.rejects(() => Raid.publishHostResult(accountId, { ...payload, preparedEquipment: { necklace: { lootId: 'arcane_necklace' } } }),
      { statusCode: 409, errorCode: 'RESULT_CONFLICT' });
  });
});

// ---------------------------------------------------------------------------------------------------------------------
// A6: areEquipmentEquivalent derives its slots from EQUIPMENT_SLOTS (legacy, non-instance publication path)
// ---------------------------------------------------------------------------------------------------------------------

test('A6: republishing a legacy-format result with a different necklace conflicts; the same necklace is idempotent', async t => {
  const originals = { exists: Character.exists, find: Character.findOne, findResult: Result.findOne, create: Result.create };
  t.after(() => { Character.exists = originals.exists; Character.findOne = originals.find; Result.findOne = originals.findResult; Result.create = originals.create; });
  Character.exists = async () => null;
  Character.findOne = async () => null;
  Result.create = async doc => ({ ...doc, _id: 'created' });
  const raidId = 'raid_necklace'; const targetAccountId = 'player_necklace';
  const payload = (necklace, extra = {}) => {
    const body = { raidId, resultId: 'res_necklace', targetAccountId, items: [], experienceGranted: 0, issuedAt: '2026-12-11T12:00:00.000Z',
      preparedEquipment: { weaponSlot1: 'arming_sword', necklace }, ...extra };
    body.hostSignature = crypto.createHmac('sha256', env.webhookSecret).update(buildCanonicalResultString(body)).digest('hex');
    return body;
  };
  Result.findOne = async () => ({ raidId, accountId: targetAccountId, consumed: false, experienceGranted: 0, items: [],
    preparedEquipment: { weaponSlot1: 'arming_sword', necklace: 'vitality_necklace' } });

  const same = await Raid.publishHostResult('host_necklace', payload('vitality_necklace'));
  assert.equal(same.alreadyPublished, true);
  await assert.rejects(() => Raid.publishHostResult('host_necklace', payload('endurance_necklace')),
    { statusCode: 409, errorCode: 'RESULT_CONFLICT' });
  await assert.rejects(() => Raid.publishHostResult('host_necklace', payload('')),
    { statusCode: 409, errorCode: 'RESULT_CONFLICT' }, 'dropping the necklace is a different result');
});

// ---------------------------------------------------------------------------------------------------------------------
// A6/S5: definitive defeat
// ---------------------------------------------------------------------------------------------------------------------

test('S5: definitive defeat discards the reservation with its necklace, and a result that holds a necklace is not a defeat', async t => {
  const originals = { find: Character.findOne, update: Character.findOneAndUpdate, resultFind: Result.findOne, resultUpdate: Result.findOneAndUpdate };
  t.after(() => { Character.findOne = originals.find; Character.findOneAndUpdate = originals.update; Result.findOne = originals.resultFind; Result.findOneAndUpdate = originals.resultUpdate; });
  const makeCharacter = () => ({
    accountId: 'acc-defeat', level: 1, experience: 0, revision: 1, lastAppliedProgressionResultSequence: 0, lastProgressionReceipt: null,
    appliedProgressionReceipts: [], characterAttributes: { vitality: 5, resistance: 5, strength: 5, dexterity: 5, intelligence: 5, luck: 5, availablePoints: 0 },
    inventory: { inventorySchemaVersion: 3, currency: 0, stash: [], loadout: [], preparedEquipment: emptyEquipment(), appliedExtractionReceipts: [],
      pendingReservation: { reservationId: 'res-defeat', raidId: 'raid-defeat', admittedAt: new Date('2026-12-11T10:00:00Z'), items: [],
        preparedEquipment: { ...emptyEquipment(), weaponSlot1: equipment('arming_sword', 1), necklace: equipment('vitality_necklace', 2) } } }
  });
  const published = extra => ({ _id: 'auth-defeat', raidId: 'raid-defeat', accountId: 'acc-defeat', reservationId: 'res-defeat',
    resultSequence: 1, items: [], experienceGranted: 40, consumed: false, ...extra });

  await t.test('the reservation, and the necklace in it, is discarded; nothing returns to the player', async () => {
    const char = makeCharacter();
    Character.findOne = async () => char;
    Result.findOne = async () => published({ preparedEquipment: emptyEquipment() });
    Result.findOneAndUpdate = async () => ({ consumed: true });
    Character.findOneAndUpdate = async (query, update) => {
      if (query.revision !== char.revision) return null;
      Object.assign(char, update.$set);
      for (const key of Object.keys(update.$unset || {})) delete char.inventory[key.split('.')[1]];
      char.appliedProgressionReceipts.push(...update.$push.appliedProgressionReceipts.$each);
      char.revision += update.$inc.revision;
      return char;
    };
    assert.equal(char.inventory.pendingReservation.preparedEquipment.necklace.lootId, 'vitality_necklace');
    const committed = await DefeatCommitService.commit('acc-defeat', { raidId: 'raid-defeat', resultSequence: 1 });
    assert.equal(committed.alreadySecured, false);
    assert.equal(char.inventory.pendingReservation, undefined, 'the reservation is gone');
    assert.deepEqual(char.inventory.stash, []); assert.deepEqual(char.inventory.loadout, []);
    assert.deepEqual(char.inventory.preparedEquipment, emptyEquipment(), 'no necklace comes back to the player');
    assert.equal(JSON.stringify(char.inventory).includes('vitality_necklace'), false);
  });

  await t.test('a result that carries a necklace is an extraction, not a defeat', async () => {
    const char = makeCharacter();
    const before = structuredClone(char);
    Character.findOne = async () => char;
    Result.findOne = async () => published({ preparedEquipment: { necklace: { lootId: 'vitality_necklace' } } });
    Result.findOneAndUpdate = async () => assert.fail('must not claim the result');
    await assert.rejects(() => DefeatCommitService.commit('acc-defeat', { raidId: 'raid-defeat', resultSequence: 1 }),
      { statusCode: 422, errorCode: 'NO_AUTHORITATIVE_RESULT' });
    assert.deepEqual(char, before);
  });
});
