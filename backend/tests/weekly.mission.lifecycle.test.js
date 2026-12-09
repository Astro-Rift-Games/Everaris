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
const WeeklyMissionService = require('../src/services/WeeklyMissionService');
const MissionClaimService = require('../src/services/MissionClaimService');
const { computeWeeklyWindow, selectGlobalWeeklyMissionIds } = require('../src/services/WeeklyMissionRotationService');
const { getMissionDefinition, getWeeklyMissionPool } = require('../src/config/missionCatalog');

let mongod;
let tokenA;
let accountIdA;
let characterIdA;
let tokenB;
let accountIdB;

const DEFAULT_CONFIG = {
  resetDayUtc: 1,
  resetHourUtc: 0,
  resetMinuteUtc: 0,
  activeCount: 7,
  durationDays: 7
};

test.before(async () => {
  mongod = await MongoMemoryServer.create();
  await mongoose.connect(mongod.getUri());

  const regA = await request(app).post('/auth/register').send({
    username: 'weeklyplayerA',
    password: 'password123'
  });
  assert.equal(regA.status, 201);
  tokenA = regA.body.token;
  await request(app).post('/character/me').set('Authorization', `Bearer ${tokenA}`).send({ name: 'WeeklyHeroA' });
  const charA = await Character.findOne({ name: 'WeeklyHeroA' });
  accountIdA = charA.accountId;
  characterIdA = String(charA._id);

  const regB = await request(app).post('/auth/register').send({
    username: 'weeklyplayerB',
    password: 'password123'
  });
  assert.equal(regB.status, 201);
  tokenB = regB.body.token;
  await request(app).post('/character/me').set('Authorization', `Bearer ${tokenB}`).send({ name: 'WeeklyHeroB' });
  const charB = await Character.findOne({ name: 'WeeklyHeroB' });
  accountIdB = charB.accountId;
});

test.after(async () => {
  await EconomyTelemetry.flush();
  await mongoose.disconnect();
  await mongod.stop();
});

async function resetChar(accountId, patch = {}) {
  await EconomyTelemetryEvent.deleteMany({});
  await Character.updateOne(
    { accountId },
    {
      $set: {
        revision: 0,
        appliedShopReceipts: [],
        shopReceiptWatermark: 0,
        appliedMissionClaims: [],
        'inventory.inventorySchemaVersion': 6,
        'inventory.currency': 100,
        'inventory.stash': [],
        'inventory.loadout': [],
        'inventory.pendingReservation': null,
        weeklyMissions: {
          weekId: '',
          cycleStartUtc: null,
          expiresAtUtc: null,
          missions: [],
          processedEventIds: [],
          expiredHistory: []
        },
        ...patch
      }
    }
  );
}

test('GET /character/me/missions/weekly auto-activates the same 7 global weeklies for both players without incrementing revision', async () => {
  await resetChar(accountIdA);
  await resetChar(accountIdB);

  const resA = await request(app)
    .get('/character/me/missions/weekly')
    .set('Authorization', `Bearer ${tokenA}`);
  assert.equal(resA.status, 200, JSON.stringify(resA.body));

  const resB = await request(app)
    .get('/character/me/missions/weekly')
    .set('Authorization', `Bearer ${tokenB}`);
  assert.equal(resB.status, 200, JSON.stringify(resB.body));

  assert.equal(resA.body.missions.length, 7);
  assert.equal(resB.body.missions.length, 7);
  assert.equal(resA.body.weekId, resB.body.weekId);
  assert.deepEqual(
    resA.body.missions.map(m => m.missionId),
    resB.body.missions.map(m => m.missionId)
  );
  assert.ok(resA.body.missions.every(m => m.state === 'Activa' && m.currentAmount === 0));

  const charAfter = await Character.findOne({ accountId: accountIdA }).lean();
  assert.equal(charAfter.revision, 0, 'Bootstrapping weekly state on GET must not bump inventory revision');
});

test('Weekly progress advances simultaneously across Dungeon and Town events, deduplicates eventIds, and never overflows', async () => {
  await resetChar(accountIdA);

  // Pick a cycle where SEM_001 and SEM_005 (both EliminacionPvE) plus Town missions are active.
  // First verify with HTTP POST endpoint on live active cycle:
  const initialRes = await request(app)
    .get('/character/me/missions/weekly')
    .set('Authorization', `Bearer ${tokenA}`);
  assert.equal(initialRes.status, 200);

  const activeIds = initialRes.body.missions.map(m => m.missionId);
  // Emit EliminacionPvE event via HTTP
  const evtId = `kill-evt-${Date.now()}`;
  const prog1 = await request(app)
    .post('/character/me/missions/weekly/progress')
    .set('Authorization', `Bearer ${tokenA}`)
    .send({ eventId: evtId, family: 'EliminacionPvE', amount: 2 });
  assert.equal(prog1.status, 200, JSON.stringify(prog1.body));

  // Duplicate eventId is idempotent
  const progDup = await request(app)
    .post('/character/me/missions/weekly/progress')
    .set('Authorization', `Bearer ${tokenA}`)
    .send({ eventId: evtId, family: 'EliminacionPvE', amount: 2 });
  assert.equal(progDup.status, 200);
  assert.equal(progDup.body.deduplicated, true);

  for (const id of ['SEM_001', 'SEM_005']) {
    if (activeIds.includes(id)) {
      const m = progDup.body.missions.find(x => x.missionId === id);
      assert.equal(m.currentAmount, 2, `${id} should advance simultaneously without duplication`);
    }
  }

  // Test controlled clock where all matching weeklies are checked, capped at requiredAmount, and saved across reconnect
  const fixedWeekStart = new Date('2026-12-07T00:00:00.000Z');
  await resetChar(accountIdA);
  const stateInit = await WeeklyMissionService.getWeeklyState(accountIdA, { now: fixedWeekStart, config: DEFAULT_CONFIG });
  const sem5 = stateInit.missions.find(m => m.missionId === 'SEM_005');
  const sem1 = stateInit.missions.find(m => m.missionId === 'SEM_001');
  if (sem1 && sem5) {
    const overshot = await WeeklyMissionService.recordProgress(
      accountIdA,
      { eventId: 'huge-kill', family: 'EliminacionPvE', amount: 999 },
      { now: new Date('2026-12-08T12:00:00.000Z'), config: DEFAULT_CONFIG }
    );
    const updated1 = overshot.missions.find(m => m.missionId === 'SEM_001');
    const updated5 = overshot.missions.find(m => m.missionId === 'SEM_005');
    assert.equal(updated1.currentAmount, updated1.requiredAmount, 'Progress must clamp to requiredAmount');
    assert.equal(updated1.state, 'PendienteDeReclamar');
    assert.equal(updated5.currentAmount, updated5.requiredAmount, 'Second EliminacionPvE weekly also advances simultaneously');
    assert.equal(updated5.state, 'PendienteDeReclamar');
  }
});

test('Weekly Claim resolves RandomGem atomically with origin town, rejects Loadout full cleanly, and replays identically on retry', async () => {
  await resetChar(accountIdA);

  // Pick a cycle where a gem-reward weekly mission (e.g. SEM_002, SEM_004, SEM_005, SEM_007, SEM_008, SEM_009) is active
  const nowMid = new Date('2026-12-09T10:00:00.000Z');
  const window = computeWeeklyWindow(nowMid, DEFAULT_CONFIG);
  const selected = selectGlobalWeeklyMissionIds(window, DEFAULT_CONFIG, getWeeklyMissionPool());
  const gemMissionId = selected.find(id => Boolean(getMissionDefinition(id)?.gemReward));
  assert.ok(gemMissionId, 'Expected at least one gem-reward weekly mission in selected set');
  const gemMission = getMissionDefinition(gemMissionId);

  const state = await WeeklyMissionService.getWeeklyState(accountIdA, { now: nowMid, config: DEFAULT_CONFIG });
  assert.equal(state.weekId, window.weekId);

  // Complete it
  await WeeklyMissionService.recordProgress(
    accountIdA,
    {
      eventId: 'complete-gem-weekly',
      family: gemMission.objective.family,
      targetId: gemMission.objective.targetId,
      amount: gemMission.objective.requiredAmount
    },
    { now: nowMid, config: DEFAULT_CONFIG }
  );

  // Fill Loadout (30 slots) while leaving Stash empty to prove gems never fall back to Stash
  const fullLoadout = Array.from({ length: 30 }, (_, slot) => ({
    slot,
    lootId: 'CON_HEALTH_POTION',
    amount: 1
  }));
  await Character.updateOne(
    { accountId: accountIdA },
    { $set: { 'inventory.loadout': fullLoadout, 'inventory.stash': [] } }
  );

  const claimKey = `${gemMissionId}:${window.weekId}`;
  await assert.rejects(
    () => MissionClaimService.claim(
      accountIdA,
      {
        transactionId: `${Date.now()}_aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa`,
        missionId: gemMissionId,
        claimKey,
        expectedRevision: 0
      },
      { now: nowMid, config: DEFAULT_CONFIG }
    ),
    err => err && err.statusCode === 409 && err.errorCode === 'INVENTORY_FULL'
  );

  // After full Loadout rejection, mission remains PendienteDeReclamar, Stash stays empty, and gold unchanged
  const afterRejected = await Character.findOne({ accountId: accountIdA }).lean();
  assert.equal(afterRejected.inventory.currency, 100);
  assert.equal(afterRejected.inventory.stash.length, 0);
  assert.equal(
    afterRejected.weeklyMissions.missions.find(m => m.missionId === gemMissionId).state,
    'PendienteDeReclamar'
  );

  // Free Loadout and fill Stash (60 slots) to prove Stash capacity does not block gem delivery
  const fullStash = Array.from({ length: 60 }, (_, slot) => ({
    slot,
    lootId: 'CON_HEALTH_POTION',
    amount: 1
  }));
  await Character.updateOne(
    { accountId: accountIdA },
    { $set: { 'inventory.loadout': [], 'inventory.stash': fullStash } }
  );
  const txId = `${Date.now() + 1}_bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb`;
  const claimRes = await MissionClaimService.claim(
    accountIdA,
    { transactionId: txId, missionId: gemMissionId, claimKey, expectedRevision: 0 },
    { now: nowMid, config: DEFAULT_CONFIG, rng: () => 0.1 }
  );

  assert.equal(claimRes.alreadySecured, false);
  assert.equal(claimRes.goldGranted, gemMission.goldReward);
  assert.equal(claimRes.currency, 100 + gemMission.goldReward);
  assert.equal(claimRes.revision, 1);
  assert.equal(claimRes.grantedGems.length, 1);
  assert.equal(claimRes.grantedGems[0].instance.origin, 'town');
  assert.equal(claimRes.loadout.length, 1);
  assert.equal(claimRes.stash, undefined);

  const afterClaim = await Character.findOne({ accountId: accountIdA }).lean();
  assert.equal(afterClaim.inventory.loadout.length, 1);
  assert.equal(afterClaim.inventory.loadout[0].instance.instanceId, claimRes.grantedGems[0].instance.instanceId);
  assert.equal(afterClaim.inventory.stash.length, 60);

  // Idempotent retry returns exact same outcome & gem without duplicating items or gold
  const replayRes = await MissionClaimService.claim(
    accountIdA,
    { transactionId: txId, missionId: gemMissionId, claimKey, expectedRevision: 0 },
    { now: nowMid, config: DEFAULT_CONFIG, rng: () => 0.9 }
  );
  assert.equal(replayRes.alreadySecured, true);
  assert.deepEqual(replayRes.grantedGems, claimRes.grantedGems);
  assert.deepEqual(replayRes.loadout, claimRes.loadout);
  assert.equal(replayRes.currency, claimRes.currency);

  // Double-claim with new transactionId is rejected MISSION_ALREADY_CLAIMED
  await assert.rejects(
    () => MissionClaimService.claim(
      accountIdA,
      {
        transactionId: `${Date.now() + 2}_cccccccc-cccc-cccc-cccc-cccccccccccc`,
        missionId: gemMissionId,
        claimKey,
        expectedRevision: 1
      },
      { now: nowMid, config: DEFAULT_CONFIG }
    ),
    err => err && err.statusCode === 409 && err.errorCode === 'MISSION_ALREADY_CLAIMED'
  );
});

test('Exact weekly expiration blocks late progress, blocks late claims, and expires both Activa and PendienteDeReclamar missions on rollover', async () => {
  await resetChar(accountIdA);

  const cycle1Time = new Date('2026-12-09T12:00:00.000Z');
  const window1 = computeWeeklyWindow(cycle1Time, DEFAULT_CONFIG);
  const state1 = await WeeklyMissionService.getWeeklyState(accountIdA, { now: cycle1Time, config: DEFAULT_CONFIG });

  const firstMission = state1.missions[0];
  const secondMission = state1.missions[1];
  const def1 = getMissionDefinition(firstMission.missionId);
  const def2 = getMissionDefinition(secondMission.missionId);

  // Advance first mission partially (Activa) and complete second mission (PendienteDeReclamar, unclaimed)
  await WeeklyMissionService.recordProgress(
    accountIdA,
    { eventId: 'c1-partial', family: def1.objective.family, targetId: def1.objective.targetId, amount: 1 },
    { now: cycle1Time, config: DEFAULT_CONFIG }
  );
  await WeeklyMissionService.recordProgress(
    accountIdA,
    {
      eventId: 'c1-complete-unclaimed',
      family: def2.objective.family,
      targetId: def2.objective.targetId,
      amount: def2.objective.requiredAmount
    },
    { now: cycle1Time, config: DEFAULT_CONFIG }
  );

  // Late event timestamped during cycle 1 arriving at exact cycle 2 boundary is ignored cleanly
  const exactReset = new Date('2026-12-14T00:00:00.000Z');
  const lateProgress = await WeeklyMissionService.recordProgress(
    accountIdA,
    {
      eventId: 'c1-late-after-expiry',
      family: def1.objective.family,
      targetId: def1.objective.targetId,
      amount: 100,
      occurredAtUtc: '2026-12-13T23:59:59.000Z'
    },
    { now: exactReset, config: DEFAULT_CONFIG }
  );
  assert.equal(lateProgress.ignoredExpired, true);

  // Claiming completed-but-unclaimed mission from cycle 1 at or after exact reset fails with MISSION_EXPIRED
  await assert.rejects(
    () => MissionClaimService.claim(
      accountIdA,
      {
        transactionId: `${Date.now() + 3}_dddddddd-dddd-dddd-dddd-dddddddddddd`,
        missionId: secondMission.missionId,
        claimKey: `${secondMission.missionId}:${window1.weekId}`,
        expectedRevision: 0
      },
      { now: exactReset, config: DEFAULT_CONFIG }
    ),
    err => err && err.statusCode === 409 && err.errorCode === 'MISSION_EXPIRED'
  );

  // New cycle starts cleanly with fresh Activa missions and records expired history for both incomplete and unclaimed missions
  const rolledState = await WeeklyMissionService.getWeeklyState(accountIdA, { now: exactReset, config: DEFAULT_CONFIG });
  assert.equal(rolledState.weekId, '2026-12-14T00:00Z');
  assert.equal(rolledState.missions.length, 7);
  assert.ok(rolledState.missions.every(m => m.state === 'Activa' && m.currentAmount === 0));
  assert.ok(lateProgress.expiredFromPreviousCycle.some(e => e.missionId === firstMission.missionId && e.previousState === 'Activa'));
  assert.ok(lateProgress.expiredFromPreviousCycle.some(e => e.missionId === secondMission.missionId && e.previousState === 'PendienteDeReclamar'));
  assert.ok(rolledState.expiredHistory.some(e => e.weekId === window1.weekId && e.missionId === firstMission.missionId && e.previousState === 'Activa'));
  assert.ok(rolledState.expiredHistory.some(e => e.weekId === window1.weekId && e.missionId === secondMission.missionId && e.previousState === 'PendienteDeReclamar'));
});
