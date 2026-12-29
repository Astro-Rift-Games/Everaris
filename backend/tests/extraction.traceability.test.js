'use strict';

const test = require('node:test');
const assert = require('node:assert/strict');
const mongoose = require('mongoose');

const Character = require('../src/models/Character');
const AuthoritativeExtractionResult = require('../src/models/AuthoritativeExtractionResult');
const EconomyTelemetry = require('../src/services/EconomyTelemetry');
const SessionTicketService = require('../src/services/SessionTicketService');
const RaidResultService = require('../src/services/RaidResultService');
const ExtractionCommitService = require('../src/services/ExtractionCommitService');
const { createEquipment, createGem } = require('../src/services/ItemInstances');
const {
  createTownTraceability,
  createDungeonTraceability,
  markFirstExtraction,
  reconcileExtractionTraceability
} = require('../src/services/LootTraceability');

const CHAR_A = 'aaaaaaaaaaaaaaaaaaaaaaaa';
const CHAR_B = 'bbbbbbbbbbbbbbbbbbbbbbbb';
const ACC_A = new mongoose.Types.ObjectId().toString();
const ACC_B = new mongoose.Types.ObjectId().toString();
const RAID_1 = 'raid-100001';
const RAID_2 = 'raid-200002';
const CODE_1 = '100001';
const BONE = 'RES_WITHERED_BONE';
const POTION = 'CON_HEALTH_POTION';

function makeChar({ id, accountId, name, reservation = null, loadout = [], preparedEquipment = null }) {
  const emptyEq = {
    weaponSlot1: null, weaponSlot2: null, helmet: null, armor: null,
    gloves: null, boots: null, offHand1: null, offHand2: null, necklace: null
  };
  return {
    _id: new mongoose.Types.ObjectId(id),
    accountId,
    name,
    level: 1,
    experience: 0,
    revision: 1,
    characterAttributes: { vitality: 5, resistance: 5, strength: 5, dexterity: 5, intelligence: 5, luck: 5, availablePoints: 10 },
    preparedAbilities: { slot1: '', slot2: '' },
    unlockedAbilities: [],
    lastAppliedProgressionResultSequence: 0,
    appliedProgressionReceipts: [],
    inventory: {
      inventorySchemaVersion: 8,
      currency: 100,
      stash: [],
      loadout,
      preparedEquipment: preparedEquipment || { ...emptyEq },
      pendingReservation: reservation,
      appliedExtractionReceipts: []
    }
  };
}

function makeHarness(chars, initialResults = []) {
  const cloneDoc = doc => (doc ? { ...structuredClone(doc), _id: doc._id } : null);
  const store = new Map(chars.map(c => [c.accountId, cloneDoc(c)]));
  const results = initialResults.map(r => structuredClone(r));
  const originals = {
    charFindOne: Character.findOne,
    charFind: Character.find,
    charUpdateOne: Character.updateOne,
    charFindOneAndUpdate: Character.findOneAndUpdate,
    charExists: Character.exists,
    resFindOne: AuthoritativeExtractionResult.findOne,
    resCreate: AuthoritativeExtractionResult.create,
    resFindOneAndUpdate: AuthoritativeExtractionResult.findOneAndUpdate,
    recordRaidClose: EconomyTelemetry.recordRaidClose,
    trackCapacityBlock: EconomyTelemetry.trackCapacityBlock
  };

  EconomyTelemetry.recordRaidClose = () => {};
  EconomyTelemetry.trackCapacityBlock = (_c, _op, fn) => fn();

  Character.findOne = async query => cloneDoc(store.get(query.accountId));
  Character.find = async query => {
    const raidId = query.$or[0]['inventory.pendingReservation.raidId'];
    return [...store.values()]
      .filter(c => c.inventory?.pendingReservation?.raidId === raidId ||
        (c.inventory?.closedRaidReservations || []).some(r => r.raidId === raidId))
      .map(cloneDoc);
  };
  Character.exists = async query => {
    const c = store.get(query.accountId);
    if (!c) return null;
    const rid = query['inventory.appliedExtractionReceipts.raidId'];
    return (c.inventory.appliedExtractionReceipts || []).some(r => r.raidId === rid) ? { _id: c._id } : null;
  };
  Character.updateOne = async (query, update) => {
    const c = store.get(query.accountId);
    if (!c) return { matchedCount: 0 };
    if (update.$set) {
      for (const [path, value] of Object.entries(update.$set)) {
        const parts = path.split('.');
        let target = c;
        for (let i = 0; i < parts.length - 1; i++) { target[parts[i]] ??= {}; target = target[parts[i]]; }
        target[parts.at(-1)] = structuredClone(value);
      }
    }
    return { matchedCount: 1 };
  };
  Character.findOneAndUpdate = async (query, update) => {
    const c = store.get(query.accountId);
    if (!c || (query.revision !== undefined && c.revision !== query.revision)) return null;
    const receipts = c.inventory.appliedExtractionReceipts || [];
    const forbiddenRaid = query['inventory.appliedExtractionReceipts']?.$not?.$elemMatch?.raidId;
    if (forbiddenRaid && receipts.some(r => r.raidId === forbiddenRaid)) return null;
    if (update.$unset?.['inventory.pendingReservation']) c.inventory.pendingReservation = null;
    if (update.$set) {
      for (const [path, value] of Object.entries(update.$set)) {
        const parts = path.split('.');
        let target = c;
        for (let i = 0; i < parts.length - 1; i++) { target[parts[i]] ??= {}; target = target[parts[i]]; }
        target[parts.at(-1)] = structuredClone(value);
      }
    }
    if (update.$inc) {
      for (const [path, delta] of Object.entries(update.$inc)) {
        const parts = path.split('.');
        let target = c;
        for (let i = 0; i < parts.length - 1; i++) target = target[parts[i]];
        target[parts.at(-1)] = (target[parts.at(-1)] || 0) + delta;
      }
    }
    if (update.$push) {
      for (const [path, pushVal] of Object.entries(update.$push)) {
        const items = pushVal.$each ? pushVal.$each : [pushVal];
        const parts = path.split('.');
        let target = c;
        for (let i = 0; i < parts.length - 1; i++) target = target[parts[i]];
        const arr = (target[parts.at(-1)] ??= []);
        arr.push(...structuredClone(items));
        if (pushVal.$slice) target[parts.at(-1)] = arr.slice(pushVal.$slice);
      }
    }
    return cloneDoc(c);
  };

  AuthoritativeExtractionResult.findOne = async query => {
    const match = results.find(r =>
      (query.raidId && query.accountId && r.raidId === query.raidId && r.accountId === query.accountId) ||
      (query.$or && query.$or.some(cond =>
        (cond.resultId && r.resultId === cond.resultId) ||
        (cond.raidId && cond.accountId && r.raidId === cond.raidId && r.accountId === cond.accountId)
      )) ||
      (query._id && r._id === query._id)
    );
    return match ? structuredClone(match) : null;
  };
  AuthoritativeExtractionResult.create = async doc => {
    const created = { _id: new mongoose.Types.ObjectId().toString(), ...structuredClone(doc) };
    results.push(created);
    return structuredClone(created);
  };
  AuthoritativeExtractionResult.findOneAndUpdate = async (query, update) => {
    const match = results.find(r =>
      (query._id ? r._id === query._id : r.raidId === query.raidId && r.accountId === query.accountId) &&
      (!query.consumed?.$ne || r.consumed !== query.consumed.$ne)
    );
    if (!match) return null;
    if (update.$set) Object.assign(match, structuredClone(update.$set));
    return structuredClone(match);
  };

  return {
    getChar: acc => cloneDoc(store.get(acc)),
    restore: () => {
      Character.findOne = originals.charFindOne;
      Character.find = originals.charFind;
      Character.updateOne = originals.charUpdateOne;
      Character.findOneAndUpdate = originals.charFindOneAndUpdate;
      Character.exists = originals.charExists;
      AuthoritativeExtractionResult.findOne = originals.resFindOne;
      AuthoritativeExtractionResult.create = originals.resCreate;
      AuthoritativeExtractionResult.findOneAndUpdate = originals.resFindOneAndUpdate;
      EconomyTelemetry.recordRaidClose = originals.recordRaidClose;
      EconomyTelemetry.trackCapacityBlock = originals.trackCapacityBlock;
    }
  };
}

test('Stage 3 TDD — Admission ticket carries schema 8 lots and equipment/gem traceability', async () => {
  const swordTrace = createTownTraceability(CHAR_A);
  const gemTrace = markFirstExtraction(createDungeonTraceability(RAID_2, CHAR_B), RAID_2, CHAR_B);
  const sword = createEquipment('arming_sword', {
    gemSocketCount: 1,
    gems: [{ instanceId: 'cccccccccccccccccccccccc', lootId: 'GEM_SWIFTNESS_FRAGMENT', origin: 'dungeon', traceability: gemTrace }]
  }, { schema: 8, traceability: swordTrace });

  const boneLots = [{ amount: 2, ...createTownTraceability(CHAR_A) }];
  const charA = makeChar({
    id: CHAR_A,
    accountId: ACC_A,
    name: 'PlayerA',
    reservation: {
      reservationId: 'res-a',
      raidId: null,
      admittedAt: null,
      items: [{ slot: 0, lootId: BONE, amount: 2, lots: boneLots }],
      preparedEquipment: {
        weaponSlot1: sword, weaponSlot2: null, helmet: null, armor: null,
        gloves: null, boots: null, offHand1: null, offHand2: null, necklace: null
      }
    }
  });

  const harness = makeHarness([charA]);
  try {
    const ticketRes = await SessionTicketService.issueRaidAdmissionTicket(ACC_A, CODE_1, 'res-a');
    assert.deepEqual(ticketRes.snapshot.items[0].lots, boneLots);
    assert.deepEqual(ticketRes.snapshot.preparedEquipment.weaponSlot1.traceability, swordTrace);
    assert.deepEqual(ticketRes.snapshot.preparedEquipment.weaponSlot1.gemTraceabilities, [gemTrace]);
  } finally {
    harness.restore();
  }
});

test('Stage 3 TDD — First extraction seals Dungeon and Town units atomically; second extraction and retries never overwrite', async () => {
  const townPotionTrace = createTownTraceability(CHAR_A);
  const swordTrace = createTownTraceability(CHAR_A);
  const sword = createEquipment('arming_sword', undefined, { schema: 8, traceability: swordTrace });

  const charA = makeChar({
    id: CHAR_A,
    accountId: ACC_A,
    name: 'PlayerA',
    reservation: {
      reservationId: 'res-a-1',
      raidId: RAID_1,
      admittedAt: new Date(),
      items: [{ slot: 0, lootId: POTION, amount: 1, lots: [{ amount: 1, ...townPotionTrace }] }],
      preparedEquipment: {
        weaponSlot1: sword, weaponSlot2: null, helmet: null, armor: null,
        gloves: null, boots: null, offHand1: null, offHand2: null, necklace: null
      }
    }
  });

  const harness = makeHarness([charA]);
  try {
    // Publish R1: 1 carried Town potion + 2 newly acquired Dungeon bones + 1 newly acquired Dungeon gem + 1 newly acquired Dungeon sword
    const dungeonBoneTrace = createDungeonTraceability(RAID_1, CHAR_A);
    const dungeonGemTrace = createDungeonTraceability(RAID_1, CHAR_A);
    const dungeonSwordTrace = createDungeonTraceability(RAID_1, CHAR_A);

    await RaidResultService.publishHostResult(ACC_A, {
      raidId: RAID_1,
      resultSequence: 1,
      targetAccountId: ACC_A,
      items: [
        { lootId: POTION, amount: 1, lots: [{ amount: 1, ...townPotionTrace }] },
        { lootId: BONE, amount: 2, lots: [{ amount: 2, ...dungeonBoneTrace }] },
        { lootId: 'GEM_SWIFTNESS_FRAGMENT', amount: 1, traceability: dungeonGemTrace },
        { lootId: 'arming_sword', amount: 1, traceability: dungeonSwordTrace }
      ],
      preparedEquipment: {
        weaponSlot1: { lootId: 'arming_sword', modifiers: sword.instance.modifiers, traceability: swordTrace },
        weaponSlot2: null, helmet: null, armor: null, gloves: null, boots: null, offHand1: null, offHand2: null, necklace: null
      },
      experienceGranted: 0
    });

    // Idempotent republish with differing traceability (Host Migration FIX-51) still returns alreadyPublished: true
    const republish = await RaidResultService.publishHostResult(ACC_A, {
      raidId: RAID_1,
      resultSequence: 1,
      targetAccountId: ACC_A,
      items: [
        { lootId: POTION, amount: 1, lots: [{ amount: 1, ...createTownTraceability('') }] },
        { lootId: BONE, amount: 2, lots: [{ amount: 2, ...createTownTraceability('') }] },
        { lootId: 'GEM_SWIFTNESS_FRAGMENT', amount: 1 },
        { lootId: 'arming_sword', amount: 1 }
      ],
      preparedEquipment: {
        weaponSlot1: { lootId: 'arming_sword', modifiers: sword.instance.modifiers },
        weaponSlot2: null, helmet: null, armor: null, gloves: null, boots: null, offHand1: null, offHand2: null, necklace: null
      },
      experienceGranted: 0
    });
    assert.equal(republish.alreadyPublished, true);

    const commit1 = await ExtractionCommitService.commit(ACC_A, { raidId: RAID_1, resultSequence: 1 });
    assert.equal(commit1.alreadySecured, false);

    // Retry same extraction -> alreadySecured: true, zero duplication or alteration
    const retry1 = await ExtractionCommitService.commit(ACC_A, { raidId: RAID_1, resultSequence: 1 });
    assert.equal(retry1.alreadySecured, true);

    const afterR1 = harness.getChar(ACC_A);
    const extractedBones = afterR1.inventory.loadout.find(i => i.lootId === BONE);
    const extractedPotion = afterR1.inventory.loadout.find(i => i.lootId === POTION);
    const extractedGem = afterR1.inventory.loadout.find(i => i.lootId === 'GEM_SWIFTNESS_FRAGMENT');
    const extractedSword = afterR1.inventory.loadout.find(i => i.lootId === 'arming_sword');
    const equippedSword = afterR1.inventory.preparedEquipment.weaponSlot1;

    assert.deepEqual(extractedBones.lots[0], {
      amount: 2, origin: 'dungeon', acquisitionRunId: RAID_1, acquiredByPlayerId: CHAR_A,
      hasBeenExtracted: true, firstExtractionRunId: RAID_1, firstExtractedByPlayerId: CHAR_A
    });
    assert.deepEqual(extractedPotion.lots[0], {
      amount: 1, origin: 'town', acquisitionRunId: '', acquiredByPlayerId: CHAR_A,
      hasBeenExtracted: true, firstExtractionRunId: RAID_1, firstExtractedByPlayerId: CHAR_A
    });
    assert.deepEqual(extractedGem.instance.traceability, {
      origin: 'dungeon', acquisitionRunId: RAID_1, acquiredByPlayerId: CHAR_A,
      hasBeenExtracted: true, firstExtractionRunId: RAID_1, firstExtractedByPlayerId: CHAR_A
    });
    assert.deepEqual(extractedSword.instance.traceability, {
      origin: 'dungeon', acquisitionRunId: RAID_1, acquiredByPlayerId: CHAR_A,
      hasBeenExtracted: true, firstExtractionRunId: RAID_1, firstExtractedByPlayerId: CHAR_A
    });
    assert.deepEqual(equippedSword.instance.traceability, {
      origin: 'town', acquisitionRunId: '', acquiredByPlayerId: CHAR_A,
      hasBeenExtracted: true, firstExtractionRunId: RAID_1, firstExtractedByPlayerId: CHAR_A
    });

    // Second raid (R2) with those already-extracted bones & sword -> first extraction records MUST NOT be overwritten!
    const afterR1Cleared = harness.getChar(ACC_A);
    afterR1Cleared.inventory.pendingReservation = {
      reservationId: 'res-a-2',
      raidId: RAID_2,
      admittedAt: new Date(),
      items: [extractedBones, extractedSword].map((e, idx) => ({ ...e, slot: idx })),
      preparedEquipment: afterR1Cleared.inventory.preparedEquipment
    };
    afterR1Cleared.inventory.loadout = [];
    afterR1Cleared.inventory.preparedEquipment = {
      weaponSlot1: null, weaponSlot2: null, helmet: null, armor: null,
      gloves: null, boots: null, offHand1: null, offHand2: null, necklace: null
    };
    const harness2 = makeHarness([afterR1Cleared]);
    try {
      await RaidResultService.publishHostResult(ACC_A, {
        raidId: RAID_2,
        resultSequence: 1,
        targetAccountId: ACC_A,
        items: [
          { lootId: BONE, amount: 2, lots: extractedBones.lots },
          { lootId: 'arming_sword', amount: 1, modifiers: extractedSword.instance.modifiers, traceability: extractedSword.instance.traceability }
        ],
        preparedEquipment: {
          weaponSlot1: { lootId: 'arming_sword', modifiers: equippedSword.instance.modifiers, traceability: equippedSword.instance.traceability },
          weaponSlot2: null, helmet: null, armor: null, gloves: null, boots: null, offHand1: null, offHand2: null, necklace: null
        },
        experienceGranted: 0
      });
      await ExtractionCommitService.commit(ACC_A, { raidId: RAID_2, resultSequence: 1 });
      const afterR2 = harness2.getChar(ACC_A);
      const r2Bones = afterR2.inventory.loadout.find(i => i.lootId === BONE);
      const r2Sword = afterR2.inventory.loadout.find(i => i.lootId === 'arming_sword');
      assert.deepEqual(r2Bones.lots[0], extractedBones.lots[0]);
      assert.deepEqual(r2Sword.instance.traceability, extractedSword.instance.traceability);
    } finally {
      harness2.restore();
    }
  } finally {
    harness.restore();
  }
});

test('Stage 3 TDD — Duo transfer preserves teammate acquirer and prior first extraction, and reconciles equipment + mixed gems', async () => {
  const teammatePriorExtracted = markFirstExtraction(createDungeonTraceability(RAID_2, CHAR_A), RAID_2, CHAR_A);
  const teammateGemTrace = createTownTraceability(CHAR_A);
  const teammateSword = createEquipment('arming_sword', {
    gemSocketCount: 1,
    gems: [{ instanceId: 'dddddddddddddddddddddddd', lootId: 'GEM_SWIFTNESS_FRAGMENT', origin: 'town', traceability: teammateGemTrace }]
  }, { schema: 8, traceability: teammatePriorExtracted });

  const bOwnSword = createEquipment('arming_sword', undefined, { schema: 8, traceability: createTownTraceability(CHAR_B) });

  const charA = makeChar({
    id: CHAR_A,
    accountId: ACC_A,
    name: 'TeammateA',
    reservation: {
      reservationId: 'res-a',
      raidId: RAID_1,
      admittedAt: new Date(),
      items: [
        { slot: 0, lootId: BONE, amount: 2, lots: [{ amount: 2, ...teammatePriorExtracted }] },
        { slot: 1, amount: 1, ...teammateSword }
      ],
      preparedEquipment: {
        weaponSlot1: bOwnSword, weaponSlot2: null, helmet: null, armor: null,
        gloves: null, boots: null, offHand1: null, offHand2: null, necklace: null
      }
    }
  });
  const charB = makeChar({
    id: CHAR_B,
    accountId: ACC_B,
    name: 'ExtractorB',
    reservation: {
      reservationId: 'res-b',
      raidId: RAID_1,
      admittedAt: new Date(),
      items: [],
      preparedEquipment: {
        weaponSlot1: bOwnSword, weaponSlot2: null, helmet: null, armor: null,
        gloves: null, boots: null, offHand1: null, offHand2: null, necklace: null
      }
    }
  });

  const harness = makeHarness([charA, charB]);
  try {
    // Player B receives A's prior-extracted bones, A's sword (with Town gem), AND 1 newly acquired Dungeon bone where A was first acquirer
    const acquiredByA = createDungeonTraceability(RAID_1, CHAR_A);
    await RaidResultService.publishHostResult(ACC_A, {
      raidId: RAID_1,
      resultSequence: 1,
      targetAccountId: ACC_B,
      items: [
        {
          lootId: BONE,
          amount: 3,
          lots: [
            { amount: 2, ...teammatePriorExtracted },
            { amount: 1, ...acquiredByA }
          ]
        },
        {
          lootId: 'arming_sword',
          amount: 1,
          modifiers: { primary: undefined, secondary: undefined, gemSocketCount: 1, gems: ['GEM_SWIFTNESS_FRAGMENT'] },
          traceability: teammatePriorExtracted,
          gemTraceabilities: [teammateGemTrace]
        }
      ],
      preparedEquipment: {
        weaponSlot1: { lootId: 'arming_sword', modifiers: bOwnSword.instance.modifiers, traceability: bOwnSword.instance.traceability },
        weaponSlot2: null, helmet: null, armor: null, gloves: null, boots: null, offHand1: null, offHand2: null, necklace: null
      },
      experienceGranted: 0
    });

    await ExtractionCommitService.commit(ACC_B, { raidId: RAID_1, resultSequence: 1 });
    const afterB = harness.getChar(ACC_B);
    const bonesB = afterB.inventory.loadout.find(i => i.lootId === BONE);
    assert.equal(bonesB.amount, 3);
    assert.deepEqual(bonesB.lots, [
      { amount: 2, ...teammatePriorExtracted },
      {
        amount: 1,
        origin: 'dungeon',
        acquisitionRunId: RAID_1,
        acquiredByPlayerId: CHAR_A,
        hasBeenExtracted: true,
        firstExtractionRunId: RAID_1,
        firstExtractedByPlayerId: CHAR_B
      }
    ]);

    const swordB = afterB.inventory.loadout.find(i => i.lootId === 'arming_sword');
    assert.deepEqual(swordB.instance.traceability, teammatePriorExtracted);
    assert.deepEqual(swordB.instance.modifiers.gems[0].traceability, {
      origin: 'town',
      acquisitionRunId: '',
      acquiredByPlayerId: CHAR_A,
      hasBeenExtracted: true,
      firstExtractionRunId: RAID_1,
      firstExtractedByPlayerId: CHAR_B
    });
  } finally {
    harness.restore();
  }
});

test('Stage 3 TDD — Reconciler rejects spoofed carried claims and computes pre-seal XP eligibility per component without double counting', () => {
  const unextractedDungeonGem = createDungeonTraceability(RAID_1, CHAR_A);
  const townSword = createTownTraceability(CHAR_A);
  const extractedGem = markFirstExtraction(createDungeonTraceability(RAID_2, CHAR_A), RAID_2, CHAR_A);

  const reconciled = reconcileExtractionTraceability({
    items: [
      { lootId: BONE, amount: 2, lots: [{ amount: 2, ...markFirstExtraction(createDungeonTraceability(RAID_2, CHAR_A), RAID_2, CHAR_A) }] },
      {
        lootId: 'arming_sword',
        amount: 1,
        modifiers: { gemSocketCount: 2, gems: ['GEM_SWIFTNESS_FRAGMENT', 'GEM_FORTITUDE_FRAGMENT'] },
        traceability: townSword,
        gemTraceabilities: [unextractedDungeonGem, extractedGem]
      }
    ],
    preparedEquipment: {
      weaponSlot1: null, weaponSlot2: null, helmet: null, armor: null, gloves: null, boots: null, offHand1: null, offHand2: null, necklace: null
    },
    raidReservations: [{ _id: CHAR_A, pendingReservation: { items: [], preparedEquipment: {} } }],
    raidId: RAID_1,
    extractorCharacterId: CHAR_A
  });

  // Spoofed prior-extracted bones (not in any admitted reservation) fail closed to Town, then seal on first extraction
  assert.equal(reconciled.items[0].lots[0].origin, 'town');
  assert.equal(reconciled.items[0].lots[0].hasBeenExtracted, true);
  assert.equal(reconciled.items[0].lots[0].firstExtractedByPlayerId, CHAR_A);

  // Sword was Town (not admitted as carried -> fails closed to Town), gem 0 is new Dungeon (pre-seal eligible = true!), gem 1 spoofed extracted -> Town (not eligible)
  assert.equal(reconciled.preSealEligibleCount, 1);
  assert.equal(reconciled.items[1].gemTraceabilities[0].origin, 'dungeon');
  assert.equal(reconciled.items[1].gemTraceabilities[0].hasBeenExtracted, true);
});
