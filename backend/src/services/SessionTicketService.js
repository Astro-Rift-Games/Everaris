// src/services/SessionTicketService.js
const crypto = require('crypto');
const Character = require('../models/Character');
const env = require('../config/env');
const { EQUIPMENT_SLOTS } = require('../config/equipmentSlots');
const { normalizeItems, normalizeLootId } = require('./InventoryLootIdNormalizer');
const { inventoryVersion, hasInstances, requireMigratedInventory, serializeItems, copyEntry } = require('./InventoryEntries');
const { validatePreparedAbilities } = require('./PreparedAbilityValidation');
const { requirePreparedWeapon } = require('./PreparedEquipmentValidation');
const { isProvenanceStackable, PROVENANCE_SCHEMA } = require('./ItemProvenance');
const { TRACEABILITY_SCHEMA, isTraceabilityStackable } = require('./LootTraceability');
const { isGemLootId } = require('../config/shopCatalog');

const TOWN_TICKET_TTL_SECONDS = 1800; // 30 minutes
const RAID_TICKET_TTL_SECONDS = 600;  // 10 minutes

// The signed Raid projection is deliberately not a stored inventory entry. IDs and Town
// slot addresses remain in pendingReservation; only template and weapon modifiers cross.
function admissionEquipment(item, version = 3) {
  if (!item) return null;
  const { lootId, instance } = copyEntry(item);
  // Installed gems cross as catalog lootIds: the Raid never carries gem identity (TASK-343 S3).
  const rawGems = instance?.modifiers?.gems;
  const gems = rawGems?.map(gem => gem && typeof gem === 'object' ? gem.lootId : gem);
  const gemTraceabilities = version >= TRACEABILITY_SCHEMA && Array.isArray(rawGems)
    ? rawGems.map(gem => (gem && typeof gem === 'object' && gem.traceability) ? copyEntry(gem.traceability) : null)
    : undefined;
  return {
    lootId: normalizeLootId(lootId),
    ...(instance?.modifiers ? { modifiers: gems ? { ...instance.modifiers, gems } : instance.modifiers } : {}),
    ...(version >= TRACEABILITY_SCHEMA && instance?.traceability ? { traceability: copyEntry(instance.traceability) } : {}),
    ...(gemTraceabilities !== undefined ? { gemTraceabilities } : {})
  };
}

class SessionTicketService {
  /**
   * Helper to sign a payload object using HMAC-SHA256 and base64url encoding.
   */
  static signPayload(payload) {
    const json = JSON.stringify(payload);
    const payloadB64 = Buffer.from(json, 'utf8').toString('base64url');
    const signature = crypto
      .createHmac('sha256', env.jwtSecret)
      .update(payloadB64)
      .digest('hex');
    return `${payloadB64}.${signature}`;
  }

  /**
   * Helper to verify and decode a signed ticket string.
   */
  static verifyAndDecode(ticketString) {
    if (typeof ticketString !== 'string' || !ticketString.includes('.')) {
      return { valid: false, error: 'MALFORMED_TICKET' };
    }

    const parts = ticketString.split('.');
    if (parts.length !== 2) {
      return { valid: false, error: 'MALFORMED_TICKET' };
    }

    const [payloadB64, providedSigHex] = parts;
    const expectedSigHex = crypto
      .createHmac('sha256', env.jwtSecret)
      .update(payloadB64)
      .digest('hex');

    const providedBuf = Buffer.from(providedSigHex, 'hex');
    const expectedBuf = Buffer.from(expectedSigHex, 'hex');

    if (providedBuf.length !== expectedBuf.length || !crypto.timingSafeEqual(providedBuf, expectedBuf)) {
      return { valid: false, error: 'INVALID_SIGNATURE' };
    }

    try {
      const json = Buffer.from(payloadB64, 'base64url').toString('utf8');
      const payload = JSON.parse(json);
      return { valid: true, payload };
    } catch {
      return { valid: false, error: 'MALFORMED_PAYLOAD' };
    }
  }

  /**
   * Issues a signed Town Session Ticket for the account's character.
   *
   * The buy-back epoch is the login session: `sessionId` is the access token `sid` (refresh family),
   * stable across refreshes and new on every login. Renewing the ticket inside the same login keeps the
   * history; the first ticket of a new login empties it (TASK-384). Without a `sessionId` (legacy token
   * without `sid`) there is nothing to compare with, so the history is reset on every call.
   * @param {*} accountId
   * @param {string} [sessionId] access token `sid`
   * @throws 404 if no character exists.
   */
  static async issueTownTicket(accountId, sessionId) {
    // Epoch changes do not alter owned items/currency and need not bump revision.
    // Trading guards the epoch as well as revision, so an in-flight sale cannot revive old entries.
    let character;
    if (sessionId) {
      // Atomic: only a different stored epoch is reset, so a same-session renewal writes nothing.
      character = await Character.findOneAndUpdate(
        { accountId, 'inventory.buyback.sessionEpoch': { $ne: sessionId } },
        { $set: { 'inventory.buyback': { sessionEpoch: sessionId, entries: [] } } },
        { returnDocument: 'after' }
      ) || await Character.findOne({ accountId });
    } else {
      character = await Character.findOneAndUpdate({ accountId }, {
        $set: { 'inventory.buyback': { sessionEpoch: crypto.randomUUID(), entries: [] } }
      }, { returnDocument: 'after' });
    }
    if (!character) {
      throw { statusCode: 404, errorCode: 'CHARACTER_NOT_FOUND', message: 'No character found for this account.' };
    }

    const now = Math.floor(Date.now() / 1000);
    const expiresAt = now + TOWN_TICKET_TTL_SECONDS;

    const payload = {
      characterId: character._id.toString(),
      characterName: character.name,
      sessionType: 'Town',
      sessionName: 'Lobby-Town',
      issuedAt: now,
      expiresAt
    };

    const ticket = this.signPayload(payload);

    return {
      ticket,
      characterId: payload.characterId,
      characterName: payload.characterName,
      sessionName: payload.sessionName,
      expiresAt: payload.expiresAt
    };
  }

  /**
   * Verifies a Town Session Ticket.
   */
  static verifyTownTicket(ticketString) {
    const decoded = this.verifyAndDecode(ticketString);
    if (!decoded.valid) {
      return decoded;
    }

    const payload = decoded.payload;
    const now = Math.floor(Date.now() / 1000);

    if (payload.sessionType !== 'Town' || payload.sessionName !== 'Lobby-Town') {
      return { valid: false, error: 'INVALID_SESSION' };
    }

    if (!payload.expiresAt || now > payload.expiresAt) {
      return { valid: false, error: 'TICKET_EXPIRED' };
    }

    return {
      valid: true,
      characterId: payload.characterId,
      characterName: payload.characterName,
      sessionName: payload.sessionName,
      expiresAt: payload.expiresAt
    };
  }

  /**
   * Issues an Authoritative Raid Admission Ticket backed by the active pendingReservation.
   * @throws 404 if character not found.
   * @throws 422 if reservationId does not match active pendingReservation.
   */
  static async issueRaidAdmissionTicket(accountId, raidCode, reservationId) {
    if (!raidCode || typeof raidCode !== 'string' || raidCode.trim().length !== 6) {
      throw { statusCode: 400, errorCode: 'INVALID_RAID_CODE', message: 'raidCode must be a 6-character string.' };
    }

    if (!reservationId || typeof reservationId !== 'string' || reservationId.trim() === '') {
      throw { statusCode: 400, errorCode: 'INVALID_RESERVATION_ID', message: 'reservationId is required.' };
    }

    const character = await Character.findOne({ accountId });
    if (!character) {
      throw { statusCode: 404, errorCode: 'CHARACTER_NOT_FOUND', message: 'No character found for this account.' };
    }

    requireMigratedInventory(character);
    const reservation = character.inventory && character.inventory.pendingReservation;
    if (!reservation || reservation.reservationId !== reservationId) {
      throw {
        statusCode: 422,
        errorCode: 'NO_ACTIVE_RESERVATION',
        message: 'No active reservation matches the specified reservationId.'
      };
    }

    requirePreparedWeapon(reservation.preparedEquipment);

    const now = Math.floor(Date.now() / 1000);
    const expiresAt = now + RAID_TICKET_TTL_SECONDS;

    const characterAttributes = character.characterAttributes || {
      vitality: 5, resistance: 5, strength: 5, dexterity: 5, intelligence: 5, luck: 5, availablePoints: 10
    };

    // Defense in depth for reservations persisted before FIX-32: never sign unknown or unowned abilities.
    const preparedAbilities = validatePreparedAbilities(
      (reservation.preparedAbilities && (reservation.preparedAbilities.slot1 || reservation.preparedAbilities.slot2))
        ? { slot1: reservation.preparedAbilities.slot1 || '', slot2: reservation.preparedAbilities.slot2 || '' }
        : { slot1: character.preparedAbilities?.slot1 || '', slot2: character.preparedAbilities?.slot2 || '' },
      character.unlockedAbilities
    );

    const snapshot = {
      level: character.level || 1,
      experience: character.experience || 0,
      characterAttributes: {
        vitality: characterAttributes.vitality ?? 5,
        resistance: characterAttributes.resistance ?? 5,
        strength: characterAttributes.strength ?? 5,
        dexterity: characterAttributes.dexterity ?? 5,
        intelligence: characterAttributes.intelligence ?? 5,
        luck: characterAttributes.luck ?? 5,
        availablePoints: characterAttributes.availablePoints ?? 0
      },
      preparedAbilities,
      // V2 aggregates only the admission DTO; v3 keeps one entry per reserved unit,
      // without exposing durable identity in either the response or signed payload. From schema 7 a stackable entry also names its
      // provenance (origin + expeditionId, as admitted), so the Host keeps it on the carried units and never re-stamps them.
      items: hasInstances(inventoryVersion(character))
        ? serializeItems(reservation.items, true, inventoryVersion(character)).map(item => {
          const version = inventoryVersion(character);
          return {
            ...admissionEquipment(item, version),
            amount: item.amount,
            ...(isTraceabilityStackable(version, item.lootId) ? { lots: copyEntry(item.lots) } : {}),
            ...(version >= TRACEABILITY_SCHEMA && isGemLootId(item.lootId) && item.instance?.traceability
              ? { traceability: copyEntry(item.instance.traceability) }
              : {}),
            ...(version === PROVENANCE_SCHEMA && isProvenanceStackable(version, item.lootId)
              ? { origin: item.origin, expeditionId: item.expeditionId }
              : {})
          };
        })
        : inventoryVersion(character) === 2
          ? normalizeItems(reservation.items)
          : (reservation.items || []).map(i => ({ lootId: i.lootId, amount: i.amount })),
      preparedEquipment: hasInstances(inventoryVersion(character))
        // Read named slots: Object.entries on a Mongoose subdocument yields its internals.
        ? Object.fromEntries(EQUIPMENT_SLOTS.map(slot =>
          [slot, admissionEquipment(reservation.preparedEquipment?.[slot], inventoryVersion(character))]))
        // Pre-v3 equipment is a map of lootId strings; the slots come from the shared list so a new slot cannot be left out of the signed snapshot.
        : Object.fromEntries(EQUIPMENT_SLOTS.map(slot => [slot, reservation.preparedEquipment?.[slot] || ''])),
      lastAppliedProgressionResultSequence: character.lastAppliedProgressionResultSequence || 0
    };

    const payload = {
      characterId: character._id.toString(),
      characterName: character.name,
      raidCode,
      reservationId,
      snapshot,
      issuedAt: now,
      expiresAt
    };

    const raidId = `raid-${raidCode.trim()}`;
    if (reservation.raidId !== raidId) {
      if (reservation.raidId && reservation.admittedAt) {
        throw { statusCode: 409, errorCode: 'RESERVATION_RAID_MISMATCH',
          message: 'The admitted reservation is bound to another raid.' };
      }

      const binding = await Character.updateOne({
        accountId,
        'inventory.pendingReservation.reservationId': reservationId,
        'inventory.pendingReservation.raidId': reservation.raidId ?? null,
        // A re-binding must not race the admission that freezes the raid binding.
        ...(reservation.raidId ? { 'inventory.pendingReservation.admittedAt': null } : {})
      }, { $set: { 'inventory.pendingReservation.raidId': raidId } });
      if (!binding.matchedCount) {
        throw { statusCode: 409, errorCode: 'REVISION_CONFLICT',
          message: 'Reservation changed during raid admission ticket issuance.' };
      }
    }

    const ticket = this.signPayload(payload);

    return {
      ticket,
      characterId: payload.characterId,
      raidCode: payload.raidCode,
      reservationId: payload.reservationId,
      snapshot: payload.snapshot,
      expiresAt: payload.expiresAt
    };
  }

  /**
   * Verifies an Authoritative Raid Admission Ticket against the expected raidCode.
   */
  static verifyRaidAdmissionTicket(ticketString, expectedRaidCode) {
    const decoded = this.verifyAndDecode(ticketString);
    if (!decoded.valid) {
      return decoded;
    }

    const payload = decoded.payload;
    const now = Math.floor(Date.now() / 1000);

    if (expectedRaidCode && payload.raidCode !== expectedRaidCode) {
      return { valid: false, error: 'RAID_CODE_MISMATCH' };
    }

    if (!payload.expiresAt || now > payload.expiresAt) {
      return { valid: false, error: 'TICKET_EXPIRED' };
    }

    return {
      valid: true,
      characterId: payload.characterId,
      raidCode: payload.raidCode,
      reservationId: payload.reservationId,
      snapshot: payload.snapshot,
      expiresAt: payload.expiresAt
    };
  }

  /**
   * Helper for tests to generate custom/expired tickets.
   */
  static buildSignedTicketForTesting(payload) {
    return this.signPayload(payload);
  }
}

module.exports = SessionTicketService;
