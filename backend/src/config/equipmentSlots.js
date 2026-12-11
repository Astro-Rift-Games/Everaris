'use strict';

/**
 * Canonical ordered list of PreparedEquipment slot names.
 *
 * All serializers, validators, normalizers and schemas derive their slot list
 * from this single source of truth.  To add or rename a slot, edit only this
 * array and update the Mongoose schema fields accordingly. New slots are
 * appended: the existing order is part of the wire and canonical contracts.
 *
 * Current slots (9):
 *   weaponSlot1 — Set A Main Hand
 *   weaponSlot2 — Set B Main Hand
 *   offHand1    — Set A Off Hand
 *   helmet
 *   armor
 *   gloves
 *   boots
 *   offHand2    — Set B Off Hand
 *   necklace    — Collar (US-95); independent of the Weapon Sets
 */
const EQUIPMENT_SLOTS = Object.freeze([
  'weaponSlot1',
  'weaponSlot2',
  'offHand1',
  'helmet',
  'armor',
  'gloves',
  'boots',
  'offHand2',
  'necklace',
]);

module.exports = { EQUIPMENT_SLOTS };
