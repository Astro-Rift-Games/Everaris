'use strict';

// Loot provenance (Sprint 21 T3, FIX-104 S13/S15/S16), inventory schema 7.
//
// Every stackable inventory entry from schema 7 carries `origin` ('town' | 'dungeon') and `expeditionId` ('' for town; for a dungeon
// unit the raid it was acquired in). The canonical expedition id is the backend `raidId` (`raid-<code>`), which is also the Unity
// `RaidGenerationId` (FusionSessionLauncher: `launchContext.RaidCode.RaidId`); the server never trusts another one for units acquired
// in the raid being committed. Equipment and gem entries are instances and carry no provenance (a gem keeps `instance.origin`).
//
// Reading is fail closed: anything that is not a complete dungeon provenance is town. Nothing here ever grants dungeon eligibility to a
// unit whose provenance cannot be proven.

const { getEquipmentTemplate, isGemLootId } = require('../config/shopCatalog');
const { normalizeLootId } = require('./InventoryLootIdNormalizer');

const PROVENANCE_SCHEMA = 7;
const ORIGINS = Object.freeze(['town', 'dungeon']);
const MAX_EXPEDITION_ID_LENGTH = 64;
const TOWN = Object.freeze({ origin: 'town', expeditionId: '' });

const present = value => value !== undefined && value !== null;
const isDungeon = (origin, expeditionId) => origin === 'dungeon' && typeof expeditionId === 'string' &&
  expeditionId.length > 0 && expeditionId.length <= MAX_EXPEDITION_ID_LENGTH;

/** True for entries that carry provenance: stackable (not equipment, not a gem instance) and from schema 7. */
function isProvenanceStackable(version, lootId) {
  return version >= PROVENANCE_SCHEMA && !getEquipmentTemplate(lootId) && !isGemLootId(lootId);
}

/** The provenance an entry stands for, `{ origin, expeditionId }`; town unless it is a complete dungeon provenance. */
function provenanceOf(entry) {
  return isDungeon(entry?.origin, entry?.expeditionId) ? { origin: 'dungeon', expeditionId: entry.expeditionId } : { ...TOWN };
}

const keyOf = ({ origin, expeditionId }) => `${origin}|${expeditionId}`;
/** Comparison key: two stacks merge only when lootId and this key are equal. */
const provenanceKey = entry => keyOf(provenanceOf(entry));
const sameProvenance = (a, b) => provenanceKey(a) === provenanceKey(b);

/**
 * Stored-shape validity: both fields absent (read as town), town (`expeditionId` '' or absent) or a complete dungeon provenance.
 * Anything else (unknown token, dungeon without an expedition, an expedition on a town unit, wrong casing) is invalid.
 */
function validStoredProvenance(entry) {
  const { origin, expeditionId } = entry ?? {};
  if (!present(origin) && !present(expeditionId)) return true;
  if (origin === 'town') return !present(expeditionId) || expeditionId === '';
  return isDungeon(origin, expeditionId);
}

const hasProvenanceFields = entry => present(entry?.origin) || present(entry?.expeditionId);

/** Copy of `entry` carrying exactly `provenance` (the stored explicit form). */
function withProvenance(entry, provenance) {
  return { ...entry, origin: provenance.origin, expeditionId: provenance.expeditionId };
}

/** Copy of `entry` without provenance fields (equipment, gems and schemas before 7). */
function withoutProvenance(entry) {
  const { origin, expeditionId, ...rest } = entry;
  return rest;
}

/** Entry as it is stored at `version`: explicit fail-closed provenance on stackables from 7, none anywhere else. */
function normalizeEntry(entry, version) {
  return isProvenanceStackable(version, entry.lootId) ? withProvenance(entry, provenanceOf(entry)) : withoutProvenance(entry);
}

const isInstanceEntry = entry => Boolean(entry?.instance) || Boolean(getEquipmentTemplate(entry?.lootId)) || isGemLootId(entry?.lootId);

/**
 * Resolves the provenance of the stackable units of an authoritative extraction result against the admitted reservation.
 *
 * `items` are canonical result items (`ItemInstances.validateResultItems` at schema 7): every stackable stack carries a valid
 * provenance, where a dungeon stack with `expeditionId === raidId` claims units acquired in this raid and any other dungeon stack
 * claims units the player carried in with that provenance. `reservationItems` are the admitted loadout entries. Per lootId:
 *   - a carried claim is honored only up to the units admitted with exactly that provenance; the excess becomes town;
 *   - units acquired in the raid cannot exceed the surplus of the lootId over everything admitted (total - admitted total): when some
 *     carried units may have been dropped or consumed the split is ambiguous and resolves to town, never to dungeon;
 *   - every unit that is not proven becomes town. Nothing is ever upgraded and no unit is created or lost.
 * Equipment and gem entries pass through unchanged. Every lootId keeps the position of its first stack and its further stacks (the ones
 * provenance splits off) follow after all of them, so the first stacks claim the same slots they always did. The stacks of a lootId are
 * emitted least eligible first (town, then carried dungeon provenances in claim order, then units acquired in the raid): the first one is
 * the stack the extraction commit folds a split into when no slot is free, so a fold never upgrades a unit.
 */
function reconcileResultProvenance(items, reservationItems, raidId) {
  const acquired = { origin: 'dungeon', expeditionId: raidId };
  const acquiredKey = keyOf(acquired);
  const townKey = keyOf(TOWN);
  const pools = new Map(); // lootId -> { total, byKey: Map(key -> units) } of the admitted reservation
  for (const entry of reservationItems ?? []) {
    if (isInstanceEntry(entry)) continue;
    const lootId = normalizeLootId(entry.lootId);
    const pool = pools.get(lootId) ?? { total: 0, byKey: new Map() };
    const key = provenanceKey(entry);
    pool.total += entry.amount;
    pool.byKey.set(key, (pool.byKey.get(key) ?? 0) + entry.amount);
    pools.set(lootId, pool);
  }

  const groups = new Map(); // lootId -> { total, claims: Map(key -> { provenance, amount }) }
  for (const item of items) {
    if (isInstanceEntry(item)) continue;
    const group = groups.get(item.lootId) ?? { total: 0, claims: new Map() };
    const provenance = provenanceOf(item);
    const key = keyOf(provenance);
    const claim = group.claims.get(key) ?? { provenance, amount: 0 };
    claim.amount += item.amount;
    group.total += item.amount;
    group.claims.set(key, claim);
    groups.set(item.lootId, group);
  }

  const resolved = new Map();
  for (const [lootId, group] of groups) {
    const pool = pools.get(lootId) ?? { total: 0, byKey: new Map() };
    const carriedStacks = [];
    let remaining = group.total;
    for (const [key, claim] of group.claims) {
      if (key === townKey || key === acquiredKey) continue;
      const kept = Math.min(claim.amount, pool.byKey.get(key) ?? 0);
      if (kept > 0) { carriedStacks.push({ ...claim.provenance, amount: kept }); remaining -= kept; }
    }
    const newClaim = group.claims.get(acquiredKey)?.amount ?? 0;
    const keptNew = Math.min(newClaim, Math.max(0, group.total - pool.total));
    if (keptNew > 0) remaining -= keptNew;
    resolved.set(lootId, [...(remaining > 0 ? [{ ...TOWN, amount: remaining }] : []), ...carriedStacks, ...(keptNew > 0 ? [{ ...acquired, amount: keptNew }] : [])]);
  }

  const output = [];
  const splits = [];
  const emitted = new Set();
  for (const item of items) {
    if (isInstanceEntry(item)) { output.push(item); continue; }
    if (emitted.has(item.lootId)) continue;
    emitted.add(item.lootId);
    const stacks = resolved.get(item.lootId).map(stack => ({ lootId: item.lootId, amount: stack.amount, origin: stack.origin, expeditionId: stack.expeditionId }));
    output.push(stacks[0]);
    splits.push(...stacks.slice(1));
  }
  return [...output, ...splits];
}

module.exports = { PROVENANCE_SCHEMA, ORIGINS, MAX_EXPEDITION_ID_LENGTH, TOWN, isProvenanceStackable, provenanceOf, provenanceKey, sameProvenance,
  validStoredProvenance, hasProvenanceFields, withProvenance, withoutProvenance, normalizeEntry, reconcileResultProvenance };
