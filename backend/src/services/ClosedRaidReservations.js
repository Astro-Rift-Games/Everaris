'use strict';

// Traceability evidence of a raid its owner already closed (US-102 / TASK-383).
//
// A teammate may extract units another participant brought, after that participant extracted, was defeated or lost the
// reservation. Closing the raid deletes `pendingReservation`, so the same write keeps what it admitted here: a concurrent
// extraction sees it either pending or closed, never missing. A rollback or refund returns the units and records nothing.

const { EQUIPMENT_SLOTS } = require('../config/equipmentSlots');
const { TRACEABILITY_SCHEMA } = require('./LootTraceability');
const { copyEntry, inventoryVersion } = require('./InventoryEntries');

// Raids an owner can close while a teammate is still inside an earlier one. Beyond it, claims fail closed to town.
const MAX_CLOSED_RAID_RESERVATIONS = 4;

/** `$push` fragment that keeps the reservation `character` is closing; empty when it proves nothing. */
function closedReservationPush(character) {
  const reservation = character.inventory?.pendingReservation;
  if (!reservation?.raidId || inventoryVersion(character) < TRACEABILITY_SCHEMA) return {};
  const closed = {
    raidId: reservation.raidId,
    items: (reservation.items || []).map(copyEntry),
    preparedEquipment: Object.fromEntries(EQUIPMENT_SLOTS.map(slot => {
      const equipped = reservation.preparedEquipment?.[slot];
      return [slot, equipped ? copyEntry(equipped) : null];
    }))
  };
  return { 'inventory.closedRaidReservations': { $each: [closed], $slice: -MAX_CLOSED_RAID_RESERVATIONS } };
}

/** Every reservation admitted to `raidId`, pending or closed, as holders for `reconcileExtractionTraceability`. */
async function findRaidReservations(Character, raidId) {
  const characters = await Character.find({
    $or: [
      { 'inventory.pendingReservation.raidId': raidId },
      { 'inventory.closedRaidReservations.raidId': raidId }
    ]
  });
  return characters.flatMap(character => [
    character.inventory.pendingReservation,
    ...(character.inventory.closedRaidReservations || [])
  ].filter(reservation => reservation?.raidId === raidId)
    .map(pendingReservation => ({ _id: character._id, pendingReservation })));
}

module.exports = { MAX_CLOSED_RAID_RESERVATIONS, closedReservationPush, findRaidReservations };
