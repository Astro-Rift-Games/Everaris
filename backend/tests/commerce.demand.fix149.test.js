'use strict';

// FIX-149 (#958): configurable demandSellMultiplier, shopSell weekId/merchant validation,
// Doc 23 §8.3 buyback eligibility, General Merchant demand restriction, and clock-independent tests.
const test = require('node:test');
const assert = require('node:assert/strict');
const mongoose = require('mongoose');
const jwt = require('jsonwebtoken');
const request = require('supertest');
const app = require('../src/app');
const env = require('../src/config/env');
const Character = require('../src/models/Character');
const RevokedToken = require('../src/models/RevokedToken');
const InventoryService = require('../src/services/InventoryService');
const EconomyTelemetry = require('../src/services/EconomyTelemetry');
const CommerceRotationService = require('../src/services/CommerceRotationService');
const { getWeeklyRotation } = CommerceRotationService;
const shopCatalog = require('../src/config/shopCatalog');
const commerceConfig = require('../src/config/commerceConfig.json');
const { EQUIPMENT_SLOTS } = require('../src/config/equipmentSlots');

const FIXED_NOW = Date.parse('2026-11-18T10:00:00Z'); // Wednesday -> weekId 2026-11-16
const emptyEquipment = () => Object.fromEntries(EQUIPMENT_SLOTS.map(slot => [slot, null]));

function setupInMemoryCharacter(t, initialOverrides = {}) {
  const accountId = new mongoose.Types.ObjectId().toString();
  const events = [];
  const state = {
    stored: {
      _id: new mongoose.Types.ObjectId().toString(),
      accountId,
      name: 'Fix149Hero',
      revision: 1,
      level: 1,
      experience: 0,
      characterAttributes: { availablePoints: 0 },
      appliedShopReceipts: [],
      appliedProgressionReceipts: [],
      inventory: {
        inventorySchemaVersion: 6,
        currency: 100,
        stash: [],
        loadout: [],
        preparedEquipment: emptyEquipment(),
        weeklyStock: {},
        pendingReservation: null,
        buyback: { sessionEpoch: 'town', entries: [] },
        appliedExtractionReceipts: [],
        ...initialOverrides
      }
    },
    events
  };

  const originals = {
    findOne: Character.findOne,
    findOneAndUpdate: Character.findOneAndUpdate,
    recordCommerce: EconomyTelemetry.recordCommerce,
    revokedExists: RevokedToken.exists
  };
  t.after(() => {
    Character.findOne = originals.findOne;
    Character.findOneAndUpdate = originals.findOneAndUpdate;
    EconomyTelemetry.recordCommerce = originals.recordCommerce;
    RevokedToken.exists = originals.revokedExists;
  });

  RevokedToken.exists = async () => false;
  EconomyTelemetry.recordCommerce = (_character, operation, details) => {
    events.push({ operation, ...details });
  };
  Character.findOne = async query => {
    if (query?.accountId && String(query.accountId) !== String(accountId)) return null;
    return structuredClone(state.stored);
  };
  Character.findOneAndUpdate = async (filter, update) => {
    if (filter.revision !== state.stored.revision) return null;
    const get = path => path.split('.').reduce((obj, key) => obj?.[key], state.stored);
    const put = (path, value) => {
      const keys = path.split('.');
      let obj = state.stored;
      for (const key of keys.slice(0, -1)) obj = obj[key];
      obj[keys.at(-1)] = structuredClone(value);
    };
    for (const [path, value] of Object.entries(update.$set || {})) put(path, value);
    for (const [path, amount] of Object.entries(update.$inc || {})) {
      if (path === 'inventory.buyback.entries.$.amount') {
        const entryId = filter['inventory.buyback.entries']?.$elemMatch?.entryId;
        const entry = state.stored.inventory.buyback.entries.find(e => e.entryId === entryId);
        if (entry) entry.amount += amount;
      } else {
        put(path, (get(path) || 0) + amount);
      }
    }
    for (const [path, value] of Object.entries(update.$push || {})) {
      const existing = get(path) || [];
      const next = existing.concat(value.$each || [value]);
      put(path, value.$slice ? next.slice(value.$slice) : next);
    }
    for (const [path, match] of Object.entries(update.$pull || {})) {
      put(path, (get(path) || []).filter(entry => entry.entryId !== match.entryId));
    }
    return structuredClone(state.stored);
  };

  return { accountId, state };
}

test('changing demandSellMultiplier updates rotation display, saleUnitValue, shopSell, shopTrade, and buyback equally', async t => {
  t.mock.timers.enable({ apis: ['Date'], now: FIXED_NOW });
  const originalMultiplier = commerceConfig.multipliers.demandSellMultiplier;
  t.after(() => { commerceConfig.multipliers.demandSellMultiplier = originalMultiplier; });

  commerceConfig.multipliers.demandSellMultiplier = 1.5;

  const week = getWeeklyRotation(FIXED_NOW);
  const demandItem = week.demandItems.find(item => item.lootId.startsWith('RES_') || item.lootId.startsWith('TRE_'));
  assert.ok(demandItem, 'fixed week must include a demand resource or treasure');
  const expectedUnit = Math.floor(demandItem.objectValue * 1.5);
  assert.equal(demandItem.demandSellPrice, expectedUnit, 'rotation demandSellPrice uses configured multiplier');
  assert.equal(InventoryService.saleUnitValue(demandItem.lootId, undefined, { isDemand: true }), expectedUnit);

  const singleCtx = setupInMemoryCharacter(t, {
    currency: 0,
    loadout: [{ slot: 0, lootId: demandItem.lootId, amount: 2 }]
  });
  const stateView = await InventoryService.getCommercialState(singleCtx.accountId, 'general');
  assert.equal(stateView.offers.demand.find(d => d.lootId === demandItem.lootId).demandSellPrice, expectedUnit);

  const singleResult = await InventoryService.shopSell(
    singleCtx.accountId, demandItem.lootId, 2, 0, 1, 'tx-single-mult', 0, { weekId: week.weekId, merchant: 'general' }
  );
  assert.equal(singleResult.currency, expectedUnit * 2);
  assert.equal(singleResult.buyback.entries[0].unitPrice, Math.ceil(expectedUnit * 1.5));

  const cartCtx = setupInMemoryCharacter(t, {
    currency: 0,
    loadout: [{ slot: 0, lootId: demandItem.lootId, amount: 2 }]
  });
  const cartResult = await InventoryService.shopTrade(cartCtx.accountId, {
    transactionId: 'tx-cart-mult',
    expectedRevision: 1,
    weekId: week.weekId,
    merchant: 'general',
    sales: [{ lootId: demandItem.lootId, amount: 2, sourceSlot: 0 }]
  });
  assert.equal(cartResult.currency, expectedUnit * 2);
  assert.equal(cartResult.buyback.entries[0].unitPrice, Math.ceil(expectedUnit * 1.5));
});

test('shopSell rejects expired weekId with 409 ROTATION_EXPIRED without mutating state (service and HTTP)', async t => {
  t.mock.timers.enable({ apis: ['Date'], now: FIXED_NOW });
  const week = getWeeklyRotation(FIXED_NOW);
  const { accountId, state } = setupInMemoryCharacter(t, {
    currency: 50,
    loadout: [{ slot: 0, lootId: 'RES_SLIME_GEL', amount: 3 }]
  });
  const before = structuredClone(state.stored);

  await assert.rejects(
    () => InventoryService.shopSell(accountId, 'RES_SLIME_GEL', 1, 0, 1, 'tx-stale-week', 0, { weekId: '2020-01-01' }),
    err => err.statusCode === 409 && err.errorCode === 'ROTATION_EXPIRED'
  );
  assert.deepEqual(state.stored, before);
  assert.equal(state.events.length, 0);

  const accessToken = jwt.sign({ sub: accountId, jti: 'fix149-jti', sid: 'town' }, env.jwtSecret, { expiresIn: 3600 });
  const staleHttp = await request(app)
    .post('/character/me/inventory/shop/sell')
    .set('Authorization', `Bearer ${accessToken}`)
    .send({ transactionId: 'tx-http-stale', lootId: 'RES_SLIME_GEL', amount: 1, expectedRevision: 1, sourceSlot: 0, weekId: '2020-01-01' });
  assert.equal(staleHttp.status, 409);
  assert.equal(staleHttp.body.error, 'ROTATION_EXPIRED');

  const invalidFormatHttp = await request(app)
    .post('/character/me/inventory/shop/sell')
    .set('Authorization', `Bearer ${accessToken}`)
    .send({ transactionId: 'tx-http-bad-week', lootId: 'RES_SLIME_GEL', amount: 1, expectedRevision: 1, sourceSlot: 0, weekId: 'not-a-week' });
  assert.equal(invalidFormatHttp.status, 400);
  assert.equal(invalidFormatHttp.body.error, 'VALIDATION_FAILED');

  const okHttp = await request(app)
    .post('/character/me/inventory/shop/sell')
    .set('Authorization', `Bearer ${accessToken}`)
    .send({ transactionId: 'tx-http-ok', lootId: 'RES_SLIME_GEL', amount: 1, expectedRevision: 1, sourceSlot: 0, weekId: week.weekId, merchant: 'general' });
  assert.equal(okHttp.status, 200);
  assert.equal(okHttp.body.revision, 2);
});

test('weekly demand bonus is restricted to General Merchant (or omitted merchant) and denied to Blacksmith and Arcanist', async t => {
  t.mock.timers.enable({ apis: ['Date'], now: FIXED_NOW });
  assert.equal(CommerceRotationService.isDemandAllowedForMerchant('general'), true);
  assert.equal(CommerceRotationService.isDemandAllowedForMerchant(''), true);
  assert.equal(CommerceRotationService.isDemandAllowedForMerchant(undefined), true);
  assert.equal(CommerceRotationService.isDemandAllowedForMerchant('blacksmith'), false);
  assert.equal(CommerceRotationService.isDemandAllowedForMerchant('arcanist'), false);

  const week = getWeeklyRotation(FIXED_NOW);
  const demandItem = week.demandItems[0];
  const baseValue = shopCatalog.getSellOffer(demandItem.lootId).sellValue;
  const demandValue = Math.floor(baseValue * shopCatalog.getDemandSellMultiplier());

  // 1. General Merchant and omitted merchant receive the demand bonus
  for (const merchant of ['general', undefined]) {
    const ctx = setupInMemoryCharacter(t, {
      currency: 0,
      loadout: [{ slot: 0, lootId: demandItem.lootId, amount: 1 }]
    });
    const res = await InventoryService.shopSell(ctx.accountId, demandItem.lootId, 1, 0, 1, `tx-${merchant || 'omitted'}`, 0, {
      weekId: week.weekId,
      ...(merchant ? { merchant } : {})
    });
    assert.equal(res.currency, demandValue, `merchant=${merchant || 'omitted'} must receive demand bonus`);
  }

  // 2. Blacksmith/Arcanist cannot buy demand materials (422 INVALID_MERCHANT_ITEM)
  for (const merchant of ['blacksmith', 'arcanist']) {
    const ctx = setupInMemoryCharacter(t, {
      currency: 0,
      loadout: [{ slot: 0, lootId: demandItem.lootId, amount: 1 }]
    });
    await assert.rejects(
      () => InventoryService.shopSell(ctx.accountId, demandItem.lootId, 1, 0, 1, `tx-reject-${merchant}`, 0, { weekId: week.weekId, merchant }),
      err => err.statusCode === 422 && err.errorCode === 'INVALID_MERCHANT_ITEM'
    );
  }

  // 3. Defense-in-depth: even if an item accepted by Blacksmith/Arcanist were in demandItems, non-General merchants never apply demand bonus
  const realGetWeeklyRotation = CommerceRotationService.getWeeklyRotation;
  t.after(() => { CommerceRotationService.getWeeklyRotation = realGetWeeklyRotation; });
  // Directly exercise shopTrade & shopSell with an armor piece placed in a mocked week.demandItems?
  // Wait: InventoryService captures destructured getWeeklyRotation, so instead test merchant specialization + demand rule via CommerceRotationService or mutating demandItems array in-place!
  week.demandItems.push({ lootId: 'arming_sword', merchant: 'general', objectValue: 60, regularSellPrice: 60, demandSellPrice: 72 });
  t.after(() => { week.demandItems.pop(); });

  const blacksmithCtx = setupInMemoryCharacter(t, {
    currency: 0,
    loadout: [{
      slot: 0,
      lootId: 'arming_sword',
      amount: 1,
      instance: { instanceId: '111111111111111111111111', modifiers: { gemSocketCount: 0, gems: [] } }
    }]
  });
  const blacksmithTrade = await InventoryService.shopTrade(blacksmithCtx.accountId, {
    transactionId: 'tx-bs-no-demand',
    expectedRevision: 1,
    weekId: week.weekId,
    merchant: 'blacksmith',
    sales: [{ lootId: 'arming_sword', amount: 1, sourceSlot: 0 }]
  });
  assert.equal(blacksmithTrade.currency, 60, 'Blacksmith must NOT apply demand bonus even if item were in demandItems');
});

test('Doc 23 §8.3: tradable materials, treasures, consumables and utilities are buyback eligible from demand-paid gold', async t => {
  t.mock.timers.enable({ apis: ['Date'], now: FIXED_NOW });
  const week = getWeeklyRotation(FIXED_NOW);
  const demandMaterial = week.demandItems.find(item => item.lootId.startsWith('RES_') && item.lootId !== 'RES_RUNE_FRAGMENT' && item.lootId !== 'RES_ATTUNEMENT_GEM')
    || week.demandItems[0];
  const demandUnit = Math.floor(demandMaterial.objectValue * shopCatalog.getDemandSellMultiplier());
  const expectedBuyback = Math.ceil(demandUnit * 1.5);

  const ctx = setupInMemoryCharacter(t, {
    currency: 0,
    loadout: [
      { slot: 0, lootId: demandMaterial.lootId, amount: 3 },
      { slot: 1, lootId: 'TRE_CROWN', amount: 1 },
      { slot: 2, lootId: 'CON_HEALTH_POTION', amount: 2 },
      { slot: 3, lootId: 'UTL_RUNE_COMPASS', amount: 1 }
    ]
  });

  // Sell in-demand material via shopSell -> buyback unitPrice derives from demandUnit paid
  const soldMat = await InventoryService.shopSell(
    ctx.accountId, demandMaterial.lootId, 2, 0, 1, 'tx-bb-mat', 0, { weekId: week.weekId, merchant: 'general' }
  );
  assert.equal(soldMat.currency, demandUnit * 2);
  assert.equal(soldMat.buyback.entries.length, 1);
  assert.equal(soldMat.buyback.entries[0].lootId, demandMaterial.lootId);
  assert.equal(soldMat.buyback.entries[0].unitPrice, expectedBuyback);

  // Rebuy the in-demand material -> stack returns and gold deducts expectedBuyback
  const reboughtMat = await InventoryService.shopBuyback(ctx.accountId, soldMat.buyback.entries[0].entryId, 1, 2, 'tx-rebuy-mat');
  assert.equal(reboughtMat.currency, demandUnit * 2 - expectedBuyback);
  assert.equal(reboughtMat.buyback.entries[0].amount, 1);

  // Sell treasure, consumable and utility via shopTrade -> all enter shared buyback
  const traded = await InventoryService.shopTrade(ctx.accountId, {
    transactionId: 'tx-bb-all',
    expectedRevision: 3,
    weekId: week.weekId,
    merchant: 'general',
    sales: [
      { lootId: 'TRE_CROWN', amount: 1, sourceSlot: 1 },
      { lootId: 'CON_HEALTH_POTION', amount: 2, sourceSlot: 2 },
      { lootId: 'UTL_RUNE_COMPASS', amount: 1, sourceSlot: 3 }
    ]
  });
  const bbIds = traded.buyback.entries.map(e => e.lootId);
  assert.ok(bbIds.includes('TRE_CROWN'), 'TRE_CROWN must be buyback eligible');
  assert.ok(bbIds.includes('CON_HEALTH_POTION'), 'CON_HEALTH_POTION must be buyback eligible');
  assert.ok(bbIds.includes('UTL_RUNE_COMPASS'), 'UTL_RUNE_COMPASS must be buyback eligible');

  // Exclusions remain ineligible
  for (const excluded of ['coins', 'gold_coin', 'training_short_sword', 'training_dagger', 'training_wand', 'long_bow', 'shield', 'zweihander', 'unknown_item']) {
    assert.equal(shopCatalog.isBuybackEligible(excluded, 6), false, `${excluded} must not be buyback eligible`);
  }
});
