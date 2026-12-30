'use strict';

/**
 * Authoritative mission reward catalog mirroring Unity MissionDefinition assets
 * (Project Grimhold/Assets/Scriptable Objects/Missions/**).
 * Clients never declare gold rewards; the server resolves goldReward exclusively by missionId.
 * Parity is verified automatically by backend/tests/mission.catalog.parity.test.js.
 */
const MISSION_CATALOG = Object.freeze({
  // Canonical Rank E daily contracts (Contratos Diarios — Rango E)
  CON_E_001: Object.freeze({ type: 'Normal', rank: 'E', goldReward: 20 }),
  CON_E_002: Object.freeze({ type: 'Normal', rank: 'E', goldReward: 30 }),
  CON_E_003: Object.freeze({ type: 'Normal', rank: 'E', goldReward: 15 }),
  CON_E_004: Object.freeze({ type: 'Normal', rank: 'E', goldReward: 20 }),
  CON_E_005: Object.freeze({ type: 'Normal', rank: 'E', goldReward: 20 }),
  CON_E_006: Object.freeze({ type: 'Normal', rank: 'E', goldReward: 35 }),

  // Canonical Rank D daily contracts (GD-31 — Contratos Diarios Rango D y Rango C)
  CON_D_001: Object.freeze({ type: 'Normal', rank: 'D', goldReward: 45, xpReward: 110, guildReputationReward: 12 }),
  CON_D_002: Object.freeze({ type: 'Normal', rank: 'D', goldReward: 40, xpReward: 100, guildReputationReward: 12 }),
  CON_D_003: Object.freeze({ type: 'Normal', rank: 'D', goldReward: 50, xpReward: 120, guildReputationReward: 14 }),
  CON_D_004: Object.freeze({ type: 'Normal', rank: 'D', goldReward: 55, xpReward: 130, guildReputationReward: 15 }),
  CON_D_005: Object.freeze({ type: 'Normal', rank: 'D', goldReward: 65, xpReward: 150, guildReputationReward: 18 }),
  CON_D_006: Object.freeze({
    type: 'Normal',
    rank: 'D',
    goldReward: 60,
    xpReward: 150,
    guildReputationReward: 16,
    itemRewards: Object.freeze([Object.freeze({ lootId: 'RES_RUNE_FRAGMENT', amount: 2 })])
  }),

  // Canonical Rank C daily contracts (GD-31 — Contratos Diarios Rango D y Rango C)
  CON_C_001: Object.freeze({ type: 'Normal', rank: 'C', goldReward: 130, xpReward: 320, guildReputationReward: 35 }),
  CON_C_002: Object.freeze({
    type: 'Normal',
    rank: 'C',
    goldReward: 160,
    xpReward: 380,
    guildReputationReward: 40,
    itemRewards: Object.freeze([Object.freeze({ lootId: 'RES_ATTUNEMENT_GEM', amount: 1 })])
  }),
  CON_C_003: Object.freeze({ type: 'Normal', rank: 'C', goldReward: 170, xpReward: 400, guildReputationReward: 45 }),
  CON_C_004: Object.freeze({ type: 'Normal', rank: 'C', goldReward: 130, xpReward: 300, guildReputationReward: 35 }),
  CON_C_005: Object.freeze({ type: 'Normal', rank: 'C', goldReward: 150, xpReward: 360, guildReputationReward: 40 }),
  CON_C_006: Object.freeze({ type: 'Normal', rank: 'C', goldReward: 120, xpReward: 300, guildReputationReward: 35 }),

  // Provisional Weekly Missions pool (9 templates -> 7 active globally per cycle, US-99 / TASK-378)
  SEM_001: Object.freeze({
    type: 'Semanal',
    rank: 'E',
    goldReward: 120,
    xpReward: 200,
    guildReputationReward: 25,
    objective: Object.freeze({ family: 'EliminacionPvE', targetId: '', requiredAmount: 15 })
  }),
  SEM_002: Object.freeze({
    type: 'Semanal',
    rank: 'E',
    goldReward: 150,
    xpReward: 250,
    guildReputationReward: 30,
    gemReward: Object.freeze({ family: 'conventional', size: 'SHARD', amount: 1 }),
    objective: Object.freeze({ family: 'Extraccion', targetId: '', requiredAmount: 3 })
  }),
  SEM_003: Object.freeze({
    type: 'Semanal',
    rank: 'E',
    goldReward: 100,
    xpReward: 180,
    guildReputationReward: 20,
    objective: Object.freeze({ family: 'Exploracion', targetId: '', requiredAmount: 5 })
  }),
  SEM_004: Object.freeze({
    type: 'Semanal',
    rank: 'E',
    goldReward: 110,
    xpReward: 180,
    guildReputationReward: 25,
    gemReward: Object.freeze({ family: 'conventional', size: 'FRAGMENT', amount: 1 }),
    objective: Object.freeze({ family: 'Interaccion', targetId: '', requiredAmount: 6 })
  }),
  SEM_005: Object.freeze({
    type: 'Semanal',
    rank: 'E',
    goldReward: 200,
    xpReward: 350,
    guildReputationReward: 40,
    gemReward: Object.freeze({ family: 'elemental', size: 'GEM', amount: 1 }),
    objective: Object.freeze({ family: 'EliminacionPvE', targetId: '', requiredAmount: 25 })
  }),
  SEM_006: Object.freeze({
    type: 'Semanal',
    rank: 'E',
    goldReward: 90,
    xpReward: 120,
    guildReputationReward: 20,
    objective: Object.freeze({ family: 'ActividadPueblo', targetId: 'TOWN_TRADE', requiredAmount: 3 })
  }),
  SEM_007: Object.freeze({
    type: 'Semanal',
    rank: 'E',
    goldReward: 130,
    xpReward: 160,
    guildReputationReward: 25,
    gemReward: Object.freeze({ family: 'conventional', size: 'FRAGMENT', amount: 1 }),
    objective: Object.freeze({ family: 'ActividadPueblo', targetId: 'TOWN_UPGRADE', requiredAmount: 2 })
  }),
  SEM_008: Object.freeze({
    type: 'Semanal',
    rank: 'E',
    goldReward: 140,
    xpReward: 180,
    guildReputationReward: 30,
    gemReward: Object.freeze({ family: 'conventional', size: 'SHARD', amount: 1 }),
    objective: Object.freeze({ family: 'ActividadPueblo', targetId: 'TOWN_GEM_OPERATION', requiredAmount: 2 })
  }),
  SEM_009: Object.freeze({
    type: 'Semanal',
    rank: 'E',
    goldReward: 160,
    xpReward: 220,
    guildReputationReward: 35,
    gemReward: Object.freeze({ family: 'elemental', size: 'GEM', amount: 1 }),
    objective: Object.freeze({ family: 'ActividadPueblo', targetId: 'TOWN_GEM_FUSION', requiredAmount: 1 })
  }),

  // [PLACEHOLDER] Narrative chain test missions (US-100 / TASK-380)
  NAR_PH_001: Object.freeze({
    type: 'Unica',
    rank: 'E',
    goldReward: 75,
    xpReward: 50,
    guildReputationReward: 25,
    chainId: 'CHAIN_PLACEHOLDER_01',
    chainStepIndex: 0
  }),
  NAR_PH_002: Object.freeze({
    type: 'Unica',
    rank: 'E',
    goldReward: 125,
    xpReward: 75,
    guildReputationReward: 35,
    chainId: 'CHAIN_PLACEHOLDER_01',
    chainStepIndex: 1
  }),
  NAR_PH_003: Object.freeze({
    type: 'Unica',
    rank: 'E',
    goldReward: 200,
    xpReward: 100,
    guildReputationReward: 50,
    chainId: 'CHAIN_PLACEHOLDER_01',
    chainStepIndex: 2
  })
});

function getMissionDefinition(missionId) {
  if (typeof missionId !== 'string' || !missionId.trim()) return null;
  const key = missionId.trim();
  return Object.hasOwn(MISSION_CATALOG, key) ? MISSION_CATALOG[key] : null;
}

function getWeeklyMissionPool() {
  return Object.entries(MISSION_CATALOG)
    .filter(([, def]) => def.type === 'Semanal')
    .sort(([idA], [idB]) => (idA < idB ? -1 : idA > idB ? 1 : 0))
    .map(([missionId, def]) => ({ missionId, ...def }));
}

module.exports = {
  MISSION_CATALOG,
  getMissionDefinition,
  getWeeklyMissionPool
};
