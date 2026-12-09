'use strict';

const test = require('node:test');
const assert = require('node:assert/strict');
const request = require('supertest');
const mongoose = require('mongoose');
const { MongoMemoryServer } = require('mongodb-memory-server');

const app = require('../src/app');
const Character = require('../src/models/Character');
const EconomyTelemetry = require('../src/services/EconomyTelemetry');
const EconomyTelemetryEvent = require('../src/models/EconomyTelemetryEvent');
const { MISSION_CATALOG } = require('../src/config/missionCatalog');

let mongod;
let token;
let accountId;

test.before(async () => {
  mongod = await MongoMemoryServer.create();
  await mongoose.connect(mongod.getUri());

  const reg = await request(app).post('/auth/register').send({
    username: 'chainplayer1',
    password: 'password123'
  });
  assert.equal(reg.status, 201);
  token = reg.body.token;
  await request(app).post('/character/me').set('Authorization', `Bearer ${token}`).send({ name: 'ChainHero' });
  const char = await Character.findOne({ name: 'ChainHero' });
  accountId = char.accountId;
});

test.after(async () => {
  await EconomyTelemetry.flush();
  await mongoose.disconnect();
  await mongod.stop();
});

async function resetChar(patch = {}) {
  await EconomyTelemetryEvent.deleteMany({});
  await Character.updateOne(
    { accountId },
    {
      $set: {
        revision: 0,
        appliedShopReceipts: [],
        shopReceiptWatermark: 0,
        appliedMissionClaims: [],
        narrativeChains: [],
        'inventory.inventorySchemaVersion': 6,
        'inventory.currency': 100,
        'inventory.stash': [],
        'inventory.loadout': [],
        'inventory.pendingReservation': null,
        ...patch
      }
    }
  );
}

test('GET /character/me/missions/chains returns initial unstarted state without incrementing revision', async () => {
  await resetChar();

  const res = await request(app)
    .get('/character/me/missions/chains')
    .set('Authorization', `Bearer ${token}`);

  assert.equal(res.status, 200, JSON.stringify(res.body));
  assert.ok(Array.isArray(res.body.chains));
  const chain = res.body.chains.find(c => c.chainId === 'CHAIN_PLACEHOLDER_01');
  assert.ok(chain);
  assert.equal(chain.npcId, 'town_trainer_npc');
  assert.equal(chain.isPlaceholder, true);
  assert.equal(chain.totalSteps, 3);
  assert.deepEqual(chain.claimedMissionIds, []);
  assert.equal(chain.currentStepIndex, 0);
  assert.equal(chain.nextMissionId, 'NAR_PH_001');
  assert.equal(chain.isCompleted, false);
  assert.equal(chain.completedAt, null);

  const charAfter = await Character.findOne({ accountId }).lean();
  assert.equal(charAfter.revision, 0);
});

test('claiming step 2 or 3 out of order is rejected with 409 CHAIN_PREREQUISITE_NOT_MET and leaves state unchanged', async () => {
  await resetChar();

  for (const [idx, missionId] of ['NAR_PH_002', 'NAR_PH_003'].entries()) {
    const res = await request(app)
      .post('/character/me/missions/claim')
      .set('Authorization', `Bearer ${token}`)
      .send({
        transactionId: `tx-chain-ooo-${idx}`,
        missionId,
        claimKey: missionId,
        expectedRevision: 0
      });

    assert.equal(res.status, 409, JSON.stringify(res.body));
    assert.equal(res.body.error, 'CHAIN_PREREQUISITE_NOT_MET');
  }

  const charAfter = await Character.findOne({ accountId }).lean();
  assert.equal(charAfter.revision, 0);
  assert.equal(charAfter.inventory.currency, 100);
  assert.deepEqual(charAfter.appliedMissionClaims, []);
  assert.deepEqual(charAfter.narrativeChains, []);
});

test('sequential claims unlock steps 1 -> 2 -> 3, complete the chain, and reject replays/duplicates cleanly', async () => {
  await resetChar();

  // Step 1: NAR_PH_001 (gold 75)
  const claim1 = await request(app)
    .post('/character/me/missions/claim')
    .set('Authorization', `Bearer ${token}`)
    .send({
      transactionId: 'tx-chain-step-1',
      missionId: 'NAR_PH_001',
      claimKey: 'NAR_PH_001',
      expectedRevision: 0
    });
  assert.equal(claim1.status, 200, JSON.stringify(claim1.body));
  assert.equal(claim1.body.goldGranted, MISSION_CATALOG.NAR_PH_001.goldReward);
  assert.equal(claim1.body.currency, 175);
  assert.equal(claim1.body.revision, 1);
  assert.equal(claim1.body.narrativeChain.chainId, 'CHAIN_PLACEHOLDER_01');
  assert.equal(claim1.body.narrativeChain.currentStepIndex, 1);
  assert.equal(claim1.body.narrativeChain.nextMissionId, 'NAR_PH_002');
  assert.equal(claim1.body.narrativeChain.isCompleted, false);

  // Idempotent retry on Step 1 must not double-grant or advance step
  const replay1 = await request(app)
    .post('/character/me/missions/claim')
    .set('Authorization', `Bearer ${token}`)
    .send({
      transactionId: 'tx-chain-step-1',
      missionId: 'NAR_PH_001',
      claimKey: 'NAR_PH_001',
      expectedRevision: 0
    });
  assert.equal(replay1.status, 200, JSON.stringify(replay1.body));
  assert.equal(replay1.body.alreadySecured, true);
  assert.equal(replay1.body.narrativeChain.currentStepIndex, 1);

  // Different transactionId on already-claimed step 1 -> 409 MISSION_ALREADY_CLAIMED
  const dup1 = await request(app)
    .post('/character/me/missions/claim')
    .set('Authorization', `Bearer ${token}`)
    .send({
      transactionId: 'tx-chain-step-1-dup',
      missionId: 'NAR_PH_001',
      claimKey: 'NAR_PH_001',
      expectedRevision: 1
    });
  assert.equal(dup1.status, 409, JSON.stringify(dup1.body));
  assert.equal(dup1.body.error, 'MISSION_ALREADY_CLAIMED');

  // Step 3 is still locked while only Step 1 was claimed
  const ooo3 = await request(app)
    .post('/character/me/missions/claim')
    .set('Authorization', `Bearer ${token}`)
    .send({
      transactionId: 'tx-chain-step-3-early',
      missionId: 'NAR_PH_003',
      claimKey: 'NAR_PH_003',
      expectedRevision: 1
    });
  assert.equal(ooo3.status, 409, JSON.stringify(ooo3.body));
  assert.equal(ooo3.body.error, 'CHAIN_PREREQUISITE_NOT_MET');

  // Step 2: NAR_PH_002 (gold 125)
  const claim2 = await request(app)
    .post('/character/me/missions/claim')
    .set('Authorization', `Bearer ${token}`)
    .send({
      transactionId: 'tx-chain-step-2',
      missionId: 'NAR_PH_002',
      claimKey: 'NAR_PH_002',
      expectedRevision: 1
    });
  assert.equal(claim2.status, 200, JSON.stringify(claim2.body));
  assert.equal(claim2.body.currency, 300);
  assert.equal(claim2.body.revision, 2);
  assert.equal(claim2.body.narrativeChain.currentStepIndex, 2);
  assert.equal(claim2.body.narrativeChain.nextMissionId, 'NAR_PH_003');
  assert.equal(claim2.body.narrativeChain.isCompleted, false);

  // Step 3: NAR_PH_003 (gold 200) -> completes chain
  const claim3 = await request(app)
    .post('/character/me/missions/claim')
    .set('Authorization', `Bearer ${token}`)
    .send({
      transactionId: 'tx-chain-step-3',
      missionId: 'NAR_PH_003',
      claimKey: 'NAR_PH_003',
      expectedRevision: 2
    });
  assert.equal(claim3.status, 200, JSON.stringify(claim3.body));
  assert.equal(claim3.body.currency, 500);
  assert.equal(claim3.body.revision, 3);
  assert.deepEqual(claim3.body.narrativeChain.claimedMissionIds, ['NAR_PH_001', 'NAR_PH_002', 'NAR_PH_003']);
  assert.equal(claim3.body.narrativeChain.currentStepIndex, 3);
  assert.equal(claim3.body.narrativeChain.nextMissionId, null);
  assert.equal(claim3.body.narrativeChain.isCompleted, true);
  assert.ok(claim3.body.narrativeChain.completedAt);

  // Reload across session via GET /character/me/missions/chains
  const reloadRes = await request(app)
    .get('/character/me/missions/chains')
    .set('Authorization', `Bearer ${token}`);
  assert.equal(reloadRes.status, 200);
  const chainReloaded = reloadRes.body.chains.find(c => c.chainId === 'CHAIN_PLACEHOLDER_01');
  assert.equal(chainReloaded.currentStepIndex, 3);
  assert.equal(chainReloaded.isCompleted, true);
  assert.deepEqual(chainReloaded.claimedMissionIds, ['NAR_PH_001', 'NAR_PH_002', 'NAR_PH_003']);

  const charFinal = await Character.findOne({ accountId }).lean();
  assert.equal(charFinal.revision, 3);
});

test('legacy character without narrativeChains reconciles from appliedMissionClaims and non-chain missions remain unaffected', async () => {
  await resetChar();
  await Character.updateOne(
    { accountId },
    {
      $unset: { narrativeChains: 1 },
      $set: { appliedMissionClaims: ['NAR_PH_001'] }
    }
  );

  const res = await request(app)
    .get('/character/me/missions/chains')
    .set('Authorization', `Bearer ${token}`);
  assert.equal(res.status, 200);
  const chain = res.body.chains.find(c => c.chainId === 'CHAIN_PLACEHOLDER_01');
  assert.equal(chain.currentStepIndex, 1);
  assert.equal(chain.nextMissionId, 'NAR_PH_002');
  assert.deepEqual(chain.claimedMissionIds, ['NAR_PH_001']);

  // Claiming a regular non-chain mission (CON_E_001) does not touch narrativeChains
  const normalClaim = await request(app)
    .post('/character/me/missions/claim')
    .set('Authorization', `Bearer ${token}`)
    .send({
      transactionId: 'tx-non-chain-con',
      missionId: 'CON_E_001',
      claimKey: 'CON_E_001:2026-12-09',
      expectedRevision: 0
    });
  assert.equal(normalClaim.status, 200, JSON.stringify(normalClaim.body));
  assert.equal(normalClaim.body.narrativeChain, undefined);
});
