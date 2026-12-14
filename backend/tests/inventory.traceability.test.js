'use strict';

const test = require('node:test');
const assert = require('node:assert/strict');
const mongoose = require('mongoose');

const EconomyTelemetry = require('../src/services/EconomyTelemetry');
const Character = require('../src/models/Character');
const InventoryService = require('../src/services/InventoryService');
const MissionClaimService = require('../src/services/MissionClaimService');
const { createEquipment, createGem } = require('../src/services/ItemInstances');
const {
  createTownTraceability,
  createDungeonTraceability,
  markFirstExtraction
} = require('../src/services/LootTraceability');
const { getWeeklyRotation } = require('../src/services/CommerceRotationService');

const CHAR_ID = 'aaaaaaaaaaaaaaaaaaaaaaaa';
const OTHER_PLAYER = 'bbbbbbbbbbbbbbbbbbbbbbbb';
const ACCOUNT_ID = new mongoose.Types.ObjectId().toString();
const RAID_1 = 'raid-100001';
const RAID_2 = 'raid-200002';
const BONE = 'RES_WITHERED_BONE';
const POTION = 'CON_HEALTH_POTION';

function makeV8Character(patch = {}) {
  return {
    _id: new mongoose.Types.ObjectId(CHAR_ID),
    accountId: ACCOUNT_ID,
    name: 'Hero',
    level: 1,
    experience: 0,
    revision: 1,
    appliedShopReceipts: [],
    appliedMissionClaims: [],
    shopReceiptWatermark: 0,
    inventory: {
      inventorySchemaVersion: 8,
      currency: 5000,
      stash: [],
      loadout: [],
      preparedEquipment: {
        weaponSlot1: null, weaponSlot2: null, helmet: null, armor: null,
        gloves: null, boots: null, offHand1: null, offHand2: null, necklace: null
      },
      pendingReservation: null,
      buyback: { sessionEpoch: 'epoch-1', entries: [] },
      weeklyStock: { weekId: '', purchased: new Map() },
      appliedExtractionReceipts: [],
      ...patch
    }
  };
}

function withMockedCharacter(initialChar, fn) {
  const cloneDoc = c => ({ ...structuredClone(c), _id: c._id });
  let current = cloneDoc(initialChar);
  const originals = {
    findOne: Character.findOne,
    findOneAndUpdate: Character.findOneAndUpdate,
    recordCommerce: EconomyTelemetry.recordCommerce,
    recordUpgrade: EconomyTelemetry.recordUpgrade,
    recordGemFusion: EconomyTelemetry.recordGemFusion,
    recordGemImbue: EconomyTelemetry.recordGemImbue,
    recordMissionReward: EconomyTelemetry.recordMissionReward
  };
  EconomyTelemetry.recordCommerce = () => {};
  EconomyTelemetry.recordUpgrade = () => {};
  EconomyTelemetry.recordGemFusion = () => {};
  EconomyTelemetry.recordGemImbue = () => {};
  EconomyTelemetry.recordMissionReward = () => {};
  Character.findOne = async () => cloneDoc(current);
  Character.findOneAndUpdate = async (query, update) => {
    if (query.revision !== undefined && current.revision !== query.revision) return null;
    if (query['inventory.pendingReservation'] === null && current.inventory.pendingReservation) return null;
    if (update.$set) {
      for (const [path, value] of Object.entries(update.$set)) {
        if (path === 'inventory.buyback.entries.$.lots') {
          const entryId = query['inventory.buyback.entries']?.$elemMatch?.entryId;
          const found = current.inventory.buyback.entries.find(e => e.entryId === entryId);
          if (found) found.lots = structuredClone(value);
          continue;
        }
        const parts = path.split('.');
        let target = current;
        for (let i = 0; i < parts.length - 1; i++) {
          target[parts[i]] ??= {};
          target = target[parts[i]];
        }
        target[parts.at(-1)] = structuredClone(value);
      }
    }
    if (update.$pull?.['inventory.buyback.entries']) {
      const entryId = update.$pull['inventory.buyback.entries'].entryId;
      current.inventory.buyback.entries = current.inventory.buyback.entries.filter(e => e.entryId !== entryId);
    }
    if (update.$inc) {
      for (const [path, delta] of Object.entries(update.$inc)) {
        if (path === 'inventory.buyback.entries.$.amount') {
          const entryId = query['inventory.buyback.entries']?.$elemMatch?.entryId;
          const found = current.inventory.buyback.entries.find(e => e.entryId === entryId);
          if (found) found.amount += delta;
          continue;
        }
        const parts = path.split('.');
        let target = current;
        for (let i = 0; i < parts.length - 1; i++) target = target[parts[i]];
        target[parts.at(-1)] = (target[parts.at(-1)] || 0) + delta;
      }
    }
    if (update.$push) {
      for (const [path, pushVal] of Object.entries(update.$push)) {
        const items = pushVal.$each ? pushVal.$each : [pushVal];
        const parts = path.split('.');
        let target = current;
        for (let i = 0; i < parts.length - 1; i++) target = target[parts[i]];
        const arr = (target[parts.at(-1)] ??= []);
        arr.push(...structuredClone(items));
        if (pushVal.$slice) {
          target[parts.at(-1)] = arr.slice(pushVal.$slice);
        }
      }
    }
    return cloneDoc(current);
  };
  return Promise.resolve()
    .then(() => fn(() => current, next => { current = next; }))
    .finally(() => {
      Character.findOne = originals.findOne;
      Character.findOneAndUpdate = originals.findOneAndUpdate;
      EconomyTelemetry.recordCommerce = originals.recordCommerce;
      EconomyTelemetry.recordUpgrade = originals.recordUpgrade;
      EconomyTelemetry.recordGemFusion = originals.recordGemFusion;
      EconomyTelemetry.recordGemImbue = originals.recordGemImbue;
      EconomyTelemetry.recordMissionReward = originals.recordMissionReward;
    });
}

test('Stage 2 TDD — Town purchases and training weapon stamp Town traceability with acquiredByPlayerId', async () => {
  const char = makeV8Character();
  await withMockedCharacter(char, async () => {
    const afterBuy = await InventoryService.shopBuy(ACCOUNT_ID, POTION, 2, 0, 1, 'tx-buy-1');
    assert.equal(afterBuy.loadout.length, 1);
    assert.deepEqual(afterBuy.loadout[0].lots, [{
      amount: 2,
      origin: 'town',
      acquisitionRunId: '',
      acquiredByPlayerId: CHAR_ID,
      hasBeenExtracted: false,
      firstExtractionRunId: '',
      firstExtractedByPlayerId: ''
    }]);

    const week = getWeeklyRotation();
    const gemOffer = week.permanentGems[0];
    const weaponOffer = week.normalWeapons[0];
    const afterTrade = await InventoryService.shopTrade(ACCOUNT_ID, {
      transactionId: 'tx-trade-1',
      expectedRevision: afterBuy.revision,
      weekId: week.weekId,
      purchases: [
        { lootId: weaponOffer.lootId, amount: 1 },
        { lootId: gemOffer.lootId, amount: 1 }
      ]
    });
    const boughtWeapon = afterTrade.loadout.find(i => i.lootId === weaponOffer.lootId);
    const boughtGem = afterTrade.loadout.find(i => i.lootId === gemOffer.lootId);
    assert.deepEqual(boughtWeapon.instance.traceability, createTownTraceability(CHAR_ID));
    assert.deepEqual(boughtGem.instance.traceability, createTownTraceability(CHAR_ID));

    const afterTraining = await InventoryService.requestTrainingWeapon(ACCOUNT_ID, 'training_short_sword', 'weaponSlot1', afterTrade.revision);
    assert.deepEqual(afterTraining.preparedEquipment.weaponSlot1.instance.traceability, createTownTraceability(CHAR_ID));
  });
});

test('Stage 2 TDD — Mixed-traceability stacks merge on Stash/Loadout transfers and split by Doc 07 §6 priority', async () => {
  const extracted = markFirstExtraction(createDungeonTraceability(RAID_1, OTHER_PLAYER), RAID_1, CHAR_ID);
  const town = createTownTraceability(CHAR_ID);
  const dungeonUnextracted = createDungeonTraceability(RAID_2, CHAR_ID);

  const char = makeV8Character({
    loadout: [{
      slot: 0,
      lootId: BONE,
      amount: 5,
      lots: [
        { amount: 2, ...dungeonUnextracted },
        { amount: 1, ...town },
        { amount: 2, ...extracted }
      ]
    }],
    stash: [{
      slot: 0,
      lootId: BONE,
      amount: 1,
      lots: [{ amount: 1, ...town }]
    }]
  });

  await withMockedCharacter(char, async () => {
    // Partial move loadout -> stash (3 units): priority picks 2 extracted + 1 town, and merges into existing stash slot 0
    const s1 = await InventoryService.moveToStash(ACCOUNT_ID, BONE, 3, 1, 0);
    assert.equal(s1.loadout.length, 1);
    assert.equal(s1.loadout[0].amount, 2);
    assert.deepEqual(s1.loadout[0].lots, [{ amount: 2, ...dungeonUnextracted }]);

    assert.equal(s1.stash.length, 1);
    assert.equal(s1.stash[0].amount, 4);
    assert.deepEqual(s1.stash[0].lots, [
      { amount: 2, ...town },
      { amount: 2, ...extracted }
    ]);

    // Split inside stash: split 3 units to slot 5 -> priority takes 2 extracted + 1 town, leaving 1 town in slot 0
    const s2 = await InventoryService.splitSlot(ACCOUNT_ID, 'stash', 0, 3, 5, BONE, s1.revision);
    const slot0 = s2.stash.find(i => i.slot === 0);
    const slot5 = s2.stash.find(i => i.slot === 5);
    assert.equal(slot0.amount, 1);
    assert.deepEqual(slot0.lots, [{ amount: 1, ...town }]);
    assert.equal(slot5.amount, 3);
    assert.deepEqual(slot5.lots, [
      { amount: 2, ...extracted },
      { amount: 1, ...town }
    ]);

    // moveSlot merges slot 5 back into slot 0 conserving all lots
    const s3 = await InventoryService.moveSlot(ACCOUNT_ID, 'stash', 5, 'stash', 0, BONE, s2.revision);
    assert.equal(s3.stash.length, 1);
    assert.equal(s3.stash[0].amount, 4);
    assert.deepEqual(s3.stash[0].lots, [
      { amount: 2, ...town },
      { amount: 2, ...extracted }
    ]);
  });
});

test('Stage 2 TDD — Equipment, socketed gems, gem fusion/extraction/imbue/upgrade preserve traceability and consume materials by priority', async () => {
  const swordTrace = markFirstExtraction(createDungeonTraceability(RAID_1, OTHER_PLAYER), RAID_1, OTHER_PLAYER);
  const gemTrace = createDungeonTraceability(RAID_2, OTHER_PLAYER);
  const sword = createEquipment('arming_sword', {
    gemSocketCount: 1,
    gems: [null]
  }, { schema: 8, traceability: swordTrace });
  const gem = createGem('GEM_SWIFTNESS_FRAGMENT', 'dungeon', undefined, gemTrace);
  const fuseGems = [0, 1, 2].map(() => createGem('GEM_FORTITUDE_FRAGMENT', 'dungeon', undefined, gemTrace));

  const extractedBone = markFirstExtraction(createDungeonTraceability(RAID_1, OTHER_PLAYER), RAID_1, CHAR_ID);
  const dungeonBone = createDungeonTraceability(RAID_2, CHAR_ID);

  const char = makeV8Character({
    loadout: [
      { slot: 0, amount: 1, ...sword },
      { slot: 1, amount: 1, ...gem },
      { slot: 2, amount: 1, ...fuseGems[0] },
      { slot: 3, amount: 1, ...fuseGems[1] },
      { slot: 4, amount: 1, ...fuseGems[2] },
      {
        slot: 5,
        lootId: 'RES_RUNE_FRAGMENT',
        amount: 4,
        lots: [
          { amount: 3, ...dungeonBone },
          { amount: 1, ...extractedBone }
        ]
      }
    ]
  });

  await withMockedCharacter(char, async () => {
    // Install gem -> piece and installed gem keep their distinct traceabilities
    const s1 = await InventoryService.installGem(ACCOUNT_ID, {
      transactionId: 'tx-install-1',
      expectedRevision: 1,
      weaponList: 'loadout',
      weaponSlot: 0,
      instanceId: sword.instance.instanceId,
      gemList: 'loadout',
      gemSlot: 1,
      gemLootId: gem.lootId,
      gemInstanceId: gem.instance.instanceId
    });
    const pieceAfterInstall = s1.loadout.find(i => i.slot === 0);
    assert.deepEqual(pieceAfterInstall.instance.traceability, swordTrace);
    assert.deepEqual(pieceAfterInstall.instance.modifiers.gems[0].traceability, gemTrace);

    // Equip & unequip preserve piece and gem traceability
    const s2 = await InventoryService.updatePreparedEquipment(ACCOUNT_ID, {
      weaponSlot1: { lootId: sword.lootId, instanceId: sword.instance.instanceId }
    }, s1.revision);
    assert.deepEqual(s2.preparedEquipment.weaponSlot1.instance.traceability, swordTrace);
    assert.deepEqual(s2.preparedEquipment.weaponSlot1.instance.modifiers.gems[0].traceability, gemTrace);

    // Upgrade (scaling) consumes materials in Doc 07 §6 priority (1 extracted + 1 unextracted dungeon) and keeps piece/gem traceability
    const s3 = await InventoryService.upgradeItem(ACCOUNT_ID, {
      transactionId: 'tx-upgrade-1',
      expectedRevision: s2.revision,
      merchant: 'blacksmith',
      operation: 'primary_scaling',
      instanceId: sword.instance.instanceId,
      location: 'equipment',
      slot: 'weaponSlot1'
    });
    assert.deepEqual(s3.preparedEquipment.weaponSlot1.instance.traceability, swordTrace);
    assert.deepEqual(s3.preparedEquipment.weaponSlot1.instance.modifiers.gems[0].traceability, gemTrace);
    const remainingMat = s3.loadout.find(i => i.lootId === 'RES_RUNE_FRAGMENT');
    assert.equal(remainingMat.amount, 2);
    assert.deepEqual(remainingMat.lots, [{ amount: 2, ...dungeonBone }]);

    // Extract gems back to loadout -> loose gem retains its exact gemTrace
    const s4 = await InventoryService.extractGems(ACCOUNT_ID, {
      transactionId: 'tx-extract-gems-1',
      expectedRevision: s3.revision,
      pieceList: 'equipment',
      equipmentSlot: 'weaponSlot1',
      instanceId: sword.instance.instanceId
    });
    const extractedGem = s4.loadout.find(i => i.instance?.instanceId === gem.instance.instanceId);
    assert.ok(extractedGem);
    assert.deepEqual(extractedGem.instance.traceability, gemTrace);

    // Fuse 3 gems -> output is a brand new Town gem with hasBeenExtracted: false
    const s5 = await InventoryService.fuseGems(ACCOUNT_ID, {
      transactionId: 'tx-fuse-1',
      expectedRevision: s4.revision,
      gems: fuseGems.map((g, idx) => ({ list: 'loadout', slot: idx + 2, lootId: g.lootId, instanceId: g.instance.instanceId }))
    });
    const fused = s5.loadout.find(i => i.instance?.instanceId === s5.fusedGem.instanceId);
    assert.deepEqual(fused.instance.traceability, createTownTraceability(CHAR_ID));
  });
});

test('Stage 2 TDD — Sell and buyback preserve stackable lots, equipment traceability, and gem traceability', async () => {
  const swordTrace = markFirstExtraction(createDungeonTraceability(RAID_1, OTHER_PLAYER), RAID_1, CHAR_ID);
  const gemTrace = createDungeonTraceability(RAID_2, OTHER_PLAYER);
  const sword = createEquipment('arming_sword', {
    gemSocketCount: 1,
    gems: [{
      instanceId: 'cccccccccccccccccccccccc',
      lootId: 'GEM_SWIFTNESS_FRAGMENT',
      origin: 'dungeon',
      traceability: gemTrace
    }]
  }, { schema: 8, traceability: swordTrace });
  const dungeonLot = createDungeonTraceability(RAID_2, CHAR_ID);
  const townLot = createTownTraceability(CHAR_ID);

  const char = makeV8Character({
    loadout: [
      { slot: 0, amount: 1, ...sword },
      {
        slot: 1,
        lootId: 'RES_RUNE_FRAGMENT',
        amount: 3,
        lots: [{ amount: 1, ...townLot }, { amount: 2, ...dungeonLot }]
      }
    ]
  });

  await withMockedCharacter(char, async () => {
    const s1 = await InventoryService.shopSell(ACCOUNT_ID, 'RES_RUNE_FRAGMENT', 2, 0, 1, 'tx-sell-rune', 1);
    assert.equal(s1.loadout.find(i => i.slot === 1).amount, 1);
    assert.deepEqual(s1.loadout.find(i => i.slot === 1).lots, [{ amount: 1, ...dungeonLot }]);
    assert.equal(s1.buyback.entries.length, 1);
    assert.deepEqual(s1.buyback.entries[0].lots, [
      { amount: 1, ...townLot },
      { amount: 1, ...dungeonLot }
    ]);

    const runeEntryId = s1.buyback.entries[0].entryId;
    const s2 = await InventoryService.shopSell(ACCOUNT_ID, sword.lootId, 1, 0, s1.revision, 'tx-sell-sword', 0);
    const swordEntryId = s2.buyback.entries[1].entryId;

    // Partial buyback (1 of 2 rune fragments) restores 1 lot and keeps remaining lot in buyback entry
    const s3 = await InventoryService.shopBuyback(ACCOUNT_ID, runeEntryId, 1, s2.revision, 'tx-bb-rune');
    assert.equal(s3.loadout.find(i => i.lootId === 'RES_RUNE_FRAGMENT').amount, 2);
    assert.equal(s3.buyback.entries.find(e => e.entryId === runeEntryId).lots.length, 1);

    // Equipment buyback restores exact instanceId, equipment traceability, and installed gem traceability
    const s4 = await InventoryService.shopBuyback(ACCOUNT_ID, swordEntryId, 1, s3.revision, 'tx-bb-sword');
    const restoredSword = s4.loadout.find(i => i.instance?.instanceId === sword.instance.instanceId);
    assert.ok(restoredSword);
    assert.deepEqual(restoredSword.instance.traceability, swordTrace);
    assert.deepEqual(restoredSword.instance.modifiers.gems[0].traceability, gemTrace);
  });
});

test('Stage 2 TDD — MissionClaimService consumes exact matching lots from mixed v8 stacks', async () => {
  const townLot = createTownTraceability(CHAR_ID);
  const dungeonExtracted = markFirstExtraction(createDungeonTraceability(RAID_1, CHAR_ID), RAID_1, CHAR_ID);
  const char = makeV8Character({
    loadout: [{
      slot: 0,
      lootId: 'RES_BLACK_IRON_ORE',
      amount: 3,
      lots: [
        { amount: 1, ...townLot },
        { amount: 2, ...dungeonExtracted }
      ]
    }]
  });

  await withMockedCharacter(char, async () => {
    const res = await MissionClaimService.claim(ACCOUNT_ID, {
      transactionId: 'tx-claim-1',
      missionId: 'CON_E_005',
      claimKey: 'CON_E_005:day-1',
      expectedRevision: 1,
      deliveredItems: [{
        lootId: 'RES_BLACK_IRON_ORE',
        amount: 2,
        origin: 'dungeon',
        expeditionId: RAID_1
      }]
    });
    assert.equal(res.loadout.length, 1);
    assert.equal(res.loadout[0].amount, 1);
    assert.deepEqual(res.loadout[0].lots, [{ amount: 1, ...townLot }]);
  });
});
