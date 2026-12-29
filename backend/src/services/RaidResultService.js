// src/services/RaidResultService.js
'use strict';

const crypto = require('crypto');
const env = require('../config/env');
const AuthoritativeExtractionResult = require('../models/AuthoritativeExtractionResult');
const Character = require('../models/Character');
const { buildCanonicalResultString } = require('../utils/raidResultCanonicalizer');
const { normalizeItems, normalizePreparedEquipment } = require('./InventoryLootIdNormalizer');
const { EQUIPMENT_SLOTS } = require('../config/equipmentSlots');
const { requireMigratedInventory, inventoryVersion } = require('./InventoryEntries');
const { validateResultItems, validateResultEquipment } = require('./ItemInstances');
const { PROVENANCE_SCHEMA, isProvenanceStackable } = require('./ItemProvenance');
const { TRACEABILITY_SCHEMA, isTraceabilityStackable } = require('./LootTraceability');
const { normalizeLootId } = require('./InventoryLootIdNormalizer');
const { isKnownLootId } = require('../config/itemCatalog');
const { isDuplicateKeyError } = require('../utils/mongoErrors');
// Payload equality includes instance modifiers; the legacy HMAC wire contract is unchanged.
function stableStringify(value) {
  if (Array.isArray(value)) return `[${value.map(stableStringify).join(',')}]`;
  if (value && typeof value === 'object') return `{${Object.keys(value).sort().filter(key => value[key] !== undefined)
    .map(key => `${JSON.stringify(key)}:${stableStringify(value[key])}`).join(',')}}`;
  return JSON.stringify(value);
}

const MAX_EXTRACTION_ITEMS = 30;
// From schema 7 a published stack list is bounded by the slots it needs, not by its entries: provenance splits one lootId into several
// entries (carried units of each provenance, units acquired in the raid) that merged into a single slot before. The bound is 30 slots
// (distinct stackable lootIds plus instance entries) and a few stacks per slot.
const MAX_STACKS_PER_SLOT = 4;

function resultSlotCount(items, schema) {
  if (!(schema >= PROVENANCE_SCHEMA)) return items.length;
  const stackables = new Set();
  let instances = 0;
  for (const item of items) {
    const lootId = typeof item?.lootId === 'string' ? normalizeLootId(item.lootId) : null;
    if (lootId !== null && (isTraceabilityStackable(schema, lootId) || isProvenanceStackable(schema, lootId))) stackables.add(lootId);
    else instances++;
  }
  return stackables.size + instances;
}
const MAX_RAID_EXPERIENCE_BUDGET = 5000;

// What a republish must repeat to be "the same result" (FIX-51, Host Migration): from schema 7/8 the provenance/traceability
// does not take part, because a replacement Host may have lost the non-networked carried ledger; the first publish wins.
function resultIdentity(items, schema) {
  if (!(schema >= PROVENANCE_SCHEMA)) return items.map(stableStringify).sort();
  const totals = new Map();
  const instances = [];
  for (const item of items) {
    if (isTraceabilityStackable(schema, item.lootId) || isProvenanceStackable(schema, item.lootId)) {
      totals.set(item.lootId, (totals.get(item.lootId) ?? 0) + item.amount);
      continue;
    }
    if (schema >= TRACEABILITY_SCHEMA) {
      const { traceability, gemTraceabilities, ...core } = item;
      instances.push(stableStringify(core));
    } else {
      instances.push(stableStringify(item));
    }
  }
  return { stackables: [...totals].sort(([a], [b]) => (a < b ? -1 : a > b ? 1 : 0)), instances: instances.sort() };
}

function stripEquipmentTraceability(equipment) {
  return Object.fromEntries(Object.entries(equipment || {}).map(([slot, val]) => {
    if (!val || typeof val !== 'object') return [slot, val];
    const { traceability, gemTraceabilities, ...core } = val;
    return [slot, core];
  }));
}

function areItemsEquivalent(existingItems, incomingItems) {
  const normA = normalizeItems(existingItems || []);
  const normB = normalizeItems(incomingItems || []);
  if (normA.length !== normB.length) return false;
  const mapA = new Map(normA.map(i => [i.lootId, i.amount]));
  for (const item of normB) {
    if (mapA.get(item.lootId) !== item.amount) return false;
  }
  return true;
}

function areEquipmentEquivalent(existingEq, incomingEq) {
  const normA = normalizePreparedEquipment(existingEq || {});
  const normB = normalizePreparedEquipment(incomingEq || {});
  for (const slot of EQUIPMENT_SLOTS) {
    if ((normA[slot] || '') !== (normB[slot] || '')) return false;
  }
  return true;
}

function unknownLootId(lootId) {
  return {
    statusCode: 422,
    errorCode: 'UNKNOWN_LOOT_ID',
    message: `Unknown lootId: ${lootId}`,
  };
}

// Every published item and equipment identifier must name a game item (FIX-18).
// Shape errors are left to the format-specific validation that follows.
function requireCatalogLoot(items, preparedEquipment) {
  if (Array.isArray(items)) {
    for (const item of items) {
      if (item && typeof item.lootId === 'string' && !isKnownLootId(item.lootId)) throw unknownLootId(item.lootId);
    }
  }
  if (preparedEquipment && typeof preparedEquipment === 'object') {
    for (const slot of EQUIPMENT_SLOTS) {
      const value = preparedEquipment[slot];
      const lootId = value && typeof value === 'object' ? value.lootId : value;
      if (typeof lootId === 'string' && lootId !== '' && !isKnownLootId(lootId)) throw unknownLootId(lootId);
    }
  }
}

// A Host keeps simulating the raid for its teammate after its own extraction or defeat commit cleared its reservation;
// the receipt of that commit still proves it took part.
function isRaidParticipant(character, raidId) {
  const ofRaid = receipt => receipt.raidId === raidId;
  return character.inventory?.pendingReservation?.raidId === raidId ||
    (character.inventory?.appliedExtractionReceipts || []).some(ofRaid) ||
    (character.appliedProgressionReceipts || []).some(ofRaid);
}

class RaidResultService {
  /**
   * Verifies the host HMAC signature or enforces Bounded Player-Host Authority (TASK-223 / SEC-223),
   * enforces producer authorization, prevents conflicting overwrites,
   * and creates an AuthoritativeExtractionResult.
   *
   * @param {string} callerAccountId The host / caller account ID
   * @param {Object} payload The result payload
   */
  static async publishHostResult(callerAccountId, payload) {
    if (!payload || typeof payload !== 'object') {
      throw {
        statusCode: 400,
        errorCode: 'INVALID_RESULT_PAYLOAD',
        message: 'Missing result payload.',
      };
    }

    const {
      raidId,
      resultId,
      resultSequence,
      targetAccountId,
      targetCharacterId,
      accountId: bodyAccountId,
      items,
      preparedEquipment,
      experienceGranted,
      hostSignature,
      issuedAt
    } = payload;

    let recipientAccountId = targetAccountId || bodyAccountId;
    const characterId = targetCharacterId;
    const targetIdentifier = targetAccountId || bodyAccountId || targetCharacterId || callerAccountId;
    const effectiveResultId = resultId || (resultSequence !== undefined ? `${raidId}:${targetIdentifier}:${resultSequence}` : `${raidId}:${targetIdentifier}`);

    if (!raidId || !effectiveResultId) {
      throw {
        statusCode: 400,
        errorCode: 'INVALID_RESULT_PAYLOAD',
        message: 'Missing required fields for authoritative result (raidId, resultId/resultSequence).',
      };
    }

    if (issuedAt !== undefined && issuedAt !== null && issuedAt !== '') {
      const parsedIssuedAt = new Date(issuedAt);
      if (Number.isNaN(parsedIssuedAt.getTime())) {
        throw {
          statusCode: 400,
          errorCode: 'INVALID_RESULT_PAYLOAD',
          message: 'Invalid issuedAt timestamp.',
        };
      }
    }

    // Determine authority verification mode:
    // 1. If hostSignature is provided and non-empty, verify against env.webhookSecret (Dedicated Server / tool worker).
    // 2. If hostSignature is absent / empty, enforce Bounded Player-Host Authority (MVP client-hosted topology).
    let isDedicatedServerVerified = false;
    const rawSignature = hostSignature !== undefined && hostSignature !== null ? String(hostSignature).trim() : '';

    if (rawSignature !== '') {
      const canonicalMessage = buildCanonicalResultString({
        raidId,
        resultId: effectiveResultId,
        targetAccountId: targetIdentifier,
        items: items || [],
        preparedEquipment: preparedEquipment || {},
        experienceGranted: experienceGranted || 0,
        issuedAt: issuedAt || ''
      });

      const expectedSignature = crypto
        .createHmac('sha256', env.webhookSecret)
        .update(canonicalMessage)
        .digest('hex');

      const signatureBuf = Buffer.from(rawSignature, 'hex');
      const expectedBuf = Buffer.from(expectedSignature, 'hex');

      if (
        signatureBuf.length === 0 ||
        expectedBuf.length === 0 ||
        signatureBuf.length !== expectedBuf.length ||
        !crypto.timingSafeEqual(signatureBuf, expectedBuf)
      ) {
        throw {
          statusCode: 401,
          errorCode: 'INVALID_HOST_SIGNATURE',
          message: 'The host signature is invalid or the payload has been tampered with.',
        };
      }

      isDedicatedServerVerified = true;
    }

    // Signed producers skip the bounded checks below, so the list shape is enforced here.
    if (items !== undefined && items !== null && !Array.isArray(items)) {
      throw {
        statusCode: 400,
        errorCode: 'INVALID_RESULT_PAYLOAD',
        message: 'items must be an array.',
      };
    }
    requireCatalogLoot(items, preparedEquipment);

    // Resolve recipient Character and recipientAccountId
    let recipientChar = null;
    if (targetCharacterId) {
      try {
        recipientChar = await Character.findById(targetCharacterId);
      } catch {
        recipientChar = null;
      }
      if (!recipientChar) {
        throw {
          statusCode: 404,
          errorCode: 'CHARACTER_NOT_FOUND',
          message: 'Target character for extraction result was not found.',
        };
      }
      recipientAccountId = recipientChar.accountId.toString();
    } else if (recipientAccountId) {
      try {
        recipientChar = await Character.findOne({ accountId: recipientAccountId });
      } catch {
        recipientChar = null;
      }
      if (!recipientChar && !isDedicatedServerVerified) {
        throw {
          statusCode: 404,
          errorCode: 'CHARACTER_NOT_FOUND',
          message: 'Target character for extraction result was not found.',
        };
      }
    } else {
      recipientAccountId = callerAccountId;
      try {
        recipientChar = await Character.findOne({ accountId: callerAccountId });
      } catch {
        recipientChar = null;
      }
      if (!recipientChar && !isDedicatedServerVerified) {
        throw {
          statusCode: 404,
          errorCode: 'CHARACTER_NOT_FOUND',
          message: 'Host caller character was not found.',
        };
      }
    }

    // The target may differ from the authenticated host. Gate both documents,
    // including signed dedicated-server publications, before accepting rewards.
    if (recipientChar) requireMigratedInventory(recipientChar);

    const instanceFormat = recipientChar && inventoryVersion(recipientChar) >= 3;
    // Result sockets follow the recipient's schema: non-weapon sockets are only valid for a schema 5 owner.
    const schema = instanceFormat ? inventoryVersion(recipientChar) : undefined;
    const resultItems = instanceFormat ? validateResultItems(items || [], schema, { raidId }) : items || [];
    const resultEquipment = instanceFormat ? validateResultEquipment(preparedEquipment || {}, schema, { raidId }) : preparedEquipment || {};

    // Under Bounded Player-Host Authority (TASK-223 / SEC-223):
    if (!isDedicatedServerVerified) {
      // 1. Caller identity
      if (!callerAccountId) {
        throw {
          statusCode: 401,
          errorCode: 'UNAUTHORIZED',
          message: 'Authentication required for player-hosted extraction result.',
        };
      }

      const callerChar = await Character.findOne({ accountId: callerAccountId });
      if (!callerChar) {
        throw {
          statusCode: 404,
          errorCode: 'CHARACTER_NOT_FOUND',
          message: 'Host caller character not found.',
        };
      }

      requireMigratedInventory(callerChar);

      // 2. Active reservation on target character (must have entered a raid)
      if (!recipientChar || !recipientChar.inventory || !recipientChar.inventory.pendingReservation) {
        throw {
          statusCode: 422,
          errorCode: 'NO_ACTIVE_RESERVATION',
          message: 'Target character does not have an active raid reservation.',
        };
      }

      if (recipientChar.inventory.pendingReservation.raidId !== raidId) {
        throw {
          statusCode: 422,
          errorCode: 'RESERVATION_RAID_MISMATCH',
          message: 'Target reservation is not bound to this raid.',
        };
      }

      // 3. Host raid membership validation
      if (callerAccountId !== recipientAccountId) {
        if (!isRaidParticipant(callerChar, raidId)) {
          throw {
            statusCode: 403,
            errorCode: 'HOST_NOT_IN_RAID',
            message: 'Host is not a participant in this raid.',
          };
        }
      }

      // 4. Loot bounds and structure validation
      if (items !== undefined && items !== null) {
        if (!Array.isArray(items)) {
          throw {
            statusCode: 400,
            errorCode: 'INVALID_RESULT_PAYLOAD',
            message: 'items must be an array.',
          };
        }
        if (resultSlotCount(items, schema) > MAX_EXTRACTION_ITEMS || items.length > MAX_EXTRACTION_ITEMS * MAX_STACKS_PER_SLOT) {
          throw {
            statusCode: 422,
            errorCode: 'EXCEEDS_INVENTORY_CAPACITY',
            message: `Item list exceeds maximum capacity of ${MAX_EXTRACTION_ITEMS} slots.`,
          };
        }
        for (const item of items) {
          if (!item || typeof item !== 'object') {
            throw {
              statusCode: 422,
              errorCode: 'INVALID_ITEM_SPECIFICATION',
              message: 'Invalid item entry.',
            };
          }
          if (typeof item.lootId !== 'string' || !/^[a-zA-Z0-9_-]{1,64}$/.test(item.lootId.trim())) {
            throw {
              statusCode: 422,
              errorCode: 'INVALID_ITEM_SPECIFICATION',
              message: `Invalid lootId: ${item.lootId}`,
            };
          }
          if (!Number.isInteger(item.amount) || item.amount < 1 || item.amount > 999) {
            throw {
              statusCode: 422,
              errorCode: 'INVALID_ITEM_SPECIFICATION',
              message: `Invalid item amount for ${item.lootId}: ${item.amount}`,
            };
          }
        }
      }

      // 5. Equipment slot format check
      if (!instanceFormat && preparedEquipment && typeof preparedEquipment === 'object') {
        for (const slot of EQUIPMENT_SLOTS) {
          const val = preparedEquipment[slot];
          if (val !== undefined && val !== null && val !== '') {
            if (typeof val !== 'string' || !/^[a-zA-Z0-9_-]{1,64}$/.test(val.trim())) {
              throw {
                statusCode: 422,
                errorCode: 'INVALID_EQUIPMENT_SPECIFICATION',
                message: `Invalid equipment lootId for slot ${slot}: ${val}`,
              };
            }
          }
        }
      }

      // 6. Experience budget validation
      const exp = Number(experienceGranted || 0);
      if (!Number.isInteger(exp) || exp < 0) {
        throw {
          statusCode: 422,
          errorCode: 'INVALID_EXPERIENCE',
          message: 'experienceGranted must be a non-negative integer.',
        };
      }
      if (exp > MAX_RAID_EXPERIENCE_BUDGET) {
        throw {
          statusCode: 422,
          errorCode: 'EXCEEDS_EXPERIENCE_BUDGET',
          message: `Experience granted (${exp}) exceeds allowable raid budget (${MAX_RAID_EXPERIENCE_BUDGET} XP).`,
        };
      }
    }

    // Results expire, but the character's atomic reward receipt must never expire.
    const consumedRaid = await Character.exists({
      accountId: recipientAccountId,
      'inventory.appliedExtractionReceipts.raidId': raidId
    });
    if (consumedRaid) {
      throw {
        statusCode: 409,
        errorCode: 'RESULT_ALREADY_CONSUMED',
        message: 'This raid has already been consumed by the recipient.',
      };
    }

    // Check for existing result (immutability and conflict prevention)
    const existingQuery = {
      $or: [
        { resultId: effectiveResultId },
        { raidId, accountId: recipientAccountId }
      ]
    };
    const existing = await AuthoritativeExtractionResult.findOne(existingQuery);

    function resolveExisting(existing) {
      if (existing.raidId !== raidId || existing.accountId !== recipientAccountId) {
        throw {
          statusCode: 409,
          errorCode: 'RESULT_CONFLICT',
          message: 'An authoritative extraction result already exists with conflicting rewards.',
        };
      }

      if (existing.consumed) {
        throw {
          statusCode: 409,
          errorCode: 'RESULT_ALREADY_CONSUMED',
          message: 'This authoritative extraction result has already been consumed and cannot be overwritten.',
        };
      }

      const isIdentical = (
        existing.experienceGranted === (experienceGranted || 0) &&
        (instanceFormat
          ? stableStringify(resultIdentity(validateResultItems(existing.items, schema, { raidId }), schema)) === stableStringify(resultIdentity(resultItems, schema)) &&
            (schema >= TRACEABILITY_SCHEMA
              ? stableStringify(stripEquipmentTraceability(validateResultEquipment(existing.preparedEquipment || {}, schema, { raidId }))) === stableStringify(stripEquipmentTraceability(resultEquipment))
              : stableStringify(validateResultEquipment(existing.preparedEquipment || {}, schema)) === stableStringify(resultEquipment))
          : areItemsEquivalent(existing.items, items || []) && areEquipmentEquivalent(existing.preparedEquipment, preparedEquipment || {}))
      );

      if (!isIdentical) {
        throw {
          statusCode: 409,
          errorCode: 'RESULT_CONFLICT',
          message: 'An authoritative extraction result already exists with conflicting rewards.',
        };
      }

      return {
        status: 'published',
        alreadyPublished: true,
        raidId,
        accountId: recipientAccountId,
        resultId: effectiveResultId
      };
    }

    if (existing) return resolveExisting(existing);

    // Unique indexes arbitrate concurrent check/create publications.
    try {
      await AuthoritativeExtractionResult.create({
        resultId: effectiveResultId,
        ...(Number.isSafeInteger(resultSequence) && resultSequence > 0 ? { resultSequence } : {}),
        raidId,
        accountId: recipientAccountId,
        reservationId: isDedicatedServerVerified ? null : recipientChar.inventory.pendingReservation.reservationId,
        ...(characterId ? { characterId } : {}),
        items: resultItems,
        preparedEquipment: resultEquipment,
        experienceGranted: experienceGranted || 0,
        hostSignature: rawSignature,
        consumed: false,
        consumedAt: null,
        issuedAt: issuedAt ? new Date(issuedAt) : new Date()
      });
    } catch (error) {
      if (!isDuplicateKeyError(error)) throw error;
      const winner = await AuthoritativeExtractionResult.findOne(existingQuery);
      if (!winner) throw error;
      return resolveExisting(winner);
    }

    return {
      status: 'published',
      alreadyPublished: false,
      raidId,
      accountId: recipientAccountId,
      resultId: effectiveResultId
    };
  }
}

module.exports = RaidResultService;
