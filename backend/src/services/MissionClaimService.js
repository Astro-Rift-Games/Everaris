'use strict';

const Character = require('../models/Character');
const { getMissionDefinition, getWeeklyMissionPool } = require('../config/missionCatalog');
const { receiptPush, watermarkUpdate, assertWithinRetention } = require('./ShopReceiptRetention');
const EconomyTelemetry = require('./EconomyTelemetry');
const { requireMigratedInventory, inventoryVersion, inventoryItems, serializeItems, receiveItem, copyEntry } = require('./InventoryEntries');
const { normalizeLootId } = require('./InventoryLootIdNormalizer');
const { isProvenanceStackable, PROVENANCE_SCHEMA, provenanceKey, validStoredProvenance } = require('./ItemProvenance');
const {
  TRACEABILITY_SCHEMA,
  createTownTraceability,
  takeLotsMatching,
  validLots,
  legacyFromV7Provenance
} = require('./LootTraceability');
const { GEM_INSTANCE_SCHEMA } = require('./ItemInstances');
const { resolveGemReward } = require('./GemRewards');
const { computeWeeklyWindow, selectGlobalWeeklyMissionIds } = require('./WeeklyMissionRotationService');
const WeeklyMissionService = require('./WeeklyMissionService');
const { getChainForMission } = require('../config/narrativeChainCatalog');
const NarrativeChainService = require('./NarrativeChainService');

const MAX_DELIVERED_LINES = 30;
const MAX_DELIVERED_AMOUNT = 999 * 30;
const DELIVERY_KEYS = ['lootId', 'amount', 'origin', 'expeditionId'];
const validationFailed = () => { throw { statusCode: 400, errorCode: 'VALIDATION_FAILED', message: 'Invalid mission claim parameters.' }; };

function findReceipt(character, transactionId) {
  return (character.appliedShopReceipts || []).find(r => r.transactionId === transactionId);
}

/**
 * Canonical delivery of a claim (Sprint 21 T6 / I3): `[{ lootId, amount, origin, expeditionId }]` of stackable units, merged by
 * (lootId, provenance) and sorted. From schema 7 every line must name its exact provenance (origin 'town' with '' or 'dungeon' with a
 * non-empty expedition); before it the provenance fields are ignored and lines are `{ lootId, amount }`. Anything malformed, any
 * equipment/gem lootId and more than 30 lines is VALIDATION_FAILED. Returns null when nothing is delivered.
 */
function canonicalDelivery(deliveredItems, version) {
  if (deliveredItems === undefined || deliveredItems === null) return null;
  if (!Array.isArray(deliveredItems) || deliveredItems.length > MAX_DELIVERED_LINES) validationFailed();
  const merged = new Map();
  for (const line of deliveredItems) {
    if (line === null || typeof line !== 'object' || Array.isArray(line) || Object.keys(line).some(key => !DELIVERY_KEYS.includes(key)) ||
        typeof line.lootId !== 'string' || !line.lootId.trim() || !Number.isSafeInteger(line.amount) || line.amount < 1 || line.amount > MAX_DELIVERED_AMOUNT) validationFailed();
    const lootId = normalizeLootId(line.lootId.trim());
    if (!isProvenanceStackable(PROVENANCE_SCHEMA, lootId)) validationFailed();
    let entry = { lootId, amount: line.amount };
    if (version >= PROVENANCE_SCHEMA) {
      const complete = (line.origin === 'town' && line.expeditionId === '') || (line.origin === 'dungeon' && typeof line.expeditionId === 'string' && line.expeditionId.length > 0);
      if (!complete || !validStoredProvenance(line)) validationFailed();
      entry = { ...entry, origin: line.origin, expeditionId: line.expeditionId };
    }
    const key = `${lootId}|${version >= PROVENANCE_SCHEMA ? provenanceKey(entry) : ''}`;
    const existing = merged.get(key);
    if (existing) existing.amount += entry.amount; else merged.set(key, entry);
  }
  if (merged.size === 0) return null;
  return [...merged.values()].sort((a, b) => (a.lootId < b.lootId ? -1 : a.lootId > b.lootId ? 1 : 0) ||
    ((a.origin ?? '') < (b.origin ?? '') ? -1 : (a.origin ?? '') > (b.origin ?? '') ? 1 : 0) || ((a.expeditionId ?? '') < (b.expeditionId ?? '') ? -1 : (a.expeditionId ?? '') > (b.expeditionId ?? '') ? 1 : 0));
}

// Removes the delivered units from the loadout (never the stash), lowest slot first within the exact provenance; null when any line cannot be met.
function consumeDelivery(loadout, delivery, version) {
  const next = structuredClone(loadout);
  for (const line of delivery) {
    if (version >= TRACEABILITY_SCHEMA) {
      const stacks = next.filter(item => normalizeLootId(item.lootId) === line.lootId)
        .sort((a, b) => (a.slot ?? 0) - (b.slot ?? 0));
      const predicate = lot => line.origin === 'town'
        ? lot.origin === 'town'
        : lot.origin === 'dungeon' && (lot.firstExtractionRunId || lot.acquisitionRunId) === line.expeditionId;
      let remaining = line.amount;
      for (const item of stacks) {
        if (remaining === 0) break;
        const lots = validLots(item.lots, item.amount) ? item.lots : legacyFromV7Provenance(item);
        const { taken, remaining: nextLots } = takeLotsMatching(lots, predicate, remaining);
        const takenCount = taken.reduce((sum, lot) => sum + lot.amount, 0);
        if (takenCount === 0) continue;
        remaining -= takenCount;
        item.lots = nextLots;
        item.amount -= takenCount;
        if (item.amount === 0) next.splice(next.indexOf(item), 1);
      }
      if (remaining > 0) return null;
      continue;
    }
    const stacks = next.filter(item => normalizeLootId(item.lootId) === line.lootId && (version < PROVENANCE_SCHEMA || provenanceKey(item) === provenanceKey(line)))
      .sort((a, b) => (a.slot ?? 0) - (b.slot ?? 0));
    if (stacks.reduce((sum, item) => sum + item.amount, 0) < line.amount) return null;
    let remaining = line.amount;
    for (const item of stacks) {
      const taken = Math.min(item.amount, remaining);
      item.amount -= taken; remaining -= taken;
      if (item.amount === 0) next.splice(next.indexOf(item), 1);
      if (remaining === 0) break;
    }
  }
  return next;
}

const deliveryUnavailable = () => ({ statusCode: 409, errorCode: 'MISSION_DELIVERY_ITEMS_UNAVAILABLE', message: 'The delivered items are not in the loadout with that provenance.' });

function claimResponse(character, { transactionId, missionId, claimKey, goldGranted, alreadySecured, deliveredItems, grantedGems, grantedItems, loadout, stash, narrativeChain }) {
  const hasAuthoritativeLists = Boolean(deliveredItems || grantedItems);
  return {
    alreadySecured,
    transactionId,
    missionId,
    claimKey,
    goldGranted,
    currency: character.inventory?.currency || 0,
    revision: character.revision || 0,
    ...(deliveredItems ? { deliveredItems } : {}),
    // Return both post-claim lists when delivery or itemRewards touched inventory so Unity's hydration always converges both Loadout and Stash.
    ...(hasAuthoritativeLists ? { stash: stash || inventoryItems(character, 'stash'), loadout: loadout || inventoryItems(character, 'loadout') } : {}),
    ...(grantedGems ? { grantedGems } : {}),
    ...(grantedItems ? { grantedItems } : {}),
    ...(!hasAuthoritativeLists && loadout ? { loadout } : {}),
    ...(narrativeChain ? { narrativeChain } : {})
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
    { transactionId, missionId, claimKey, expectedRevision, deliveredItems } = {},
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

    const version = inventoryVersion(character);
    const delivery = canonicalDelivery(deliveredItems, version);
    const intent = { missionId: canonicalMissionId, claimKey: canonicalClaimKey, ...(delivery ? { deliveredItems: delivery } : {}) };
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

    let chainUpdate = null;
    if (mission.type === 'Unica') {
      const chainInfo = getChainForMission(canonicalMissionId);
      if (chainInfo) {
        chainUpdate = NarrativeChainService.buildNextNarrativeChains(character, chainInfo, canonicalMissionId, currentNow);
      }
    }

    // The delivered units must be in the loadout with that exact provenance; the same guarded write that credits the gold removes them.
    let nextLoadout = null;
    let nextStash = null;
    let loadoutModified = false;
    let stashModified = false;
    if (delivery) {
      requireMigratedInventory(character);
      nextLoadout = consumeDelivery(inventoryItems(character, 'loadout'), delivery, version);
      if (!nextLoadout) throw deliveryUnavailable();
      loadoutModified = true;
    }

    const goldReward = Number.isSafeInteger(mission.goldReward) && mission.goldReward > 0 ? mission.goldReward : 0;
    const currentCurrency = character.inventory?.currency || 0;
    if (!Number.isSafeInteger(currentCurrency + goldReward)) {
      throw { statusCode: 400, errorCode: 'INTEGER_OVERFLOW', message: 'Calculated currency causes integer overflow.' };
    }

    let grantedGems = null;
    if (mission.gemReward) {
      if (version < GEM_INSTANCE_SCHEMA) {
        throw { statusCode: 409, errorCode: 'INVENTORY_MIGRATION_REQUIRED', message: 'Inventory migration is required.' };
      }
      const resolvedGems = resolveGemReward(mission.gemReward, {
        origin: 'town',
        ...(version >= TRACEABILITY_SCHEMA ? { traceability: createTownTraceability(character._id ? character._id.toString() : '') } : {}),
        ...(rng ? { rng } : {})
      });
      nextLoadout = nextLoadout || inventoryItems(character, 'loadout');
      const resolvedIds = new Set(resolvedGems.map(entry => entry.instance.instanceId));
      for (const gemEntry of resolvedGems) {
        receiveItem(nextLoadout, 'loadout', gemEntry, version);
      }
      loadoutModified = true;
      grantedGems = nextLoadout
        .filter(entry => resolvedIds.has(entry.instance?.instanceId))
        .map(copyEntry);
    }

    let grantedItems = null;
    if (Array.isArray(mission.itemRewards) && mission.itemRewards.length > 0) {
      if (version >= PROVENANCE_SCHEMA) {
        requireMigratedInventory(character);
      }
      nextLoadout = nextLoadout || inventoryItems(character, 'loadout');
      const acquiredByPlayerId = character._id ? character._id.toString() : '';
      grantedItems = [];
      for (const reward of mission.itemRewards) {
        const rewardLootId = normalizeLootId(reward.lootId);
        const buildEntry = () => ({
          lootId: rewardLootId,
          amount: reward.amount,
          ...(version >= PROVENANCE_SCHEMA ? { origin: 'town', expeditionId: '' } : {}),
          ...(version >= TRACEABILITY_SCHEMA ? { lots: [{ amount: reward.amount, ...createTownTraceability(acquiredByPlayerId) }] } : {})
        });
        try {
          receiveItem(nextLoadout, 'loadout', buildEntry(), version, { acquiredByPlayerId });
          loadoutModified = true;
          grantedItems.push({ lootId: rewardLootId, amount: reward.amount, destination: 'loadout' });
        } catch (err) {
          if (err?.errorCode !== 'INVENTORY_FULL') {
            throw err;
          }
          nextStash = nextStash || inventoryItems(character, 'stash');
          receiveItem(nextStash, 'stash', buildEntry(), version, { acquiredByPlayerId });
          stashModified = true;
          grantedItems.push({ lootId: rewardLootId, amount: reward.amount, destination: 'stash' });
        }
      }
    }

    const serializedNextLoadout = loadoutModified ? serializeItems(nextLoadout, true, version) : null;
    const serializedNextStash = stashModified ? serializeItems(nextStash, true, version) : null;
    const nextCurrency = currentCurrency + goldReward;
    const nextRevision = expectedRevision + 1;
    const outcome = {
      goldGranted: goldReward,
      currency: nextCurrency,
      revision: nextRevision,
      ...(grantedGems ? { grantedGems } : {}),
      ...(grantedItems ? { grantedItems } : {}),
      ...(serializedNextLoadout && (grantedGems || grantedItems) ? { loadout: serializedNextLoadout } : {}),
      ...(serializedNextStash && grantedItems ? { stash: serializedNextStash } : {}),
      ...(chainUpdate ? { narrativeChain: chainUpdate.updatedChainState } : {})
    };

    const filter = {
      accountId,
      revision: expectedRevision,
      'inventory.pendingReservation': null,
      appliedMissionClaims: { $ne: canonicalClaimKey },
      'appliedShopReceipts.transactionId': { $ne: canonicalTxId }
    };
    const updateSet = {};
    if (loadoutModified && nextLoadout) {
      updateSet['inventory.loadout'] = nextLoadout;
    }
    if (stashModified && nextStash) {
      updateSet['inventory.stash'] = nextStash;
    }
    if (chainUpdate) {
      updateSet.narrativeChains = chainUpdate.nextNarrativeChains;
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
      deliveredItems: delivery,
      grantedGems: grantedGems || undefined,
      grantedItems: grantedItems || undefined,
      loadout: serializedNextLoadout || undefined,
      stash: serializedNextStash || undefined,
      narrativeChain: chainUpdate ? chainUpdate.updatedChainState : undefined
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
      deliveredItems: expectedIntent.deliveredItems,
      grantedGems: storedOutcome?.grantedGems,
      grantedItems: storedOutcome?.grantedItems,
      loadout: storedOutcome?.loadout,
      stash: storedOutcome?.stash,
      narrativeChain: storedOutcome?.narrativeChain
    });
  }
}

module.exports = MissionClaimService;
