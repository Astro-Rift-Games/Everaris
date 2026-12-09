'use strict';

const { body } = require('express-validator');
const validate = require('../middleware/validate');
const WeeklyMissionService = require('../services/WeeklyMissionService');

const ALLOWED_CLAIM_FIELDS = ['transactionId', 'missionId', 'claimKey', 'expectedRevision', 'deliveredItems'];
const ALLOWED_PROGRESS_FIELDS = ['eventId', 'family', 'targetId', 'amount', 'occurredAtUtc'];

// Reject unknown fields (such as client-declared gold or currency amounts).
const missionClaimValidator = [
  body().custom(value => {
    if (!value || typeof value !== 'object' || Array.isArray(value)) return false;
    if (Object.keys(value).some(key => !ALLOWED_CLAIM_FIELDS.includes(key))) return false;
    if (typeof value.transactionId !== 'string' || !value.transactionId.trim() || value.transactionId.length > 128) return false;
    if (typeof value.missionId !== 'string' || !value.missionId.trim() || value.missionId.length > 128) return false;
    if (typeof value.claimKey !== 'string' || !value.claimKey.trim() || value.claimKey.length > 160) return false;
    if (!Number.isSafeInteger(value.expectedRevision) || value.expectedRevision < 0) return false;
    // The lines are validated by the service against the character's schema; here only the envelope.
    if (value.deliveredItems !== undefined && (!Array.isArray(value.deliveredItems) || value.deliveredItems.length > 30)) return false;
    return true;
  }).withMessage('Invalid mission claim request.'),
  validate
];

const weeklyProgressValidator = [
  body().custom(value => {
    if (!value || typeof value !== 'object' || Array.isArray(value)) return false;
    if (Object.keys(value).some(key => !ALLOWED_PROGRESS_FIELDS.includes(key))) return false;
    if (typeof value.eventId !== 'string' || !value.eventId.trim() || value.eventId.length > 128) return false;
    if (typeof value.family !== 'string' || !WeeklyMissionService.ALLOWED_WEEKLY_OBJECTIVE_FAMILIES.includes(value.family)) return false;
    if (value.targetId !== undefined && (typeof value.targetId !== 'string' || value.targetId.length > 128)) return false;
    if (value.amount !== undefined && (!Number.isSafeInteger(value.amount) || value.amount < 1)) return false;
    if (value.occurredAtUtc !== undefined && value.occurredAtUtc !== null && typeof value.occurredAtUtc !== 'string') return false;
    return true;
  }).withMessage('Invalid weekly mission progress request.'),
  validate
];

module.exports = { missionClaimValidator, weeklyProgressValidator };
