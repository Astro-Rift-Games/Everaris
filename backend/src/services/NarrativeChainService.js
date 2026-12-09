'use strict';

const Character = require('../models/Character');
const {
  getNarrativeChainCatalog,
  reconcileChainProgress
} = require('../config/narrativeChainCatalog');

/**
 * Authoritative service for NPC narrative chain progress (US-100 / TASK-380).
 *
 * Invariants:
 * 1. GET /character/me/missions/chains is purely read-only (never increments revision).
 * 2. Step N requires step N-1 to already be claimed (present in appliedMissionClaims or narrativeChains).
 * 3. Reconciles appliedMissionClaims so legacy characters without narrativeChains still compute valid state.
 */
class NarrativeChainService {
  static async getChainsState(accountId) {
    const character = await Character.findOne({ accountId }).lean();
    if (!character) {
      throw { statusCode: 404, errorCode: 'CHARACTER_NOT_FOUND', message: 'No character found for this account.' };
    }

    const storedChains = Array.isArray(character.narrativeChains) ? character.narrativeChains : [];
    const claims = Array.isArray(character.appliedMissionClaims) ? character.appliedMissionClaims : [];

    const chains = getNarrativeChainCatalog().map(chain => {
      const stored = storedChains.find(entry => entry.chainId === chain.chainId) || null;
      return reconcileChainProgress(chain, stored, claims);
    });

    return { chains };
  }

  static buildNextNarrativeChains(character, chainInfo, missionId, now = new Date()) {
    const { chain, stepIndex } = chainInfo;
    const storedChains = Array.isArray(character.narrativeChains) ? character.narrativeChains : [];
    const claims = Array.isArray(character.appliedMissionClaims) ? character.appliedMissionClaims : [];
    const storedEntry = storedChains.find(entry => entry.chainId === chain.chainId) || null;

    if (stepIndex > 0) {
      const prerequisiteMissionId = chain.steps[stepIndex - 1];
      const preState = reconcileChainProgress(chain, storedEntry, claims);
      if (!preState.claimedMissionIds.includes(prerequisiteMissionId)) {
        throw {
          statusCode: 409,
          errorCode: 'CHAIN_PREREQUISITE_NOT_MET',
          message: `Cannot claim '${missionId}' before claiming prerequisite '${prerequisiteMissionId}' in chain '${chain.chainId}'.`
        };
      }
    }

    const updatedClaims = [...claims];
    if (!updatedClaims.includes(missionId)) {
      updatedClaims.push(missionId);
    }

    const nextProgress = reconcileChainProgress(chain, storedEntry, updatedClaims);
    const completedAt = nextProgress.isCompleted ? (storedEntry?.completedAt || now) : null;
    const nextEntry = {
      chainId: chain.chainId,
      claimedMissionIds: nextProgress.claimedMissionIds,
      currentStepIndex: nextProgress.currentStepIndex,
      completedAt,
      updatedAt: now
    };

    const nextNarrativeChains = storedChains
      .filter(entry => entry.chainId !== chain.chainId)
      .map(entry => ({
        chainId: entry.chainId,
        claimedMissionIds: Array.isArray(entry.claimedMissionIds) ? [...entry.claimedMissionIds] : [],
        currentStepIndex: entry.currentStepIndex ?? 0,
        completedAt: entry.completedAt || null,
        updatedAt: entry.updatedAt || null
      }));
    nextNarrativeChains.push(nextEntry);

    return {
      nextNarrativeChains,
      updatedChainState: {
        ...nextProgress,
        completedAt,
        updatedAt: now
      }
    };
  }
}

module.exports = NarrativeChainService;
