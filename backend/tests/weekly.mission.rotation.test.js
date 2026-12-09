'use strict';

const test = require('node:test');
const assert = require('node:assert/strict');

const {
  computeWeeklyWindow,
  selectGlobalWeeklyMissionIds,
  fnv1a32
} = require('../src/services/WeeklyMissionRotationService');
const { getWeeklyMissionPool } = require('../src/config/missionCatalog');

test('weekly mission pool has 9 templates and global selection picks 7 deterministically', () => {
  const pool = getWeeklyMissionPool();
  assert.equal(pool.length, 9, 'Baseline weekly template pool must contain 9 missions');

  const config = {
    resetDayUtc: 1, // Monday
    resetHourUtc: 0,
    resetMinuteUtc: 0,
    activeCount: 7,
    durationDays: 7
  };

  const wednesdayMidCycle = new Date('2026-12-09T15:30:00.000Z'); // Wednesday
  const windowA = computeWeeklyWindow(wednesdayMidCycle, config);
  const sundayBeforeReset = new Date('2026-12-13T23:59:59.000Z');
  const windowB = computeWeeklyWindow(sundayBeforeReset, config);

  assert.equal(windowA.weekId, '2026-12-07T00:00Z');
  assert.equal(windowB.weekId, windowA.weekId);
  assert.equal(windowA.cycleStartUtc.toISOString(), '2026-12-07T00:00:00.000Z');
  assert.equal(windowA.expiresAtUtc.toISOString(), '2026-12-14T00:00:00.000Z');

  // Mid-cycle login gets remaining time up to the fixed global Monday 00:00 UTC reset, not 7 full days
  assert.ok(windowA.remainingSeconds > 0 && windowA.remainingSeconds < 5 * 86400);
  assert.equal(windowB.remainingSeconds, 1);

  const selectedA = selectGlobalWeeklyMissionIds(windowA, config, pool);
  const selectedB = selectGlobalWeeklyMissionIds(windowB, config, pool);
  assert.equal(selectedA.length, 7);
  assert.equal(new Set(selectedA).size, 7);
  assert.deepEqual(selectedA, selectedB, 'Two players / times in the same cycle must see the exact same 7 weeklies');
});

test('weekly window rolls over at the exact configured UTC reset instant and picks a valid set', () => {
  const pool = getWeeklyMissionPool();
  const config = {
    resetDayUtc: 1,
    resetHourUtc: 0,
    resetMinuteUtc: 0,
    activeCount: 7,
    durationDays: 7
  };

  const exactReset = new Date('2026-12-14T00:00:00.000Z');
  const nextWindow = computeWeeklyWindow(exactReset, config);
  assert.equal(nextWindow.weekId, '2026-12-14T00:00Z');
  assert.equal(nextWindow.cycleStartUtc.toISOString(), '2026-12-14T00:00:00.000Z');
  assert.equal(nextWindow.expiresAtUtc.toISOString(), '2026-12-21T00:00:00.000Z');
  assert.equal(nextWindow.remainingSeconds, 7 * 86400);

  const selectedNext = selectGlobalWeeklyMissionIds(nextWindow, config, pool);
  assert.equal(selectedNext.length, 7);

  // Configurable count and reset schedule change behavior without code changes
  const customConfig = {
    resetDayUtc: 3, // Wednesday
    resetHourUtc: 14,
    resetMinuteUtc: 30,
    activeCount: 5,
    durationDays: 7
  };
  const wedBefore = new Date('2026-12-09T14:29:59.000Z');
  const wedAfter = new Date('2026-12-09T14:30:00.000Z');
  assert.equal(computeWeeklyWindow(wedBefore, customConfig).weekId, '2026-12-02T14:30Z');
  assert.equal(computeWeeklyWindow(wedAfter, customConfig).weekId, '2026-12-09T14:30Z');
  assert.equal(selectGlobalWeeklyMissionIds(computeWeeklyWindow(wedAfter, customConfig), customConfig, pool).length, 5);
});

test('fnv1a32 matches C# parity vectors for deterministic global weekly selection', () => {
  assert.equal(fnv1a32('weekly:2026-12-07T00:00Z:SEM_001'), 3588506109);
  assert.equal(fnv1a32('weekly:2026-12-07T00:00Z:SEM_009'), 3454285157);
  const window = computeWeeklyWindow(new Date('2026-12-09T15:30:00.000Z'), {
    resetDayUtc: 1,
    resetHourUtc: 0,
    resetMinuteUtc: 0,
    activeCount: 7,
    durationDays: 7
  });
  assert.deepEqual(
    selectGlobalWeeklyMissionIds(window, { activeCount: 7 }, getWeeklyMissionPool()),
    ['SEM_008', 'SEM_009', 'SEM_006', 'SEM_007', 'SEM_004', 'SEM_005', 'SEM_002']
  );
});
