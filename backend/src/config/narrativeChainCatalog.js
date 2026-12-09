'use strict';

/**
 * Authoritative NPC narrative chain catalog mirroring Unity NarrativeChainDefinition assets
 * (Project Grimhold/Assets/Scriptable Objects/Missions/Narrative/**).
 *
 * Steps within each chain are ordered sequentially. Unlocking step N requires claiming step N-1
 * (plus RankRequired enforcement on the client & future rank checks if added).
 */
const NARRATIVE_CHAIN_CATALOG = Object.freeze({
  CHAIN_PLACEHOLDER_01: Object.freeze({
    chainId: 'CHAIN_PLACEHOLDER_01',
    npcId: 'town_trainer_npc',
    isPlaceholder: true,
    steps: Object.freeze(['NAR_PH_001', 'NAR_PH_002', 'NAR_PH_003'])
  })
});

function getNarrativeChainCatalog() {
  return Object.values(NARRATIVE_CHAIN_CATALOG);
}

function getNarrativeChain(chainId) {
  if (typeof chainId !== 'string' || !chainId.trim()) return null;
  const key = chainId.trim();
  return Object.hasOwn(NARRATIVE_CHAIN_CATALOG, key) ? NARRATIVE_CHAIN_CATALOG[key] : null;
}

function getChainForMission(missionId) {
  if (typeof missionId !== 'string' || !missionId.trim()) return null;
  const key = missionId.trim();
  for (const chain of Object.values(NARRATIVE_CHAIN_CATALOG)) {
    const stepIndex = chain.steps.indexOf(key);
    if (stepIndex !== -1) {
      return { chain, stepIndex };
    }
  }
  return null;
}

function getPrerequisiteMissionId(missionId) {
  const info = getChainForMission(missionId);
  if (!info || info.stepIndex <= 0) return null;
  return info.chain.steps[info.stepIndex - 1];
}

/**
 * Computes the canonical chain state by reconciling stored chain progress with durable appliedMissionClaims.
 * Preserves sequential order and gracefully handles legacy characters that lack narrativeChains entries.
 */
function reconcileChainProgress(chain, storedEntry, appliedMissionClaims = []) {
  const claimSet = new Set(Array.isArray(appliedMissionClaims) ? appliedMissionClaims : []);
  const storedClaimed = Array.isArray(storedEntry?.claimedMissionIds) ? storedEntry.claimedMissionIds : [];
  for (const id of storedClaimed) {
    if (typeof id === 'string' && id.trim()) {
      claimSet.add(id.trim());
    }
  }

  const claimedMissionIds = [];
  for (const stepMissionId of chain.steps) {
    if (claimSet.has(stepMissionId)) {
      claimedMissionIds.push(stepMissionId);
    }
  }

  let currentStepIndex = 0;
  while (currentStepIndex < chain.steps.length && claimedMissionIds.includes(chain.steps[currentStepIndex])) {
    currentStepIndex += 1;
  }

  const isCompleted = currentStepIndex >= chain.steps.length;
  const nextMissionId = isCompleted ? null : chain.steps[currentStepIndex];

  return {
    chainId: chain.chainId,
    npcId: chain.npcId,
    isPlaceholder: Boolean(chain.isPlaceholder),
    totalSteps: chain.steps.length,
    claimedMissionIds,
    currentStepIndex,
    nextMissionId,
    isCompleted,
    completedAt: isCompleted ? (storedEntry?.completedAt || null) : null,
    updatedAt: storedEntry?.updatedAt || null
  };
}

module.exports = {
  NARRATIVE_CHAIN_CATALOG,
  getNarrativeChainCatalog,
  getNarrativeChain,
  getChainForMission,
  getPrerequisiteMissionId,
  reconcileChainProgress
};
