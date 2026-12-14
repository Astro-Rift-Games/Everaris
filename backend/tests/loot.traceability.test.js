'use strict';

const test = require('node:test');
const assert = require('node:assert/strict');
const request = require('supertest');
const jwt = require('jsonwebtoken');
const mongoose = require('mongoose');

const app = require('../src/app');
const env = require('../src/config/env');
const Character = require('../src/models/Character');
const RevokedToken = require('../src/models/RevokedToken');
const {
  TRACEABILITY_SCHEMA,
  ORIGINS,
  MAX_RUN_ID_LENGTH,
  createTownTraceability,
  createDungeonTraceability,
  markFirstExtraction,
  isXpEligiblePreSeal,
  validTraceability,
  validLots,
  coalesceLots,
  mergeLots,
  takeLotsByPriority,
  takeLotsMatching,
  legacyFromV7Provenance
} = require('../src/services/LootTraceability');
const { validInventory, validItem, createEquipment, createGem } = require('../src/services/ItemInstances');
const { serializeItems } = require('../src/services/InventoryEntries');

const PLAYER_A = 'aaaaaaaaaaaaaaaaaaaaaaaa';
const PLAYER_B = 'bbbbbbbbbbbbbbbbbbbbbbbb';
const RAID_1 = 'raid-100001';
const RAID_2 = 'raid-200002';
const BONE = 'RES_WITHERED_BONE';

test('LootTraceability constants and pure builders (Doc 07 §7)', () => {
  assert.equal(TRACEABILITY_SCHEMA, 8);
  assert.deepEqual([...ORIGINS], ['town', 'dungeon']);
  assert.equal(MAX_RUN_ID_LENGTH, 64);

  const townUnit = createTownTraceability(PLAYER_A);
  assert.deepEqual(townUnit, {
    origin: 'town',
    acquisitionRunId: '',
    acquiredByPlayerId: PLAYER_A,
    hasBeenExtracted: false,
    firstExtractionRunId: '',
    firstExtractedByPlayerId: ''
  });
  assert.equal(validTraceability(townUnit), true);
  assert.equal(isXpEligiblePreSeal(townUnit), false);

  const dungeonUnit = createDungeonTraceability(RAID_1, PLAYER_A);
  assert.deepEqual(dungeonUnit, {
    origin: 'dungeon',
    acquisitionRunId: RAID_1,
    acquiredByPlayerId: PLAYER_A,
    hasBeenExtracted: false,
    firstExtractionRunId: '',
    firstExtractedByPlayerId: ''
  });
  assert.equal(validTraceability(dungeonUnit), true);
  assert.equal(isXpEligiblePreSeal(dungeonUnit), true);
});

test('markFirstExtraction seals once and never overwrites acquisition or prior first extraction', () => {
  const dungeonUnit = createDungeonTraceability(RAID_1, PLAYER_A);
  const first = markFirstExtraction(dungeonUnit, RAID_1, PLAYER_B);
  assert.deepEqual(first, {
    origin: 'dungeon',
    acquisitionRunId: RAID_1,
    acquiredByPlayerId: PLAYER_A,
    hasBeenExtracted: true,
    firstExtractionRunId: RAID_1,
    firstExtractedByPlayerId: PLAYER_B
  });
  assert.equal(isXpEligiblePreSeal(first), false);

  const second = markFirstExtraction(first, RAID_2, PLAYER_A);
  assert.deepEqual(second, first);

  const townUnit = createTownTraceability(PLAYER_A);
  const townExtracted = markFirstExtraction(townUnit, RAID_1, PLAYER_A);
  assert.equal(townExtracted.origin, 'town');
  assert.equal(townExtracted.hasBeenExtracted, true);
  assert.equal(townExtracted.firstExtractionRunId, RAID_1);
  assert.equal(townExtracted.firstExtractedByPlayerId, PLAYER_A);
  assert.equal(isXpEligiblePreSeal(townExtracted), false);
});

test('validTraceability rejects malformed data and accepts Option A migrated unassigned IDs', () => {
  assert.equal(validTraceability({
    origin: 'town',
    acquisitionRunId: '',
    acquiredByPlayerId: '',
    hasBeenExtracted: true,
    firstExtractionRunId: '',
    firstExtractedByPlayerId: ''
  }), true);

  assert.equal(validTraceability({
    origin: 'dungeon',
    acquisitionRunId: RAID_1,
    acquiredByPlayerId: '',
    hasBeenExtracted: true,
    firstExtractionRunId: RAID_1,
    firstExtractedByPlayerId: ''
  }), true);

  const invalidCases = [
    null,
    undefined,
    {},
    { ...createTownTraceability(PLAYER_A), acquisitionRunId: RAID_1 },
    { ...createTownTraceability(PLAYER_A), origin: 'Town' },
    { ...createTownTraceability(PLAYER_A), origin: 'raid' },
    { ...createTownTraceability(PLAYER_A), acquiredByPlayerId: 'not-hex' },
    { ...createTownTraceability(PLAYER_A), firstExtractionRunId: RAID_1 },
    { ...createTownTraceability(PLAYER_A), firstExtractedByPlayerId: PLAYER_A },
    { ...createDungeonTraceability(RAID_1, PLAYER_A), extra: true },
    { ...createDungeonTraceability(RAID_1, PLAYER_A), acquisitionRunId: 'x'.repeat(65) },
    { ...createDungeonTraceability(RAID_1, PLAYER_A), hasBeenExtracted: 'yes' }
  ];
  for (const bad of invalidCases) {
    assert.equal(validTraceability(bad), false, JSON.stringify(bad));
  }
});

test('validLots, coalesceLots, and mergeLots conserve exact quantities and individual records', () => {
  const tExtracted = markFirstExtraction(createDungeonTraceability(RAID_1, PLAYER_A), RAID_1, PLAYER_A);
  const tTown = createTownTraceability(PLAYER_A);
  const tDungeon = createDungeonTraceability(RAID_2, PLAYER_B);

  const lotsA = [{ amount: 2, ...tTown }, { amount: 1, ...tExtracted }];
  const lotsB = [{ amount: 3, ...tTown }, { amount: 4, ...tDungeon }];

  assert.equal(validLots(lotsA, 3), true);
  assert.equal(validLots(lotsA, 4), false);
  assert.equal(validLots([], 0), false);
  assert.equal(validLots([{ amount: 0, ...tTown }], 0), false);

  const merged = mergeLots(lotsA, lotsB);
  assert.equal(merged.reduce((sum, lot) => sum + lot.amount, 0), 10);
  assert.equal(merged.length, 3);
  assert.equal(merged[0].amount, 5); // coalesced tTown preserving first-seen order
  assert.deepEqual(merged[1], { amount: 1, ...tExtracted });
  assert.deepEqual(merged[2], { amount: 4, ...tDungeon });

  const coalesced = coalesceLots([{ amount: 1, ...tDungeon }, { amount: 2, ...tDungeon }]);
  assert.deepEqual(coalesced, [{ amount: 3, ...tDungeon }]);
});

test('takeLotsByPriority obeys Doc 07 §6 priority (Extracted -> Town -> Dungeon, FIFO per tier)', () => {
  const dungeonOld = createDungeonTraceability(RAID_1, PLAYER_A);
  const dungeonNew = createDungeonTraceability(RAID_2, PLAYER_B);
  const town1 = createTownTraceability(PLAYER_A);
  const town2 = createTownTraceability(PLAYER_B);
  const extracted1 = markFirstExtraction(createDungeonTraceability(RAID_1, PLAYER_A), RAID_1, PLAYER_A);
  const extracted2 = markFirstExtraction(createTownTraceability(PLAYER_B), RAID_2, PLAYER_B);

  const mixed = [
    { amount: 2, ...dungeonOld },
    { amount: 1, ...town1 },
    { amount: 2, ...extracted1 },
    { amount: 1, ...town2 },
    { amount: 1, ...extracted2 },
    { amount: 3, ...dungeonNew }
  ];

  // Take 4: should take 2 extracted1 + 1 extracted2 + 1 town1
  const step1 = takeLotsByPriority(mixed, 4);
  assert.equal(step1.taken.reduce((s, l) => s + l.amount, 0), 4);
  assert.equal(step1.remaining.reduce((s, l) => s + l.amount, 0), 6);
  assert.deepEqual(step1.taken, [
    { amount: 2, ...extracted1 },
    { amount: 1, ...extracted2 },
    { amount: 1, ...town1 }
  ]);
  assert.deepEqual(step1.remaining, [
    { amount: 2, ...dungeonOld },
    { amount: 1, ...town2 },
    { amount: 3, ...dungeonNew }
  ]);

  // Take 3 more from remaining: 1 town2 + 2 dungeonOld (FIFO inside dungeon tier)
  const step2 = takeLotsByPriority(step1.remaining, 3);
  assert.deepEqual(step2.taken, [
    { amount: 1, ...town2 },
    { amount: 2, ...dungeonOld }
  ]);
  assert.deepEqual(step2.remaining, [
    { amount: 3, ...dungeonNew }
  ]);
});

test('takeLotsMatching extracts exact mission-matching lots while preserving remainder', () => {
  const d1 = markFirstExtraction(createDungeonTraceability(RAID_1, PLAYER_A), RAID_1, PLAYER_A);
  const t1 = createTownTraceability(PLAYER_A);
  const mixed = [{ amount: 2, ...t1 }, { amount: 3, ...d1 }];
  const res = takeLotsMatching(mixed, lot => lot.origin === 'dungeon' && lot.firstExtractionRunId === RAID_1, 2);
  assert.deepEqual(res.taken, [{ amount: 2, ...d1 }]);
  assert.deepEqual(res.remaining, [{ amount: 2, ...t1 }, { amount: 1, ...d1 }]);
});

test('legacyFromV7Provenance implements Option A fail-closed migration', () => {
  assert.deepEqual(legacyFromV7Provenance({ lootId: BONE, amount: 4, origin: 'dungeon', expeditionId: RAID_1 }), [
    {
      amount: 4,
      origin: 'dungeon',
      acquisitionRunId: RAID_1,
      acquiredByPlayerId: '',
      hasBeenExtracted: true,
      firstExtractionRunId: RAID_1,
      firstExtractedByPlayerId: ''
    }
  ]);
  assert.deepEqual(legacyFromV7Provenance({ lootId: BONE, amount: 2, origin: 'town', expeditionId: '' }), [
    {
      amount: 2,
      origin: 'town',
      acquisitionRunId: '',
      acquiredByPlayerId: '',
      hasBeenExtracted: true,
      firstExtractionRunId: '',
      firstExtractedByPlayerId: ''
    }
  ]);
});

test('Schema v8 inventory validation covers stackable lots, equipment traceability, and gem traceability', () => {
  const eqTrace = createDungeonTraceability(RAID_1, PLAYER_A);
  const gemTrace = createDungeonTraceability(RAID_1, PLAYER_B);
  const sword = createEquipment('arming_sword', {
    primary: undefined,
    secondary: undefined,
    gemSocketCount: 1,
    gems: [{
      instanceId: 'cccccccccccccccccccccccc',
      lootId: 'GEM_SWIFTNESS_FRAGMENT',
      origin: 'dungeon',
      traceability: gemTrace
    }]
  }, { schema: 8, traceability: eqTrace });

  const looseGem = createGem('GEM_SWIFTNESS_SHARD', 'town', undefined, createTownTraceability(PLAYER_A));
  const stack = {
    slot: 0,
    lootId: BONE,
    amount: 3,
    lots: [
      { amount: 1, ...createTownTraceability(PLAYER_A) },
      { amount: 2, ...createDungeonTraceability(RAID_1, PLAYER_B) }
    ]
  };

  const v8Inv = {
    inventorySchemaVersion: 8,
    stash: [stack, { slot: 1, amount: 1, ...sword }, { slot: 2, amount: 1, ...looseGem }],
    loadout: [],
    preparedEquipment: {
      weaponSlot1: null, weaponSlot2: null, helmet: null, armor: null, gloves: null, boots: null,
      offHand1: null, offHand2: null, necklace: null
    },
    pendingReservation: null
  };

  assert.equal(validInventory(v8Inv), true);

  // Rejects mismatched lot sum, flat v7 fields on v8 stackable, or lot on equipment
  assert.equal(validItem({ ...stack, amount: 4 }, true, 8), false);
  assert.equal(validItem({ ...stack, origin: 'town', expeditionId: '' }, true, 8), false);
  assert.equal(validItem({ slot: 1, amount: 1, ...sword, lots: [{ amount: 1, ...eqTrace }] }, true, 8), false);

  // Preserves v7 and v6 compatibility
  assert.equal(validItem({ slot: 0, lootId: BONE, amount: 2, origin: 'dungeon', expeditionId: RAID_1 }, true, 7), true);
  assert.equal(serializeItems([stack], false, 8)[0].lots.length, 2);
});

test('Protocol 9 and INVENTORY_TRACEABILITY_PROTOCOL_GATE enforce schema 8 without breaking lower gates', async t => {
  const accountId = new mongoose.Types.ObjectId().toString();
  const token = jwt.sign({ sub: accountId }, env.jwtSecret);
  const originals = {
    findOne: Character.findOne,
    exists: RevokedToken.exists
  };
  const gatePrev = {
    p2: process.env.INVENTORY_PROTOCOL_GATE,
    p3: process.env.INVENTORY_INSTANCE_PROTOCOL_GATE,
    p4: process.env.INVENTORY_GEM_PROTOCOL_GATE,
    p5: process.env.INVENTORY_SOCKETS_PROTOCOL_GATE,
    p6: process.env.INVENTORY_IMBUE_PROTOCOL_GATE,
    p7: process.env.INVENTORY_PROVENANCE_PROTOCOL_GATE,
    p8: process.env.INVENTORY_NECKLACE_PROTOCOL_GATE,
    p9: process.env.INVENTORY_TRACEABILITY_PROTOCOL_GATE
  };

  let character = {
    _id: new mongoose.Types.ObjectId(),
    accountId,
    name: 'Tester',
    revision: 1,
    inventory: {
      inventorySchemaVersion: 7,
      currency: 100,
      stash: [{ slot: 0, lootId: BONE, amount: 1, origin: 'town', expeditionId: '' }],
      loadout: [],
      preparedEquipment: {},
      pendingReservation: null,
      appliedExtractionReceipts: []
    }
  };
  Character.findOne = async () => character;
  RevokedToken.exists = async () => false;

  t.after(() => {
    Character.findOne = originals.findOne;
    RevokedToken.exists = originals.exists;
    for (const [k, envKey] of [
      ['p2', 'INVENTORY_PROTOCOL_GATE'],
      ['p3', 'INVENTORY_INSTANCE_PROTOCOL_GATE'],
      ['p4', 'INVENTORY_GEM_PROTOCOL_GATE'],
      ['p5', 'INVENTORY_SOCKETS_PROTOCOL_GATE'],
      ['p6', 'INVENTORY_IMBUE_PROTOCOL_GATE'],
      ['p7', 'INVENTORY_PROVENANCE_PROTOCOL_GATE'],
      ['p8', 'INVENTORY_NECKLACE_PROTOCOL_GATE'],
      ['p9', 'INVENTORY_TRACEABILITY_PROTOCOL_GATE']
    ]) {
      if (gatePrev[k] === undefined) delete process.env[envKey];
      else process.env[envKey] = gatePrev[k];
    }
  });

  process.env.INVENTORY_GEM_PROTOCOL_GATE = 'true';
  process.env.INVENTORY_SOCKETS_PROTOCOL_GATE = 'true';
  process.env.INVENTORY_IMBUE_PROTOCOL_GATE = 'true';
  process.env.INVENTORY_PROVENANCE_PROTOCOL_GATE = 'true';
  process.env.INVENTORY_NECKLACE_PROTOCOL_GATE = 'true';
  process.env.INVENTORY_TRACEABILITY_PROTOCOL_GATE = 'true';

  assert.equal(env.inventoryTraceabilityProtocolGate, true);
  assert.equal(env.newInventorySchemaVersion, 8);

  const resUpgrade = await request(app)
    .get('/character/me/inventory')
    .set('Authorization', `Bearer ${token}`)
    .set('X-Grimhold-Inventory-Protocol', '8');
  assert.equal(resUpgrade.status, 426);
  assert.equal(resUpgrade.body.error, 'CLIENT_UPGRADE_REQUIRED');

  const resMigrate = await request(app)
    .get('/character/me/inventory')
    .set('Authorization', `Bearer ${token}`)
    .set('X-Grimhold-Inventory-Protocol', '9');
  assert.equal(resMigrate.status, 409);
  assert.equal(resMigrate.body.error, 'INVENTORY_MIGRATION_REQUIRED');

  character.inventory.inventorySchemaVersion = 8;
  character.inventory.stash = [{
    slot: 0,
    lootId: BONE,
    amount: 1,
    lots: [{ amount: 1, ...createTownTraceability(PLAYER_A) }]
  }];

  const resOk = await request(app)
    .get('/character/me/inventory')
    .set('Authorization', `Bearer ${token}`)
    .set('X-Grimhold-Inventory-Protocol', '9');
  assert.equal(resOk.status, 200);
  assert.equal(resOk.body.stash[0].lots.length, 1);

  // With traceability gate off, protocol 9 is still accepted by lower gates and v7 still loads
  process.env.INVENTORY_TRACEABILITY_PROTOCOL_GATE = 'false';
  assert.equal(env.newInventorySchemaVersion, 7);
  character.inventory.inventorySchemaVersion = 7;
  character.inventory.stash = [{ slot: 0, lootId: BONE, amount: 1, origin: 'town', expeditionId: '' }];
  const resV7 = await request(app)
    .get('/character/me/inventory')
    .set('Authorization', `Bearer ${token}`)
    .set('X-Grimhold-Inventory-Protocol', '9');
  assert.equal(resV7.status, 200);
});
