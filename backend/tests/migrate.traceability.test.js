'use strict';

// US-102 / TASK-383 Stage 4: explicit v7 -> v8 Option A cutover for per-unit loot traceability.
const test = require('node:test');
const assert = require('node:assert/strict');
const mongoose = require('mongoose');
const { startMemoryMongo } = require('./support/memoryMongo');
const { planTraceabilitySchema, migrateLootTraceability } = require('../scripts/migrate_loot_traceability');
const { validInventory, createEquipment } = require('../src/services/ItemInstances');
const Character = require('../src/models/Character');

const BONE = 'RES_WITHERED_BONE';
const RUNE = 'RES_RUNE_FRAGMENT';
const id = n => n.toString(16).padStart(24, '0');
const emptyEquipment = () => ({
  weaponSlot1: null, weaponSlot2: null, offHand1: null, offHand2: null,
  helmet: null, armor: null, gloves: null, boots: null, necklace: null
});
const swordWithGem = (slot, gemOrigin = 'dungeon', gemIdSeed = 90 + slot) => ({
  slot,
  amount: 1,
  ...createEquipment('arming_sword', {
    gemSocketCount: 1,
    gems: [{ instanceId: id(gemIdSeed), lootId: 'GEM_SWIFTNESS_FRAGMENT', origin: gemOrigin }]
  }, { schema: 7 })
});
const looseGem = (slot, n, origin = 'dungeon') => ({
  slot,
  amount: 1,
  lootId: 'GEM_SWIFTNESS_SHARD',
  instance: { instanceId: id(n), origin }
});
const v7Stack = (slot, lootId, amount, origin = 'town', expeditionId = '') => ({ slot, lootId, amount, origin, expeditionId });
const makeCharacter = (name, inventory, revision = 7) => ({
  _id: new mongoose.Types.ObjectId(),
  accountId: new mongoose.Types.ObjectId(),
  name,
  revision,
  level: 1,
  experience: 0,
  inventory: {
    currency: 500,
    weeklyStock: {},
    appliedExtractionReceipts: [],
    stash: [],
    loadout: [],
    preparedEquipment: emptyEquipment(),
    pendingReservation: null,
    buyback: { sessionEpoch: 'town', entries: [] },
    ...inventory
  }
});

function v7Sample() {
  return makeCharacter('Seven', {
    inventorySchemaVersion: 7,
    stash: [
      v7Stack(0, BONE, 4, 'dungeon', 'raid-101'),
      swordWithGem(1, 'dungeon', 91),
      v7Stack(2, RUNE, 9, 'town', ''),
      looseGem(3, 50, 'dungeon')
    ],
    loadout: [
      v7Stack(0, BONE, 2, 'town', ''),
      v7Stack(5, 'CON_HEALTH_POTION', 3, 'dungeon', 'raid-202')
    ],
    preparedEquipment: {
      ...emptyEquipment(),
      weaponSlot1: createEquipment('arming_sword', undefined, { schema: 7 })
    },
    pendingReservation: {
      reservationId: 'res-7',
      raidId: 'raid-303',
      admittedAt: new Date('2026-12-01T10:00:00Z'),
      startedAt: null,
      items: [v7Stack(0, BONE, 7, 'dungeon', 'raid-101'), swordWithGem(1, 'town', 92)],
      preparedEquipment: { ...emptyEquipment(), weaponSlot1: createEquipment('arming_sword', undefined, { schema: 7 }) }
    },
    buyback: {
      sessionEpoch: 'epoch',
      entries: [
        { entryId: 'e1', lootId: RUNE, amount: 2, unitPrice: 6, origin: 'dungeon', expeditionId: 'raid-101', soldAt: new Date('2026-12-02T10:00:00Z') },
        { entryId: 'e2', lootId: 'arming_sword', amount: 1, unitPrice: 9, instance: swordWithGem(9, 'town', 99).instance, soldAt: new Date('2026-12-02T10:00:00Z') }
      ]
    }
  });
}

test('planTraceabilitySchema applies Option A fail-closed migration across stash, loadout, equipment, gems, reservation, and buyback', () => {
  const source = v7Sample();
  const plan = planTraceabilitySchema(source);
  assert.equal(plan.status, 'planned');
  const set = plan.set;
  assert.equal(set['inventory.inventorySchemaVersion'], 8);

  // Stash dungeon v7 stack -> Option A dungeon extracted with acquisition=firstExtraction=raid-101, unassigned player IDs
  assert.deepEqual(set['inventory.stash'][0], {
    slot: 0,
    lootId: BONE,
    amount: 4,
    lots: [{
      amount: 4,
      origin: 'dungeon',
      acquisitionRunId: 'raid-101',
      acquiredByPlayerId: '',
      hasBeenExtracted: true,
      firstExtractionRunId: 'raid-101',
      firstExtractedByPlayerId: ''
    }]
  });

  // Stash equipment + installed dungeon gem -> Option A equipment town, gem preserves dungeon origin with empty IDs
  assert.deepEqual(set['inventory.stash'][1].instance.traceability, {
    origin: 'town',
    acquisitionRunId: '',
    acquiredByPlayerId: '',
    hasBeenExtracted: true,
    firstExtractionRunId: '',
    firstExtractedByPlayerId: ''
  });
  assert.deepEqual(set['inventory.stash'][1].instance.modifiers.gems[0].traceability, {
    origin: 'dungeon',
    acquisitionRunId: '',
    acquiredByPlayerId: '',
    hasBeenExtracted: true,
    firstExtractionRunId: '',
    firstExtractedByPlayerId: ''
  });

  // Stash town stack -> Option A town extracted
  assert.deepEqual(set['inventory.stash'][2].lots, [{
    amount: 9,
    origin: 'town',
    acquisitionRunId: '',
    acquiredByPlayerId: '',
    hasBeenExtracted: true,
    firstExtractionRunId: '',
    firstExtractedByPlayerId: ''
  }]);

  // Loose gem preserves dungeon origin
  assert.deepEqual(set['inventory.stash'][3].instance.traceability, {
    origin: 'dungeon',
    acquisitionRunId: '',
    acquiredByPlayerId: '',
    hasBeenExtracted: true,
    firstExtractionRunId: '',
    firstExtractedByPlayerId: ''
  });

  // Prepared equipment & buyback
  assert.equal(set['inventory.preparedEquipment'].weaponSlot1.instance.traceability.hasBeenExtracted, true);
  assert.equal(set['inventory.buyback.entries'][0].lots[0].acquisitionRunId, 'raid-101');
  assert.equal(Object.hasOwn(set['inventory.buyback.entries'][0], 'origin'), false);
  assert.equal(set['inventory.buyback.entries'][1].instance.traceability.origin, 'town');

  const candidate = {
    ...source.inventory,
    inventorySchemaVersion: 8,
    stash: set['inventory.stash'],
    loadout: set['inventory.loadout'],
    preparedEquipment: set['inventory.preparedEquipment'],
    pendingReservation: {
      ...source.inventory.pendingReservation,
      items: set['inventory.pendingReservation.items'],
      preparedEquipment: set['inventory.pendingReservation.preparedEquipment']
    }
  };
  assert.equal(validInventory(candidate), true);
});

test('planTraceabilitySchema skips v8 and <v7, and aborts invalid v7 without repairing', () => {
  assert.deepEqual(planTraceabilitySchema(makeCharacter('Eight', { inventorySchemaVersion: 8 })), { status: 'skipped', reason: 'ALREADY_V8' });
  for (const version of [undefined, 1, 6]) {
    assert.deepEqual(planTraceabilitySchema(makeCharacter('Old', { inventorySchemaVersion: version })), { status: 'skipped', reason: 'UNSUPPORTED_VERSION' });
  }
  const broken = makeCharacter('Broken', { inventorySchemaVersion: 7, stash: [v7Stack(0, BONE, 1), v7Stack(0, RUNE, 1)] });
  assert.deepEqual(planTraceabilitySchema(broken), { status: 'aborted', reason: 'INVALID_INVENTORY' });
});

test('migration against real Mongo: dry run by default, apply, idempotence, and Mongoose hydration', async t => {
  const server = await startMemoryMongo();
  await mongoose.connect(server.getUri());
  t.after(async () => { await mongoose.disconnect(); await server.stop(); });

  const collection = mongoose.connection.db.collection('characters');
  const seven = v7Sample();
  const eight = makeCharacter('Eight', { inventorySchemaVersion: 8 });
  const six = makeCharacter('Six', { inventorySchemaVersion: 6, stash: [{ slot: 0, lootId: BONE, amount: 1 }] });
  const broken = makeCharacter('Broken', { inventorySchemaVersion: 7, stash: [v7Stack(0, BONE, 1), v7Stack(0, RUNE, 1)] });
  await collection.insertMany([seven, eight, six, broken]);

  const snapshot = async () => Object.fromEntries((await collection.find({}).toArray()).map(doc => [String(doc._id), doc]));
  const before = await snapshot();

  const dry = await migrateLootTraceability(collection, { report: () => {} });
  assert.deepEqual([dry.dryRun, dry.scanned, dry.planned, dry.migrated, dry.skipped, dry.aborted, dry.exitCode], [true, 4, 1, 0, 2, 1, 1]);
  assert.deepEqual(await snapshot(), before);

  const applied = await migrateLootTraceability(collection, { apply: true, report: () => {} });
  assert.deepEqual([applied.dryRun, applied.migrated, applied.skipped, applied.aborted], [false, 1, 2, 1]);

  const hydrated = await Character.findById(seven._id);
  assert.equal(hydrated.validateSync(), undefined);
  assert.equal(hydrated.inventory.inventorySchemaVersion, 8);
  assert.equal(hydrated.revision, 8);
  assert.equal(hydrated.inventory.stash[0].lots[0].acquisitionRunId, 'raid-101');

  const settled = await snapshot();
  const rerun = await migrateLootTraceability(collection, { apply: true, report: () => {} });
  assert.deepEqual([rerun.migrated, rerun.skipped], [0, 3]);
  assert.deepEqual(await snapshot(), settled);
});
