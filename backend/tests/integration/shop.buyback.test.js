'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const request = require('supertest');
const app = require('../../src/app');
const testDb = require('./testDb');
const Character = require('../../src/models/Character');
const InventoryService = require('../../src/services/InventoryService');
const SessionTicketService = require('../../src/services/SessionTicketService');
const jwt = require('jsonwebtoken');
const env = require('../../src/config/env');

// placeholder_helmet: SELL_CATALOG sellValue 85 (Doc 23 §6.2); the buyback unitPrice is ceil(1.5 x 85) = 128 (Doc 23 §8.3).
const HELMET_SELL = 85;
const START_CURRENCY = 100;

test('merchant buyback atomic persistence and HTTP contract', async t => {
  await testDb.connect();
  t.after(async () => testDb.closeDatabase());
  const registered = await request(app).post('/auth/register').send({ username: 'buyback123', password: 'password123' });
  const token = registered.body.token;
  const created = await request(app).post('/character/me').set('Authorization', `Bearer ${token}`).send({ name: 'Seller' });
  assert.equal(created.status, 201);
  const character = await Character.findOne({ name: 'Seller' });
  const accountId = character.accountId;
  const post = (operation, body) => request(app).post(`/character/me/inventory/shop/${operation}`).set('Authorization', `Bearer ${token}`).send(body);
  const reset = async () => Character.updateOne({ accountId }, { $set: {
    revision: 0, appliedShopReceipts: [], 'inventory.currency': START_CURRENCY,
    'inventory.pendingReservation': null, 'inventory.loadout': [{ lootId: 'placeholder_helmet', amount: 30 }],
    'inventory.buyback': { sessionEpoch: 'epoch', entries: [] }
  } });
  await t.test('eligible sale freezes ceil price; partial and full rebuy merge loadout and replay once', async () => {
    await reset();
    const sale = await post('sell', { transactionId: 'sale', lootId: 'placeholder_helmet', amount: 2, expectedRevision: 0 });
    assert.equal(sale.status, 200);
    const entry = sale.body.buyback.entries[0];
    assert.equal(entry.unitPrice, 128); // ceil(1.5 x 85), Doc 23 §8.3
    assert.equal(entry.amount, 2);
    const replaySale = await post('sell', { transactionId: 'sale', lootId: 'placeholder_helmet', amount: 2, expectedRevision: 0 });
    assert.equal(replaySale.body.buyback.entries.length, 1);
    const body = { transactionId: 'rebuy', entryId: entry.entryId, amount: 1, expectedRevision: 1 };
    const buy = await post('buyback', body);
    assert.equal(buy.status, 200);
    assert.equal(buy.body.currency, START_CURRENCY + 2 * HELMET_SELL - 128); // 142
    assert.equal(buy.body.loadout.find(i => i.lootId === entry.lootId).amount, 29);
    assert.equal(buy.body.buyback.entries[0].amount, 1);
    const replay = await post('buyback', body);
    assert.equal(replay.body.alreadySecured, true);
    assert.equal(replay.body.currency, START_CURRENCY + 2 * HELMET_SELL - 128);
    const full = await post('buyback', { ...body, transactionId: 'rest', expectedRevision: 2 });
    assert.equal(full.body.currency, START_CURRENCY + 2 * HELMET_SELL - 2 * 128); // 14
    assert.deepEqual(full.body.buyback.entries, []);
    const saved = await Character.findOne({ accountId });
    assert.equal(saved.appliedShopReceipts.at(-1).type, 'buyback');
    const snapshot = await request(app).get('/character/me/inventory').set('Authorization', `Bearer ${token}`);
    assert.deepEqual(snapshot.body.buyback, { entries: [] });
  });
  for (const lootId of ['coins', 'RES_WITHERED_BONE', 'healthpotion']) await t.test(`${lootId} sale has no buyback`, async () => {
    await reset();
    await Character.updateOne({ accountId }, { $set: { 'inventory.loadout': [{ lootId, amount: 1 }] } });
    const sale = await InventoryService.shopSell(accountId, lootId, 1, 0, 0, `sell-${lootId}`);
    assert.deepEqual(sale.buyback.entries, []);
  });
  await t.test('FIFO cap, account isolation and login-session epoch expiry', async () => {
    await reset();
    const soldIds = [];
    for (let i = 0; i < 17; i++) {
      const sale = await InventoryService.shopSell(accountId, 'placeholder_helmet', 1, 0, i, `fifo-${i}`);
      soldIds.push(sale.buyback.entries.at(-1).entryId);
    }
    const saved = await Character.findOne({ accountId });
    assert.equal(saved.inventory.buyback.entries.length, 16);
    assert.deepEqual(saved.inventory.buyback.entries.map(e => e.entryId), soldIds.slice(1));
    const entryId = saved.inventory.buyback.entries[0].entryId;
    const other = await Character.create({ accountId: new (require('mongoose').Types.ObjectId)(), name: 'Other' });
    await assert.rejects(InventoryService.shopBuyback(other.accountId, entryId, 1, 0, 'foreign'), e => e.errorCode === 'BUYBACK_ENTRY_NOT_FOUND');
    // TASK-384/D1: renewing the Town ticket inside the same login session is not "finalizar sesión".
    await SessionTicketService.issueTownTicket(accountId, 'epoch');
    const renewed = await Character.findOne({ accountId });
    assert.equal(renewed.inventory.buyback.sessionEpoch, 'epoch');
    assert.deepEqual(renewed.inventory.buyback.entries.map(e => e.entryId), soldIds.slice(1));
    assert.equal(renewed.revision, 17);
    // A new login session (new sid) expires the whole history.
    await SessionTicketService.issueTownTicket(accountId, 'next-login-session');
    const fresh = await Character.findOne({ accountId });
    assert.equal(fresh.inventory.buyback.sessionEpoch, 'next-login-session');
    assert.deepEqual(fresh.inventory.buyback.entries, []);
    assert.equal(fresh.revision, 17);
    await assert.rejects(InventoryService.shopBuyback(accountId, entryId, 1, 17, 'expired'), e => e.errorCode === 'BUYBACK_ENTRY_NOT_FOUND');
  });
  await t.test('Town ticket route binds the epoch to the token sid: refresh and renewal keep, a new login clears', async () => {
    await reset();
    const sidOf = accessToken => jwt.decode(accessToken).sid;
    const ticket = bearer => request(app).post('/character/me/session-ticket/town').set('Authorization', `Bearer ${bearer}`);
    const storedBuyback = async () => (await Character.findOne({ accountId }).lean()).inventory.buyback;
    const firstSid = sidOf(token);
    assert.ok(firstSid, 'access tokens carry the refresh family id as sid');

    assert.equal((await ticket(token)).status, 200);
    assert.deepEqual(await storedBuyback(), { sessionEpoch: firstSid, entries: [] });
    const sale = await post('sell', { transactionId: 'sid-sale', lootId: 'placeholder_helmet', amount: 1, expectedRevision: 0 });
    assert.equal(sale.status, 200);
    const entryId = sale.body.buyback.entries[0].entryId;

    // Ticket renewal inside the same login keeps the history.
    assert.equal((await ticket(token)).status, 200);
    let stored = await storedBuyback();
    assert.equal(stored.sessionEpoch, firstSid);
    assert.deepEqual(stored.entries.map(e => e.entryId), [entryId]);

    // A silent refresh issues a new access token of the same family, so it is still the same session.
    const refreshed = await request(app).post('/auth/refresh').send({ refreshToken: registered.body.refreshToken });
    assert.equal(refreshed.status, 200);
    assert.notEqual(refreshed.body.token, token);
    assert.equal(sidOf(refreshed.body.token), firstSid);
    assert.equal((await ticket(refreshed.body.token)).status, 200);
    stored = await storedBuyback();
    assert.deepEqual(stored.entries.map(e => e.entryId), [entryId]);

    // A new login is a new session: its first Town ticket clears the history and adopts the new sid.
    const relogin = await request(app).post('/auth/login').send({ username: 'buyback123', password: 'password123' });
    assert.equal(relogin.status, 200);
    const secondSid = sidOf(relogin.body.token);
    assert.notEqual(secondSid, firstSid);
    assert.equal((await ticket(relogin.body.token)).status, 200);
    assert.deepEqual(await storedBuyback(), { sessionEpoch: secondSid, entries: [] });
  });
  await t.test('Town ticket route with a legacy token without sid keeps the unconditional reset', async () => {
    await reset();
    await Character.updateOne({ accountId }, { $set: { 'inventory.buyback': { sessionEpoch: 'legacy-epoch',
      entries: [{ entryId: 'e1', lootId: 'placeholder_helmet', amount: 1, unitPrice: 128 }] } } });
    const legacyToken = jwt.sign({ sub: accountId.toString() }, env.jwtSecret);
    assert.equal((await request(app).post('/character/me/session-ticket/town').set('Authorization', `Bearer ${legacyToken}`)).status, 200);
    const stored = (await Character.findOne({ accountId }).lean()).inventory.buyback;
    assert.deepEqual(stored.entries, []);
    assert.notEqual(stored.sessionEpoch, 'legacy-epoch');
  });
  // TASK-384/S2 + D1: starting an expedition (the backend accepting the reservation) ends the history,
  // and nothing that later undoes the reservation (refund, rollback, loss) may bring it back.
  for (const [name, undo] of [
    ['refund', () => InventoryService.refundPendingReservation(accountId, 'expedition-1')],
    ['rollback clear', () => InventoryService.clearPendingReservation(accountId, { rollback: true })],
    ['loss clear', () => InventoryService.clearPendingReservation(accountId)]
  ]) await t.test(`accepted reservation empties the history and ${name} does not restore it`, async () => {
    await reset();
    await Character.updateOne({ accountId }, { $set: { 'inventory.preparedEquipment.weaponSlot1': 'arming_sword' } });
    const sale = await InventoryService.shopSell(accountId, 'placeholder_helmet', 2, 0, 0, `exp-sale-${name}`);
    assert.equal(sale.buyback.entries.length, 1);
    const epochBefore = (await Character.findOne({ accountId }).lean()).inventory.buyback.sessionEpoch;

    const reserved = await InventoryService.savePendingReservation(accountId, 'expedition-1');
    assert.equal(reserved.pendingReservation.reservationId, 'expedition-1');
    let saved = await Character.findOne({ accountId }).lean();
    assert.deepEqual(saved.inventory.buyback.entries, [], 'the reservation save empties the history');
    assert.equal(saved.inventory.buyback.sessionEpoch, epochBefore, 'the epoch is not the clearing mechanism');

    await undo();
    saved = await Character.findOne({ accountId }).lean();
    assert.equal(saved.inventory.pendingReservation, null, 'the reservation is closed');
    assert.deepEqual(saved.inventory.buyback.entries, [], `${name} must not restore the history`);
    await assert.rejects(InventoryService.shopBuyback(accountId, sale.buyback.entries[0].entryId, 1, saved.revision, `late-${name}`),
      e => e.errorCode === 'BUYBACK_ENTRY_NOT_FOUND');
  });
  await t.test('reservation created between read and write blocks debit atomically', async () => {
    await reset();
    const sale = await InventoryService.shopSell(accountId, 'placeholder_helmet', 1, 0, 0, 'race-sale');
    const original = Character.findOneAndUpdate;
    let reserved;
    Character.findOneAndUpdate = async function(filter, update, options) {
      await Character.updateOne({ accountId }, { $set: { 'inventory.pendingReservation': { reservationId: 'race' } } });
      reserved = await Character.findOne({ accountId }).lean();
      return original.call(this, filter, update, options);
    };
    try {
      await assert.rejects(InventoryService.shopBuyback(accountId, sale.buyback.entries[0].entryId, 1, 1, 'race'), e => e.errorCode === 'RESERVATION_PENDING');
      assert.deepEqual(await Character.findOne({ accountId }).lean(), reserved);
    } finally { Character.findOneAndUpdate = original; }
  });
  await t.test('funds, units, reservation and revision rejection leave persisted state unchanged', async () => {
    for (const [patch, amount, revision, code] of [
      [{ 'inventory.currency': 0 }, 1, 1, 'INSUFFICIENT_FUNDS'],
      [{}, 2, 1, 'INSUFFICIENT_BUYBACK_UNITS'],
      [{ 'inventory.pendingReservation': { reservationId: 'pending' } }, 1, 1, 'RESERVATION_PENDING'],
      [{}, 1, 0, 'REVISION_CONFLICT']
    ]) {
      await reset();
      const sale = await InventoryService.shopSell(accountId, 'placeholder_helmet', 1, 0, 0, 'negative-sale');
      if (Object.keys(patch).length) await Character.updateOne({ accountId }, { $set: patch });
      const before = await Character.findOne({ accountId }).lean();
      await assert.rejects(InventoryService.shopBuyback(accountId, sale.buyback.entries[0].entryId, amount, revision, 'negative'), e => e.errorCode === code);
      assert.deepEqual(await Character.findOne({ accountId }).lean(), before);
    }
  });
  await t.test('epoch reset between sale read and write cannot repopulate the new session', async () => {
    await reset();
    const original = Character.findOneAndUpdate;
    let fresh;
    Character.findOneAndUpdate = async function(filter, update, options) {
      await Character.updateOne({ accountId }, { $set: { 'inventory.buyback': { sessionEpoch: 'new-epoch', entries: [] } } });
      fresh = await Character.findOne({ accountId }).lean();
      return original.call(this, filter, update, options);
    };
    try {
      await assert.rejects(InventoryService.shopSell(accountId, 'placeholder_helmet', 1, 0, 0, 'epoch-race'), e => e.errorCode === 'REVISION_CONFLICT');
      assert.deepEqual(await Character.findOne({ accountId }).lean(), fresh);
    } finally { Character.findOneAndUpdate = original; }
  });
  await t.test('buyback HTTP validation and authentication', async () => {
    assert.equal((await request(app).post('/character/me/inventory/shop/buyback').send({})).status, 401);
    for (const patch of [{ transactionId: 'x'.repeat(129) }, { transactionId: '' }, { entryId: '' }, { amount: 0 }, { amount: 1000 }, { expectedRevision: -1 }]) {
      const response = await post('buyback', { transactionId: 'valid', entryId: 'entry', amount: 1, expectedRevision: 0, ...patch });
      assert.equal(response.status, 400);
      assert.equal(response.body.error, 'VALIDATION_FAILED');
    }
  });
});
