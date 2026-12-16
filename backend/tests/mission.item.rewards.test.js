'use strict';

const test = require('node:test');
const assert = require('node:assert/strict');
const request = require('supertest');
const mongoose = require('mongoose');
const { MongoMemoryServer } = require('mongodb-memory-server');
const app = require('../src/app');
const Character = require('../src/models/Character');

let mongod;
let token;
let accountId;
let characterId;

test.before(async () => {
  mongod = await MongoMemoryServer.create();
  await mongoose.connect(mongod.getUri());

  const reg = await request(app).post('/auth/register').send({
    username: 'itemrewardhero',
    password: 'password123'
  });
  assert.equal(reg.status, 201);
  token = reg.body.token;

  const created = await request(app)
    .post('/character/me')
    .set('Authorization', `Bearer ${token}`)
    .send({ name: 'ItemRewardHero' });
  assert.equal(created.status, 201);

  const character = await Character.findOne({ name: 'ItemRewardHero' });
  accountId = character.accountId;
  characterId = String(character._id);
});

test.after(async () => {
  await mongoose.disconnect();
  await mongod.stop();
});

function makeDungeonLot(amount, expeditionId) {
  return {
    amount,
    origin: 'dungeon',
    acquisitionRunId: expeditionId,
    acquiredByPlayerId: characterId,
    hasBeenExtracted: true,
    firstExtractionRunId: expeditionId,
    firstExtractedByPlayerId: characterId
  };
}

async function resetCharacter({ loadout = [], stash = [], currency = 100 } = {}) {
  await Character.updateOne(
    { accountId },
    {
      $set: {
        revision: 0,
        appliedShopReceipts: [],
        shopReceiptWatermark: 0,
        appliedMissionClaims: [],
        'inventory.inventorySchemaVersion': 8,
        'inventory.currency': currency,
        'inventory.pendingReservation': null,
        'inventory.loadout': loadout,
        'inventory.stash': stash
      }
    }
  );
}

function postClaim(body) {
  return request(app)
    .post('/character/me/missions/claim')
    .set('Authorization', `Bearer ${token}`)
    .send(body);
}

test('CON_D_006 claim grants 2x RES_RUNE_FRAGMENT (Origin=town) to Loadout when Loadout has space and replays idempotently', async () => {
  const expId = 'raid-con-d-006-a';
  await resetCharacter({
    loadout: [
      { slot: 0, lootId: 'RES_SPECTRAL_ESSENCE', amount: 2, lots: [makeDungeonLot(2, expId)] },
      { slot: 1, lootId: 'RES_SLIME_GEL', amount: 3, lots: [makeDungeonLot(3, expId)] }
    ],
    stash: [],
    currency: 50
  });

  const txId = `${Date.now()}_aaaaaaaa-1111-1111-1111-111111111111`;
  const claimKey = 'CON_D_006:2026-12-16T00:00Z';
  const deliveredItems = [
    { lootId: 'RES_SLIME_GEL', amount: 3, origin: 'dungeon', expeditionId: expId },
    { lootId: 'RES_SPECTRAL_ESSENCE', amount: 2, origin: 'dungeon', expeditionId: expId }
  ];

  const res = await postClaim({
    transactionId: txId,
    missionId: 'CON_D_006',
    claimKey,
    expectedRevision: 0,
    deliveredItems
  });

  assert.equal(res.status, 200, JSON.stringify(res.body));
  assert.equal(res.body.alreadySecured, false);
  assert.equal(res.body.goldGranted, 60);
  assert.equal(res.body.currency, 110);
  assert.deepEqual(res.body.grantedItems, [{ lootId: 'RES_RUNE_FRAGMENT', amount: 2, destination: 'loadout' }]);
  assert.equal(res.body.loadout.length, 1);
  assert.equal(res.body.loadout[0].lootId, 'RES_RUNE_FRAGMENT');
  assert.equal(res.body.loadout[0].amount, 2);
  assert.equal(res.body.loadout[0].lots[0].origin, 'town');
  assert.equal(res.body.loadout[0].lots[0].hasBeenExtracted, false);
  assert.equal(res.body.stash.length, 0);

  // Replay returns identical outcome without doubling items or gold
  const replay = await postClaim({
    transactionId: txId,
    missionId: 'CON_D_006',
    claimKey,
    expectedRevision: 0,
    deliveredItems
  });
  assert.equal(replay.status, 200, JSON.stringify(replay.body));
  assert.equal(replay.body.alreadySecured, true);
  assert.equal(replay.body.currency, 110);
  assert.deepEqual(replay.body.grantedItems, [{ lootId: 'RES_RUNE_FRAGMENT', amount: 2, destination: 'loadout' }]);
  assert.equal(replay.body.loadout.length, 1);
  assert.equal(replay.body.loadout[0].amount, 2);
});

test('CON_C_002 claim falls back to Stash when Loadout is completely full after delivery', async () => {
  // Fill all 30 Loadout slots with distinct equipment-free items + deliver 1 RES_GOLEM_CORE (so after consuming 1 slot it frees?
  // Put amount 2 of RES_GOLEM_CORE in slot 0 so slot 0 remains occupied after delivering 1 -> Loadout stays at 30/30!)
  const expId = 'raid-con-c-002-a';
  const fullLoadout = [
    { slot: 0, lootId: 'RES_GOLEM_CORE', amount: 2, lots: [makeDungeonLot(2, expId)] }
  ];
  for (let slot = 1; slot < 30; slot++) {
    fullLoadout.push({
      slot,
      lootId: `RES_WITHERED_BONE_${slot}`,
      amount: 1,
      lots: [makeDungeonLot(1, expId)]
    });
  }

  await resetCharacter({ loadout: fullLoadout, stash: [], currency: 100 });

  const res = await postClaim({
    transactionId: `${Date.now()}_bbbbbbbb-2222-2222-2222-222222222222`,
    missionId: 'CON_C_002',
    claimKey: 'CON_C_002:2026-12-16T00:00Z',
    expectedRevision: 0,
    deliveredItems: [{ lootId: 'RES_GOLEM_CORE', amount: 1, origin: 'dungeon', expeditionId: expId }]
  });

  assert.equal(res.status, 200, JSON.stringify(res.body));
  assert.equal(res.body.goldGranted, 160);
  assert.equal(res.body.currency, 260);
  assert.deepEqual(res.body.grantedItems, [{ lootId: 'RES_ATTUNEMENT_GEM', amount: 1, destination: 'stash' }]);
  assert.equal(res.body.loadout.length, 30);
  assert.equal(res.body.stash.length, 1);
  assert.equal(res.body.stash[0].lootId, 'RES_ATTUNEMENT_GEM');
  assert.equal(res.body.stash[0].amount, 1);
  assert.equal(res.body.stash[0].lots[0].origin, 'town');
});

test('CON_C_002 claim rejects with 409 INVENTORY_FULL without mutating currency or inventory when both Loadout and Stash are full', async () => {
  const expId = 'raid-con-c-002-full';
  const fullLoadout = [
    { slot: 0, lootId: 'RES_GOLEM_CORE', amount: 2, lots: [makeDungeonLot(2, expId)] }
  ];
  for (let slot = 1; slot < 30; slot++) {
    fullLoadout.push({ slot, lootId: `FILLER_L_${slot}`, amount: 1, lots: [makeDungeonLot(1, expId)] });
  }
  const fullStash = [];
  for (let slot = 0; slot < 60; slot++) {
    fullStash.push({ slot, lootId: `FILLER_S_${slot}`, amount: 1, lots: [makeDungeonLot(1, expId)] });
  }

  await resetCharacter({ loadout: fullLoadout, stash: fullStash, currency: 100 });

  const res = await postClaim({
    transactionId: `${Date.now()}_cccccccc-3333-3333-3333-333333333333`,
    missionId: 'CON_C_002',
    claimKey: 'CON_C_002:2026-12-16T00:00Z',
    expectedRevision: 0,
    deliveredItems: [{ lootId: 'RES_GOLEM_CORE', amount: 1, origin: 'dungeon', expeditionId: expId }]
  });

  assert.equal(res.status, 409, JSON.stringify(res.body));
  assert.equal(res.body.error, 'INVENTORY_FULL');

  const unchanged = await Character.findOne({ accountId }).lean();
  assert.equal(unchanged.inventory.currency, 100);
  assert.equal(unchanged.revision, 0);
  assert.equal(unchanged.appliedMissionClaims.length, 0);
  assert.equal(unchanged.inventory.loadout[0].amount, 2);
});
