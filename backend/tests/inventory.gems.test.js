'use strict';
// TASK-343 S2/S3/S5: schema v4 gem instances through the public service and HTTP contract.
const test = require('node:test');
const assert = require('node:assert/strict');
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
const { EQUIPMENT_SLOTS } = require('../src/config/equipmentSlots');

const id = n => n.toString(16).padStart(24, '0');
const FORT = 'GEM_FORTITUDE_FRAGMENT';
const MANA = 'GEM_MANA_SHARD';
// Offensive, so it fits a weapon (TASK-344 T5 compatibility); Fortitude is defensive and no longer installs into weapons.
const SWIFT = 'GEM_SWIFTNESS_FRAGMENT';
const FIRE = 'GEM_FIRE_GEM';
const PERFECT = 'GEM_SWIFTNESS_PERFECT';
const gem = (slot, lootId = FORT, n = 1, origin = 'town', extra = {}) => ({ slot, lootId, amount: 1, instance: { instanceId: id(n), origin, ...extra } });
const socket = (lootId = FORT, n = 1, origin = 'town', extra = {}) => ({ instanceId: id(n), lootId, origin, ...extra });
const mods = (gems = [null, null]) => ({ primary: { attribute: 'strength', grade: 'E' }, gemSocketCount: gems.length, gems });
const equipment = (n, gems = [null, null], lootId = 'arming_sword') => ({ lootId, instance: { instanceId: id(n), ...(lootId === 'arming_sword' ? { modifiers: mods(gems) } : {}) } });
const weapon = (slot, n, gems = [null, null]) => ({ slot, amount: 1, ...equipment(n, gems) });
const emptyEquipment = () => Object.fromEntries(EQUIPMENT_SLOTS.map(slot => [slot, null]));
const accountId = new mongoose.Types.ObjectId().toString();
const token = jwt.sign({ sub: accountId }, env.jwtSecret);
const GATES = ['INVENTORY_PROTOCOL_GATE', 'INVENTORY_INSTANCE_PROTOCOL_GATE', 'INVENTORY_GEM_PROTOCOL_GATE', 'INVENTORY_SPLIT_ENABLED'];

// A detached read models Mongoose: changing a fetched candidate cannot change stored state.
test('v4 gem instance public HTTP/service contract', async t => {
  let stored, result, writes, claims, publications, loseWrite;
  const originals = { find: Character.findOne, update: Character.findOneAndUpdate, exists: Character.exists,
    result: Result.findOne, claim: Result.findOneAndUpdate, create: Result.create, pending: Result.exists, revoked: Revoked.exists };
  const previous = GATES.map(key => process.env[key]);
  t.after(() => {
    Character.findOne = originals.find; Character.findOneAndUpdate = originals.update; Character.exists = originals.exists;
    Result.findOne = originals.result; Result.findOneAndUpdate = originals.claim; Result.create = originals.create;
    Result.exists = originals.pending; Revoked.exists = originals.revoked;
    GATES.forEach((key, index) => { if (previous[index] === undefined) delete process.env[key]; else process.env[key] = previous[index]; });
  });
  t.beforeEach(() => {
    for (const key of GATES) process.env[key] = 'false';
    process.env.INVENTORY_SPLIT_ENABLED = 'true';
    writes = 0; claims = 0; publications = 0; loseWrite = false;
    stored = { _id: new mongoose.Types.ObjectId().toString(), accountId, name: 'Gems', revision: 4, level: 1, experience: 0,
      characterAttributes: { availablePoints: 0 }, appliedShopReceipts: [], appliedProgressionReceipts: [],
      inventory: { inventorySchemaVersion: 4, currency: 500, stash: [], loadout: [], preparedEquipment: emptyEquipment(), weeklyStock: {},
        pendingReservation: null, buyback: { sessionEpoch: 'town', entries: [] }, appliedExtractionReceipts: [] } };
    result = { _id: 'result', raidId: 'raid', accountId, items: [], experienceGranted: 0, consumed: false };
    Character.findOne = async () => structuredClone(stored);
    Character.exists = async () => false;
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
      for (const [path, match] of Object.entries(update.$pull || {})) put(path, get(path).filter(value => value.entryId !== match.entryId));
      return structuredClone(stored);
    };
    Result.findOne = async () => structuredClone(result);
    Result.findOneAndUpdate = async () => { claims++; result.consumed = true; return structuredClone(result); };
    Result.create = async value => { publications++; result = structuredClone(value); return result; };
    Result.exists = async () => false; Revoked.exists = async () => false;
  });
  const send = (method, path, body, header) => {
    const req = request(app)[method](`/character${path}`).set('Authorization', `Bearer ${token}`);
    if (header !== undefined) req.set('X-Grimhold-Inventory-Protocol', header);
    return body === undefined ? req : req.send(body);
  };
  const snapshot = () => Inventory.getInventory(accountId);
  async function rejected(operation, code, statusCode = 409) {
    const before = structuredClone(stored); const counters = [writes, claims, publications];
    await assert.rejects(operation, { statusCode, errorCode: code });
    assert.deepEqual(stored, before); assert.deepEqual([writes, claims, publications], counters);
  }
  async function rejectedHttp(path, body, code, status = 409) {
    const before = structuredClone(stored); const counters = [writes, claims, publications];
    const res = await send('post', path, body);
    assert.equal(res.status, status, JSON.stringify(res.body)); assert.equal(res.body.error, code);
    assert.deepEqual(stored, before); assert.deepEqual([writes, claims, publications], counters);
  }

  await t.test('gem gate requires protocol 4 and schema 4; the instance gate admits 3 and 4; the v2 gate admits 2, 3 and 4', async () => {
    process.env.INVENTORY_GEM_PROTOCOL_GATE = 'true';
    for (const header of [undefined, '1', '2', '3']) {
      const before = structuredClone(stored);
      const res = await send('post', '/me/inventory/gems/install', {}, header);
      assert.equal(res.status, 426); assert.deepEqual(res.body, { error: 'CLIENT_UPGRADE_REQUIRED', message: 'Inventory protocol 4 is required.' });
      assert.deepEqual(stored, before); assert.equal(writes, 0);
    }
    assert.equal((await send('get', '/me/inventory', undefined, '4')).status, 200);
    stored.inventory.inventorySchemaVersion = 3;
    const legacy = await send('get', '/me/inventory', undefined, '4');
    assert.equal(legacy.status, 409); assert.deepEqual(legacy.body, { error: 'INVENTORY_MIGRATION_REQUIRED', message: 'Inventory migration is required.' });
    stored.inventory.inventorySchemaVersion = 4; process.env.INVENTORY_GEM_PROTOCOL_GATE = 'false';
    process.env.INVENTORY_INSTANCE_PROTOCOL_GATE = 'true';
    for (const header of ['3', '4']) assert.equal((await send('get', '/me/inventory', undefined, header)).status, 200, header);
    for (const header of [undefined, '2']) {
      const res = await send('get', '/me/inventory', undefined, header);
      assert.equal(res.status, 426); assert.equal(res.body.message, 'Inventory protocol 3 is required.');
    }
    stored.inventory.inventorySchemaVersion = 3;
    assert.equal((await send('get', '/me/inventory', undefined, '3')).status, 200, 'the instance gate still admits schema 3');
    stored.inventory.inventorySchemaVersion = 4;
    process.env.INVENTORY_INSTANCE_PROTOCOL_GATE = 'false'; process.env.INVENTORY_PROTOCOL_GATE = 'true';
    for (const header of ['2', '3', '4']) assert.equal((await send('get', '/me/inventory', undefined, header)).status, 200, header);
    assert.equal(writes, 0);
  });

  await t.test('v4 read preserves gem instances and installed identities without writes', async () => {
    stored.inventory.stash = [gem(9, PERFECT, 2, 'dungeon', { secondaryEffect: 'MANA' }), weapon(3, 3, [socket(FORT, 4, 'dungeon'), null])];
    const before = structuredClone(stored);
    const res = await send('get', '/me/inventory');
    assert.equal(res.status, 200); assert.equal(res.body.inventorySchemaVersion, 4);
    assert.deepEqual(res.body.stash, [weapon(3, 3, [socket(FORT, 4, 'dungeon'), null]), gem(9, PERFECT, 2, 'dungeon', { secondaryEffect: 'MANA' })]);
    assert.deepEqual(stored, before); assert.equal(writes, 0);
  });

  for (const direction of ['moveToLoadout', 'moveToStash']) await t.test(`${direction} carries gem instances whole, never merges same-lootId gems and rejects full capacity`, async () => {
    const from = direction === 'moveToLoadout' ? 'stash' : 'loadout'; const to = from === 'stash' ? 'loadout' : 'stash';
    stored.inventory[from] = [gem(8, FORT, 1, 'dungeon')]; stored.inventory[to] = [gem(5, FORT, 2, 'town')];
    const response = await Inventory[direction](accountId, FORT, 1, 4, 8);
    assert.deepEqual(response, { [from]: [], [to]: [gem(0, FORT, 1, 'dungeon'), gem(5, FORT, 2, 'town')], revision: 5 });
    stored.inventory[from] = [gem(8, FORT, 3)];
    stored.inventory[to] = Array.from({ length: to === 'loadout' ? 30 : 60 }, (_, slot) => gem(slot, MANA, slot + 10));
    await rejected(() => Inventory[direction](accountId, FORT, 1, 5, 8), 'INVENTORY_FULL');
    await rejected(() => Inventory[direction](accountId, FORT, 2, 5, 8), 'INSUFFICIENT_' + (from === 'stash' ? 'STASH' : 'LOADOUT') + '_ITEMS');
  });

  await t.test('transfer-all, slot move (swap), order and split keep every gem identity; split rejects as not splittable', async () => {
    stored.inventory.stash = [gem(1, FORT, 1, 'dungeon'), gem(2, FORT, 2), weapon(3, 3, [socket(MANA, 4), null])];
    const all = await Inventory.transferAll(accountId, 'toLoadout', 4);
    assert.deepEqual(all.stash, []); assert.equal(all.results.every(r => r.moved), true);
    assert.deepEqual(all.loadout, [gem(0, FORT, 1, 'dungeon'), gem(1, FORT, 2), weapon(2, 3, [socket(MANA, 4), null])]);
    const swapped = await Inventory.moveSlot(accountId, 'loadout', 0, 'loadout', 1, FORT, 5);
    assert.deepEqual(swapped.loadout, [gem(0, FORT, 2), gem(1, FORT, 1, 'dungeon'), weapon(2, 3, [socket(MANA, 4), null])]);
    const ordered = await Inventory.updateOrder(accountId, 'loadout', undefined, 6, [2, 0, 1]);
    assert.deepEqual(ordered.loadout, [weapon(0, 3, [socket(MANA, 4), null]), gem(1, FORT, 2), gem(2, FORT, 1, 'dungeon')]);
    await rejected(() => Inventory.splitSlot(accountId, 'loadout', 1, 1, 9, FORT, 7), 'INSTANCE_NOT_SPLITTABLE');
  });

  await t.test('equip and unequip keep the installed gem identities of the weapon', async () => {
    const installed = [socket(FORT, 4, 'dungeon'), socket(MANA, 5)];
    stored.inventory.stash = [weapon(9, 1, installed)];
    const equipped = await Inventory.updatePreparedEquipment(accountId, { weaponSlot1: { lootId: 'arming_sword', instanceId: id(1) } }, 4);
    assert.deepEqual(equipped.preparedEquipment.weaponSlot1, equipment(1, installed));
    assert.deepEqual(stored.inventory.preparedEquipment.weaponSlot1, equipment(1, installed));
    const unequipped = await Inventory.updatePreparedEquipment(accountId, {}, 5);
    assert.deepEqual(unequipped.loadout, [weapon(0, 1, installed)]); assert.deepEqual(unequipped.preparedEquipment, emptyEquipment());
  });

  await t.test('selling a weapon pays its total ObjectValue, installed gems included at 100%; buy-back returns the same instance and gem identities', async () => {
    const installed = [socket(FORT, 4, 'dungeon'), socket('GEM_HEALING_GEM', 5)];
    stored.inventory.loadout = [weapon(8, 1, installed)];
    const sold = await Inventory.shopSell(accountId, 'arming_sword', 1, 99999, 4, 'sell', 8);
    // TASK-350 S5 (Doc 25 section 13): ObjectValue = base 60 + 20 (primary scaling E) + 60 for the first socket (Doc 23 §9.3) + the ObjectValue of
    // each installed gem at 100% (Fortitude Fragmento 20 + Healing Gema 300), no longer their sell values (15 + 450). Buy-back: ceil(460 x 1.5) = 690.
    const unit = 60 + 20 + 60 + 20 + 300;
    assert.equal(unit, 460); assert.equal(Math.ceil(unit * 1.5), 690);
    assert.equal(sold.currency, 500 + unit); assert.deepEqual(sold.loadout, []);
    assert.equal(sold.buyback.entries[0].unitPrice, Math.ceil(unit * 1.5));
    assert.deepEqual(stored.inventory.buyback.entries[0].instance, equipment(1, installed).instance);
    const entryId = sold.buyback.entries[0].entryId;
    const rebought = await Inventory.shopBuyback(accountId, entryId, 1, 5, 'rebuy');
    assert.deepEqual(rebought.loadout, [weapon(0, 1, installed)]); assert.equal(rebought.currency, 500 + unit - Math.ceil(unit * 1.5));
    assert.deepEqual((await Inventory.shopBuyback(accountId, entryId, 1, 5, 'rebuy')), { ...rebought, alreadySecured: true });
  });

  await t.test('a cart trade buy-back also returns the sold weapon with the same gem identities', async () => {
    const installed = [socket(FORT, 4, 'dungeon'), null];
    stored.inventory.loadout = [weapon(8, 1, installed)];
    const sold = await Inventory.shopSell(accountId, 'arming_sword', 1, 0, 4, 'sell', 8);
    const traded = await Inventory.shopTrade(accountId, { transactionId: 'trade-rebuy', expectedRevision: sold.revision,
      buybacks: [{ entryId: sold.buyback.entries[0].entryId, amount: 1 }] });
    assert.deepEqual(traded.loadout, [weapon(0, 1, installed)]); assert.deepEqual(traded.buyback.entries, []);
  });

  await t.test('the Trainer keeps gem instances in the loadout and issues its weapon as a plain instance', async () => {
    stored.inventory.loadout = [gem(2, MANA, 1, 'dungeon')];
    const trained = await Inventory.requestTrainingWeapon(accountId, 'training_short_sword', '', 4);
    assert.deepEqual(trained.loadout.filter(item => item.lootId === MANA), [gem(2, MANA, 1, 'dungeon')]);
    assert.equal(trained.loadout.find(item => item.lootId === 'training_short_sword').instance.modifiers.gemSocketCount, 0);
  });

  await t.test('trade buy-back and plain gem sales: one unit per sale line at the catalog value, each kept in the buy-back ledger (TASK-350 S7)', async () => {
    stored.inventory.loadout = [gem(2, MANA, 1, 'dungeon'), gem(3, MANA, 2)];
    const sold = await Inventory.shopSell(accountId, MANA, 1, 0, 4, 'sell-a', 2);
    assert.equal(sold.currency, 500 + 60); assert.deepEqual(sold.loadout, [gem(3, MANA, 2)]);
    // TASK-350 S7 (Doc 25 section 13): every gem sold can be bought back, so the sale creates an entry at ceil(1.5 x the 60 received).
    assert.deepEqual(sold.buyback.entries.map(({ lootId, amount, unitPrice }) => ({ lootId, amount, unitPrice })), [{ lootId: MANA, amount: 1, unitPrice: 90 }]);
    assert.deepEqual(stored.inventory.buyback.entries[0].instance, { instanceId: id(1), origin: 'dungeon' });
    await rejected(() => Inventory.shopSell(accountId, MANA, 2, 0, 5, 'sell-b', 3), 'INSUFFICIENT_ITEMS');
    await rejected(() => Inventory.shopBuy(accountId, FORT, 1, 0, 5, 'buy-gem'), 'ITEM_NOT_OFFERED', 404);
    const trade = await Inventory.shopTrade(accountId, { transactionId: 'trade', expectedRevision: 5, sales: [{ lootId: MANA, amount: 1, sourceSlot: 3 }] });
    assert.equal(trade.currency, 500 + 60 + 60); assert.deepEqual(trade.loadout, []);
    assert.deepEqual(trade.buyback.entries.map(entry => [entry.lootId, entry.unitPrice]), [[MANA, 90], [MANA, 90]]);
  });

  const installBody = () => ({ transactionId: 'install', weaponList: 'stash', weaponSlot: 9, instanceId: id(1),
    gemList: 'loadout', gemSlot: 3, gemLootId: SWIFT, gemInstanceId: id(7), expectedRevision: 4 });
  const setupInstall = (gems = [null, null], gemEntry = gem(3, SWIFT, 7, 'dungeon')) => {
    stored.inventory.stash = [weapon(9, 1, gems)]; stored.inventory.loadout = [gemEntry];
  };
  for (const [weaponList, gemList] of [['stash', 'loadout'], ['stash', 'stash'], ['loadout', 'stash'], ['loadout', 'loadout']]) {
    await t.test(`install ${gemList} -> ${weaponList} keeps the gem instance in the lowest empty socket, in one write, and replays`, async () => {
      stored.inventory.stash = []; stored.inventory.loadout = [];
      stored.inventory[weaponList].push(weapon(9, 1, [null, socket(MANA, 8)]));
      stored.inventory[gemList].push(gem(3, PERFECT, 7, 'dungeon', { secondaryEffect: 'FORTITUDE' }));
      const body = { ...installBody(), weaponList, gemList, gemLootId: PERFECT };
      const response = await send('post', '/me/inventory/gems/install', body);
      assert.equal(response.status, 200, JSON.stringify(response.body));
      const expected = { stash: [], loadout: [], revision: 5 };
      expected[weaponList] = [weapon(9, 1, [socket(PERFECT, 7, 'dungeon', { secondaryEffect: 'FORTITUDE' }), socket(MANA, 8)])];
      assert.deepEqual(response.body, expected); assert.equal(writes, 1);
      assert.equal(stored.appliedShopReceipts.length, 1); assert.equal(stored.appliedShopReceipts[0].type, 'install_gem');
      assert.deepEqual(stored.appliedShopReceipts[0].intent, { weaponList, weaponSlot: 9, instanceId: id(1), gemList, gemSlot: 3, gemLootId: PERFECT, gemInstanceId: id(7) });
      const replay = await send('post', '/me/inventory/gems/install', body);
      assert.equal(replay.status, 200); assert.deepEqual(replay.body, { ...expected, alreadySecured: true }); assert.equal(writes, 1);
      await rejectedHttp('/me/inventory/gems/install', { ...body, gemInstanceId: id(8) }, 'TRANSACTION_ID_REUSED');
      await rejectedHttp('/me/inventory/gems/install', { ...body, gemSlot: 4 }, 'TRANSACTION_ID_REUSED');
    });
  }
  await t.test('a pre-v4 install receipt (intent without gemInstanceId) is never replayed as a v4 install', async () => {
    setupInstall();
    stored.appliedShopReceipts = [{ transactionId: 'install', type: 'install_gem', intent: { weaponList: 'stash', weaponSlot: 9, instanceId: id(1),
      gemList: 'loadout', gemSlot: 3, gemLootId: FORT }, outcome: { stash: [], loadout: [], revision: 3 }, timestamp: new Date() }];
    await rejectedHttp('/me/inventory/gems/install', installBody(), 'TRANSACTION_ID_REUSED');
  });
  await t.test('installing two gems of the same lootId keeps two distinct installed instances', async () => {
    setupInstall(); stored.inventory.loadout.push(gem(4, SWIFT, 9, 'town'), gem(5, SWIFT, 10, 'town'));
    const first = await send('post', '/me/inventory/gems/install', installBody());
    const second = await send('post', '/me/inventory/gems/install', { ...installBody(), transactionId: 'install-2', gemSlot: 4, gemInstanceId: id(9), expectedRevision: first.body.revision });
    assert.equal(second.status, 200, JSON.stringify(second.body));
    assert.deepEqual(second.body.stash[0].instance.modifiers.gems, [socket(SWIFT, 7, 'dungeon'), socket(SWIFT, 9, 'town')]);
    assert.deepEqual(second.body.loadout, [gem(5, SWIFT, 10, 'town')]);
    await rejectedHttp('/me/inventory/gems/install', { ...installBody(), transactionId: 'install-3', gemSlot: 5, gemInstanceId: id(10), expectedRevision: second.body.revision }, 'GEM_NO_EMPTY_SOCKET');
  });
  await t.test('TASK-344 S5: a schema 5 character still installs a gem in a weapon (up to four sockets), in one write', async () => {
    stored.inventory.inventorySchemaVersion = 5;
    setupInstall([null, null, null, null]);
    const response = await send('post', '/me/inventory/gems/install', installBody());
    assert.equal(response.status, 200, JSON.stringify(response.body));
    assert.deepEqual(response.body.stash, [weapon(9, 1, [socket(SWIFT, 7, 'dungeon'), null, null, null])]);
    assert.deepEqual(response.body.loadout, []); assert.equal(response.body.revision, 5); assert.equal(writes, 1);
    assert.equal(stored.inventory.inventorySchemaVersion, 5);
  });
  for (const [label, patch, setup, code] of [
    ['missing weapon', { weaponSlot: 8 }, [], 'INSTANCE_MISMATCH'],
    ['instance mismatch', { instanceId: id(2) }, [], 'INSTANCE_MISMATCH'],
    ['missing gem', { gemSlot: 4 }, [], 'GEM_NOT_AVAILABLE'],
    ['gem instance mismatch', { gemInstanceId: id(99) }, [], 'GEM_NOT_AVAILABLE'],
    ['gem lootId mismatch', { gemLootId: MANA }, [], 'GEM_NOT_AVAILABLE'],
    ['not a catalog gem', { gemLootId: 'RES_WITHERED_BONE' }, [], 'GEM_NOT_AVAILABLE'],
    ['elemental gem', { gemLootId: FIRE, gemInstanceId: id(11) }, [gem(3, FIRE, 11)], 'GEM_NOT_SOCKETABLE'],
    ['Attunement material', { gemLootId: 'RES_ATTUNEMENT_GEM' }, [{ slot: 3, lootId: 'RES_ATTUNEMENT_GEM', amount: 2 }], 'GEM_NOT_SOCKETABLE'],
    ['Rune Fragment material', { gemLootId: 'RES_RUNE_FRAGMENT' }, [{ slot: 3, lootId: 'RES_RUNE_FRAGMENT', amount: 2 }], 'GEM_NOT_SOCKETABLE'],
    ['retired placeholder gem', { gemLootId: 'RES_RUBY_GEM' }, [{ slot: 3, lootId: 'RES_RUBY_GEM', amount: 2 }], 'GEM_NOT_AVAILABLE'],
    ['stale revision', { expectedRevision: 3 }, [], 'REVISION_CONFLICT']
  ]) await t.test(`install rejects ${label} without consuming the gem, receipts or revision`, async () => {
    setupInstall(); if (setup.length) stored.inventory.loadout = setup;
    await rejectedHttp('/me/inventory/gems/install', { ...installBody(), ...patch }, code);
  });
  await t.test('install rejects weapons without sockets or with every socket occupied, pending reservations and v3 documents', async () => {
    setupInstall([]); await rejectedHttp('/me/inventory/gems/install', installBody(), 'GEM_NO_SOCKETS');
    setupInstall([socket(FORT, 20), socket(MANA, 21)]); await rejectedHttp('/me/inventory/gems/install', installBody(), 'GEM_NO_EMPTY_SOCKET');
    setupInstall(); stored.inventory.pendingReservation = { reservationId: 'r', items: [], preparedEquipment: emptyEquipment() };
    await rejectedHttp('/me/inventory/gems/install', installBody(), 'RESERVATION_PENDING');
    stored.inventory.pendingReservation = null; stored.inventory.preparedEquipment.weaponSlot1 = equipment(1); stored.inventory.stash = [];
    await rejectedHttp('/me/inventory/gems/install', installBody(), 'INSTANCE_MISMATCH');
    setupInstall(); stored.inventory.preparedEquipment = emptyEquipment(); stored.inventory.inventorySchemaVersion = 3;
    stored.inventory.loadout = [{ slot: 3, lootId: FORT, amount: 2 }];
    await rejectedHttp('/me/inventory/gems/install', installBody(), 'INVENTORY_MIGRATION_REQUIRED');
  });
  await t.test('install loses a write race safely', async () => {
    setupInstall(); loseWrite = true;
    await rejectedHttp('/me/inventory/gems/install', installBody(), 'REVISION_CONFLICT'); loseWrite = false;
    assert.equal((await send('post', '/me/inventory/gems/install', installBody())).status, 200);
  });
  for (const patch of [{ weaponList: 'preparedEquipment' }, { weaponSlot: '9' }, { gemSlot: -1 }, { instanceId: 'ABC' }, { gemInstanceId: 'ABC' },
    { gemInstanceId: undefined }, { gemInstanceId: 7 }, { expectedRevision: null }, { transactionId: '' }, { gemLootId: '' }]) {
    await t.test(`install validates DTO ${JSON.stringify(patch)}`, async () => {
      setupInstall(); await rejectedHttp('/me/inventory/gems/install', { ...installBody(), ...patch }, 'VALIDATION_FAILED', 400);
    });
  }

  await t.test('reservation keeps loose and installed gem instances; admission signs ID-free lootIds only', async () => {
    const installed = [socket(FORT, 4, 'dungeon'), null];
    stored.inventory.preparedEquipment.weaponSlot1 = equipment(1, installed);
    stored.inventory.loadout = [gem(3, MANA, 2, 'dungeon'), gem(5, MANA, 3)];
    const reserved = await Inventory.savePendingReservation(accountId, 'reserve');
    assert.deepEqual(reserved.pendingReservation.items, [gem(3, MANA, 2, 'dungeon'), gem(5, MANA, 3)]);
    assert.deepEqual(reserved.pendingReservation.preparedEquipment.weaponSlot1, equipment(1, installed));
    assert.deepEqual(stored.inventory.loadout, []); assert.deepEqual(stored.inventory.preparedEquipment, emptyEquipment());
    stored.inventory.pendingReservation.raidId = 'raid-ABC123';
    const before = structuredClone(stored);
    const ticket = await Session.issueRaidAdmissionTicket(accountId, 'ABC123', 'reserve');
    assert.deepEqual(ticket.snapshot.items, [{ lootId: MANA, amount: 1 }, { lootId: MANA, amount: 1 }]);
    assert.deepEqual(ticket.snapshot.preparedEquipment.weaponSlot1, { lootId: 'arming_sword', modifiers: mods([FORT, null]) });
    const signed = JSON.stringify(JSON.parse(Buffer.from(ticket.ticket.split('.')[0], 'base64url').toString('utf8')).snapshot);
    assert.equal(signed.includes('instanceId'), false); assert.equal(signed.includes('origin'), false);
    assert.deepEqual(stored, before);
    const refund = await Inventory.clearPendingReservation(accountId, { rollback: true });
    assert.equal(refund.pendingReservation, null);
    assert.deepEqual(stored.inventory.loadout, [gem(3, MANA, 2, 'dungeon'), gem(5, MANA, 3)]);
    assert.deepEqual(stored.inventory.preparedEquipment.weaponSlot1, equipment(1, installed));
  });

  // Extraction (S3): the reservation is the only Origin source; the Raid carries catalog lootIds, never identity.
  const reserveForRaid = () => {
    stored.inventory.pendingReservation = { reservationId: 'reserve', raidId: 'raid', admittedAt: null, startedAt: null,
      items: [gem(3, FORT, 21, 'town'), gem(4, MANA, 22, 'dungeon'), weapon(5, 23, [socket(FORT, 24, 'town'), null])],
      preparedEquipment: { ...emptyEquipment(), weaponSlot1: equipment(25, [socket(MANA, 26, 'town'), null]) } };
    stored.inventory.loadout = []; stored.inventory.preparedEquipment = emptyEquipment();
  };
  await t.test('extraction issues new ids for loose and installed gems and gives each back its reserved Origin', async () => {
    reserveForRaid();
    // The same gems come back: loose FORT (town) and MANA (dungeon), a loadout sword socketing FORT (town), an equipped sword socketing MANA (town).
    result.items = [{ lootId: FORT, amount: 1 }, { lootId: MANA, amount: 1 }, { lootId: 'arming_sword', amount: 1, modifiers: mods([FORT, null]) }, { lootId: 'RES_WITHERED_BONE', amount: 2 }];
    result.preparedEquipment = { weaponSlot1: { lootId: 'arming_sword', modifiers: mods([MANA, null]) } };
    const committed = await Extraction.commit(accountId, { raidId: 'raid', resultSequence: 1 });
    assert.equal(committed.alreadySecured, false); assert.equal(committed.revision, 5); assert.equal(writes, 1); assert.equal(claims, 1);
    const [looseFort, looseMana, sword] = committed.loadout;
    assert.deepEqual([looseFort, looseMana].map(item => [item.lootId, item.amount, item.instance.origin]), [[FORT, 1, 'town'], [MANA, 1, 'dungeon']]);
    assert.deepEqual(sword.instance.modifiers.gems.map(gem => gem && [gem.lootId, gem.origin]), [[FORT, 'town'], null]);
    const equipped = (await snapshot()).preparedEquipment.weaponSlot1.instance.modifiers.gems;
    assert.deepEqual(equipped.map(gem => gem && [gem.lootId, gem.origin]), [[MANA, 'town'], null]);
    assert.deepEqual(committed.loadout[3], { slot: 3, lootId: 'RES_WITHERED_BONE', amount: 2 });
    const ids = [looseFort.instance.instanceId, looseMana.instance.instanceId, sword.instance.modifiers.gems[0].instanceId, equipped[0].instanceId, sword.instance.instanceId];
    assert.equal(new Set(ids).size, ids.length); for (const value of ids) assert.match(value, /^[a-f0-9]{24}$/);
    assert.equal(ids.some(value => [21, 22, 23, 24, 25, 26].map(id).includes(value)), false, 'reserved ids are never reused');
    assert.equal(stored.inventory.pendingReservation, null);
    const replay = await Extraction.commit(accountId, { raidId: 'raid', resultSequence: 1 });
    assert.deepEqual(replay, { ...committed, alreadySecured: true }); assert.equal(writes, 1); assert.equal(claims, 1);
  });
  await t.test('extra gem units beyond the reserved ones are dungeon; a reserved gem is consumed one-to-one across loose and installed', async () => {
    reserveForRaid();
    result.items = [{ lootId: FORT, amount: 3 }, { lootId: 'arming_sword', amount: 1, modifiers: mods([FORT, null]) }];
    const committed = await Extraction.commit(accountId, { raidId: 'raid', resultSequence: 1 });
    // FORT reserved: loose town (21) and installed town (24). Three loose units: town, town (installed fallback), dungeon; the socket: dungeon.
    assert.deepEqual(committed.loadout.slice(0, 3).map(item => item.instance.origin), ['town', 'town', 'dungeon']);
    assert.equal(committed.loadout[3].instance.modifiers.gems[0].origin, 'dungeon');
  });
  await t.test('extraction without a matching reserved gem marks every unit dungeon', async () => {
    result.items = [{ lootId: PERFECT, amount: 2 }, { lootId: 'arming_sword', amount: 1, modifiers: mods([PERFECT, null]) }];
    const committed = await Extraction.commit(accountId, { raidId: 'raid', resultSequence: 1 });
    assert.deepEqual(committed.loadout.map(item => item.lootId), [PERFECT, PERFECT, 'arming_sword']);
    assert.deepEqual(committed.loadout.slice(0, 2).map(item => item.instance.origin), ['dungeon', 'dungeon']);
    assert.equal(committed.loadout[2].instance.modifiers.gems[0].origin, 'dungeon');
  });
  await t.test('extraction derives prepared equipment from the reservation when the result omits it, keeping Origin', async () => {
    reserveForRaid(); delete result.preparedEquipment;
    await Extraction.commit(accountId, { raidId: 'raid', resultSequence: 1 });
    const installed = (await snapshot()).preparedEquipment.weaponSlot1.instance.modifiers.gems[0];
    assert.equal(installed.lootId, MANA); assert.equal(installed.origin, 'town'); assert.notEqual(installed.instanceId, id(26));
  });
  await t.test('the direct extraction commit applies the same Origin rule and replays read-only', async () => {
    reserveForRaid();
    const items = [{ lootId: MANA, amount: 2 }, { lootId: 'arming_sword', amount: 1, modifiers: mods([MANA, null]) }];
    const committed = await Inventory.commitExtraction(accountId, 'raid', 1, items);
    assert.equal(committed.alreadySecured, false);
    // MANA reserved: loose dungeon (22) and equipped socket town (26). Loose units take dungeon, then the installed one; sockets find none left.
    assert.deepEqual(committed.loadout.slice(0, 2).map(item => item.instance.origin), ['dungeon', 'town']);
    assert.equal(committed.loadout[2].instance.modifiers.gems[0].origin, 'dungeon');
    assert.equal((await snapshot()).preparedEquipment.weaponSlot1.instance.modifiers.gems[0].origin, 'dungeon');
    const replay = await Inventory.commitExtraction(accountId, 'raid', 1, items);
    assert.equal(replay.alreadySecured, true); assert.equal(writes, 1);
  });
  for (const item of [
    { lootId: FORT, amount: 1, instance: { instanceId: id(1), origin: 'town' } },
    { lootId: FORT, amount: 1, origin: 'town' },
    { lootId: FORT, amount: 1, modifiers: { gemSocketCount: 0, gems: [] } },
    { lootId: 'arming_sword', amount: 1, modifiers: mods([FIRE, null]) },
    { lootId: 'arming_sword', amount: 1, modifiers: mods(['RES_ATTUNEMENT_GEM', null]) },
    { lootId: 'arming_sword', amount: 1, modifiers: mods([socket(), null]) },
    { lootId: 'arming_sword', amount: 1, modifiers: mods(['RES_RUBY_GEM', null]) }
  ]) await t.test(`extraction rejects illegal gem result ${JSON.stringify(item)} before claim`, async () => {
    result.items = [item]; await rejected(() => Extraction.commit(accountId, { raidId: 'raid', resultSequence: 1 }), 'INVALID_INVENTORY', 400);
    assert.equal(result.consumed, false);
  });
  await t.test('extraction rejects a gem unit that does not fit the loadout without consuming the result', async () => {
    stored.inventory.stash = []; result.items = Array.from({ length: 31 }, () => ({ lootId: FORT, amount: 1 }));
    await rejected(() => Extraction.commit(accountId, { raidId: 'raid', resultSequence: 1 }), 'INVENTORY_FULL');
    assert.equal(result.consumed, false);
  });
  await t.test('host result publication accepts gem items and socketed gems, rejects non-socketable ones and binds the payload', async () => {
    stored.inventory.pendingReservation = { reservationId: 'reserve', raidId: 'raid', items: [], preparedEquipment: emptyEquipment() };
    Result.findOne = async () => null;
    const payload = { raidId: 'raid', resultSequence: 1, items: [{ lootId: FORT, amount: 2 }, { lootId: 'arming_sword', amount: 1, modifiers: mods([MANA, null]) }],
      preparedEquipment: {}, experienceGranted: 0 };
    assert.equal((await Raid.publishHostResult(accountId, payload)).alreadyPublished, false); assert.equal(publications, 1);
    assert.deepEqual(result.items, payload.items);
    Result.findOne = async () => structuredClone(result);
    assert.equal((await Raid.publishHostResult(accountId, payload)).alreadyPublished, true);
    await rejected(() => Raid.publishHostResult(accountId, { ...payload, items: [{ lootId: FORT, amount: 3 }, payload.items[1]] }), 'RESULT_CONFLICT');
    await rejected(() => Raid.publishHostResult(accountId, { ...payload, items: [{ lootId: 'arming_sword', amount: 1, modifiers: mods([FIRE, null]) }] }), 'INVALID_INVENTORY', 400);
    await rejected(() => Raid.publishHostResult(accountId, { ...payload, items: [{ lootId: 'RES_RUBY_GEM', amount: 1 }] }), 'UNKNOWN_LOOT_ID', 422);
    // TASK-362: a Host that still knows an elemental size that was removed is refused before anything is stored; the surviving GEM is fine.
    for (const lootId of ['GEM_FIRE_FRAGMENT', 'GEM_ICE_SHARD', 'GEM_LIGHTNING_PERFECT', 'GEM_TOXIC_SHARD']) {
      await rejected(() => Raid.publishHostResult(accountId, { ...payload, items: [{ lootId, amount: 1 }] }), 'UNKNOWN_LOOT_ID', 422);
    }
    Result.findOne = async () => null;
    assert.equal((await Raid.publishHostResult(accountId, { ...payload, items: [{ lootId: 'GEM_FIRE_GEM', amount: 1 }] })).alreadyPublished, false);
  });

  // TASK-344 T3a: the result validators follow the OWNER's schema through each public path.
  const chestResult = () => ({ lootId: 'placeholder_armor', amount: 1, modifiers: { upgradeLevel: 1, gemSocketCount: 2, gems: [FORT, null] } });
  const reserved = () => { stored.inventory.pendingReservation = { reservationId: 'reserve', raidId: 'raid', items: [], preparedEquipment: emptyEquipment() }; };
  await t.test('extraction commit: a v5 owner receives non-weapon sockets, a v4 owner is rejected before the claim', async () => {
    result.items = [chestResult()];
    await rejected(() => Extraction.commit(accountId, { raidId: 'raid', resultSequence: 1 }), 'INVALID_INVENTORY', 400);
    assert.equal(result.consumed, false);
    stored.inventory.inventorySchemaVersion = 5;
    const committed = await Extraction.commit(accountId, { raidId: 'raid', resultSequence: 1 });
    assert.equal(committed.revision, 5); assert.equal(claims, 1); assert.equal(writes, 1);
    const [received] = committed.loadout;
    assert.equal(received.lootId, 'placeholder_armor');
    assert.deepEqual(received.instance.modifiers.gems.map(entry => entry?.lootId ?? null), [FORT, null]);
    assert.equal(received.instance.modifiers.upgradeLevel, 1); assert.equal(received.instance.modifiers.gemSocketCount, 2);
    assert.match(received.instance.modifiers.gems[0].instanceId, /^[a-f0-9]{24}$/);
  });
  await t.test('direct extraction commit: a v5 owner receives non-weapon sockets, a v4 owner is rejected', async () => {
    await rejected(() => Inventory.commitExtraction(accountId, 'raid', 1, [chestResult()]), 'INVALID_INVENTORY', 400);
    stored.inventory.inventorySchemaVersion = 5;
    const committed = await Inventory.commitExtraction(accountId, 'raid', 1, [chestResult()]);
    assert.equal(committed.alreadySecured, false); assert.equal(writes, 1);
    assert.deepEqual(committed.loadout[0].instance.modifiers.gems.map(entry => entry?.lootId ?? null), [FORT, null]);
  });
  await t.test('host result publication: a v5 owner publishes and replays non-weapon sockets, a v4 owner is rejected', async () => {
    reserved(); Result.findOne = async () => null;
    const payload = { raidId: 'raid', resultSequence: 1, items: [chestResult()],
      preparedEquipment: { armor: { lootId: 'placeholder_armor', modifiers: { upgradeLevel: 0, gemSocketCount: 1, gems: [MANA] } } }, experienceGranted: 0 };
    await rejected(() => Raid.publishHostResult(accountId, payload), 'INVALID_INVENTORY', 400);
    stored.inventory.inventorySchemaVersion = 5;
    assert.equal((await Raid.publishHostResult(accountId, payload)).alreadyPublished, false); assert.equal(publications, 1);
    assert.deepEqual(result.items, payload.items); assert.deepEqual(result.preparedEquipment.armor, payload.preparedEquipment.armor);
    Result.findOne = async () => structuredClone(result);
    assert.equal((await Raid.publishHostResult(accountId, payload)).alreadyPublished, true, 'the stored result is validated with the same schema');
  });

  await t.test('NPC upgrades keep installed gem identities (first socket on a plain weapon, then install)', async () => {
    stored.inventory.loadout = [{ slot: 0, amount: 1, lootId: 'arming_sword', instance: { instanceId: id(1), modifiers: { gemSocketCount: 0, gems: [] } } },
      { slot: 1, lootId: 'RES_ATTUNEMENT_GEM', amount: 1 }, { slot: 2, lootId: 'RES_RUNE_FRAGMENT', amount: 2 }]; stored.inventory.currency = 500;
    const upgraded = await Inventory.upgradeItem(accountId, { transactionId: 'up', expectedRevision: 4, merchant: 'blacksmith', operation: 'first_socket',
      instanceId: id(1), location: 'loadout', slot: 0 });
    assert.deepEqual(upgraded.upgrade.instance.modifiers, { gemSocketCount: 1, gems: [null] });
    // TASK-344: the socket costs 100 Gold only, so the Attunement Gem and the Rune Fragments stay in the loadout.
    assert.deepEqual(upgraded.loadout, [{ slot: 0, amount: 1, lootId: 'arming_sword', instance: { instanceId: id(1), modifiers: { gemSocketCount: 1, gems: [null] } } },
      { slot: 1, lootId: 'RES_ATTUNEMENT_GEM', amount: 1 }, { slot: 2, lootId: 'RES_RUNE_FRAGMENT', amount: 2 }],
      'the socket unlock consumes no materials');
    assert.equal(upgraded.currency, 400, 'the first socket costs 100 Gold');
  });

  await t.test('PRESERVE v3: aggregate gem stacks, legacy installed strings and equipment instances behave as before; install needs v4', async () => {
    const legacySword = { slot: 8, amount: 1, lootId: 'arming_sword', instance: { instanceId: id(1), modifiers: { gemSocketCount: 2, gems: ['RES_RUBY_GEM', 'RES_ATTUNEMENT_GEM'] } } };
    stored.inventory.inventorySchemaVersion = 3; stored.inventory.loadout = [legacySword, { slot: 1, lootId: FORT, amount: 2 }];
    const read = await send('get', '/me/inventory'); assert.equal(read.status, 200); assert.deepEqual(read.body.loadout, [{ slot: 1, lootId: FORT, amount: 2 }, legacySword]);
    const bought = await Inventory.shopBuy(accountId, 'placeholder_helmet', 2, 0, 4, 'buy');
    assert.deepEqual(bought.loadout.filter(item => item.lootId === 'placeholder_helmet').map(item => item.amount), [1, 1]);
    const moved = await Inventory.moveToStash(accountId, FORT, 1, 5, 1);
    assert.deepEqual(moved.stash, [{ slot: 0, lootId: FORT, amount: 1 }], 'v3 gems stay aggregate stacks');
    const sold = await Inventory.shopSell(accountId, 'arming_sword', 1, 0, 6, 'sell', 8);
    assert.equal(sold.currency, 500 - 340 + 60 + 60 + 70 + 70, 'legacy installed gems keep their v3 sell value of 70');
    await rejectedHttp('/me/inventory/gems/install', { transactionId: 'x', weaponList: 'stash', weaponSlot: 0, instanceId: id(1), gemList: 'stash', gemSlot: 0,
      gemLootId: FORT, gemInstanceId: id(7), expectedRevision: 7 }, 'INVENTORY_MIGRATION_REQUIRED');
  });
});
