'use strict';

const Character = require('../models/Character');
const { getMissionDefinition, getWeeklyMissionPool } = require('../config/missionCatalog');
const { receiptPush, watermarkUpdate, assertWithinRetention } = require('./ShopReceiptRetention');
const EconomyTelemetry = require('./EconomyTelemetry');
const { GEM_INSTANCE_SCHEMA } = require('./ItemInstances');
const { inventoryVersion, inventoryItems, serializeItems, receiveItem, copyEntry } = require('./InventoryEntries');
const { resolveGemReward } = require('./GemRewards');
const { computeWeeklyWindow, selectGlobalWeeklyMissionIds } = require('./WeeklyMissionRotationService');
const WeeklyMissionService = require('./WeeklyMissionService');

function findReceipt(character, transactionId) {
  return (character.appliedShopReceipts || []).find(r => r.transactionId === transactionId);
}

function claimResponse(character, { transactionId, missionId, claimKey, goldGranted, alreadySecured, grantedGems, loadout }) {
  return {
    alreadySecured,
    transactionId,
    missionId,
    claimKey,
    goldGranted,
    currency: character.inventory?.currency || 0,
    revision: character.revision || 0,
    ...(grantedGems ? { grantedGems } : {}),
    ...(loadout ? { loadout } : {})
  };
}

function isValidClaimKeyForMission(missionId, missionType, claimKey) {
  if (typeof claimKey !== 'string' || !claimKey.trim() || claimKey.length > 160) return false;
  if (missionType === 'Unica') {
    return claimKey === missionId;
  }
  if (missionType === 'Semanal') {
    return claimKey.startsWith(`${missionId}:`) && claimKey.length > missionId.length + 1;
  }
  return claimKey === missionId || (claimKey.startsWith(`${missionId}:`) && claimKey.length > missionId.length + 1);
}

/**
 * Authoritative backend service for mission reward claims (TASK-310 + US-99 weekly atomic claims).
 *
 * Invariants:
 * 1. Authoritative pricing & rewards: goldReward & gemReward resolved exclusively from missionCatalog.js.
 * 2. Atomic single-claim: gold credit, resolved gem reward, weekly state, appliedMissionClaims barrier,
 *    shop receipt (with outcome), and revision commit together in one guarded Character.findOneAndUpdate.
 * 3. Idempotent retries: replaying the same transactionId + intent returns the exact stored outcome
 *    with alreadySecured: true without rolling/granting extra rewards or emitting telemetry.
 * 4. Unique instance barrier: appliedMissionClaims is never evicted, so reusing a claimKey with
 *    a different transactionId is rejected with 409 MISSION_ALREADY_CLAIMED.
 * 5. Weekly expiration: claims submitted against a closed cycle or after expiresAtUtc are rejected
 *    with 409 MISSION_EXPIRED without granting rewards.
 * 6. Post-commit telemetry: EconomyTelemetry.recordMissionReward runs only after a new commit.
 */
class MissionClaimService {
  static async claim(
    accountId,
    { transactionId, missionId, claimKey, expectedRevision } = {},
    { now = new Date(), config = null, rng = undefined } = {}
  ) {
    if (typeof transactionId !== 'string' || !transactionId.trim() || transactionId.length > 128 ||
        typeof missionId !== 'string' || !missionId.trim() ||
        typeof claimKey !== 'string' || !claimKey.trim() || claimKey.length > 160 ||
        !Number.isSafeInteger(expectedRevision) || expectedRevision < 0) {
      throw { statusCode: 400, errorCode: 'VALIDATION_FAILED', message: 'Invalid mission claim parameters.' };
    }

    const currentNow = now instanceof Date ? now : new Date(now);
    const canonicalTxId = transactionId.trim();
    const canonicalMissionId = missionId.trim();
    const canonicalClaimKey = claimKey.trim();

    const mission = getMissionDefinition(canonicalMissionId);
    if (!mission) {
      throw { statusCode: 404, errorCode: 'MISSION_NOT_FOUND', message: `Mission '${canonicalMissionId}' does not exist.` };
    }

    if (!isValidClaimKeyForMission(canonicalMissionId, mission.type, canonicalClaimKey)) {
      throw { statusCode: 400, errorCode: 'VALIDATION_FAILED', message: 'Claim key does not match the mission identity.' };
    }

    let character = await Character.findOne({ accountId });
    if (!character) {
      throw { statusCode: 404, errorCode: 'CHARACTER_NOT_FOUND', message: 'No character found for this account.' };
    }

    const intent = { missionId: canonicalMissionId, claimKey: canonicalClaimKey };
    const existingReceipt = findReceipt(character, canonicalTxId);
    if (existingReceipt) {
      return MissionClaimService.#replayClaim(character, existingReceipt, canonicalTxId, intent);
    }
    assertWithinRetention(character, canonicalTxId);

    if ((character.appliedMissionClaims || []).includes(canonicalClaimKey)) {
      throw {
        statusCode: 409,
        errorCode: 'MISSION_ALREADY_CLAIMED',
        message: `Mission instance '${canonicalClaimKey}' has already been claimed.`
      };
    }

    if (character.inventory?.pendingReservation) {
      throw {
        statusCode: 409,
        errorCode: 'RESERVATION_PENDING',
        message: 'Cannot claim mission rewards while a raid reservation is pending.'
      };
    }

    if (character.revision !== expectedRevision) {
      throw {
        statusCode: 409,
        errorCode: 'REVISION_CONFLICT',
        message: `Revision conflict. Expected revision ${expectedRevision}, but current revision is ${character.revision}.`
      };
    }

    let weeklyWindow = null;
    if (mission.type === 'Semanal') {
      const claimWeekId = canonicalClaimKey.slice(canonicalMissionId.length + 1);
      weeklyWindow = computeWeeklyWindow(currentNow, config);
      const selectedIds = selectGlobalWeeklyMissionIds(weeklyWindow, config, getWeeklyMissionPool());

      if (claimWeekId !== weeklyWindow.weekId ||
          currentNow >= weeklyWindow.expiresAtUtc ||
          !selectedIds.includes(canonicalMissionId)) {
        await WeeklyMissionService.ensureActiveCycle(accountId, { now: currentNow, config });
        throw {
          statusCode: 409,
          errorCode: 'MISSION_EXPIRED',
          message: `Weekly mission '${canonicalMissionId}' expired at cycle reset.`
        };
      }

      if (character.weeklyMissions?.weekId !== weeklyWindow.weekId) {
        const ensured = await WeeklyMissionService.ensureActiveCycle(accountId, { now: currentNow, config });
        character = ensured.character;
      }

      const weeklyEntry = (character.weeklyMissions?.missions || []).find(m => m.missionId === canonicalMissionId);
      if (!weeklyEntry || weeklyEntry.state === 'Expirada') {
        throw {
          statusCode: 409,
          errorCode: 'MISSION_EXPIRED',
          message: `Weekly mission '${canonicalMissionId}' expired at cycle reset.`
        };
      }
      if (weeklyEntry.state === 'Reclamada') {
        throw {
          statusCode: 409,
          errorCode: 'MISSION_ALREADY_CLAIMED',
          message: `Mission instance '${canonicalClaimKey}' has already been claimed.`
        };
      }
      if (weeklyEntry.state !== 'PendienteDeReclamar') {
        throw {
          statusCode: 409,
          errorCode: 'MISSION_NOT_COMPLETED',
          message: `Weekly mission '${canonicalMissionId}' is not ready to claim.`
        };
      }
    }

    const goldReward = Number.isSafeInteger(mission.goldReward) && mission.goldReward > 0 ? mission.goldReward : 0;
    const currentCurrency = character.inventory?.currency || 0;
    if (!Number.isSafeInteger(currentCurrency + goldReward)) {
      throw { statusCode: 400, errorCode: 'INTEGER_OVERFLOW', message: 'Calculated currency causes integer overflow.' };
    }

    let nextLoadout = null;
    let grantedGems = null;
    if (mission.gemReward) {
      const version = inventoryVersion(character);
      if (version < GEM_INSTANCE_SCHEMA) {
        throw { statusCode: 409, errorCode: 'INVENTORY_MIGRATION_REQUIRED', message: 'Inventory migration is required.' };
      }
      const resolvedGems = resolveGemReward(mission.gemReward, { origin: 'town', ...(rng ? { rng } : {}) });
      nextLoadout = inventoryItems(character, 'loadout');
      const resolvedIds = new Set(resolvedGems.map(entry => entry.instance.instanceId));
      for (const gemEntry of resolvedGems) {
        receiveItem(nextLoadout, 'loadout', gemEntry, version);
      }
      grantedGems = nextLoadout
        .filter(entry => resolvedIds.has(entry.instance?.instanceId))
        .map(copyEntry);
    }

    const serializedNextLoadout = nextLoadout ? serializeItems(nextLoadout, true) : null;
    const nextCurrency = currentCurrency + goldReward;
    const nextRevision = expectedRevision + 1;
    const outcome = {
      goldGranted: goldReward,
      currency: nextCurrency,
      revision: nextRevision,
      ...(grantedGems ? { grantedGems, loadout: serializedNextLoadout } : {})
    };

    const filter = {
      accountId,
      revision: expectedRevision,
      'inventory.pendingReservation': null,
      appliedMissionClaims: { $ne: canonicalClaimKey },
      'appliedShopReceipts.transactionId': { $ne: canonicalTxId }
    };
    const updateSet = {};
    if (nextLoadout) {
      updateSet['inventory.loadout'] = nextLoadout;
    }
    if (mission.type === 'Semanal') {
      filter['weeklyMissions.weekId'] = weeklyWindow.weekId;
      filter['weeklyMissions.missions'] = {
        $elemMatch: { missionId: canonicalMissionId, state: 'PendienteDeReclamar' }
      };
      updateSet['weeklyMissions.missions.$.state'] = 'Reclamada';
      updateSet['weeklyMissions.missions.$.claimedAt'] = currentNow;
    }

    const update = {
      ...(Object.keys(updateSet).length > 0 ? { $set: updateSet } : {}),
      $inc: { 'inventory.currency': goldReward, revision: 1 },
      $addToSet: { appliedMissionClaims: canonicalClaimKey },
      ...watermarkUpdate(character),
      $push: {
        appliedShopReceipts: receiptPush({
          transactionId: canonicalTxId,
          type: 'mission_claim',
          intent,
          outcome,
          amount: 1,
          totalAmount: goldReward,
          timestamp: currentNow
        })
      }
    };

    const updated = await Character.findOneAndUpdate(filter, update, { returnDocument: 'after' });

    if (!updated) {
      const latest = await Character.findOne({ accountId });
      if (!latest) {
        throw { statusCode: 404, errorCode: 'CHARACTER_NOT_FOUND', message: 'No character found for this account.' };
      }
      const recorded = findReceipt(latest, canonicalTxId);
      if (recorded) {
        return MissionClaimService.#replayClaim(latest, recorded, canonicalTxId, intent);
      }
      if ((latest.appliedMissionClaims || []).includes(canonicalClaimKey)) {
        throw {
          statusCode: 409,
          errorCode: 'MISSION_ALREADY_CLAIMED',
          message: `Mission instance '${canonicalClaimKey}' has already been claimed.`
        };
      }
      if (mission.type === 'Semanal' && latest.weeklyMissions?.weekId !== weeklyWindow.weekId) {
        throw {
          statusCode: 409,
          errorCode: 'MISSION_EXPIRED',
          message: `Weekly mission '${canonicalMissionId}' expired at cycle reset.`
        };
      }
      if (latest.inventory?.pendingReservation) {
        throw {
          statusCode: 409,
          errorCode: 'RESERVATION_PENDING',
          message: 'Cannot claim mission rewards while a raid reservation is pending.'
        };
      }
      throw { statusCode: 409, errorCode: 'REVISION_CONFLICT', message: 'Revision conflict during mission claim.' };
    }

    EconomyTelemetry.recordMissionReward(updated, {
      missionId: canonicalMissionId,
      claimKey: canonicalClaimKey,
      gold: goldReward
    });

    return claimResponse(updated, {
      transactionId: canonicalTxId,
      missionId: canonicalMissionId,
      claimKey: canonicalClaimKey,
      goldGranted: goldReward,
      alreadySecured: false,
      grantedGems: grantedGems || undefined,
      loadout: serializedNextLoadout || undefined
    });
  }

  static #replayClaim(character, receipt, transactionId, expectedIntent) {
    if (receipt.type !== 'mission_claim' || JSON.stringify(receipt.intent) !== JSON.stringify(expectedIntent)) {
      throw {
        statusCode: 409,
        errorCode: 'TRANSACTION_ID_REUSED',
        message: 'Transaction ID was previously applied with a different operation or parameters.'
      };
    }
    const storedOutcome = receipt.outcome;
    return claimResponse(character, {
      transactionId,
      missionId: expectedIntent.missionId,
      claimKey: expectedIntent.claimKey,
      goldGranted: storedOutcome?.goldGranted ?? receipt.totalAmount ?? 0,
      alreadySecured: true,
      grantedGems: storedOutcome?.grantedGems,
      loadout: storedOutcome?.loadout
    });
  }
}

module.exports = MissionClaimService;
