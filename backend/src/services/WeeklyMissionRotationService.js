'use strict';

const env = require('../config/env');
const { getWeeklyMissionPool } = require('../config/missionCatalog');

const MS_PER_MINUTE = 60 * 1000;
const MS_PER_DAY = 24 * 60 * MS_PER_MINUTE;

function getDefaultConfig() {
  return {
    resetDayUtc: env.weeklyMissionResetDayUtc,
    resetHourUtc: env.weeklyMissionResetHourUtc,
    resetMinuteUtc: env.weeklyMissionResetMinuteUtc,
    activeCount: env.weeklyMissionActiveCount,
    durationDays: env.weeklyMissionDurationDays
  };
}

function normalizeConfig(config) {
  const defaults = getDefaultConfig();
  const merged = { ...defaults, ...(config || {}) };
  return {
    resetDayUtc: Number.isSafeInteger(merged.resetDayUtc) && merged.resetDayUtc >= 0 && merged.resetDayUtc <= 6
      ? merged.resetDayUtc
      : 1,
    resetHourUtc: Number.isSafeInteger(merged.resetHourUtc) && merged.resetHourUtc >= 0 && merged.resetHourUtc <= 23
      ? merged.resetHourUtc
      : 0,
    resetMinuteUtc: Number.isSafeInteger(merged.resetMinuteUtc) && merged.resetMinuteUtc >= 0 && merged.resetMinuteUtc <= 59
      ? merged.resetMinuteUtc
      : 0,
    activeCount: Number.isSafeInteger(merged.activeCount) && merged.activeCount >= 1 ? merged.activeCount : 7,
    durationDays: Number.isSafeInteger(merged.durationDays) && merged.durationDays >= 1 ? merged.durationDays : 7
  };
}

/**
 * Unsigned 32-bit FNV-1a over UTF-16 code units (ASCII-identical to C# char iteration).
 * Ensures global weekly selection parity between Node.js and Unity C#.
 */
function fnv1a32(value) {
  const input = String(value ?? '');
  let hash = 2166136261;
  for (let i = 0; i < input.length; i++) {
    hash ^= input.charCodeAt(i);
    hash = Math.imul(hash, 16777619) >>> 0;
  }
  return hash >>> 0;
}

/**
 * Computes the fixed UTC weekly cycle window containing `now`.
 * Default anchor: Monday 00:00 UTC, 7-day duration.
 */
function computeWeeklyWindow(now = new Date(), config = null) {
  const resolved = normalizeConfig(config);
  const utcNow = now instanceof Date ? now : new Date(now);
  const nowMs = utcNow.getTime();

  const candidateDayStart = Date.UTC(
    utcNow.getUTCFullYear(),
    utcNow.getUTCMonth(),
    utcNow.getUTCDate(),
    resolved.resetHourUtc,
    resolved.resetMinuteUtc,
    0,
    0
  );
  const daysSinceResetDay = (utcNow.getUTCDay() - resolved.resetDayUtc + 7) % 7;
  let cycleStartMs = candidateDayStart - daysSinceResetDay * MS_PER_DAY;
  if (cycleStartMs > nowMs) {
    cycleStartMs -= resolved.durationDays * MS_PER_DAY;
  }

  const cycleStartUtc = new Date(cycleStartMs);
  const expiresAtUtc = new Date(cycleStartMs + resolved.durationDays * MS_PER_DAY);
  const weekId = `${cycleStartUtc.toISOString().slice(0, 16)}Z`;
  const remainingSeconds = Math.max(0, Math.floor((expiresAtUtc.getTime() - nowMs) / 1000));

  return {
    weekId,
    cycleStartUtc,
    expiresAtUtc,
    remainingSeconds
  };
}

/**
 * Deterministically selects `activeCount` unique weekly mission IDs for the given cycle window
 * across the entire server population.
 */
function selectGlobalWeeklyMissionIds(window, config = null, pool = null) {
  const resolved = normalizeConfig(config);
  const sourcePool = Array.isArray(pool) ? pool : getWeeklyMissionPool();
  if (!window || !window.weekId || sourcePool.length === 0) return [];

  const targetCount = Math.min(resolved.activeCount, sourcePool.length);
  return [...sourcePool]
    .sort((a, b) => {
      const idA = a.missionId;
      const idB = b.missionId;
      const hashA = fnv1a32(`weekly:${window.weekId}:${idA}`);
      const hashB = fnv1a32(`weekly:${window.weekId}:${idB}`);
      if (hashA !== hashB) return hashA < hashB ? -1 : 1;
      return idA < idB ? -1 : idA > idB ? 1 : 0;
    })
    .slice(0, targetCount)
    .map(entry => entry.missionId);
}

module.exports = {
  getDefaultConfig,
  normalizeConfig,
  fnv1a32,
  computeWeeklyWindow,
  selectGlobalWeeklyMissionIds
};
