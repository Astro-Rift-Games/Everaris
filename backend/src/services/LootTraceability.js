'use strict';

// Per-unit loot traceability (US-102 / TASK-383, Doc 07 §§6-7), inventory schema 8.
//
// Tracks six immutable/write-once fields per unit (or per FIFO lot inside stackables):
//   origin, acquisitionRunId, acquiredByPlayerId, hasBeenExtracted, firstExtractionRunId, firstExtractedByPlayerId.
// Stackables in schema 8 group compatible units of differing traceability into ordered `lots` while conserving
// individual records and selecting for consumption/split/drop in Doc 07 §6 priority order:
//   (1) hasBeenExtracted === true (FIFO), (2) origin === 'town' && !hasBeenExtracted (FIFO), (3) origin === 'dungeon' && !hasBeenExtracted (FIFO).

const { getEquipmentTemplate, isGemLootId } = require('../config/shopCatalog');
const { EQUIPMENT_SLOTS } = require('../config/equipmentSlots');
const { normalizeLootId } = require('./InventoryLootIdNormalizer');

const TRACEABILITY_SCHEMA = 8;
const ORIGINS = Object.freeze(['town', 'dungeon']);
const MAX_RUN_ID_LENGTH = 64;
const PLAYER_ID_REGEX = /^[a-f0-9]{24}$/;
const TRACEABILITY_KEYS = Object.freeze([
  'origin',
  'acquisitionRunId',
  'acquiredByPlayerId',
  'hasBeenExtracted',
  'firstExtractionRunId',
  'firstExtractedByPlayerId'
]);
const LOT_KEYS = Object.freeze(['amount', ...TRACEABILITY_KEYS]);

const plainObject = value => value !== null && typeof value === 'object' && !Array.isArray(value);
const exactKeys = (value, keys) => plainObject(value) &&
  Object.keys(value).length === keys.length &&
  keys.every(key => Object.hasOwn(value, key));
const validPlayerId = value => typeof value === 'string' && (value === '' || PLAYER_ID_REGEX.test(value));
const validRunId = value => typeof value === 'string' && value.length <= MAX_RUN_ID_LENGTH;

/** True for stackable items carrying `lots` at `version >= TRACEABILITY_SCHEMA` (not equipment, not gems). */
function isTraceabilityStackable(version, lootId) {
  return version >= TRACEABILITY_SCHEMA && !getEquipmentTemplate(lootId) && !isGemLootId(lootId);
}

/** Creates Town traceability for a newly generated Town unit (`hasBeenExtracted` starts false). */
function createTownTraceability(acquiredByPlayerId = '') {
  return {
    origin: 'town',
    acquisitionRunId: '',
    acquiredByPlayerId: validPlayerId(acquiredByPlayerId) ? acquiredByPlayerId : '',
    hasBeenExtracted: false,
    firstExtractionRunId: '',
    firstExtractedByPlayerId: ''
  };
}

/** Creates Dungeon traceability for a newly acquired Dungeon unit (`hasBeenExtracted` starts false). */
function createDungeonTraceability(acquisitionRunId, acquiredByPlayerId = '') {
  if (!validRunId(acquisitionRunId) || acquisitionRunId.length === 0) {
    return createTownTraceability(acquiredByPlayerId);
  }
  return {
    origin: 'dungeon',
    acquisitionRunId,
    acquiredByPlayerId: validPlayerId(acquiredByPlayerId) ? acquiredByPlayerId : '',
    hasBeenExtracted: false,
    firstExtractionRunId: '',
    firstExtractedByPlayerId: ''
  };
}

/** Extracts the 6 traceability fields from a traceability object or lot. */
function pickTraceability(source) {
  return {
    origin: source.origin,
    acquisitionRunId: source.acquisitionRunId,
    acquiredByPlayerId: source.acquiredByPlayerId,
    hasBeenExtracted: source.hasBeenExtracted,
    firstExtractionRunId: source.firstExtractionRunId,
    firstExtractedByPlayerId: source.firstExtractedByPlayerId
  };
}

/**
 * Seals first extraction on a unit if `hasBeenExtracted` is false.
 * Never overwrites `origin`, `acquisitionRunId`, `acquiredByPlayerId`, or an already-sealed first extraction.
 */
function markFirstExtraction(trace, raidId, extractorPlayerId) {
  const base = pickTraceability(trace);
  if (base.hasBeenExtracted) return base;
  return {
    ...base,
    hasBeenExtracted: true,
    firstExtractionRunId: validRunId(raidId) ? raidId : '',
    firstExtractedByPlayerId: validPlayerId(extractorPlayerId) ? extractorPlayerId : ''
  };
}

/** Pre-seal Doc 05 §8 eligibility predicate (`origin === 'dungeon' && !hasBeenExtracted`). */
function isXpEligiblePreSeal(trace) {
  return Boolean(trace) && trace.origin === 'dungeon' && trace.hasBeenExtracted === false;
}

/** Strict validator for the 6-field traceability record. */
function validTraceability(trace) {
  if (!exactKeys(trace, TRACEABILITY_KEYS)) return false;
  if (!ORIGINS.includes(trace.origin)) return false;
  if (!validRunId(trace.acquisitionRunId)) return false;
  if (trace.origin === 'town' && trace.acquisitionRunId !== '') return false;
  if (!validPlayerId(trace.acquiredByPlayerId)) return false;
  if (typeof trace.hasBeenExtracted !== 'boolean') return false;
  if (!trace.hasBeenExtracted) {
    return trace.firstExtractionRunId === '' && trace.firstExtractedByPlayerId === '';
  }
  return validRunId(trace.firstExtractionRunId) && validPlayerId(trace.firstExtractedByPlayerId);
}

/** Strict validator for stackable `lots` array against `expectedAmount`. */
function validLots(lots, expectedAmount) {
  if (!Array.isArray(lots) || lots.length === 0) return false;
  let total = 0;
  for (const lot of lots) {
    if (!exactKeys(lot, LOT_KEYS)) return false;
    if (!Number.isSafeInteger(lot.amount) || lot.amount < 1) return false;
    if (!validTraceability(pickTraceability(lot))) return false;
    total += lot.amount;
    if (!Number.isSafeInteger(total)) return false;
  }
  return total === expectedAmount;
}

function traceabilityKey(trace) {
  return `${trace.origin}|${trace.acquisitionRunId}|${trace.acquiredByPlayerId}|${trace.hasBeenExtracted ? 1 : 0}|${trace.firstExtractionRunId}|${trace.firstExtractedByPlayerId}`;
}

/** Coalesces lots sharing identical 6-field traceability in first-seen FIFO order. */
function coalesceLots(lots) {
  const result = [];
  const byKey = new Map();
  for (const lot of lots || []) {
    if (!lot || !Number.isSafeInteger(lot.amount) || lot.amount < 1) continue;
    const trace = pickTraceability(lot);
    const key = traceabilityKey(trace);
    const existing = byKey.get(key);
    if (existing) {
      existing.amount += lot.amount;
    } else {
      const copy = { amount: lot.amount, ...trace };
      byKey.set(key, copy);
      result.push(copy);
    }
  }
  return result;
}

/** Merges two lot arrays without altering individual records or total quantity. */
function mergeLots(targetLots, incomingLots) {
  return coalesceLots([...(targetLots || []), ...(incomingLots || [])]);
}

function priorityTier(lot) {
  if (lot.hasBeenExtracted) return 0;
  return lot.origin === 'town' ? 1 : 2;
}

/**
 * Selects `amount` units from `lots` according to Doc 07 §6 priority:
 *   Tier 0: hasBeenExtracted === true (FIFO)
 *   Tier 1: hasBeenExtracted === false && origin === 'town' (FIFO)
 *   Tier 2: hasBeenExtracted === false && origin === 'dungeon' (FIFO)
 */
function takeLotsByPriority(lots, amount) {
  if (!Number.isSafeInteger(amount) || amount < 0) {
    throw new RangeError('Amount must be a non-negative integer.');
  }
  const working = (lots || []).map(lot => ({ amount: lot.amount, ...pickTraceability(lot) }));
  const total = working.reduce((sum, lot) => sum + lot.amount, 0);
  if (total < amount) {
    throw new RangeError(`Cannot take ${amount} unit(s) from ${total} available.`);
  }
  const taken = [];
  let remainingToTake = amount;
  for (let tier = 0; tier <= 2 && remainingToTake > 0; tier++) {
    for (const lot of working) {
      if (lot.amount <= 0 || priorityTier(lot) !== tier) continue;
      const take = Math.min(lot.amount, remainingToTake);
      lot.amount -= take;
      remainingToTake -= take;
      taken.push({ amount: take, ...pickTraceability(lot) });
      if (remainingToTake === 0) break;
    }
  }
  const remaining = working.filter(lot => lot.amount > 0);
  return { taken: coalesceLots(taken), remaining };
}

/**
 * Extracts up to `amount` units matching `predicate(lot)` in FIFO order, preserving non-matching lots.
 */
function takeLotsMatching(lots, predicate, amount) {
  if (!Number.isSafeInteger(amount) || amount < 0) {
    throw new RangeError('Amount must be a non-negative integer.');
  }
  const working = (lots || []).map(lot => ({ amount: lot.amount, ...pickTraceability(lot) }));
  const taken = [];
  let remainingToTake = amount;
  for (const lot of working) {
    if (remainingToTake === 0) break;
    if (lot.amount <= 0 || !predicate(lot)) continue;
    const take = Math.min(lot.amount, remainingToTake);
    lot.amount -= take;
    remainingToTake -= take;
    taken.push({ amount: take, ...pickTraceability(lot) });
  }
  const remaining = working.filter(lot => lot.amount > 0);
  return { taken: coalesceLots(taken), remaining, satisfied: remainingToTake === 0 };
}

/**
 * Option A (fail-closed) conversion of pre-v8 stackables (including v7 `{ origin, expeditionId }`) to v8 `lots`.
 * Existing items are already extracted (`hasBeenExtracted: true`) with unassigned player IDs (`''`).
 */
function legacyFromV7Provenance(entry) {
  const amount = entry?.amount ?? 1;
  const isDungeon = entry?.origin === 'dungeon' &&
    typeof entry?.expeditionId === 'string' &&
    entry.expeditionId.length > 0 &&
    entry.expeditionId.length <= MAX_RUN_ID_LENGTH;
  if (isDungeon) {
    return [{
      amount,
      origin: 'dungeon',
      acquisitionRunId: entry.expeditionId,
      acquiredByPlayerId: '',
      hasBeenExtracted: true,
      firstExtractionRunId: entry.expeditionId,
      firstExtractedByPlayerId: ''
    }];
  }
  return [{
    amount,
    origin: 'town',
    acquisitionRunId: '',
    acquiredByPlayerId: '',
    hasBeenExtracted: true,
    firstExtractionRunId: '',
    firstExtractedByPlayerId: ''
  }];
}

/** Option A conversion for pre-v8 gem instances (loose or installed). */
function legacyGemTraceability(origin) {
  return {
    origin: origin === 'dungeon' ? 'dungeon' : 'town',
    acquisitionRunId: '',
    acquiredByPlayerId: '',
    hasBeenExtracted: true,
    firstExtractionRunId: '',
    firstExtractedByPlayerId: ''
  };
}

/** Option A conversion for pre-v8 equipment instances. */
function legacyEquipmentTraceability() {
  return {
    origin: 'town',
    acquisitionRunId: '',
    acquiredByPlayerId: '',
    hasBeenExtracted: true,
    firstExtractionRunId: '',
    firstExtractedByPlayerId: ''
  };
}

/** Normalizes a stackable entry for schema 8 storage/serialization (drops legacy flat provenance keys). */
function normalizeStackableV8(entry) {
  const { origin, expeditionId, lots, ...rest } = entry;
  if (validLots(lots, entry.amount)) {
    return { ...rest, lots: coalesceLots(lots) };
  }
  return { ...rest, lots: legacyFromV7Provenance(entry) };
}

/** Strips v8 `lots` field when targeting pre-v8 schemas. */
function withoutLots(entry) {
  const { lots, ...rest } = entry;
  return rest;
}

function canonicalEquipmentShapeKey(lootId, modifiers) {
  const id = normalizeLootId(lootId);
  if (!modifiers || typeof modifiers !== 'object') return `${id}|`;
  const clean = {};
  if (modifiers.primary) clean.primary = modifiers.primary;
  if (modifiers.secondary) clean.secondary = modifiers.secondary;
  if (Number.isInteger(modifiers.upgradeLevel)) clean.upgradeLevel = modifiers.upgradeLevel;
  if (Number.isInteger(modifiers.gemSocketCount)) clean.gemSocketCount = modifiers.gemSocketCount;
  if (Array.isArray(modifiers.gems)) {
    clean.gems = modifiers.gems.map(gem => (gem && typeof gem === 'object' ? normalizeLootId(gem.lootId) : gem ? normalizeLootId(gem) : null));
  }
  if (modifiers.imbue) clean.imbue = modifiers.imbue;
  return `${id}|${JSON.stringify(clean)}`;
}

function addPoolUnit(pool, matchKey, trace, amount = 1) {
  if (!trace || !validTraceability(trace) || amount <= 0) return;
  const byTrace = pool.get(matchKey) ?? new Map();
  const key = traceabilityKey(trace);
  const existing = byTrace.get(key) ?? { trace: pickTraceability(trace), amount: 0 };
  existing.amount += amount;
  byTrace.set(key, existing);
  pool.set(matchKey, byTrace);
}

function takePoolUnit(pool, matchKey, claimedTrace, requestedAmount = 1) {
  const byTrace = pool.get(matchKey);
  if (!byTrace) return 0;
  const entry = byTrace.get(traceabilityKey(claimedTrace));
  if (!entry || entry.amount <= 0) return 0;
  const taken = Math.min(entry.amount, requestedAmount);
  entry.amount -= taken;
  return taken;
}

/**
 * Reconciles published Raid traceability against all admitted reservations for `raidId`,
 * computes pre-seal XP eligibility (Doc 05 §8 / Doc 07 §7, without double-counting installed gems),
 * and seals first extraction once atomically without overwriting acquisition or prior extractions.
 */
function reconcileExtractionTraceability({ items = [], preparedEquipment = {}, raidReservations = [], raidId, extractorCharacterId }) {
  const participantIds = new Set();
  if (validPlayerId(extractorCharacterId) && extractorCharacterId !== '') participantIds.add(extractorCharacterId);

  const raidStackPool = new Map();
  const ownStackTotal = new Map();
  const raidEquipmentPool = new Map();
  const raidGemPool = new Map();

  for (const holder of raidReservations || []) {
    const holderId = holder?._id ? String(holder._id) : (holder?.characterId ? String(holder.characterId) : '');
    if (validPlayerId(holderId) && holderId !== '') participantIds.add(holderId);
    const isExtractor = holderId === extractorCharacterId;
    const res = holder?.pendingReservation ?? holder?.inventory?.pendingReservation;
    if (!res) continue;

    for (const entry of res.items || []) {
      const lootId = normalizeLootId(entry.lootId);
      if (getEquipmentTemplate(lootId)) {
        const eqTrace = entry.instance?.traceability ?? entry.traceability;
        addPoolUnit(raidEquipmentPool, canonicalEquipmentShapeKey(lootId, entry.instance?.modifiers ?? entry.modifiers), eqTrace, 1);
        for (const gem of entry.instance?.modifiers?.gems ?? []) {
          if (gem && typeof gem === 'object' && gem.traceability) {
            addPoolUnit(raidGemPool, normalizeLootId(gem.lootId), gem.traceability, 1);
          }
        }
      } else if (isGemLootId(lootId)) {
        const gemTrace = entry.instance?.traceability ?? entry.traceability;
        addPoolUnit(raidGemPool, lootId, gemTrace, 1);
      } else {
        const lots = validLots(entry.lots, entry.amount) ? entry.lots : legacyFromV7Provenance(entry);
        for (const lot of lots) {
          addPoolUnit(raidStackPool, lootId, pickTraceability(lot), lot.amount);
          if (isExtractor) ownStackTotal.set(lootId, (ownStackTotal.get(lootId) ?? 0) + lot.amount);
        }
      }
    }

    for (const slot of EQUIPMENT_SLOTS) {
      const eq = res.preparedEquipment?.[slot];
      if (!eq || typeof eq !== 'object' || !eq.lootId) continue;
      const lootId = normalizeLootId(eq.lootId);
      const eqTrace = eq.instance?.traceability ?? eq.traceability;
      addPoolUnit(raidEquipmentPool, canonicalEquipmentShapeKey(lootId, eq.instance?.modifiers ?? eq.modifiers), eqTrace, 1);
      for (const gem of eq.instance?.modifiers?.gems ?? []) {
        if (gem && typeof gem === 'object' && gem.traceability) {
          addPoolUnit(raidGemPool, normalizeLootId(gem.lootId), gem.traceability, 1);
        }
      }
    }
  }

  let preSealEligibleCount = 0;

  const isCarriedClaim = trace =>
    trace.hasBeenExtracted === true ||
    trace.origin === 'town' ||
    (trace.origin === 'dungeon' && trace.acquisitionRunId !== raidId && trace.acquisitionRunId !== '');

  function reconcileUnit(claimedTrace, pool, matchKey) {
    if (!claimedTrace || !validTraceability(claimedTrace)) {
      return createTownTraceability('');
    }
    if (isCarriedClaim(claimedTrace)) {
      return takePoolUnit(pool, matchKey, claimedTrace, 1) === 1
        ? pickTraceability(claimedTrace)
        : createTownTraceability('');
    }
    const acquirer = participantIds.has(claimedTrace.acquiredByPlayerId) ? claimedTrace.acquiredByPlayerId : extractorCharacterId;
    return createDungeonTraceability(raidId, acquirer);
  }

  // Group stackable totals & carried claims per lootId first for anti-relabeling surplus checks
  const stackTotals = new Map();
  for (const item of items) {
    const lootId = normalizeLootId(item.lootId);
    if (getEquipmentTemplate(lootId) || isGemLootId(lootId)) continue;
    stackTotals.set(lootId, (stackTotals.get(lootId) ?? 0) + item.amount);
  }
  const acquiredAllowance = new Map();
  const keptCarriedByLoot = new Map();

  // Pass 1: honor carried stackable lots against raidStackPool so we know how many carried units remain accounted for
  const firstPassItems = items.map(item => {
    const lootId = normalizeLootId(item.lootId);
    if (getEquipmentTemplate(lootId) || isGemLootId(lootId)) return item;
    const rawLots = Array.isArray(item.lots) && item.lots.length > 0
      ? item.lots
      : [{ amount: item.amount, ...createTownTraceability('') }];
    const preLots = [];
    for (const lot of rawLots) {
      const trace = pickTraceability(lot);
      if (isCarriedClaim(trace)) {
        const honored = takePoolUnit(raidStackPool, lootId, trace, lot.amount);
        if (honored > 0) {
          keptCarriedByLoot.set(lootId, (keptCarriedByLoot.get(lootId) ?? 0) + honored);
          preLots.push({ amount: honored, ...trace });
        }
        if (lot.amount > honored) {
          preLots.push({ amount: lot.amount - honored, ...createTownTraceability('') });
        }
      } else {
        preLots.push({ amount: lot.amount, ...trace, _pendingAcquired: true });
      }
    }
    return { ...item, lootId, lots: preLots };
  });

  for (const [lootId, total] of stackTotals) {
    const own = ownStackTotal.get(lootId) ?? 0;
    const kept = keptCarriedByLoot.get(lootId) ?? 0;
    const unaccountedOwn = Math.max(0, own - kept);
    acquiredAllowance.set(lootId, Math.max(0, total - unaccountedOwn));
  }

  const reconciledItems = firstPassItems.map(item => {
    const lootId = normalizeLootId(item.lootId);
    if (getEquipmentTemplate(lootId)) {
      const reconciledEq = reconcileUnit(item.traceability, raidEquipmentPool, canonicalEquipmentShapeKey(lootId, item.modifiers));
      if (isXpEligiblePreSeal(reconciledEq)) preSealEligibleCount++;
      const sealedEq = markFirstExtraction(reconciledEq, raidId, extractorCharacterId);

      let sealedGemTraces;
      if (Array.isArray(item.modifiers?.gems)) {
        sealedGemTraces = item.modifiers.gems.map((gemId, idx) => {
          if (!gemId) return null;
          const reconciledGem = reconcileUnit(item.gemTraceabilities?.[idx], raidGemPool, normalizeLootId(gemId));
          if (isXpEligiblePreSeal(reconciledGem)) preSealEligibleCount++;
          return markFirstExtraction(reconciledGem, raidId, extractorCharacterId);
        });
      }
      return {
        ...item,
        lootId,
        traceability: sealedEq,
        ...(sealedGemTraces !== undefined ? { gemTraceabilities: sealedGemTraces } : {})
      };
    }

    if (isGemLootId(lootId)) {
      const reconciledGem = reconcileUnit(item.traceability, raidGemPool, lootId);
      if (isXpEligiblePreSeal(reconciledGem)) preSealEligibleCount++;
      return {
        ...item,
        lootId,
        traceability: markFirstExtraction(reconciledGem, raidId, extractorCharacterId)
      };
    }

    // Stackable pass 2: enforce acquiredAllowance, count preSealEligibleCount, and seal
    const finalLots = [];
    for (const lot of item.lots) {
      let resolvedTrace;
      if (lot._pendingAcquired) {
        const allow = acquiredAllowance.get(lootId) ?? 0;
        const honored = Math.min(lot.amount, allow);
        acquiredAllowance.set(lootId, allow - honored);
        if (honored > 0) {
          const acquirer = participantIds.has(lot.acquiredByPlayerId) ? lot.acquiredByPlayerId : extractorCharacterId;
          resolvedTrace = createDungeonTraceability(raidId, acquirer);
          if (isXpEligiblePreSeal(resolvedTrace)) preSealEligibleCount += honored;
          finalLots.push({ amount: honored, ...markFirstExtraction(resolvedTrace, raidId, extractorCharacterId) });
        }
        if (lot.amount > honored) {
          const fallback = createTownTraceability('');
          finalLots.push({ amount: lot.amount - honored, ...markFirstExtraction(fallback, raidId, extractorCharacterId) });
        }
      } else {
        resolvedTrace = pickTraceability(lot);
        if (isXpEligiblePreSeal(resolvedTrace)) preSealEligibleCount += lot.amount;
        finalLots.push({ amount: lot.amount, ...markFirstExtraction(resolvedTrace, raidId, extractorCharacterId) });
      }
    }
    return { ...item, lootId, lots: coalesceLots(finalLots) };
  });

  const reconciledEquipment = Object.fromEntries(EQUIPMENT_SLOTS.map(slot => {
    const val = preparedEquipment?.[slot] ?? null;
    if (!val) return [slot, null];
    const lootId = normalizeLootId(val.lootId);
    const reconciledEq = reconcileUnit(val.traceability, raidEquipmentPool, canonicalEquipmentShapeKey(lootId, val.modifiers));
    if (isXpEligiblePreSeal(reconciledEq)) preSealEligibleCount++;
    const sealedEq = markFirstExtraction(reconciledEq, raidId, extractorCharacterId);

    let sealedGemTraces;
    if (Array.isArray(val.modifiers?.gems)) {
      sealedGemTraces = val.modifiers.gems.map((gemId, idx) => {
        if (!gemId) return null;
        const reconciledGem = reconcileUnit(val.gemTraceabilities?.[idx], raidGemPool, normalizeLootId(gemId));
        if (isXpEligiblePreSeal(reconciledGem)) preSealEligibleCount++;
        return markFirstExtraction(reconciledGem, raidId, extractorCharacterId);
      });
    }
    return [slot, {
      ...val,
      lootId,
      traceability: sealedEq,
      ...(sealedGemTraces !== undefined ? { gemTraceabilities: sealedGemTraces } : {})
    }];
  }));

  return { items: reconciledItems, preparedEquipment: reconciledEquipment, preSealEligibleCount };
}

module.exports = {
  TRACEABILITY_SCHEMA,
  ORIGINS,
  MAX_RUN_ID_LENGTH,
  PLAYER_ID_REGEX,
  TRACEABILITY_KEYS,
  LOT_KEYS,
  isTraceabilityStackable,
  createTownTraceability,
  createDungeonTraceability,
  pickTraceability,
  markFirstExtraction,
  isXpEligiblePreSeal,
  validTraceability,
  validLots,
  traceabilityKey,
  coalesceLots,
  mergeLots,
  takeLotsByPriority,
  takeLotsMatching,
  legacyFromV7Provenance,
  legacyGemTraceability,
  legacyEquipmentTraceability,
  normalizeStackableV8,
  withoutLots,
  reconcileExtractionTraceability
};
