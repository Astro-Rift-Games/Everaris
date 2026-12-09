'use strict';

const express = require('express');
const router = express.Router();
const authenticate = require('../middleware/authenticate');
const MissionClaimService = require('../services/MissionClaimService');
const WeeklyMissionService = require('../services/WeeklyMissionService');
const NarrativeChainService = require('../services/NarrativeChainService');
const { missionClaimValidator, weeklyProgressValidator } = require('../validators/mission.validators');

// All mission endpoints require a valid JWT token.
router.use(authenticate);

// GET /character/me/missions/weekly (US-99 / TASK-378 & TASK-379)
// Returns the global weekly cycle, remaining time, and player's authoritative weekly mission states.
router.get('/me/missions/weekly', async (req, res, next) => {
  try {
    const result = await WeeklyMissionService.getWeeklyState(req.accountId);
    res.json(result);
  } catch (err) {
    next(err);
  }
});

// GET /character/me/missions/chains (US-100 / TASK-380)
// Returns the character's authoritative progression across all NPC narrative chains.
router.get('/me/missions/chains', async (req, res, next) => {
  try {
    const result = await NarrativeChainService.getChainsState(req.accountId);
    res.json(result);
  } catch (err) {
    next(err);
  }
});

// POST /character/me/missions/weekly/progress (US-99 / TASK-379)
// Applies a deduplicated Dungeon or Town contribution event across all active weekly missions before cycle expiration.
router.post('/me/missions/weekly/progress', weeklyProgressValidator, async (req, res, next) => {
  try {
    const result = await WeeklyMissionService.recordProgress(req.accountId, req.body);
    res.json(result);
  } catch (err) {
    next(err);
  }
});

// POST /character/me/missions/claim (TASK-310 + US-99 weekly atomic claim w/ random gem)
// Authoritatively credits the mission's configured rewards once per claimKey and records mission_reward telemetry.
router.post('/me/missions/claim', missionClaimValidator, async (req, res, next) => {
  try {
    const result = await MissionClaimService.claim(req.accountId, req.body);
    res.json(result);
  } catch (err) {
    next(err);
  }
});

module.exports = router;
