const mongoose = require('mongoose');
const { EQUIPMENT_SLOTS } = require('../config/equipmentSlots');
const { validInventory } = require('../services/ItemInstances');

// Embedded schema for a single item slot (stash or loadout entry).
const itemSchema = new mongoose.Schema({
  slot: {
    type: Number,
    min: 0,
    validate: {
      validator: value => value === undefined || Number.isInteger(value),
      message: 'slot must be a non-negative integer.'
    }
  },
  lootId: { type: String, required: true },
  amount: { type: Number, required: true, min: 1 },
  // Union payload is validated in context of its owning template and schema version.
  instance: { type: mongoose.Schema.Types.Mixed },
  // Loot provenance (schema 7, services/ItemProvenance.js): only stackable entries carry it. No defaults on purpose: a default would
  // stamp equipment, gems and every earlier schema; absent reads as town (fail closed).
  origin: { type: String },
  expeditionId: { type: String },
  // Per-unit loot traceability lots (schema 8, services/LootTraceability.js): default undefined so schemas 1-7 never receive `lots: []`.
  lots: { type: [mongoose.Schema.Types.Mixed], default: undefined }
}, { _id: false });

// V1/v2 strings and v3+ {lootId, instance} coexist during the explicit cutover.
const preparedEquipmentSchema = new mongoose.Schema(Object.fromEntries(EQUIPMENT_SLOTS.map(slot => [slot, {
  type: mongoose.Schema.Types.Mixed,
  default: function () { return this.ownerDocument().inventory?.inventorySchemaVersion >= 3 ? null : ''; }
}])), { _id: false });

const preparedAbilitiesSchema = new mongoose.Schema({
  slot1: { type: String, default: '' },
  slot2: { type: String, default: '' }
}, { _id: false });

// Embedded schema for the pending raid reservation snapshot.
// Captures the loadout items and equipment committed at the moment the player
// queued for a raid. Rollback restores ownership only before admission;
// admitted reservations remain until extraction or a loss consumes them.
const pendingReservationSchema = new mongoose.Schema({
  reservationId:     { type: String, required: true },
  raidId:            { type: String, default: null },
  admittedAt:        { type: Date, default: null },
  // FIX-95: set by the Host when the raid effectively starts; once set, the pre-start refund is closed.
  startedAt:         { type: Date, default: null },
  items:             { type: [itemSchema], default: [] },
  preparedEquipment: { type: preparedEquipmentSchema, default: () => ({}) },
  preparedAbilities: { type: preparedAbilitiesSchema, default: () => ({}) }
}, { _id: false });

// What a closed raid admitted: evidence only, never ownership (services/ClosedRaidReservations.js).
const closedRaidReservationSchema = new mongoose.Schema({
  raidId:            { type: String, required: true },
  items:             { type: [mongoose.Schema.Types.Mixed], default: [] },
  preparedEquipment: { type: mongoose.Schema.Types.Mixed, default: null }
}, { _id: false });

// Embedded schema for a single applied extraction receipt.
// Acts as an idempotency key: (raidId, resultSequence) is unique per character.
// profileId is intentionally omitted — it is implicit in the document owner.
const extractionReceiptSchema = new mongoose.Schema({
  raidId:         { type: String, required: true },
  resultSequence: { type: Number, required: true },
  resultId:       { type: String },
  reservationId:  { type: String },
  timestamp:      { type: Date, default: Date.now }
}, { _id: false });

const progressionReceiptSchema = new mongoose.Schema({
  reservationId:          { type: String },
  raidId:                 { type: String, required: true },
  resultSequence:         { type: Number, required: true },
  consolidatedExperience: { type: Number, required: true },
  resultingLevel:         { type: Number, required: true }
}, { _id: false });

const characterAttributeStateSchema = new mongoose.Schema({
  vitality:        { type: Number, default: 5, min: 0 },
  resistance:      { type: Number, default: 5, min: 0 },
  strength:        { type: Number, default: 5, min: 0 },
  dexterity:       { type: Number, default: 5, min: 0 },
  intelligence:    { type: Number, default: 5, min: 0 },
  luck:            { type: Number, default: 5, min: 0 },
  availablePoints: { type: Number, default: 10, min: 0 }
}, { _id: false });

const buybackEntrySchema = new mongoose.Schema({
  entryId: { type: String, required: true },
  lootId: { type: String, required: true },
  amount: { type: Number, required: true, min: 1 },
  unitPrice: { type: Number, required: true, min: 0 },
  instance: { type: mongoose.Schema.Types.Mixed },
  // The sold stack's provenance (schema 7) or traceability lots (schema 8): a buy-back restores the units with it.
  origin: { type: String },
  expeditionId: { type: String },
  lots: { type: [mongoose.Schema.Types.Mixed], default: undefined },
  soldAt: { type: Date, default: Date.now }
}, { _id: false });

const buybackSchema = new mongoose.Schema({
  sessionEpoch: { type: String, default: '' },
  entries: { type: [buybackEntrySchema], default: [] }
}, { _id: false });

const weeklyStockSchema = new mongoose.Schema({
  weekId: { type: String, default: '' },
  purchased: { type: Map, of: Number, default: () => new Map() }
}, { _id: false });

const weeklyMissionProgressSchema = new mongoose.Schema({
  missionId:      { type: String, required: true },
  state:          { type: String, enum: ['Activa', 'PendienteDeReclamar', 'Reclamada', 'Expirada'], required: true, default: 'Activa' },
  currentAmount:  { type: Number, required: true, default: 0, min: 0 },
  requiredAmount: { type: Number, required: true, min: 1 },
  completedAt:    { type: Date, default: null },
  claimedAt:      { type: Date, default: null }
}, { _id: false });

const expiredWeeklyMissionSchema = new mongoose.Schema({
  weekId:         { type: String, required: true },
  missionId:      { type: String, required: true },
  previousState:  { type: String, enum: ['Activa', 'PendienteDeReclamar'], required: true },
  currentAmount:  { type: Number, required: true, default: 0, min: 0 },
  requiredAmount: { type: Number, required: true, min: 1 },
  expiredAt:      { type: Date, default: Date.now }
}, { _id: false });

const weeklyMissionsSchema = new mongoose.Schema({
  weekId:            { type: String, default: '' },
  cycleStartUtc:     { type: Date, default: null },
  expiresAtUtc:      { type: Date, default: null },
  missions:          { type: [weeklyMissionProgressSchema], default: [] },
  processedEventIds: { type: [String], default: [] },
  expiredHistory:    { type: [expiredWeeklyMissionSchema], default: [] }
}, { _id: false });

const narrativeChainProgressSchema = new mongoose.Schema({
  chainId:           { type: String, required: true, trim: true },
  claimedMissionIds: { type: [String], default: [] },
  currentStepIndex:  { type: Number, default: 0, min: 0 },
  completedAt:       { type: Date, default: null },
  updatedAt:         { type: Date, default: null }
}, { _id: false });

const shopReceiptSchema = new mongoose.Schema({
  transactionId: { type: String, required: true },
  type:          { type: String, enum: ['buy', 'sell', 'buyback', 'ability_purchase', 'install_gem', 'trade', 'upgrade', 'respec', 'mission_claim', 'attribute_spend', 'fuse_gems', 'extract_gems', 'remove_gems', 'imbue_gem'], required: true },
  entryId:       { type: String },
  intent:        { type: mongoose.Schema.Types.Mixed },
  outcome:       { type: mongoose.Schema.Types.Mixed },
  sourceSlot:    { type: Number, min: 0 },
  lootId:        { type: String },
  abilityId:     { type: String, default: '' },
  amount:        { type: Number },
  totalAmount:   { type: Number },
  timestamp:     { type: Date, default: Date.now }
}, { _id: false });

const characterSchema = new mongoose.Schema({
  accountId: {
    type: mongoose.Schema.Types.ObjectId,
    ref: 'Account',
    required: true,
    unique: true // Garantiza: 1 cuenta = 1 personaje
  },
  name: {
    type: String,
    required: true
  },
  profile: {
    lastSeen:   { type: Date, default: null },
    customNote: { type: String, maxlength: 256, default: '' }
  },
  level:      { type: Number, default: 1 },
  experience: { type: Number, default: 0 },
  lastAppliedProgressionResultSequence: { type: Number, default: 0 },
  lastProgressionReceipt:               { type: progressionReceiptSchema, default: null },
  appliedProgressionReceipts:           { type: [progressionReceiptSchema], default: [] },
  characterAttributes:                  { type: characterAttributeStateSchema, default: () => ({}) },
  preparedAbilities:                    { type: preparedAbilitiesSchema,       default: () => ({}) },
  unlockedAbilities:                    { type: [String],                      default: [] },
  inventory: {
    inventorySchemaVersion: { type: Number, default: 1 },
    buyback: { type: buybackSchema, default: () => ({}) },
    weeklyStock: { type: weeklyStockSchema, default: () => ({}) },
    currency:           { type: Number, default: 0 },
    stash:              { type: [itemSchema],             default: [] },
    loadout:            { type: [itemSchema],             default: [] },
    preparedEquipment:  { type: preparedEquipmentSchema,  default: () => ({}) },
    // Null when no raid reservation is active; set when the player queues for a raid.
    pendingReservation: { type: pendingReservationSchema, default: null },
    // Server-only, bounded; default undefined keeps schemas 1-7 unchanged.
    closedRaidReservations: { type: [closedRaidReservationSchema], default: undefined },
    // Durable backend replay barriers: unlike the client cache, these must not be pruned.
    // Authoritative results have a TTL, so these receipts preserve single consumption.
    appliedExtractionReceipts: { type: [extractionReceiptSchema], default: [] }
  },
  createdAt: {
    type: Date,
    default: Date.now
  },
  // Newest 64 Shop/ability/mission receipts: the replay window. Older receipts are evicted, so a retry of an
  // evicted timestamped id is rejected through shopReceiptWatermark instead of being applied again.
  appliedShopReceipts: { type: [shopReceiptSchema], default: [] },
  // Durable mission claim keys (TASK-310): never evicted, ensuring each mission instance claims gold at most once.
  appliedMissionClaims: { type: [String], default: [] },
  // Global weekly missions state (US-99 / TASK-378 & TASK-379).
  weeklyMissions: { type: weeklyMissionsSchema, default: () => ({}) },
  // NPC narrative chains progression (US-100 / TASK-380).
  narrativeChains: { type: [narrativeChainProgressSchema], default: () => [] },
  // Highest id timestamp (unix ms) among evicted receipts; see services/ShopReceiptRetention.js.
  shopReceiptWatermark: { type: Number, default: 0 },
  revision: {
    type: Number,
    default: 0
  }
});

// A document save must obey the same cross-location invariants as service writes.
characterSchema.path('inventory.inventorySchemaVersion').validate(function (version) {
  return !(version >= 3) || validInventory(this.inventory);
}, 'INVALID_INVENTORY');

// A slot missing from a stored document is defaulted while its embedded equipment is cast, which can happen before a
// later-stored inventorySchemaVersion is applied; the slot then receives the legacy '' default inside a v3+ inventory
// (US-95: profiles saved before the necklace slot). '' is never a valid v3+ slot value, so it reads as the empty slot.
function readEmptySlotsAsNull(equipment) {
  if (!equipment) return;
  for (const slot of EQUIPMENT_SLOTS) {
    if (equipment[slot] === '') equipment[slot] = null;
  }
}

characterSchema.post('init', function () {
  if (!(this.inventory?.inventorySchemaVersion >= 3)) return;
  readEmptySlotsAsNull(this.inventory.preparedEquipment);
  readEmptySlotsAsNull(this.inventory.pendingReservation?.preparedEquipment);
});

module.exports = mongoose.model('Character', characterSchema);
