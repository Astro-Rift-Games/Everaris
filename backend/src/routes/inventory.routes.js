// src/routes/inventory.routes.js
const express = require('express');
const router = express.Router();
const InventoryService = require('../services/InventoryService');
const ExtractionCommitService = require('../services/ExtractionCommitService');
const DefeatCommitService = require('../services/DefeatCommitService');
const env = require('../config/env');
const { EQUIPMENT_SLOTS } = require('../config/equipmentSlots');
const authenticate = require('../middleware/authenticate');
const inventoryProtocol = require('../middleware/inventoryProtocol');
const { requireSplitEnabled } = require('../services/InventoryEntries');
const {
  inventoryOrderValidator,
  slotMoveValidator,
  slotSplitValidator,
  moveItemValidator,
  transferAllValidator,
  preparedEquipmentValidator,
  trainingWeaponValidator,
  pendingReservationValidator,
  admitReservationValidator,
  refundReservationValidator,
  raidStartedValidator,
  commitExtractionValidator,
  shopSellValidator,
  shopTradeValidator,
  shopBuyValidator,
  shopBuybackValidator
} = require('../validators/inventory.validators');
const { commitExtractionUnifiedValidator, commitDefeatValidator } = require('../validators/extraction.validators');

// All inventory routes require a valid JWT token.
router.use(authenticate);

// GET /character/me/inventory
// Returns the full inventory snapshot (stash, loadout, preparedEquipment, pendingReservation).
// Called at login to hydrate the local Unity state.
router.get('/me/inventory', inventoryProtocol, async (req, res, next) => {
  try {
    const inventory = await InventoryService.getInventory(req.accountId);
    res.json(inventory);
  } catch (err) {
    next(err);
  }
});

// POST /character/me/inventory/gems/install (v4 and later; the gem keeps its instanceId and Origin in the socket)
// Body: { transactionId, weaponList, weaponSlot, instanceId, gemList, gemSlot, gemLootId, gemInstanceId, expectedRevision }
// weaponList/weaponSlot keep their names for compatibility and address the TARGET equipment piece (TASK-344): any of
// Weapon, Shield, Helmet, Armor, Gloves, Boots; a non-weapon target needs schema 5. Incompatible gem type: 409 GEM_INCOMPATIBLE.
router.post('/me/inventory/gems/install', inventoryProtocol, async (req, res, next) => {
  try { res.json(await InventoryService.installGem(req.accountId, req.body)); }
  catch (err) { next(err); }
});

// POST /character/me/inventory/gems/fuse (v4 and later; TASK-347, Doc 25 section 5; Arcanist, costs Gold)
// Body: { transactionId, expectedRevision, gems: [ { list, slot, lootId, instanceId } x3 ] }; list is stash|loadout as for install.
// Three identical gems (same lootId, conventional, below Perfect: elemental and special gems never fuse, 409 GEM_FUSION_MAX_SIZE) become one gem of the next size in the loadout.
router.post('/me/inventory/gems/fuse', inventoryProtocol, async (req, res, next) => {
  try { res.json(await InventoryService.fuseGems(req.accountId, req.body)); }
  catch (err) { next(err); }
});

// POST /character/me/inventory/gems/extract (v4 and later; TASK-347, Doc 25 section 11; Arcanist, free)
// Body: { transactionId, expectedRevision, pieceList, pieceSlot, instanceId }; the piece is addressed like the install target
// (pieceList stash|loadout) or, equipped, { pieceList: "equipment", equipmentSlot: <prepared-equipment slot name>, instanceId }.
// Every installed gem returns to the loadout and the piece is destroyed (an equipped piece leaves its equipment slot).
router.post('/me/inventory/gems/extract', inventoryProtocol, async (req, res, next) => {
  try { res.json(await InventoryService.extractGems(req.accountId, req.body)); }
  catch (err) { next(err); }
});

// POST /character/me/inventory/gems/remove (v4 and later; TASK-347, Doc 25 section 11; Blacksmith, free)
// Body identical to extract. Every installed gem is destroyed on any piece, physical or magic (TASK-366); the piece stays in place, equipped or not.
router.post('/me/inventory/gems/remove', inventoryProtocol, async (req, res, next) => {
  try { res.json(await InventoryService.removeGems(req.accountId, req.body)); }
  catch (err) { next(err); }
});

// POST /character/me/inventory/gems/imbue (schema 6 only; TASK-348, Doc 25 section 10; Blacksmith, costs Gold)
// Body: { transactionId, expectedRevision, pieceList, pieceSlot, instanceId, gem: { list, slot, lootId, instanceId } }; the piece is addressed
// as in extract/remove (an equipped piece: { pieceList: "equipment", equipmentSlot, instanceId }) and the elemental gem comes from stash|loadout.
// The gem is consumed and the piece gets { element } (an imbuing has no level), replacing any previous imbuing without refund; the Gold is a fixed 350.
router.post('/me/inventory/gems/imbue', inventoryProtocol, async (req, res, next) => {
  try { res.json(await InventoryService.imbueGem(req.accountId, req.body)); }
  catch (err) { next(err); }
});

// POST /character/me/inventory/upgrades (v3 and later; Doc 23 §9, TASK-302)
// Body: { transactionId, expectedRevision, merchant, operation: primary_scaling|unlock_socket|armor_level (first_socket: weapon-only alias of unlock_socket),
//         instanceId, location: loadout|equipment, slot: loadout slot number or equipment slot name }
router.post('/me/inventory/upgrades', inventoryProtocol, async (req, res, next) => {
  try { res.json(await InventoryService.upgradeItem(req.accountId, req.body)); }
  catch (err) { next(err); }
});

// PUT /character/me/inventory/order
// Body v1: { list, lootIds, expectedRevision }; v2: { list, slotOrder, expectedRevision }
router.put('/me/inventory/order', inventoryProtocol, inventoryOrderValidator, async (req, res, next) => {
  try {
    const { list, lootIds, slotOrder, expectedRevision } = req.body;
    const result = await InventoryService.updateOrder(req.accountId, list, lootIds, expectedRevision, slotOrder);
    res.json(result);
  } catch (err) {
    next(err);
  }
});

// POST /character/me/inventory/slots/move (v2 only)
// Body: { fromList, fromSlot, toList, toSlot, lootId, expectedRevision }
router.post('/me/inventory/slots/move', inventoryProtocol, slotMoveValidator, async (req, res, next) => {
  try {
    const { fromList, fromSlot, toList, toSlot, lootId, expectedRevision } = req.body;
    res.json(await InventoryService.moveSlot(req.accountId, fromList, fromSlot, toList, toSlot, lootId, expectedRevision));
  } catch (err) {
    next(err);
  }
});

// POST /character/me/inventory/slots/split (v2 only, feature flag defaults off)
// Body: { list, sourceSlot, amount, destinationSlot, lootId, expectedRevision }
router.post('/me/inventory/slots/split', (req, res, next) => {
  // Check before protocol middleware, which may read the character.
  requireSplitEnabled();
  next();
}, inventoryProtocol, slotSplitValidator, async (req, res, next) => {
  try {
    const { list, sourceSlot, amount, destinationSlot, lootId, expectedRevision } = req.body;
    res.json(await InventoryService.splitSlot(req.accountId, list, sourceSlot, amount, destinationSlot, lootId, expectedRevision));
  } catch (err) {
    next(err);
  }
});

// POST /character/me/inventory/stash/move-to-loadout
// Moves amount units from the guarded source (sourceSlot required for v2).
// Body: { lootId, amount, expectedRevision, sourceSlot? }
router.post('/me/inventory/stash/move-to-loadout', inventoryProtocol, moveItemValidator, async (req, res, next) => {
  try {
    const { lootId, amount, expectedRevision, sourceSlot } = req.body;
    const result = await InventoryService.moveToLoadout(req.accountId, lootId, amount, expectedRevision, sourceSlot);
    res.json(result);
  } catch (err) {
    next(err);
  }
});

// POST /character/me/inventory/loadout/move-to-stash
// Moves amount units from the guarded source (sourceSlot required for v2).
// Body: { lootId, amount, expectedRevision, sourceSlot? }
router.post('/me/inventory/loadout/move-to-stash', inventoryProtocol, moveItemValidator, async (req, res, next) => {
  try {
    const { lootId, amount, expectedRevision, sourceSlot } = req.body;
    const result = await InventoryService.moveToStash(req.accountId, lootId, amount, expectedRevision, sourceSlot);
    res.json(result);
  } catch (err) {
    next(err);
  }
});

// POST /character/me/inventory/transfer-all
// Moves every stack of the source list in one revision-guarded write (Take All / Leave All).
// Body: { direction: 'toLoadout' | 'toStash', expectedRevision }
router.post('/me/inventory/transfer-all', inventoryProtocol, transferAllValidator, async (req, res, next) => {
  try {
    const { direction, expectedRevision } = req.body;
    res.json(await InventoryService.transferAll(req.accountId, direction, expectedRevision));
  } catch (err) {
    next(err);
  }
});

// POST /character/me/inventory/shop/sell
// Sells an item from the loadout, awarding authoritative currency from shop catalog.
// Body: { transactionId, lootId, amount, expectedRevision, sourceSlot? (required v2), declaredSellValue? }
router.post('/me/inventory/shop/sell', inventoryProtocol, shopSellValidator, async (req, res, next) => {
  try {
    const { transactionId, lootId, amount, declaredSellValue, expectedRevision, sourceSlot, weekId, merchant } = req.body;
    const result = await InventoryService.shopSell(req.accountId, lootId, amount, declaredSellValue, expectedRevision, transactionId, sourceSlot, { weekId, merchant });
    res.json(result);
  } catch (err) {
    next(err);
  }
});

// POST /character/me/inventory/shop/buy
// Buys an item into the loadout, deducting authoritative currency from shop catalog.
// Body: { transactionId, lootId, amount, expectedRevision, declaredPrice? }
router.post('/me/inventory/shop/buy', inventoryProtocol, shopBuyValidator, async (req, res, next) => {
  try {
    const { transactionId, lootId, amount, declaredPrice, expectedRevision } = req.body;
    const result = await InventoryService.shopBuy(req.accountId, lootId, amount, declaredPrice, expectedRevision, transactionId);
    res.json(result);
  } catch (err) {
    next(err);
  }
});

// GET /character/me/inventory/shop/state
// Query: ?merchant=general|blacksmith|arcanist
router.get('/me/inventory/shop/state', inventoryProtocol, async (req, res, next) => {
  try {
    const merchant = req.query.merchant || '';
    res.json(await InventoryService.getCommercialState(req.accountId, merchant));
  } catch (err) {
    next(err);
  }
});

// POST /character/me/inventory/shop/trade
// Body: { transactionId, expectedRevision, purchases: [{lootId, amount}], sales: [{lootId, amount, sourceSlot?}] }
router.post('/me/inventory/shop/trade', inventoryProtocol, shopTradeValidator, async (req, res, next) => {
  try { res.json(await InventoryService.shopTrade(req.accountId, req.body)); }
  catch (err) { next(err); }
});

// POST /character/me/inventory/shop/buyback
// Body: { transactionId, entryId, amount, expectedRevision }
router.post('/me/inventory/shop/buyback', inventoryProtocol, shopBuybackValidator, async (req, res, next) => {
  try {
    const { transactionId, entryId, amount, expectedRevision } = req.body;
    res.json(await InventoryService.shopBuyback(req.accountId, entryId, amount, expectedRevision, transactionId));
  } catch (err) {
    next(err);
  }
});

// PUT /character/me/inventory/prepared-equipment
// Replaces every equipment slot assignment (EQUIPMENT_SLOTS) atomically: a slot the body omits is emptied.
// Body: { weaponSlot1?, weaponSlot2?, offHand1?, offHand2?, helmet?, armor?, gloves?, boots?, necklace?, expectedRevision }
router.put('/me/inventory/prepared-equipment', inventoryProtocol, preparedEquipmentValidator, async (req, res, next) => {
  try {
    // Build the slots object from EQUIPMENT_SLOTS so new slots are covered automatically.
    const slots = {};
    for (const slot of EQUIPMENT_SLOTS) {
      slots[slot] = req.body[slot] || '';
    }
    const expectedRevision = req.body.expectedRevision;
    const result = await InventoryService.updatePreparedEquipment(req.accountId, slots, expectedRevision);
    res.json(result);
  } catch (err) {
    next(err);
  }
});

// POST /character/me/inventory/training-weapon
// Body: { weaponId: string, destinationSlot?: ''|'weaponSlot1'|'weaponSlot2', expectedRevision: number }
router.post('/me/inventory/training-weapon', inventoryProtocol, trainingWeaponValidator, async (req, res, next) => {
  try {
    const { weaponId, destinationSlot = '' } = req.body;
    const expectedRevision = req.body.expectedRevision;
    const result = await InventoryService.requestTrainingWeapon(
      req.accountId, weaponId, destinationSlot, expectedRevision
    );
    res.json(result);
  } catch (err) {
    next(err);
  }
});

// POST /character/me/inventory/reservation
// Persists a raid reservation snapshot to survive disconnection.
// Body: { reservationId: string, preparedAbilities?: { slot1?: string, slot2?: string } }
router.post('/me/inventory/reservation', inventoryProtocol, pendingReservationValidator, async (req, res, next) => {
  try {
    const { reservationId, preparedAbilities } = req.body;
    const result = await InventoryService.savePendingReservation(
      req.accountId, reservationId, preparedAbilities
    );
    res.status(201).json(result);
  } catch (err) {
    next(err);
  }
});

// POST /character/me/inventory/reservation/admit
// Body: { reservationId: string }. Retains reserved ownership until the Raid outcome.
// Returns { pendingReservation, revision }; repeated admission of the same id is unchanged.
// Missing/mismatched reservation: 422 NO_ACTIVE_RESERVATION.
router.post('/me/inventory/reservation/admit', inventoryProtocol, admitReservationValidator, async (req, res, next) => {
  try {
    const result = await InventoryService.admitPendingReservation(req.accountId, req.body.reservationId);
    res.json(result);
  } catch (err) {
    next(err);
  }
});

// POST /character/me/inventory/reservation/raid-started  (FIX-95)
// Body: { raidId: string }. The Host reports that the raid effectively started; every admitted
// reservation bound to the raid gets startedAt, which closes its pre-start refund. Idempotent.
// Returns { raidId, marked }. Caller not admitted in the raid: 403 HOST_NOT_IN_RAID.
router.post('/me/inventory/reservation/raid-started', inventoryProtocol, raidStartedValidator, async (req, res, next) => {
  try {
    res.json(await InventoryService.markRaidStarted(req.accountId, req.body.raidId));
  } catch (err) {
    next(err);
  }
});

// POST /character/me/inventory/reservation/refund  (FIX-95)
// Body: { reservationId: string }. Restores reserved items and clears the reservation when raid
// entry failed before the raid started and within the refund window. Returns
// { pendingReservation: null, revision }; no active reservation is a 200 no-op (idempotent retry).
// 409: RESERVATION_MISMATCH, RAID_ALREADY_STARTED, REFUND_WINDOW_EXPIRED,
// EXTRACTION_RESULT_PENDING, RESULT_ALREADY_CONSUMED, REVISION_CONFLICT.
router.post('/me/inventory/reservation/refund', inventoryProtocol, refundReservationValidator, async (req, res, next) => {
  try {
    res.json(await InventoryService.refundPendingReservation(req.accountId, req.body.reservationId));
  } catch (err) {
    next(err);
  }
});

// DELETE /character/me/inventory/reservation
// Consumes a reservation as a loss without restoring ownership. ?rollback=true restores
// only pre-admission reservations (409 RESERVATION_ADMITTED otherwise). Loss clear or
// replacement of an admitted reservation rejects with 409 EXTRACTION_RESULT_PENDING
// while an unconsumed authoritative result targets this character.
router.delete('/me/inventory/reservation', inventoryProtocol, async (req, res, next) => {
  try {
    const rollback = req.query.rollback === 'true' || req.body?.rollback === true;
    const expectedReservationId = req.query.expectedReservationId ?? req.body?.expectedReservationId;
    const result = await InventoryService.clearPendingReservation(req.accountId, { rollback, expectedReservationId });
    res.json(result);
  } catch (err) {
    next(err);
  }
});

// POST /character/me/inventory/extraction
// Persists the loot obtained from a successful raid extraction.
// Idempotent: replaying the same (raidId, resultSequence) pair returns { alreadySecured: true }.
// Body: { raidId: string, resultSequence: number, items: [{ lootId, amount }] }
router.post('/me/inventory/extraction', (req, res, next) => {
  if (!env.enableLegacyExtraction) return res.status(404).json({ error: 'NOT_FOUND', message: 'Legacy extraction endpoint is disabled or not found.' });
  next();
}, inventoryProtocol, commitExtractionValidator, async (req, res, next) => {
  try {
    const { raidId, resultSequence, items } = req.body;
    const result = await InventoryService.commitExtraction(
      req.accountId,
      raidId,
      resultSequence,
      items || []
    );
    res.json(result);
  } catch (err) {
    next(err);
  }
});

// POST /character/me/extraction/commit  [UNIFIED — Etapa 1]
// Persists loot and progression from a successful raid extraction in one atomic write.
// Idempotent: replaying the same (raidId, resultSequence) returns { alreadySecured: true }.
// Body: {
//   raidId:         string,
//   resultSequence: number,
//   items?:         [{ lootId, amount }],
//   progression?:   { consolidatedExperience: number, resultingLevel: number }
// }
router.post('/me/extraction/commit', inventoryProtocol, commitExtractionUnifiedValidator, async (req, res, next) => {
  try {
    const result = await ExtractionCommitService.commit(req.accountId, req.body);
    res.status(result.alreadySecured ? 200 : 201).json(result);
  } catch (err) {
    next(err);
  }
});

// POST /character/me/defeat/commit
// Persists authoritative progression from a defeat in one atomic write.
// Idempotent: replaying the same (raidId, resultSequence) returns { alreadySecured: true }.
// Body: { raidId: string, resultSequence: number }
router.post('/me/defeat/commit', inventoryProtocol, commitDefeatValidator, async (req, res, next) => {
  try {
    const result = await DefeatCommitService.commit(req.accountId, req.body);
    res.status(result.alreadySecured ? 200 : 201).json(result);
  } catch (err) {
    next(err);
  }
});

// ------------------------------------------------------------------
// TEMPORARY DEBUG ENDPOINT FOR TESTING (Stage 2)
// Simulated Fusion Webhook
// ------------------------------------------------------------------
const AuthoritativeExtractionResult = require('../models/AuthoritativeExtractionResult');

router.post('/debug/mock-fusion-result', (req, res, next) => {
  if (!env.enableDebugRoutes) return res.status(404).json({ error: 'NOT_FOUND', message: 'Mock endpoint is disabled or not found.' });
  next();
}, inventoryProtocol, async (req, res, next) => {
  try {
    const { raidId, items, experienceGranted, preparedEquipment } = req.body;
    
    await AuthoritativeExtractionResult.findOneAndUpdate(
      { raidId, accountId: req.accountId },
      { 
        items: items || [], 
        experienceGranted: experienceGranted || 100,
        ...(preparedEquipment ? { preparedEquipment } : {})
      },
      { upsert: true, new: true }
    );

    res.json({ status: 'mock_injected', raidId, accountId: req.accountId });
  } catch (err) {
    next(err);
  }
});

module.exports = router;
