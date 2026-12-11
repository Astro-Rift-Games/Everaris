'use strict';

// US-95 / TASK-368 T6 (backend): the gem socket rules of the necklace.
// Specs: S7 (the necklace socket is not unlocked at the Blacksmith but at the Altar; an incompatible gem is rejected with no change)
// and S8 (ObjectValue = base + socket + gem + imbuing, Doc 09 section 24).
// Game Design: Doc 25 section 6 (necklace: 1 socket, no Blacksmith unlock; offensive, defensive and utility gems all fit it; elemental gems
// are never socketed), Doc 25 section 7 (the Altar unlocks the first socket), Doc 09 sections 18.1 and 24.
// Not here: the imbuing of the necklace (T7, TASK-369: see necklace.imbue.test.js), the protocol gate (see necklace.protocol.test.js).
//
// Batched TDD: tests marked "(guard)" or "(regression)" pass before the implementation on purpose (default-deny characterization of what must stay refused,
// or behaviour of other pieces that must not move);
// each section also holds assertions that fail at RED, so the section as a whole discriminates.

const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const mongoose = require('mongoose');
const Character = require('../src/models/Character');
const AuthoritativeExtractionResult = require('../src/models/AuthoritativeExtractionResult');
const ExtractionCommitService = require('../src/services/ExtractionCommitService');
const Inventory = require('../src/services/InventoryService');
const sockets = require('../src/config/gemSockets');
const { GEM_FAMILIES } = require('../src/config/shopCatalog');
const { EQUIPMENT_SLOTS } = require('../src/config/equipmentSlots');
const { SOCKETS_SCHEMA, IMBUE_SCHEMA, validModifiers, validInventory, validateResultItems, validateResultEquipment,
  isImbuablePiece, createInstance } = require('../src/services/ItemInstances');
const { planImbue } = require('../src/services/GemOperations');
const { planUpgrade, objectValue } = require('../src/services/ItemUpgrades');

const NECKLACES = Object.freeze(['vitality_necklace', 'endurance_necklace', 'arcane_necklace', 'protection_necklace', 'mystic_necklace']);
const NECKLACE = 'vitality_necklace';
const SWIFT = 'GEM_SWIFTNESS_FRAGMENT'; // offensive
const FORT = 'GEM_FORTITUDE_FRAGMENT'; // defensive
const FOCUS = 'GEM_FOCUS_FRAGMENT'; // utility
const FORT_GEM = 'GEM_FORTITUDE_GEM'; // 180
const SWIFT_PERFECT = 'GEM_SWIFTNESS_PERFECT'; // 540
const FIRE = 'GEM_FIRE_GEM'; // elemental

const id = n => n.toString(16).padStart(24, '0');
const accountId = new mongoose.Types.ObjectId().toString();
const socket = (n, lootId = FORT) => ({ instanceId: id(n), lootId, origin: 'town' });
const emptyEquipment = () => Object.fromEntries(EQUIPMENT_SLOTS.map(slot => [slot, null]));
const oneSocket = gem => ({ gemSocketCount: 1, gems: [gem] });
const rejected = { errorCode: 'INVALID_INVENTORY' };

// ---------------------------------------------------------------------------------------------------------------------
// H1: config/gemSockets.js
// ---------------------------------------------------------------------------------------------------------------------

test('H1: the necklace is the seventh piece kind, mapped from the Necklace category, with 1 socket and none unlockable by an NPC', () => {
  assert.deepEqual([...sockets.PIECE_KINDS], ['weapon', 'shield', 'chest', 'gloves', 'helmet', 'boots', 'necklace'], 'appended last, the others keep their index');
  assert.equal(sockets.PIECE_KIND_BY_CATEGORY.Necklace, 'necklace');
  assert.equal(sockets.pieceKindOfCategory('Necklace'), 'necklace');
  assert.equal(sockets.maxSockets('necklace'), 1);
  assert.equal(sockets.npcUnlockableSocketCount('necklace'), 0);
  assert.ok(sockets.npcUnlockableSocketCount('necklace') <= sockets.maxSockets('necklace'));
  assert.equal(sockets.nextNpcUnlock('necklace', 0), null, 'no NPC unlock, so no Gold cost either');
  assert.equal(sockets.resolveUnlockMerchant('necklace'), null, 'no merchant unlocks it');
  assert.throws(() => sockets.maxSockets('amulet'), { name: 'TypeError' }, 'an unknown kind is still refused');
});

test('H1: offensive, defensive and utility gems all fit the necklace (Doc 25 section 6), elemental gems fit nothing', () => {
  for (const category of sockets.EFFECT_CATEGORIES) {
    assert.ok(sockets.CATEGORY_PIECES[category].includes('necklace'), category);
    assert.equal(sockets.CATEGORY_PIECES[category].at(-1), 'necklace', `${category}: the necklace is appended last, like in the Unity table`);
    assert.equal(sockets.isCompatible('necklace', category), true, category);
  }
  for (const type of Object.keys(sockets.GEM_EFFECT_CATEGORY)) assert.equal(sockets.canSocket(type, 'necklace'), true, type);
  for (const type of GEM_FAMILIES.elemental) assert.equal(sockets.canSocket(type, 'necklace'), false, `${type} is never socketable`);
  // The pieces that existed keep their compatibility untouched.
  assert.deepEqual(sockets.CATEGORY_PIECES.offensive.slice(0, 3), ['weapon', 'shield', 'gloves']);
  assert.deepEqual(sockets.CATEGORY_PIECES.defensive.slice(0, 5), ['shield', 'chest', 'gloves', 'helmet', 'boots']);
  assert.deepEqual(sockets.CATEGORY_PIECES.utility.slice(0, 6), ['weapon', 'shield', 'chest', 'gloves', 'helmet', 'boots']);
});

test('H1: the header comments no longer say that the necklace does not exist', () => {
  const source = fs.readFileSync(path.resolve(__dirname, '../src/config/gemSockets.js'), 'utf8');
  assert.doesNotMatch(source, /is not modelled because no such equipment exists/);
  assert.doesNotMatch(source, /it has no equipment in code yet/);
  assert.match(source, /necklace\s+1\s+0/, 'the table in the header lists the necklace row');
});

// ---------------------------------------------------------------------------------------------------------------------
// H2: ItemInstances.validModifiers
// ---------------------------------------------------------------------------------------------------------------------

for (const schema of [SOCKETS_SCHEMA, IMBUE_SCHEMA, 7]) {
  test(`H2 schema ${schema}: a necklace carries no modifiers, one empty socket, or one socket with a socketable gem`, () => {
    for (const lootId of NECKLACES) {
      assert.equal(validModifiers(lootId, undefined, 'instance', schema), true, `${lootId} without modifiers (a plain necklace)`);
      assert.equal(validModifiers(lootId, oneSocket(null), 'instance', schema), true, `${lootId} with an empty unlocked socket`);
      assert.equal(validModifiers(lootId, oneSocket(null), 'result', schema), true, `${lootId} empty socket, Raid result shape`);
    }
    for (const lootId of [SWIFT, FORT, FOCUS, FORT_GEM, SWIFT_PERFECT]) {
      assert.equal(validModifiers(NECKLACE, oneSocket(socket(1, lootId)), 'instance', schema), true, `stored ${lootId}`);
      assert.equal(validModifiers(NECKLACE, oneSocket(lootId), 'result', schema), true, `result ${lootId}`);
    }
    assert.equal(validModifiers(NECKLACE, oneSocket({ ...socket(1, SWIFT_PERFECT), secondaryEffect: 'FOCUS' }), 'instance', schema), true, 'a Perfect keeps its secondary effect');
  });

  test(`H2 schema ${schema} (guard): a necklace rejects 2 sockets, an elemental gem, upgrade levels, scaling and every other shape`, () => {
    // Doc 09 section 18.1: at most one socket per Instance; no +1/+2/+3 and no scaling. The imbuing (T7, TASK-369) is covered in necklace.imbue.test.js.
    const refused = [
      { gemSocketCount: 2, gems: [null, null] },
      { gemSocketCount: 0, gems: [] }, // a necklace without sockets omits its modifiers
      { gemSocketCount: 1, gems: [] }, { gemSocketCount: 1 }, { gems: [null] }, {},
      { gemSocketCount: 1, gems: [null, null] },
      { upgradeLevel: 0 }, { upgradeLevel: 1 }, { upgradeLevel: 0, gemSocketCount: 1, gems: [null] },
      { primary: { attribute: 'strength', grade: 'E' }, gemSocketCount: 1, gems: [null] },
      { primary: { attribute: 'strength', grade: 'E' } },
      { secondary: { attribute: 'luck', grade: 'E' }, gemSocketCount: 1, gems: [null] },
      { upgradeLevel: 0, imbue: { element: 'FIRE' } },
      { gemSocketCount: 1, gems: [null], extra: true }
    ];
    for (const modifiers of refused) {
      for (const shape of ['instance', 'result']) assert.equal(validModifiers(NECKLACE, modifiers, shape, schema), false, `${shape} ${JSON.stringify(modifiers)}`);
    }
    assert.equal(validModifiers(NECKLACE, oneSocket(socket(1, FIRE)), 'instance', schema), false, 'a stored elemental gem');
    assert.equal(validModifiers(NECKLACE, oneSocket(FIRE), 'result', schema), false, 'a result elemental gem');
    assert.equal(validModifiers(NECKLACE, oneSocket('RES_WITHERED_BONE'), 'result', schema), false, 'not a gem at all');
    assert.equal(validModifiers(NECKLACE, oneSocket(FORT), 'instance', schema), false, 'a lootId string is not a stored socket');
    assert.equal(validModifiers(NECKLACE, oneSocket(socket(1)), 'result', schema), false, 'a socket instance is not a result entry');
  });
}

test('H2 (guard): the necklace socket exists only from schema 5, like every non-weapon piece', () => {
  for (const schema of [3, 4]) assert.equal(validModifiers(NECKLACE, oneSocket(null), schema === 3 ? 'legacy' : 'instance', schema), false, `v${schema}`);
  assert.equal(validModifiers(NECKLACE, undefined, 'instance', 4), true, 'the plain necklace validates at every schema');
});

test('H2: stored inventories validate a necklace with one socket anywhere it can be held and reject a second socket', () => {
  const unit = (slot, n, modifiers) => ({ slot, lootId: NECKLACE, amount: 1, instance: { instanceId: id(n), ...(modifiers === undefined ? {} : { modifiers }) } });
  const inventory = (stash, equipped) => ({ inventorySchemaVersion: SOCKETS_SCHEMA, stash, loadout: [],
    preparedEquipment: { ...emptyEquipment(), necklace: equipped }, pendingReservation: null });
  assert.equal(validInventory(inventory([unit(0, 1, oneSocket(socket(2)))], null)), true, 'stash');
  assert.equal(validInventory(inventory([], { lootId: NECKLACE, instance: { instanceId: id(1), modifiers: oneSocket(socket(2)) } })), true, 'equipped');
  assert.equal(validInventory(inventory([unit(0, 1, { gemSocketCount: 2, gems: [null, null] })], null)), false, 'stash, 2 sockets');
  assert.equal(validInventory(inventory([], { lootId: NECKLACE, instance: { instanceId: id(1), modifiers: { gemSocketCount: 2, gems: [null, null] } } })), false, 'equipped, 2 sockets');
});

test('H2 (T7, TASK-369): the necklace is an imbuable piece, so its socket piece kind and its imbuing eligibility agree; the Blacksmith plan imbues it', () => {
  for (const lootId of NECKLACES) assert.equal(isImbuablePiece(lootId), true, lootId);
  const piece = { lootId: NECKLACE, instance: { instanceId: id(1), modifiers: oneSocket(null) } };
  const gem = { lootId: FIRE, instance: { instanceId: id(2), origin: 'town' } };
  assert.deepEqual(planImbue(piece, gem).modifiers, { ...oneSocket(null), imbue: { element: 'FIRE' } });
  // The mapping that opens the sockets must not leak into the other pieces' eligibility.
  assert.equal(isImbuablePiece('training_dagger'), false);
  assert.equal(isImbuablePiece('arming_sword'), true);
  assert.equal(isImbuablePiece('shield'), true);
  assert.equal(isImbuablePiece('placeholder_armor'), true);
});

test('H2: createInstance builds a necklace with its unlocked socket and refuses an invalid one', () => {
  const plain = createInstance(NECKLACE, undefined, { schema: SOCKETS_SCHEMA });
  assert.equal(plain.modifiers, undefined);
  const withSocket = createInstance(NECKLACE, oneSocket(FORT), { schema: SOCKETS_SCHEMA });
  assert.equal(withSocket.modifiers.gemSocketCount, 1);
  assert.equal(withSocket.modifiers.gems[0].lootId, FORT);
  assert.match(withSocket.modifiers.gems[0].instanceId, /^[a-f0-9]{24}$/);
  assert.throws(() => createInstance(NECKLACE, { gemSocketCount: 2, gems: [null, null] }, { schema: SOCKETS_SCHEMA }), rejected);
  assert.throws(() => createInstance(NECKLACE, oneSocket(FIRE), { schema: SOCKETS_SCHEMA }), rejected);
});

// ---------------------------------------------------------------------------------------------------------------------
// H3: the Blacksmith does not unlock the necklace socket (S7), through the real services
// ---------------------------------------------------------------------------------------------------------------------

function storedCharacter(overrides = {}) {
  return { _id: new mongoose.Types.ObjectId().toString(), accountId, name: 'Necklace', revision: 4, level: 1, experience: 0,
    appliedShopReceipts: [], appliedProgressionReceipts: [],
    inventory: { inventorySchemaVersion: SOCKETS_SCHEMA, currency: 500, stash: [], loadout: [], preparedEquipment: emptyEquipment(), weeklyStock: {},
      pendingReservation: null, buyback: { sessionEpoch: 'town', entries: [] }, appliedExtractionReceipts: [] }, ...overrides };
}

// Applies the $set / $inc / $push of the real services to an in-memory document, guarded by the revision like the real write.
function installStore(t, state) {
  const originals = { find: Character.findOne, update: Character.findOneAndUpdate };
  t.after(() => { Character.findOne = originals.find; Character.findOneAndUpdate = originals.update; });
  Character.findOne = async () => structuredClone(state.stored);
  Character.findOneAndUpdate = async (filter, update) => {
    if (filter.revision !== state.stored.revision) return null;
    state.writes++;
    for (const [key, value] of Object.entries(update.$set || {})) {
      const keys = key.split('.'); let object = state.stored;
      for (const part of keys.slice(0, -1)) object = object[part];
      object[keys.at(-1)] = structuredClone(value);
    }
    state.stored.revision += update.$inc.revision;
    if (update.$push) state.stored.appliedShopReceipts.push(structuredClone(update.$push.appliedShopReceipts.$each?.[0] ?? update.$push.appliedShopReceipts));
    return structuredClone(state.stored);
  };
}

test('H3/S7: the Blacksmith cannot unlock the necklace socket: UPGRADE_SOCKET_LIMIT, and gold, inventory and piece stay as they were', async t => {
  const state = { stored: null, writes: 0 };
  installStore(t, state);
  const necklaceUnit = (slot, modifiers) => ({ slot, lootId: NECKLACE, amount: 1, instance: { instanceId: id(1), ...(modifiers === undefined ? {} : { modifiers }) } });
  const upgrade = (merchant, operation, location, slot) => Inventory.upgradeItem(accountId,
    { transactionId: `t-${merchant}-${operation}-${location}`, expectedRevision: 4, merchant, operation, instanceId: id(1), location, slot });
  const setup = (where, modifiers) => {
    state.stored = storedCharacter(); state.writes = 0;
    if (where === 'loadout') state.stored.inventory.loadout = [necklaceUnit(0, modifiers)];
    else state.stored.inventory.preparedEquipment = { ...emptyEquipment(), necklace: { lootId: NECKLACE, instance: { instanceId: id(1), ...(modifiers === undefined ? {} : { modifiers }) } } };
  };
  const place = where => (where === 'loadout' ? ['loadout', 0] : ['equipment', 'necklace']);

  for (const where of ['loadout', 'equipment']) {
    for (const modifiers of [undefined, oneSocket(null)]) {
      for (const merchant of ['blacksmith', 'arcanist']) {
        await t.test(`unlock_socket at the ${merchant} on a ${modifiers ? 'socketed' : 'plain'} necklace (${where})`, async () => {
          setup(where, modifiers);
          const before = structuredClone(state.stored);
          await assert.rejects(() => upgrade(merchant, 'unlock_socket', ...place(where)), { statusCode: 409, errorCode: 'UPGRADE_SOCKET_LIMIT' });
          assert.deepEqual(state.stored, before, 'no change to the gold, the inventory or the piece');
          assert.equal(state.writes, 0);
        });
      }
    }
    for (const operation of ['armor_level', 'primary_scaling', 'first_socket']) {
      await t.test(`(guard) ${operation} on a necklace (${where}) is not eligible`, async () => {
        setup(where);
        const before = structuredClone(state.stored);
        await assert.rejects(() => upgrade('blacksmith', operation, ...place(where)), { statusCode: 422, errorCode: 'UPGRADE_NOT_ELIGIBLE' });
        assert.deepEqual(state.stored, before);
        assert.equal(state.writes, 0);
      });
    }
  }

  await t.test('the pure plan answers the same: the limit for the unlock, not eligible for the weapon and armor upgrades', () => {
    for (const lootId of NECKLACES) {
      assert.throws(() => planUpgrade({ merchant: 'blacksmith', operation: 'unlock_socket', lootId, instance: { instanceId: id(1) }, inventorySchemaVersion: SOCKETS_SCHEMA }),
        { statusCode: 409, errorCode: 'UPGRADE_SOCKET_LIMIT' }, lootId);
      for (const operation of ['armor_level', 'primary_scaling', 'first_socket']) {
        assert.throws(() => planUpgrade({ merchant: 'blacksmith', operation, lootId, instance: { instanceId: id(1) } }),
          { statusCode: 422, errorCode: 'UPGRADE_NOT_ELIGIBLE' }, `${lootId} ${operation}`);
      }
    }
  });
});

// ---------------------------------------------------------------------------------------------------------------------
// H4: the Town gem operations on a necklace that holds an unlocked socket (S7)
// ---------------------------------------------------------------------------------------------------------------------

test('H4/S7: Town gem operations on a necklace', async t => {
  const state = { stored: null, writes: 0 };
  installStore(t, state);
  const necklaceUnit = (slot, modifiers, n = 1) => ({ slot, lootId: NECKLACE, amount: 1,
    instance: { instanceId: id(n), ...(modifiers === undefined ? {} : { modifiers }) } });
  const gemEntry = (slot, lootId, n = 7) => ({ slot, lootId, amount: 1, instance: { instanceId: id(n), origin: 'dungeon' } });
  const equippedNecklace = modifiers => ({ lootId: NECKLACE, instance: { instanceId: id(1), ...(modifiers === undefined ? {} : { modifiers }) } });
  const installBody = (extra = {}) => ({ transactionId: 'install', weaponList: 'stash', weaponSlot: 9, instanceId: id(1),
    gemList: 'loadout', gemSlot: 3, gemLootId: SWIFT, gemInstanceId: id(7), expectedRevision: 4, ...extra });
  const setup = (where, modifiers, gem) => {
    state.stored = storedCharacter(); state.writes = 0;
    state.stored.inventory.loadout = gem ? [gemEntry(3, gem)] : [];
    if (where === 'stash') state.stored.inventory.stash = [necklaceUnit(9, modifiers)];
    else if (where === 'loadout') state.stored.inventory.loadout.push(necklaceUnit(9, modifiers));
    else state.stored.inventory.preparedEquipment = { ...emptyEquipment(), necklace: equippedNecklace(modifiers) };
  };
  async function unchanged(request, expected) {
    const before = structuredClone(state.stored);
    await assert.rejects(() => request(), expected);
    assert.deepEqual(state.stored, before, 'a rejected operation changes nothing');
    assert.equal(state.writes, 0);
  }

  for (const where of ['stash', 'loadout']) {
    for (const gem of [SWIFT, FORT, FOCUS]) {
      await t.test(`install: ${gem} (offensive, defensive and utility alike) goes into the unlocked socket of a necklace in the ${where}`, async () => {
        setup(where, oneSocket(null), gem);
        const response = await Inventory.installGem(accountId, installBody({ weaponList: where, gemLootId: gem }));
        const necklace = response[where].find(item => item.lootId === NECKLACE);
        assert.deepEqual(necklace.instance.modifiers, oneSocket({ instanceId: id(7), lootId: gem, origin: 'dungeon' }));
        assert.equal(necklace.instance.instanceId, id(1), 'the piece keeps its identity');
        assert.equal(response.revision, 5); assert.equal(state.writes, 1);
        assert.equal(state.stored.appliedShopReceipts.length, 1);
        assert.equal(validInventory(state.stored.inventory), true, 'the stored document stays valid');
        assert.equal(response.loadout.some(item => item.lootId === gem), false, 'the gem left the loadout');
      });
    }
    await t.test(`install: an elemental gem is rejected without any change (necklace in the ${where})`, async () => {
      setup(where, oneSocket(null), FIRE);
      await unchanged(() => Inventory.installGem(accountId, installBody({ weaponList: where, gemLootId: FIRE })),
        { statusCode: 409, errorCode: 'GEM_NOT_SOCKETABLE' });
    });
  }

  await t.test('install: a necklace without the unlocked socket has none, and a second gem finds no empty socket', async () => {
    setup('stash', undefined, SWIFT);
    await unchanged(() => Inventory.installGem(accountId, installBody()), { statusCode: 409, errorCode: 'GEM_NO_SOCKETS' });
    setup('stash', oneSocket(socket(5)), SWIFT);
    await unchanged(() => Inventory.installGem(accountId, installBody()), { statusCode: 409, errorCode: 'GEM_NO_EMPTY_SOCKET' });
  });

  await t.test('install (characterization of the existing addressing): a gem install addresses the stash and the loadout only, never an equipped piece, whatever the piece', async () => {
    setup('equipment', oneSocket(null), SWIFT);
    await unchanged(() => Inventory.installGem(accountId, installBody({ weaponList: 'equipment', weaponSlot: 0 })), { statusCode: 400, errorCode: 'VALIDATION_FAILED' });
  });

  for (const where of ['stash', 'loadout', 'equipment']) {
    const address = where === 'equipment' ? { pieceList: 'equipment', equipmentSlot: 'necklace' } : { pieceList: where, pieceSlot: 9 };
    const request = extra => ({ transactionId: 'op', expectedRevision: 4, instanceId: id(1), ...address, ...extra });

    await t.test(`Blacksmith removal destroys the gem of a necklace in the ${where} and leaves the unlocked socket empty`, async () => {
      setup(where, oneSocket(socket(5, FORT)));
      const response = await Inventory.removeGems(accountId, request());
      assert.equal(response.destroyedGemCount, 1);
      const piece = where === 'equipment' ? state.stored.inventory.preparedEquipment.necklace : state.stored.inventory[where].find(item => item.lootId === NECKLACE);
      assert.deepEqual(piece.instance.modifiers, oneSocket(null), 'the socket stays unlocked');
      assert.equal(piece.instance.instanceId, id(1));
      assert.equal(validInventory(state.stored.inventory), true);
      assert.equal(state.writes, 1);
    });

    await t.test(`removal on a necklace in the ${where} without a gem is refused and changes nothing`, async () => {
      setup(where, oneSocket(null));
      await unchanged(() => Inventory.removeGems(accountId, request()), { statusCode: 409, errorCode: 'NO_GEMS_INSTALLED' });
    });

    await t.test(`Arcanist extraction returns the gem to the loadout and destroys the necklace in the ${where}`, async () => {
      setup(where, oneSocket(socket(5, FOCUS)));
      const response = await Inventory.extractGems(accountId, request());
      assert.equal(response.destroyedInstanceId, id(1));
      assert.deepEqual(response.extractedGems.map(gem => [gem.lootId, gem.instanceId]), [[FOCUS, id(5)]]);
      assert.equal(state.stored.inventory.loadout.some(item => item.lootId === FOCUS && item.instance.instanceId === id(5)), true);
      const left = where === 'equipment' ? state.stored.inventory.preparedEquipment.necklace : [...state.stored.inventory.stash, ...state.stored.inventory.loadout].find(item => item.lootId === NECKLACE);
      assert.equal(left ?? null, null, 'the necklace is gone');
      assert.equal(validInventory(state.stored.inventory), true);
    });
  }

  await t.test('an old document (schema 4) cannot hold necklace sockets: the operations ask for the migration', async () => {
    setup('stash', undefined, SWIFT);
    state.stored.inventory.inventorySchemaVersion = 4;
    await unchanged(() => Inventory.installGem(accountId, installBody()), { statusCode: 409, errorCode: 'INVENTORY_MIGRATION_REQUIRED' });
  });
});

// ---------------------------------------------------------------------------------------------------------------------
// H5: the Altar, through the Raid result (S7)
// ---------------------------------------------------------------------------------------------------------------------

for (const schema of [SOCKETS_SCHEMA, IMBUE_SCHEMA]) {
  test(`H5 schema ${schema}: a result in which the necklace gained its first socket (Altar) validates; two sockets are rejected`, () => {
    const item = modifiers => [{ lootId: NECKLACE, amount: 1, ...(modifiers === undefined ? {} : { modifiers }) }];
    const equipped = modifiers => ({ ...emptyEquipment(), necklace: { lootId: NECKLACE, ...(modifiers === undefined ? {} : { modifiers }) } });
    assert.deepEqual(validateResultItems(item(oneSocket(null)), schema), item(oneSocket(null)), 'carried, one empty socket');
    assert.deepEqual(validateResultEquipment(equipped(oneSocket(null)), schema), equipped(oneSocket(null)), 'equipped, one empty socket');
    assert.deepEqual(validateResultEquipment(equipped(oneSocket(FORT)), schema), equipped(oneSocket(FORT)), 'equipped, one socketed gem');
    assert.throws(() => validateResultItems(item({ gemSocketCount: 2, gems: [null, null] }), schema), rejected, 'carried, two sockets');
    assert.throws(() => validateResultEquipment(equipped({ gemSocketCount: 2, gems: [null, null] }), schema), rejected, 'equipped, two sockets');
    assert.throws(() => validateResultEquipment(equipped(oneSocket(FIRE)), schema), rejected, 'an elemental gem is no socket content');
  });
}

test('H5: extraction commit stores the necklace that gained its socket at the Altar, and refuses a second socket without writing', async t => {
  const originals = { findOne: Character.findOne, findOneAndUpdate: Character.findOneAndUpdate,
    authFindOne: AuthoritativeExtractionResult.findOne, authFindOneAndUpdate: AuthoritativeExtractionResult.findOneAndUpdate };
  t.after(() => {
    Character.findOne = originals.findOne; Character.findOneAndUpdate = originals.findOneAndUpdate;
    AuthoritativeExtractionResult.findOne = originals.authFindOne; AuthoritativeExtractionResult.findOneAndUpdate = originals.authFindOneAndUpdate;
  });
  const character = () => {
    const doc = {
      accountId: 'acc-necklace-altar', level: 1, experience: 0, revision: 1, lastAppliedProgressionResultSequence: 0, lastProgressionReceipt: null, appliedProgressionReceipts: [],
      characterAttributes: { vitality: 5, resistance: 5, strength: 5, dexterity: 5, intelligence: 5, luck: 5, availablePoints: 0 },
      inventory: { inventorySchemaVersion: IMBUE_SCHEMA, stash: [], loadout: [], appliedExtractionReceipts: [],
        preparedEquipment: emptyEquipment(),
        pendingReservation: { reservationId: 'altar-necklace', raidId: 'altar-necklace-raid', admittedAt: new Date('2026-12-11T12:00:00.000Z'), items: [],
          preparedEquipment: { ...emptyEquipment(),
            weaponSlot1: { lootId: 'arming_sword', instance: { instanceId: id(10), modifiers: { gemSocketCount: 0, gems: [] } } },
            necklace: { lootId: NECKLACE, instance: { instanceId: id(11) } } } } }
    };
    doc.markModified = () => {}; doc.save = async function save() { return this; };
    return doc;
  };
  const commit = async necklaceModifiers => {
    const doc = character();
    let writes = 0;
    const authResult = { raidId: 'altar-necklace-raid', accountId: 'acc-necklace-altar', reservationId: 'altar-necklace', experienceGranted: 0, consumed: false, items: [],
      preparedEquipment: { ...emptyEquipment(), weaponSlot1: { lootId: 'arming_sword', modifiers: { gemSocketCount: 0, gems: [] } },
        necklace: { lootId: NECKLACE, modifiers: necklaceModifiers } } };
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
    return { doc, writes: () => writes, run: () => ExtractionCommitService.commit('acc-necklace-altar', { raidId: 'altar-necklace-raid', resultSequence: 1 }) };
  };

  const accepted = await commit(oneSocket(null));
  const result = await accepted.run();
  assert.equal(result.alreadySecured, false);
  assert.deepEqual(accepted.doc.inventory.preparedEquipment.necklace.instance.modifiers, oneSocket(null), 'the first socket unlocked at the Altar is stored');
  assert.match(accepted.doc.inventory.preparedEquipment.necklace.instance.instanceId, /^[a-f0-9]{24}$/);
  assert.equal(validInventory(accepted.doc.inventory), true);

  const refused = await commit({ gemSocketCount: 2, gems: [null, null] });
  await assert.rejects(() => refused.run(), rejected);
  assert.equal(refused.writes(), 0, 'nothing was written');
  assert.notEqual(refused.doc.inventory.pendingReservation, null, 'the reservation is untouched');
});

// ---------------------------------------------------------------------------------------------------------------------
// H6: ObjectValue (S8, Doc 09 section 24)
// ---------------------------------------------------------------------------------------------------------------------

test('H6/S8: a necklace is worth its base (60), plus 60 once its socket is unlocked, plus its gem, plus its imbuing', () => {
  const value = (lootId, modifiers) => objectValue(lootId, { instanceId: id(1), ...(modifiers === undefined ? {} : { modifiers }) });
  for (const lootId of NECKLACES) {
    assert.equal(value(lootId, undefined), 60, `${lootId}: base`);
    assert.equal(value(lootId, oneSocket(null)), 60 + 60, `${lootId}: base + the unlocked socket`);
  }
  assert.equal(value(NECKLACE, oneSocket(socket(2, FORT))), 60 + 60 + 20, 'a Fragment');
  assert.equal(value(NECKLACE, oneSocket(socket(2, FORT_GEM))), 60 + 60 + 180, 'a Gema');
  assert.equal(value(NECKLACE, oneSocket(socket(2, SWIFT_PERFECT))), 60 + 60 + 540, 'a Perfecta');
  assert.equal(value(NECKLACE, oneSocket({ ...socket(2, SWIFT_PERFECT), secondaryEffect: 'FOCUS' })), 60 + 60 + 675, 'a Perfecta with a conventional secondary');
  // The imbuing (opened by T7, TASK-369) adds its fixed 180 on top of base and socket whenever the instance carries one.
  assert.equal(value(NECKLACE, { ...oneSocket(null), imbue: { element: 'FIRE' } }), 60 + 60 + 180, 'socket + imbuing');
  assert.equal(value(NECKLACE, { ...oneSocket(socket(2, FORT_GEM)), imbue: { element: 'ICE' } }), 60 + 60 + 180 + 180, 'base + socket + gem + imbuing');
  assert.equal(value(NECKLACE, { imbue: { element: 'FIRE' } }), 60 + 180, 'an imbuing alone adds 180 and no socket term');
});

test('H6 (regression): weapons keep their value, and shields and armor still get no socket term (a pre-existing gap, not this story)', () => {
  const value = (lootId, modifiers) => objectValue(lootId, { instanceId: id(1), ...(modifiers === undefined ? {} : { modifiers }) });
  assert.equal(value('arming_sword', undefined), 60);
  assert.equal(value('arming_sword', { gemSocketCount: 0, gems: [] }), 60);
  assert.equal(value('arming_sword', { gemSocketCount: 1, gems: [null] }), 60 + 60);
  assert.equal(value('arming_sword', { primary: { attribute: 'strength', grade: 'C' }, gemSocketCount: 2, gems: [null, null] }), 60 + 50 + 60);
  assert.equal(value('shield', { gemSocketCount: 1, gems: [null] }), value('shield', undefined), 'a shield: no socket term');
  assert.equal(value('placeholder_armor', { upgradeLevel: 1, gemSocketCount: 1, gems: [null] }), value('placeholder_armor', { upgradeLevel: 1 }), 'armor: no socket term');
  assert.equal(value('placeholder_armor', { upgradeLevel: 2, gemSocketCount: 2, gems: [socket(2, FORT_GEM), null] }), 145 + 35 + 180);
  assert.equal(value('vitality_necklace', undefined), 60, 'the plain necklace never took an upgrade term');
});
