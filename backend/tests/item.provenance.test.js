'use strict';

// Sprint 21 T3: pure rules of loot provenance (schema 7). No database: the key, the fail-closed reading, schema 7 validation,
// the merge rule of receiveItem and the extraction reconciliation against the admitted reservation.
const test = require('node:test');
const assert = require('node:assert/strict');
const { PROVENANCE_SCHEMA, ORIGINS, MAX_EXPEDITION_ID_LENGTH, provenanceOf, provenanceKey, sameProvenance, validStoredProvenance,
  isProvenanceStackable, reconcileResultProvenance } = require('../src/services/ItemProvenance');
const { validInventory, validItem, validateResultItems, createEquipment, createGem } = require('../src/services/ItemInstances');
const { receiveItem, inventoryFull } = require('../src/services/InventoryEntries');

const BONE = 'RES_WITHERED_BONE';
const RAID = 'raid-111111';
const OLD = 'raid-222222';
const town = (lootId, amount) => ({ lootId, amount, origin: 'town', expeditionId: '' });
const dungeon = (lootId, amount, expeditionId = RAID) => ({ lootId, amount, origin: 'dungeon', expeditionId });
const slotted = (entry, slot) => ({ slot, ...entry });
const inventory = (patch = {}) => ({ inventorySchemaVersion: 7, stash: [], loadout: [], preparedEquipment: {}, pendingReservation: null, ...patch });
const brief = items => items.map(({ lootId, amount, origin, expeditionId }) => `${lootId}:${amount}:${origin}:${expeditionId}`).sort();

test('the schema and the canonical tokens', () => {
  assert.equal(PROVENANCE_SCHEMA, 7);
  assert.deepEqual([...ORIGINS], ['town', 'dungeon']);
  assert.equal(MAX_EXPEDITION_ID_LENGTH, 64);
});

test('reading is fail closed: anything that is not a complete dungeon provenance is town', () => {
  assert.deepEqual(provenanceOf(dungeon(BONE, 1, OLD)), { origin: 'dungeon', expeditionId: OLD });
  assert.deepEqual(provenanceOf(town(BONE, 1)), { origin: 'town', expeditionId: '' });
  for (const entry of [{}, { origin: 'dungeon' }, { origin: 'dungeon', expeditionId: '' }, { origin: 'dungeon', expeditionId: 5 }, { origin: 'DUNGEON', expeditionId: RAID },
    { origin: 'raid', expeditionId: RAID }, { origin: null, expeditionId: RAID }, { origin: 'town', expeditionId: RAID }, { expeditionId: RAID }, null, undefined]) {
    assert.deepEqual(provenanceOf(entry), { origin: 'town', expeditionId: '' }, JSON.stringify(entry));
  }
});

test('the key distinguishes origin and expedition, nothing else', () => {
  assert.equal(provenanceKey(dungeon(BONE, 1)), provenanceKey({ ...dungeon('OTHER', 9), slot: 3 }));
  assert.notEqual(provenanceKey(dungeon(BONE, 1)), provenanceKey(dungeon(BONE, 1, OLD)));
  assert.notEqual(provenanceKey(dungeon(BONE, 1)), provenanceKey(town(BONE, 1)));
  assert.equal(provenanceKey({ lootId: BONE, amount: 1 }), provenanceKey(town(BONE, 1)));
  assert.equal(sameProvenance({ lootId: BONE }, town(BONE, 1)), true);
  assert.equal(sameProvenance(dungeon(BONE, 1), dungeon(BONE, 2, OLD)), false);
});

test('stored provenance validity: absent, town or a complete dungeon provenance', () => {
  for (const entry of [{}, town(BONE, 1), dungeon(BONE, 1), dungeon(BONE, 1, 'x'.repeat(64)), { origin: 'town' }]) assert.equal(validStoredProvenance(entry), true, JSON.stringify(entry));
  for (const entry of [{ origin: 'dungeon' }, { origin: 'dungeon', expeditionId: '' }, { origin: 'town', expeditionId: OLD }, { origin: 'Town', expeditionId: '' },
    { origin: 'raid', expeditionId: RAID }, { expeditionId: RAID }, dungeon(BONE, 1, 'x'.repeat(65)), { origin: 'dungeon', expeditionId: 7 }, { origin: 4 }]) {
    assert.equal(validStoredProvenance(entry), false, JSON.stringify(entry));
  }
});

test('only stackable entries of schema 7 and later carry provenance', () => {
  assert.equal(isProvenanceStackable(7, BONE), true);
  assert.equal(isProvenanceStackable(6, BONE), false);
  assert.equal(isProvenanceStackable(7, 'arming_sword'), false);
  assert.equal(isProvenanceStackable(7, 'GEM_SWIFTNESS_FRAGMENT'), false);
});

test('schema 7 validation of stored inventories', () => {
  const sword = { slot: 3, amount: 1, ...createEquipment('arming_sword', undefined, { schema: 7 }) };
  const gem = { slot: 4, amount: 1, ...createGem('GEM_SWIFTNESS_FRAGMENT', 'town') };
  assert.equal(validInventory(inventory({ stash: [slotted(dungeon(BONE, 2), 0), slotted(town('CON_HEALTH_POTION', 1), 1), slotted({ lootId: BONE, amount: 1 }, 2), sword, gem] })), true);
  for (const bad of [{ origin: 'dungeon' }, { origin: 'town', expeditionId: OLD }, { origin: 'Dungeon', expeditionId: RAID }, { origin: 'raid', expeditionId: RAID },
    { expeditionId: RAID }, { origin: 'dungeon', expeditionId: 'x'.repeat(65) }]) {
    assert.equal(validInventory(inventory({ stash: [{ slot: 0, lootId: BONE, amount: 1, ...bad }] })), false, JSON.stringify(bad));
  }
  assert.equal(validInventory(inventory({ stash: [{ ...sword, origin: 'town', expeditionId: '' }] })), false, 'equipment never carries provenance');
  assert.equal(validInventory(inventory({ stash: [{ ...gem, origin: 'dungeon', expeditionId: RAID }] })), false, 'a gem keeps its instance origin only');
  assert.equal(validInventory(inventory({ pendingReservation: { items: [slotted({ lootId: BONE, amount: 1, origin: 'dungeon' }, 0)], preparedEquipment: {} } })), false);
  assert.equal(validInventory(inventory({ pendingReservation: { items: [slotted(dungeon(BONE, 1), 0)], preparedEquipment: {} } })), true);
  // Before schema 7 the fields do not exist.
  assert.equal(validInventory(inventory({ inventorySchemaVersion: 6, stash: [slotted(town(BONE, 1), 0)] })), false);
  assert.equal(validInventory(inventory({ inventorySchemaVersion: 6, stash: [slotted({ lootId: BONE, amount: 1 }, 0)] })), true);
  assert.equal(validItem(slotted(dungeon(BONE, 1), 0), true, 7), true);
  assert.equal(validItem(slotted(dungeon(BONE, 1), 0), true, 6), false);
});

test('receiveItem merges only stacks of the same lootId, origin and expedition', () => {
  const items = [];
  receiveItem(items, 'loadout', town(BONE, 2), 7);
  receiveItem(items, 'loadout', dungeon(BONE, 3), 7);
  receiveItem(items, 'loadout', dungeon(BONE, 1, OLD), 7);
  receiveItem(items, 'loadout', town(BONE, 1), 7);
  receiveItem(items, 'loadout', dungeon(BONE, 4), 7);
  assert.deepEqual(items, [slotted(town(BONE, 3), 0), slotted(dungeon(BONE, 7), 1), slotted(dungeon(BONE, 1, OLD), 2)]);
});

test('receiveItem stamps an incoming stack that names no provenance as town (fail closed) and keeps v6 untouched', () => {
  const items = [];
  receiveItem(items, 'loadout', { lootId: BONE, amount: 2 }, 7);
  receiveItem(items, 'loadout', { lootId: BONE, amount: 1, origin: 'raid', expeditionId: RAID }, 7);
  assert.deepEqual(items, [slotted(town(BONE, 3), 0)]);
  const legacy = [];
  receiveItem(legacy, 'loadout', { lootId: BONE, amount: 2 }, 6);
  receiveItem(legacy, 'loadout', { lootId: BONE, amount: 1, origin: 'dungeon', expeditionId: RAID }, 6);
  assert.deepEqual(legacy, [{ lootId: BONE, amount: 3, slot: 0 }]);
});

test('receiveItem never gives equipment or gem units provenance', () => {
  const items = [];
  receiveItem(items, 'loadout', { amount: 1, ...createEquipment('arming_sword', undefined, { schema: 7 }), origin: 'dungeon', expeditionId: RAID }, 7);
  receiveItem(items, 'loadout', { lootId: 'GEM_SWIFTNESS_FRAGMENT', amount: 2, origin: 'dungeon', expeditionId: RAID }, 7);
  assert.equal(items.length, 3);
  for (const item of items) { assert.equal(Object.hasOwn(item, 'origin'), false); assert.equal(Object.hasOwn(item, 'expeditionId'), false); }
});

test('a stack kept apart by provenance still needs a free slot: full inventories reject it, unless the extraction folds the split into the least eligible stack of its lootId', () => {
  const full = Array.from({ length: 30 }, (_, slot) => slotted(town(slot === 0 ? BONE : `item_${slot}`, 1), slot));
  assert.throws(() => receiveItem(structuredClone(full), 'loadout', dungeon(BONE, 1), 7), { errorCode: 'INVENTORY_FULL' });
  const folded = structuredClone(full);
  receiveItem(folded, 'loadout', dungeon(BONE, 2), 7, { foldSplit: true });
  assert.equal(folded.length, 30, 'no slot is added');
  assert.deepEqual(folded[0], slotted(town(BONE, 3), 0), 'the units take the provenance of the stack they fold into, never the other way round');
  // A lootId's first stack still obeys the capacity: only a split of a lootId that is already placed folds.
  assert.throws(() => receiveItem(structuredClone(full), 'loadout', dungeon('brand_new', 1), 7, { foldSplit: true }), { errorCode: 'INVENTORY_FULL' });
  // The fold never changes the expedition of a unit and never grants eligibility: it goes into the town stack of the lootId.
  const mixed = [slotted(dungeon(BONE, 1, OLD), 0), slotted(dungeon(BONE, 1), 1), slotted(town(BONE, 1), 2),
    ...Array.from({ length: 27 }, (_, index) => slotted(town(`item_${index}`, 1), index + 3))];
  receiveItem(mixed, 'loadout', dungeon(BONE, 5, 'raid-333333'), 7, { foldSplit: true });
  assert.deepEqual(mixed.slice(0, 3), [slotted(dungeon(BONE, 1, OLD), 0), slotted(dungeon(BONE, 1), 1), slotted(town(BONE, 6), 2)]);
  // Without a town stack the smallest dungeon stack of the lootId is relabeled town and receives the units (ties: lowest slot).
  const noTown = mixed.map(item => item.lootId === BONE && item.origin === 'town' ? { ...item, lootId: 'gone' } : item);
  receiveItem(noTown, 'loadout', dungeon(BONE, 4, 'raid-555555'), 7, { foldSplit: true });
  assert.deepEqual(noTown.slice(0, 2), [slotted(town(BONE, 5), 0), slotted(dungeon(BONE, 1), 1)], 'the acquired units never become the older expedition');
  const uneven = [slotted(dungeon(BONE, 3, OLD), 0), slotted(dungeon(BONE, 1), 1), ...Array.from({ length: 28 }, (_, index) => slotted(town(`item_${index}`, 1), index + 2))];
  receiveItem(uneven, 'loadout', dungeon(BONE, 2, 'raid-444444'), 7, { foldSplit: true });
  assert.deepEqual(uneven.slice(0, 2), [slotted(dungeon(BONE, 3, OLD), 0), slotted(town(BONE, 3), 1)]);
  assert.equal(typeof inventoryFull, 'function');
  const merged = structuredClone(full);
  receiveItem(merged, 'loadout', town(BONE, 4), 7);
  assert.equal(merged[0].amount, 5);
});

test('result items of schema 7 are canonical: provenance only on stackables, town by default, the raid id for acquired units', () => {
  const result = validateResultItems([{ lootId: BONE, amount: 2 }, { lootId: BONE, amount: 1, origin: ' Dungeon ' }, { lootId: BONE, amount: 1, origin: 'dungeon', expeditionId: OLD },
    { lootId: 'arming_sword', amount: 1 }, { lootId: BONE, amount: 3, origin: 'town', expeditionId: '' }], 7, { raidId: RAID });
  assert.deepEqual(result, [town(BONE, 2), dungeon(BONE, 1), dungeon(BONE, 1, OLD), { lootId: 'arming_sword', amount: 1 }, town(BONE, 3)]);
  // Without the raid id nothing can be acquired: fail closed.
  assert.deepEqual(validateResultItems([{ lootId: BONE, amount: 1, origin: 'dungeon' }], 7), [town(BONE, 1)]);
});

test('result items reject malformed provenance and provenance on equipment or gems', () => {
  for (const bad of [{ origin: 'raid' }, { origin: 4 }, { origin: 'dungeon', expeditionId: 4 }, { origin: 'dungeon', expeditionId: 'x'.repeat(65) }, { origin: 'town', expeditionId: OLD }, { expeditionId: OLD }]) {
    assert.throws(() => validateResultItems([{ lootId: BONE, amount: 1, ...bad }], 7, { raidId: RAID }), { errorCode: 'INVALID_INVENTORY' }, JSON.stringify(bad));
  }
  assert.throws(() => validateResultItems([{ lootId: 'arming_sword', amount: 1, origin: 'town' }], 7, { raidId: RAID }), { errorCode: 'INVALID_INVENTORY' });
  assert.throws(() => validateResultItems([{ lootId: 'GEM_SWIFTNESS_FRAGMENT', amount: 1, origin: 'dungeon' }], 7, { raidId: RAID }), { errorCode: 'INVALID_INVENTORY' });
});

test('result items of schema 6 and earlier ignore provenance fields instead of storing them', () => {
  assert.deepEqual(validateResultItems([{ lootId: BONE, amount: 2, origin: 'dungeon', expeditionId: RAID }], 6), [{ lootId: BONE, amount: 2 }]);
});

test('reconciliation: acquired units are dungeon with the raid id and carried units keep their admitted provenance', () => {
  const reserved = [slotted(town(BONE, 5), 0), slotted(dungeon(BONE, 3, OLD), 1)];
  const result = reconcileResultProvenance([town(BONE, 5), dungeon(BONE, 3, OLD), dungeon(BONE, 2)], reserved, RAID);
  assert.deepEqual(brief(result), brief([town(BONE, 5), dungeon(BONE, 3, OLD), dungeon(BONE, 2)]));
});

test('reconciliation never grants dungeon eligibility: a claim above the admitted pool becomes town', () => {
  const reserved = [slotted(dungeon(BONE, 2, OLD), 0)];
  // Carried claim above its pool, a claim of a key that was never admitted, and a town claim.
  const result = reconcileResultProvenance([dungeon(BONE, 5, OLD), dungeon(BONE, 1, 'raid-999999'), town(BONE, 1)], reserved, RAID);
  assert.deepEqual(brief(result), brief([dungeon(BONE, 2, OLD), town(BONE, 5)]));
});

test('reconciliation: units that fit inside what was carried in cannot be relabeled as acquired (ambiguity resolves to non-eligible)', () => {
  assert.deepEqual(brief(reconcileResultProvenance([dungeon(BONE, 5)], [slotted(town(BONE, 5), 0)], RAID)), brief([town(BONE, 5)]));
  assert.deepEqual(brief(reconcileResultProvenance([dungeon(BONE, 8)], [slotted(town(BONE, 5), 0)], RAID)), brief([dungeon(BONE, 3), town(BONE, 5)]));
  // Some carried units were dropped: the acquired claim is capped by the surplus over the carried total.
  assert.deepEqual(brief(reconcileResultProvenance([town(BONE, 4), dungeon(BONE, 5)], [slotted(town(BONE, 10), 0)], RAID)), brief([town(BONE, 9)]));
});

test('reconciliation without a reservation: every carried claim is town, acquired units stand', () => {
  assert.deepEqual(brief(reconcileResultProvenance([dungeon(BONE, 2), dungeon(BONE, 1, OLD)], null, RAID)), brief([dungeon(BONE, 2), town(BONE, 1)]));
  assert.deepEqual(brief(reconcileResultProvenance([dungeon(BONE, 2)], undefined, RAID)), brief([dungeon(BONE, 2)]));
});

test('reconciliation emits the least eligible stack of a lootId first: town, then carried dungeon, then acquired', () => {
  const reserved = [slotted(town(BONE, 1), 0), slotted(dungeon(BONE, 2, OLD), 1)];
  const output = reconcileResultProvenance([dungeon(BONE, 3), dungeon(BONE, 2, OLD), town(BONE, 1)], reserved, RAID);
  assert.deepEqual(output.map(item => [item.origin, item.expeditionId, item.amount]), [['town', '', 1], ['dungeon', OLD, 2], ['dungeon', RAID, 3]]);
});

test('reconciliation keeps lootIds apart, preserves equipment and gem entries and their order, and never loses a unit', () => {
  const sword = { lootId: 'arming_sword', amount: 1 };
  const reserved = [slotted(town('RES_RUNE_FRAGMENT', 3), 0), slotted(town(BONE, 1), 1)];
  const input = [dungeon(BONE, 3), sword, dungeon('RES_RUNE_FRAGMENT', 3), { lootId: 'GEM_SWIFTNESS_FRAGMENT', amount: 1 }];
  const output = reconcileResultProvenance(input, reserved, RAID);
  // Every lootId keeps the position of its first stack; the stacks provenance splits off follow after all of them.
  assert.deepEqual(output.map(item => item.lootId), [BONE, 'arming_sword', 'RES_RUNE_FRAGMENT', 'GEM_SWIFTNESS_FRAGMENT', BONE]);
  assert.deepEqual(brief(output.filter(item => item.lootId === BONE)), brief([town(BONE, 1), dungeon(BONE, 2)]));
  assert.deepEqual(brief(output.filter(item => item.lootId === 'RES_RUNE_FRAGMENT')), brief([town('RES_RUNE_FRAGMENT', 3)]));
  assert.deepEqual(output.filter(item => !isProvenanceStackable(7, item.lootId)), [sword, { lootId: 'GEM_SWIFTNESS_FRAGMENT', amount: 1 }]);
  assert.equal(output.reduce((sum, item) => sum + item.amount, 0), input.reduce((sum, item) => sum + item.amount, 0));
});

test('reconciliation does not mutate its inputs and ignores instance entries of the reservation', () => {
  const reserved = [slotted(town(BONE, 2), 0), { slot: 1, amount: 1, ...createEquipment('arming_sword', undefined, { schema: 7 }) }];
  const input = [dungeon(BONE, 2)];
  const snapshot = structuredClone([reserved, input]);
  reconcileResultProvenance(input, reserved, RAID);
  assert.deepEqual([reserved, input], snapshot);
});
