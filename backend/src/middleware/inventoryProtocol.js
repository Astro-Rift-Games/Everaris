'use strict';

const env = require('../config/env');
const Character = require('../models/Character');
const { inventoryVersion, requireMigratedInventory } = require('../services/InventoryEntries');

// Applied on individual routes: these routers share a mount point, so a global
// router.use would accidentally gate metadata/progression and unrelated routes.
async function inventoryProtocol(req, res, next) {
  try {
    const requiredProtocol = env.inventoryTraceabilityProtocolGate ? '9' : env.inventoryNecklaceProtocolGate ? '8' : env.inventoryProvenanceProtocolGate ? '7' : env.inventoryImbueProtocolGate ? '6' : env.inventorySocketsProtocolGate ? '5' : env.inventoryGemProtocolGate ? '4' : env.inventoryInstanceProtocolGate ? '3' : env.inventoryProtocolGate ? '2' : null;
    // The header is a minimum: a v6-capable client also handles older inventories by schema version. Protocol 8 (US-95) is
    // schema 7 plus the necklace slot, so it is accepted wherever 7 is. Protocol 9 (US-102) adds schema 8 traceability.
    const protocols = ['2', '3', '4', '5', '6', '7', '8', '9'];
    const acceptedProtocols = protocols.slice(protocols.indexOf(requiredProtocol));
    if (requiredProtocol && !acceptedProtocols.includes(req.get('X-Grimhold-Inventory-Protocol'))) {
      throw { statusCode: 426, errorCode: 'CLIENT_UPGRADE_REQUIRED', message: `Inventory protocol ${requiredProtocol} is required.` };
    }
    const slotInput = ['slot', 'fromSlot', 'toSlot', 'sourceSlot', 'destinationSlot', 'slotOrder']
      .some(key => Object.hasOwn(req.body || {}, key));
    if (requiredProtocol || slotInput) {
      const character = await Character.findOne({ accountId: req.accountId });
      // Creation must be possible without an existing character. Other handlers
      // retain their own CHARACTER_NOT_FOUND and payload validation contracts.
      if (character) {
        requireMigratedInventory(character);
        if (slotInput && inventoryVersion(character) < 2) {
          throw { statusCode: 409, errorCode: 'INVENTORY_MIGRATION_REQUIRED', message: 'Inventory migration is required.' };
        }
      }
    }
    next();
  } catch (err) {
    next(err);
  }
}

module.exports = inventoryProtocol;
