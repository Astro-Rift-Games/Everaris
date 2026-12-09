'use strict';

const Character = require('../models/Character');
const { getMissionDefinition, getWeeklyMissionPool } = require('../config/missionCatalog');
const { computeWeeklyWindow, selectGlobalWeeklyMissionIds } = require('./WeeklyMissionRotationService');

const MAX_PROCESSED_EVENT_IDS = 512;
const MAX_EXPIRED_HISTORY = 21;

const ALLOWED_WEEKLY_OBJECTIVE_FAMILIES = Object.freeze([
  'EliminacionPvE',
  'EliminacionEspecifica',
  'Exploracion',
  'Interaccion',
  'Obtencion',
  'ExtraccionDeObjetos',
  'Extraccion',
  'PvP',
  'ActividadPueblo'
]);

function buildInitialWeeklyEntries(missionIds) {
  return missionIds.map(missionId => {
    const def = getMissionDefinition(missionId);
    const requiredAmount = Math.max(1, def?.objective?.requiredAmount ?? 1);
    return {
      missionId,
      state: 'Activa',
      currentAmount: 0,
      requiredAmount,
      completedAt: null,
      claimedAt: null
    };
  });
}

function serializeWeeklyState(character, window, now, expiredFromPreviousCycle = [], extra = {}) {
  const wm = character.weeklyMissions || {};
  return {
    weekId: window.weekId,
    cycleStartUtc: window.cycleStartUtc.toISOString(),
    expiresAtUtc: window.expiresAtUtc.toISOString(),
    serverNowUtc: now.toISOString(),
    remainingSeconds: window.remainingSeconds,
    missions: (wm.missions || []).map(entry => ({
      missionId: entry.missionId,
      state: entry.state,
      currentAmount: entry.currentAmount,
      requiredAmount: entry.requiredAmount,
      completedAt: entry.completedAt ? new Date(entry.completedAt).toISOString() : null,
      claimedAt: entry.claimedAt ? new Date(entry.claimedAt).toISOString() : null
    })),
    expiredFromPreviousCycle,
    expiredHistory: (wm.expiredHistory || []).map(entry => ({
      weekId: entry.weekId,
      missionId: entry.missionId,
      previousState: entry.previousState,
      currentAmount: entry.currentAmount,
      requiredAmount: entry.requiredAmount,
      expiredAt: entry.expiredAt ? new Date(entry.expiredAt).toISOString() : null
    })),
    ...extra
  };
}

function collectExpiredEntries(previousWeekly, now) {
  if (!previousWeekly || !previousWeekly.weekId || !Array.isArray(previousWeekly.missions)) {
    return [];
  }
  const expired = [];
  for (const m of previousWeekly.missions) {
    if (m.state === 'Activa' || m.state === 'PendienteDeReclamar') {
      expired.push({
        weekId: previousWeekly.weekId,
        missionId: m.missionId,
        previousState: m.state,
        currentAmount: m.currentAmount ?? 0,
        requiredAmount: Math.max(1, m.requiredAmount ?? 1),
        expiredAt: now
      });
    }
  }
  return expired;
}

class WeeklyMissionService {
  /**
   * Ensures the character holds the active global cycle's weekly missions.
   * On rollover, any incomplete (Activa) or unclaimed (PendienteDeReclamar) missions from the prior cycle
   * are expired cleanly without incrementing inventory `revision`.
   */
  static async ensureActiveCycle(accountId, { now = new Date(), config = null } = {}) {
    const currentNow = now instanceof Date ? now : new Date(now);
    const window = computeWeeklyWindow(currentNow, config);
    const pool = getWeeklyMissionPool();
    const selectedIds = selectGlobalWeeklyMissionIds(window, config, pool);

    const character = await Character.findOne({ accountId });
    if (!character) {
      throw { statusCode: 404, errorCode: 'CHARACTER_NOT_FOUND', message: 'No character found for this account.' };
    }

    if (character.weeklyMissions?.weekId === window.weekId &&
        Array.isArray(character.weeklyMissions.missions) &&
        character.weeklyMissions.missions.length === selectedIds.length) {
      return { character, window, expiredFromPreviousCycle: [] };
    }

    const previousWeekly = character.weeklyMissions;
    const newlyExpired = collectExpiredEntries(previousWeekly, currentNow);
    const mergedHistory = [...(previousWeekly?.expiredHistory || []), ...newlyExpired].slice(-MAX_EXPIRED_HISTORY);
    const nextWeekly = {
      weekId: window.weekId,
      cycleStartUtc: window.cycleStartUtc,
      expiresAtUtc: window.expiresAtUtc,
      missions: buildInitialWeeklyEntries(selectedIds),
      processedEventIds: [],
      expiredHistory: mergedHistory
    };

    const updated = await Character.findOneAndUpdate(
      { accountId, 'weeklyMissions.weekId': { $ne: window.weekId } },
      { $set: { weeklyMissions: nextWeekly } },
      { returnDocument: 'after' }
    );

    if (updated) {
      return { character: updated, window, expiredFromPreviousCycle: newlyExpired };
    }

    const reloaded = await Character.findOne({ accountId });
    if (!reloaded) {
      throw { statusCode: 404, errorCode: 'CHARACTER_NOT_FOUND', message: 'No character found for this account.' };
    }
    return { character: reloaded, window, expiredFromPreviousCycle: [] };
  }

  static async getWeeklyState(accountId, opts = {}) {
    const now = opts.now instanceof Date ? opts.now : new Date(opts.now || Date.now());
    const { character, window, expiredFromPreviousCycle } = await WeeklyMissionService.ensureActiveCycle(accountId, {
      ...opts,
      now
    });
    return serializeWeeklyState(character, window, now, expiredFromPreviousCycle);
  }

  static async recordProgress(
    accountId,
    { eventId, family, targetId = '', amount = 1, occurredAtUtc = null } = {},
    opts = {}
  ) {
    if (typeof eventId !== 'string' || !eventId.trim() || eventId.length > 128 ||
        typeof family !== 'string' || !ALLOWED_WEEKLY_OBJECTIVE_FAMILIES.includes(family) ||
        typeof targetId !== 'string' || targetId.length > 128 ||
        !Number.isSafeInteger(amount) || amount < 1) {
      throw { statusCode: 400, errorCode: 'VALIDATION_FAILED', message: 'Invalid weekly mission progress payload.' };
    }

    const canonicalEventId = eventId.trim();
    const canonicalTargetId = targetId.trim();
    const now = opts.now instanceof Date ? opts.now : new Date(opts.now || Date.now());

    const { character, window, expiredFromPreviousCycle } = await WeeklyMissionService.ensureActiveCycle(accountId, {
      ...opts,
      now
    });

    if (occurredAtUtc !== null && occurredAtUtc !== undefined && occurredAtUtc !== '') {
      const occurredAt = new Date(occurredAtUtc);
      if (Number.isNaN(occurredAt.getTime())) {
        throw { statusCode: 400, errorCode: 'VALIDATION_FAILED', message: 'Invalid occurredAtUtc timestamp.' };
      }
      if (occurredAt < window.cycleStartUtc || occurredAt >= window.expiresAtUtc) {
        return serializeWeeklyState(character, window, now, expiredFromPreviousCycle, {
          ignoredExpired: true,
          deduplicated: false,
          changedMissionIds: []
        });
      }
    }

    if (now >= window.expiresAtUtc) {
      return serializeWeeklyState(character, window, now, expiredFromPreviousCycle, {
        ignoredExpired: true,
        deduplicated: false,
        changedMissionIds: []
      });
    }

    const wm = character.weeklyMissions;
    if ((wm.processedEventIds || []).includes(canonicalEventId)) {
      return serializeWeeklyState(character, window, now, expiredFromPreviousCycle, {
        ignoredExpired: false,
        deduplicated: true,
        changedMissionIds: []
      });
    }

    const nextMissions = (wm.missions || []).map(entry => ({
      missionId: entry.missionId,
      state: entry.state,
      currentAmount: entry.currentAmount,
      requiredAmount: entry.requiredAmount,
      completedAt: entry.completedAt,
      claimedAt: entry.claimedAt
    }));

    const changedMissionIds = [];
    for (const entry of nextMissions) {
      if (entry.state !== 'Activa') continue;
      const def = getMissionDefinition(entry.missionId);
      const obj = def?.objective;
      if (!obj || obj.family !== family) continue;
      if (obj.targetId && obj.targetId !== canonicalTargetId) continue;

      const nextAmount = Math.min(entry.requiredAmount, entry.currentAmount + amount);
      if (nextAmount !== entry.currentAmount || nextAmount >= entry.requiredAmount) {
        entry.currentAmount = nextAmount;
        if (nextAmount >= entry.requiredAmount) {
          entry.state = 'PendienteDeReclamar';
          entry.completedAt = now;
        }
        changedMissionIds.push(entry.missionId);
      }
    }

    const updated = await Character.findOneAndUpdate(
      {
        accountId,
        'weeklyMissions.weekId': window.weekId,
        'weeklyMissions.processedEventIds': { $ne: canonicalEventId }
      },
      {
        $set: { 'weeklyMissions.missions': nextMissions },
        $push: {
          'weeklyMissions.processedEventIds': {
            $each: [canonicalEventId],
            $slice: -MAX_PROCESSED_EVENT_IDS
          }
        }
      },
      { returnDocument: 'after' }
    );

    if (!updated) {
      const latest = await Character.findOne({ accountId });
      if (latest && latest.weeklyMissions?.weekId === window.weekId &&
          (latest.weeklyMissions.processedEventIds || []).includes(canonicalEventId)) {
        return serializeWeeklyState(latest, window, now, expiredFromPreviousCycle, {
          ignoredExpired: false,
          deduplicated: true,
          changedMissionIds: []
        });
      }
      // Concurrent rollover occurred while applying progress; do not leak progress across cycle boundary
      return serializeWeeklyState(latest || character, window, now, expiredFromPreviousCycle, {
        ignoredExpired: true,
        deduplicated: false,
        changedMissionIds: []
      });
    }

    return serializeWeeklyState(updated, window, now, expiredFromPreviousCycle, {
      ignoredExpired: false,
      deduplicated: false,
      changedMissionIds
    });
  }
}

WeeklyMissionService.ALLOWED_WEEKLY_OBJECTIVE_FAMILIES = ALLOWED_WEEKLY_OBJECTIVE_FAMILIES;

module.exports = WeeklyMissionService;
