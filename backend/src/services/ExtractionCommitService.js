// src/services/ExtractionCommitService.js
//
// Unified, authoritative commit of raid loot and progression.
//
// Design invariants:
//   - Idempotent: same (raidId, resultSequence) → alreadySecured = true, no mutation.
//   - Atomic: loot + progression applied in a single findOneAndUpdate call with DB-level lock.
//   - Authoritative: the server independently recalculates level/XP/attribute points and pulls loot from Fusion results.

'use strict';

const Character = require('../models/Character');
const AuthoritativeExtractionResult = require('../models/AuthoritativeExtractionResult');
const {
  normalizeItems,
  normalizePreparedEquipment
} = require('./InventoryLootIdNormalizer');
const { EQUIPMENT_SLOTS } = require('../config/equipmentSlots');
const { serializeItems, requireMigratedInventory, inventoryVersion, hasInstances, receiveItem } = require('./InventoryEntries');
const { validateResultItems, resultEquipmentToInstances, equipmentToResult } = require('./ItemInstances');
const { PROVENANCE_SCHEMA, reconcileResultProvenance } = require('./ItemProvenance');
const { TRACEABILITY_SCHEMA, reconcileExtractionTraceability } = require('./LootTraceability');
const { lootGemIssuer } = require('./GemOperations');
const { returnTrainingWeapons } = require('./TrainingWeapons');
const EconomyTelemetry = require('./EconomyTelemetry');
const {
  requireUncreditedResultReservation, requireResultReservation,
  uncreditedResultReservationFilter, resultReservationFilter,
} = require('./ResultReservationBinding');
const {
  computeLevelAndExperience,
  computeAttributePointsGranted,
} = require('../config/progressionBalance');

// Extraction receipts are durable replay barriers, not bounded audit history.
// Maximum number of progression receipts kept in history.
const MAX_PROGRESSION_RECEIPTS = 256;

function sanitizePreparedEquipment(eq) {
  if (!eq) return {};
  const base = {};
  for (const slot of EQUIPMENT_SLOTS) {
    base[slot] = eq[slot] || '';
  }
  return normalizePreparedEquipment(base);
}

class ExtractionCommitService {
  static async commit(accountId, payload, { rng } = {}) {
    const { raidId, resultSequence } = payload;

    // ------------------------------------------------------------------
    // 1. Authoritative Lookup
    // ------------------------------------------------------------------
    // We do NOT trust client payloads for items or experience ideally,
    // but in Stage 1 we fallback to the client payload if the mock webhook isn't used.
    let authResult = await AuthoritativeExtractionResult.findOne({ raidId, accountId });
    if (!authResult) {
      // Consumed results are TTL-deleted, but the receipt on the character is the durable
      // replay barrier: an exact replay (e.g. a never-delivered ACK) must still succeed.
      const replayCharacter = await Character.findOne({ accountId });
      if (replayCharacter && hasExactReceipt(replayCharacter, raidId, resultSequence)) {
        return alreadySecuredResponse(replayCharacter);
      }
      throw {
        statusCode: 422,
        errorCode: 'NO_AUTHORITATIVE_RESULT',
        message: 'No authoritative extraction result found for this raid. Client payloads are no longer trusted.',
      };
    }

    // ------------------------------------------------------------------
    // 2. Pre-fetch character and enforce single consumption
    // ------------------------------------------------------------------
    let character = await Character.findOne({ accountId });
    if (!character) {
      throw {
        statusCode: 404,
        errorCode: 'CHARACTER_NOT_FOUND',
        message: 'No character found for this account.',
      };
    }

    requireMigratedInventory(character);

    const extractionReceipts = character.inventory.appliedExtractionReceipts || [];

    if (hasExactReceipt(character, raidId, resultSequence)) {
      return alreadySecuredResponse(character);
    }

    // If result was already marked consumed in database
    if (authResult.consumed) {
      throw {
        statusCode: 409,
        errorCode:  'RESULT_ALREADY_CONSUMED',
        message:    'This authoritative extraction result has already been consumed and cannot be claimed again.',
      };
    }

    // If character already recorded an extraction from this raid with another sequence
    const raidAlreadyApplied = extractionReceipts.some(r => r.raidId === raidId);
    if (raidAlreadyApplied) {
      throw {
        statusCode: 409,
        errorCode:  'RESULT_ALREADY_CONSUMED',
        message:    'An extraction for this raid has already been committed and cannot be claimed with a different sequence.',
      };
    }

    requireUncreditedResultReservation(character, authResult);
    requireResultReservation(character, authResult);

    if (character.inventory.loadout && character.inventory.loadout.length > 0) {
      throw {
        statusCode: 409,
        errorCode:  'LOADOUT_NOT_EMPTY',
        message:    'Cannot commit extraction while loadout is not empty.',
      };
    }

    // Validate and place rewards before claiming the result: capacity rejection
    // must leave both the character and authoritative consumption state intact.
    const newLoadout = [];
    const version = inventoryVersion(character);
    const rewards = hasInstances(version) ? validateResultItems(authResult.items, version, { raidId: authResult.raidId }) : normalizeItems(authResult.items);
    const rawPreparedEquipment = hasInstances(version)
      ? (authResult.preparedEquipment || equipmentToResult(character.inventory.pendingReservation?.preparedEquipment))
      : undefined;
    const extractorCharacterId = character._id ? String(character._id) : '';
    let placed;
    let reconciledPreparedEquipment = rawPreparedEquipment;
    if (version >= TRACEABILITY_SCHEMA) {
      const foundRaidChars = typeof Character.find === 'function'
        ? await Character.find({ 'inventory.pendingReservation.raidId': authResult.raidId })
        : [];
      const raidReservations = Array.isArray(foundRaidChars) && foundRaidChars.length > 0
        ? foundRaidChars
        : [character];
      if (!raidReservations.some(c => String(c?._id) === extractorCharacterId)) {
        raidReservations.push(character);
      }
      const reconciled = reconcileExtractionTraceability({
        items: rewards,
        preparedEquipment: rawPreparedEquipment,
        raidReservations,
        raidId: authResult.raidId,
        extractorCharacterId
      });
      placed = reconciled.items;
      reconciledPreparedEquipment = reconciled.preparedEquipment;
    } else {
      // Provenance (schema 7) comes from the stored authoritative result, never from the commit body, and is resolved against the units admitted
      // with the reservation: a carried claim keeps its admitted provenance up to the admitted units, units acquired in the raid are stamped with
      // the raid id, and whatever cannot be proven is town (ItemProvenance.reconcileResultProvenance).
      placed = version === PROVENANCE_SCHEMA
        ? reconcileResultProvenance(rewards, character.inventory.pendingReservation?.items, authResult.raidId)
        : rewards;
    }
    // Gem Origin comes from the reservation, one-to-one across the rewards first and then the equipment (S3). A conventional Perfect that is new
    // loot of the Raid (no reserved equivalent) rolls its loot secondary here (TASK-350 S1); the roll is stored by the write below, so a replay
    // returns the stored loadout and never reaches the issuer. `rng` injects the randomness (tests).
    const issue = lootGemIssuer(character.inventory.pendingReservation, rng);
    EconomyTelemetry.trackCapacityBlock(character, 'extraction', () => {
      for (const item of placed) receiveItem(newLoadout, 'loadout', item, version, { ...issue, foldSplit: true });
    });
    // Equipment is validated and IDs issued before claiming, just like reward capacity.
    const settledPreparedEquipment = hasInstances(version)
      ? resultEquipmentToInstances(reconciledPreparedEquipment, { schema: version, raidId: authResult.raidId, ...issue })
      : sanitizePreparedEquipment(authResult.preparedEquipment || character.inventory.pendingReservation?.preparedEquipment);
    // Doc 09 §15.2: the training weapon returns to the Trainer once a normal weapon is owned.
    const trainingReturn = returnTrainingWeapons({
      loadout: newLoadout,
      stash: serializeItems(character.inventory.stash),
      preparedEquipment: settledPreparedEquipment
    });
    const newPreparedEquipment = trainingReturn.preparedEquipment;

    // ------------------------------------------------------------------
    // 3. Atomically claim authoritative result (distributed lock)
    // ------------------------------------------------------------------
    const authQuery = authResult._id ? { _id: authResult._id } : { raidId, accountId };
    const claimedResult = await AuthoritativeExtractionResult.findOneAndUpdate(
      { ...authQuery, consumed: { $ne: true } },
      { $set: { consumed: true, consumedAt: new Date() } },
      { new: true }
    );

    if (!claimedResult) {
      let refreshedChar = await Character.findOne({ accountId });
      let alreadyApplied = (refreshedChar?.inventory?.appliedExtractionReceipts || []).some(
        r => r.raidId === raidId && r.resultSequence === resultSequence
      );

      // If concurrent request is currently persisting the character, wait briefly
      for (let attempt = 0; attempt < 6 && !alreadyApplied; attempt++) {
        await new Promise(resolve => setTimeout(resolve, 50));
        refreshedChar = await Character.findOne({ accountId });
        alreadyApplied = (refreshedChar?.inventory?.appliedExtractionReceipts || []).some(
          r => r.raidId === raidId && r.resultSequence === resultSequence
        );
      }

      if (alreadyApplied) {
        return {
          alreadySecured:      true,
          loadout:             serializeItems(refreshedChar.inventory.loadout, false, inventoryVersion(refreshedChar)),
          level:               refreshedChar.level,
          experience:          refreshedChar.experience,
          characterAttributes: serializeAttributes(refreshedChar.characterAttributes),
          revision:            refreshedChar.revision || 0
        };
      }

      throw {
        statusCode: 409,
        errorCode:  'RESULT_ALREADY_CONSUMED',
        message:    'This authoritative extraction result has already been consumed.',
      };
    }

    // From here on the result is claimed: any failure before the character
    // write is confirmed must release the claim so the client can retry (FIX-20).
    // The extraction receipt filter still prevents applying the result twice.
    try {
      // ------------------------------------------------------------------
      // 4. Compute new states in memory
      // ------------------------------------------------------------------

      // Progression
      const computed = computeLevelAndExperience(
        character.level,
        character.experience,
        authResult.experienceGranted
      );
      const pointsGranted = computeAttributePointsGranted(character.level, computed.resultingLevel);
      const newAvailablePoints = (character.characterAttributes?.availablePoints || 0) + pointsGranted;

      const progressionReceipt = {
        ...(authResult.reservationId ? { reservationId: authResult.reservationId } : {}),
        raidId,
        resultSequence,
        consolidatedExperience: authResult.experienceGranted,
        resultingLevel: computed.resultingLevel,
      };


      // ------------------------------------------------------------------
      // 5. Atomic Database Update on Character
      // ------------------------------------------------------------------

      const updateDoc = {
        $unset: { 'inventory.pendingReservation': 1 },
        $set: {
          'inventory.preparedEquipment': newPreparedEquipment,
          'inventory.loadout': trainingReturn.loadout,
          ...(trainingReturn.changed ? { 'inventory.stash': trainingReturn.stash } : {}),
          level: computed.resultingLevel,
          experience: computed.resultingExperience,
          'characterAttributes.availablePoints': newAvailablePoints,
          lastAppliedProgressionResultSequence: resultSequence,
          lastProgressionReceipt: progressionReceipt
        },
        $inc: { revision: 1 },
        $push: {
          'inventory.appliedExtractionReceipts': {
            $each: [{
              raidId,
              resultSequence,
              resultId: authResult.resultId || `${raidId}:${resultSequence}`,
              ...(authResult.reservationId ? { reservationId: authResult.reservationId } : {}),
              timestamp: new Date()
            }]
          },
          'appliedProgressionReceipts': {
            $each: [progressionReceipt],
            $slice: -MAX_PROGRESSION_RECEIPTS
          }
        }
      };

      const updatedCharacter = await Character.findOneAndUpdate(
        {
          accountId: accountId,
          revision: character.revision,
          ...resultReservationFilter(authResult),
          ...uncreditedResultReservationFilter(authResult),
          'inventory.appliedExtractionReceipts': {
            $not: { $elemMatch: { raidId: raidId } }
          }
        },
        updateDoc,
        { new: true }
      );

      if (!updatedCharacter) {
        // Re-fetch to return the newly secured state; conflicts throw and the catch releases the claim
        let refreshedChar = await Character.findOne({ accountId });
        if (!refreshedChar) {
          throw { statusCode: 404, errorCode: 'CHARACTER_NOT_FOUND', message: 'Character not found after commit.' };
        }

        const lootAlreadyAppliedNow = (refreshedChar.inventory.appliedExtractionReceipts || []).some(
          r => r.raidId === raidId && r.resultSequence === resultSequence
        );

        if (lootAlreadyAppliedNow) {
          return {
            alreadySecured:      true,
            loadout:             serializeItems(refreshedChar.inventory.loadout, false, inventoryVersion(refreshedChar)),
            level:               refreshedChar.level,
            experience:          refreshedChar.experience,
            characterAttributes: serializeAttributes(refreshedChar.characterAttributes),
            revision:            refreshedChar.revision || 0
          };
        }

        // Revision conflict: the catch releases the claim so the client can retry cleanly
        throw { statusCode: 409, errorCode: 'REVISION_CONFLICT', message: 'Revision conflict during extraction commit.' };
      }

      EconomyTelemetry.recordRaidClose(updatedCharacter, {
        outcome: 'extraction',
        raidId,
        reservation: character.inventory.pendingReservation,
        extracted: EconomyTelemetry.extractedEntries(trainingReturn.loadout, newPreparedEquipment),
        experienceGranted: authResult.experienceGranted
      });

      return {
        alreadySecured:      false,
        loadout:             serializeItems(updatedCharacter.inventory.loadout, false, inventoryVersion(updatedCharacter)),
        level:               updatedCharacter.level,
        experience:          updatedCharacter.experience,
        characterAttributes: serializeAttributes(updatedCharacter.characterAttributes),
        revision:            updatedCharacter.revision
      };
    } catch (error) {
      await releaseClaim(authQuery);
      throw error;
    }
  }
}

// ---------------------------------------------------------------------------
// Internal helpers
// ---------------------------------------------------------------------------

// Makes a claimed result consumable again. A release failure must not hide the
// error that caused it, so it is logged and the original error is rethrown.
async function releaseClaim(authQuery) {
  try {
    await AuthoritativeExtractionResult.findOneAndUpdate(
      authQuery,
      { $set: { consumed: false, consumedAt: null } }
    );
  } catch (releaseError) {
    console.error('[ExtractionCommit] Failed to release the authoritative result claim:', releaseError);
  }
}

function hasExactReceipt(character, raidId, resultSequence) {
  return (character.inventory?.appliedExtractionReceipts || []).some(
    r => r.raidId === raidId && r.resultSequence === resultSequence
  );
}

function alreadySecuredResponse(character) {
  return {
    alreadySecured:      true,
    loadout:             serializeItems(character.inventory.loadout, false, inventoryVersion(character)),
    level:               character.level,
    experience:          character.experience,
    characterAttributes: serializeAttributes(character.characterAttributes),
    revision:            character.revision || 0
  };
}

function serializeAttributes(attrs) {
  if (!attrs) {
    return { vitality: 0, resistance: 0, strength: 0, dexterity: 0, intelligence: 0, luck: 0, availablePoints: 0 };
  }
  return {
    vitality:        attrs.vitality        || 0,
    resistance:      attrs.resistance      || 0,
    strength:        attrs.strength        || 0,
    dexterity:       attrs.dexterity       || 0,
    intelligence:    attrs.intelligence    || 0,
    luck:            attrs.luck            || 0,
    availablePoints: attrs.availablePoints || 0,
  };
}

module.exports = ExtractionCommitService;
