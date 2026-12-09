'use strict';
// v3 -> v4 gem migration. TASK-343 S4/S5 as corrected by Game Design Doc 25 section 2 (FIX-157 / GD-27): the provisional
// placeholder gems RES_RUBY_GEM, RES_SAPPHIRE_GEM and the INSTALLED RES_ATTUNEMENT_GEM are deleted without compensation; equipment,
// unlocked sockets and the loose RES_ATTUNEMENT_GEM material (the definitive Gema de Afinacion resource) are kept.
const test = require('node:test');
const assert = require('node:assert/strict');
const { EQUIPMENT_SLOTS } = require('../src/config/equipmentSlots');
const gemMigrationMap = require('../src/config/gemMigrationMap');
const { validInventory, validateResultItems, validateResultEquipment } = require('../src/services/ItemInstances');
const { objectValue } = require('../src/services/ItemUpgrades');
const migration = require('../scripts/migrate_gem_instances');
const { planGemInstances, planStoredResult, migrateGemInstances, main } = migration;

const id = n => n.toString(16).padStart(24, '0');
const RUBY = 'RES_RUBY_GEM'; const SAPPHIRE = 'RES_SAPPHIRE_GEM'; const ATT = 'RES_ATTUNEMENT_GEM'; const BONE = 'RES_WITHERED_BONE';
const FORT = 'GEM_FORTITUDE_FRAGMENT';
const empty = () => Object.fromEntries(EQUIPMENT_SLOTS.map(slot => [slot, null]));
const sword = (slot, n, gems = [null, null]) => ({ slot, amount: 1, lootId: 'arming_sword', instance: { instanceId: id(n), modifiers: { gemSocketCount: gems.length, gems } } });
const equipped = (n, gems) => ({ lootId: 'arming_sword', instance: sword(0, n, gems).instance });
const stack = (slot, lootId, amount) => ({ slot, lootId, amount });
const character = (inventory, extra = {}) => ({ _id: 'character', revision: 7, accountId: 'account',
  inventory: { inventorySchemaVersion: 3, currency: 321, stash: [], loadout: [], preparedEquipment: empty(), pendingReservation: null, ...inventory }, ...extra });
const socketsOf = entry => entry.instance.modifiers.gems;
const shape = list => list.map(item => [item.slot, item.lootId, item.amount]);

// Conservation oracle written independently of the script: OWNED units per raw lootId. Buy-back entries are sold items, not owned
// units: they are counted separately by `buybackUnits`.
function units(inventory) {
  const counts = {};
  const add = (lootId, amount = 1) => { counts[lootId] = (counts[lootId] ?? 0) + amount; };
  const entry = item => { if (!item) return; add(item.lootId, item.amount ?? 1); for (const gem of item.instance?.modifiers?.gems ?? []) if (gem) add(typeof gem === 'string' ? gem : gem.lootId); };
  for (const item of [...inventory.stash, ...inventory.loadout, ...(inventory.pendingReservation?.items ?? [])]) entry(item);
  for (const slot of EQUIPMENT_SLOTS) { entry(inventory.preparedEquipment?.[slot]); entry(inventory.pendingReservation?.preparedEquipment?.[slot]); }
  return counts;
}
function buybackUnits(inventory) {
  const counts = {};
  const add = (lootId, amount = 1) => { counts[lootId] = (counts[lootId] ?? 0) + amount; };
  for (const item of inventory.buyback?.entries ?? []) { add(item.lootId, item.amount); for (const gem of item.instance?.modifiers?.gems ?? []) if (gem) add(typeof gem === 'string' ? gem : gem.lootId); }
  return counts;
}
// before - after per lootId: exactly the units a deletion migration must have removed.
function lost(before, after) {
  const diff = {};
  for (const lootId of new Set([...Object.keys(before), ...Object.keys(after)])) {
    const amount = (before[lootId] ?? 0) - (after[lootId] ?? 0);
    if (amount !== 0) diff[lootId] = amount;
  }
  return diff;
}
const allIds = inventory => {
  const found = [];
  const entry = item => { if (!item?.instance) return; found.push(item.instance.instanceId); for (const gem of item.instance.modifiers?.gems ?? []) if (gem) found.push(gem.instanceId); };
  for (const item of [...inventory.stash, ...inventory.loadout, ...(inventory.pendingReservation?.items ?? [])]) entry(item);
  for (const slot of EQUIPMENT_SLOTS) { entry(inventory.preparedEquipment?.[slot]); entry(inventory.pendingReservation?.preparedEquipment?.[slot]); }
  return found;
};
const v4 = (input, plan) => ({ ...input.inventory, stash: plan.set['inventory.stash'], loadout: plan.set['inventory.loadout'],
  preparedEquipment: plan.set['inventory.preparedEquipment'], inventorySchemaVersion: 4,
  ...(plan.set['inventory.pendingReservation'] ? { pendingReservation: plan.set['inventory.pendingReservation'] } : {}),
  ...(plan.set['inventory.buyback.entries'] ? { buyback: { ...input.inventory.buyback, entries: plan.set['inventory.buyback.entries'] } } : {}) });
// The shared postconditions of every deletion case: valid v4, unique ids, no placeholder id left in a stack or a socket except the
// loose Attunement material, and the deleted counts equal what the independent oracle sees disappear.
function assertDeletion(input, plan, expectedOwned, expectedBuyback = {}) {
  assert.equal(plan.status, 'planned');
  const result = v4(input, plan);
  assert.equal(validInventory(result), true);
  const ids = allIds(result); assert.equal(new Set(ids).size, ids.length);
  assert.deepEqual(lost(units(input.inventory), units(result)), expectedOwned, 'owned units after = before - deleted placeholders');
  assert.deepEqual(lost(buybackUnits(input.inventory), buybackUnits(result)), expectedBuyback);
  assert.deepEqual(plan.deletedPlaceholders.owned, expectedOwned); assert.deepEqual(plan.deletedPlaceholders.buyback, expectedBuyback);
  return result;
}

test('the placeholder rule replaces the configurable map and keeps the v3 read constants', () => {
  assert.equal(gemMigrationMap.LEGACY_GEM_MIGRATION_MAP, undefined);
  assert.equal(migration.validateMigrationMap, undefined);
  assert.deepEqual([...gemMigrationMap.LEGACY_V3_GEM_IDS].sort(), [ATT, RUBY, SAPPHIRE]);
  assert.equal(gemMigrationMap.LEGACY_GEM_SELL_VALUE, 70);
});

test('stash: placeholder stacks are deleted, the loose Attunement stack and unrelated stacks stay untouched', () => {
  const input = character({ stash: [stack(5, RUBY, 3), stack(0, BONE, 2), stack(3, SAPPHIRE, 1), stack(4, ATT, 2)] });
  const before = structuredClone(input); const plan = planGemInstances(input);
  assert.deepEqual(input, before, 'planning never mutates the stored character');
  assert.equal(plan.set['inventory.inventorySchemaVersion'], 4);
  const result = assertDeletion(input, plan, { [RUBY]: 3, [SAPPHIRE]: 1 });
  assert.deepEqual(plan.set['inventory.stash'], [stack(0, BONE, 2), stack(4, ATT, 2)], 'no returned unit, no compensation, slots kept');
  assert.deepEqual(plan.set['inventory.loadout'], []);
  assert.equal(JSON.stringify(result).includes(RUBY) || JSON.stringify(result).includes(SAPPHIRE), false);
});

test('stash: placeholder sockets of a stored weapon become null; the weapon, its id and its socket count stay', () => {
  const input = character({ stash: [sword(3, 1, [RUBY, SAPPHIRE]), sword(4, 2, [ATT, RUBY])] });
  const plan = planGemInstances(input);
  const result = assertDeletion(input, plan, { [RUBY]: 2, [SAPPHIRE]: 1, [ATT]: 1 });
  const [first, second] = result.stash;
  assert.deepEqual([first.slot, first.lootId, first.instance.instanceId, first.instance.modifiers.gemSocketCount, socketsOf(first)], [3, 'arming_sword', id(1), 2, [null, null]]);
  assert.deepEqual([second.slot, second.instance.instanceId, second.instance.modifiers.gemSocketCount, socketsOf(second)], [4, id(2), 2, [null, null]]);
  assert.deepEqual(plan.set['inventory.loadout'], [], 'an installed Attunement is deleted, never returned to the Inventory list');
});

test('loadout: placeholder stacks and placeholder sockets are deleted; the Attunement material stack stays', () => {
  const input = character({ loadout: [stack(1, SAPPHIRE, 2), stack(2, ATT, 3), sword(4, 2, [SAPPHIRE, RUBY]), stack(6, RUBY, 1), sword(7, 3, [null, ATT])] });
  const plan = planGemInstances(input);
  const result = assertDeletion(input, plan, { [SAPPHIRE]: 3, [RUBY]: 2, [ATT]: 1 });
  assert.deepEqual(result.loadout.map(item => [item.slot, item.lootId, item.amount]), [[2, ATT, 3], [4, 'arming_sword', 1], [7, 'arming_sword', 1]]);
  assert.deepEqual([socketsOf(result.loadout[1]), socketsOf(result.loadout[2])], [[null, null], [null, null]]);
  assert.deepEqual(result.loadout.slice(1).map(item => [item.instance.instanceId, item.instance.modifiers.gemSocketCount]), [[id(2), 2], [id(3), 2]]);
});

test('preparedEquipment: placeholder sockets of equipped weapons become null and the equipped slot, id and socket count stay', () => {
  const input = character({ preparedEquipment: { ...empty(), weaponSlot1: equipped(3, [null, SAPPHIRE]), weaponSlot2: equipped(4, [RUBY, ATT]),
    helmet: { lootId: 'placeholder_helmet', instance: { instanceId: id(5) } } } });
  const plan = planGemInstances(input);
  const result = assertDeletion(input, plan, { [SAPPHIRE]: 1, [RUBY]: 1, [ATT]: 1 });
  const slots = result.preparedEquipment;
  assert.deepEqual([socketsOf(slots.weaponSlot1), socketsOf(slots.weaponSlot2)], [[null, null], [null, null]]);
  assert.deepEqual([slots.weaponSlot1.instance.instanceId, slots.weaponSlot2.instance.instanceId, slots.weaponSlot2.instance.modifiers.gemSocketCount], [id(3), id(4), 2]);
  assert.deepEqual(slots.helmet, input.inventory.preparedEquipment.helmet, 'other equipment is carried over unchanged');
  assert.deepEqual(plan.set['inventory.loadout'], []);
});

test('pendingReservation.items: placeholder stacks and sockets are deleted from the reservation; reservation fields stay', () => {
  const input = character({ pendingReservation: { reservationId: 'r', raidId: 'raid', admittedAt: null,
    items: [stack(0, RUBY, 2), sword(1, 5, [ATT, SAPPHIRE]), stack(2, ATT, 1), stack(3, BONE, 4)], preparedEquipment: empty() } });
  const plan = planGemInstances(input);
  const result = assertDeletion(input, plan, { [RUBY]: 2, [ATT]: 1, [SAPPHIRE]: 1 });
  const reservation = plan.set['inventory.pendingReservation'];
  assert.deepEqual(reservation.items.map(item => [item.slot, item.lootId, item.amount]), [[1, 'arming_sword', 1], [2, ATT, 1], [3, BONE, 4]]);
  assert.deepEqual(socketsOf(reservation.items[0]), [null, null]);
  assert.deepEqual([reservation.reservationId, reservation.raidId, reservation.admittedAt], ['r', 'raid', null]);
  assert.deepEqual(plan.set['inventory.loadout'], [], 'extraction requires an empty loadout: nothing is returned there');
  assert.equal(result.pendingReservation.items.length, 3);
});

test('pendingReservation.preparedEquipment: placeholder sockets of the reserved equipment become null', () => {
  const input = character({ pendingReservation: { reservationId: 'r', admittedAt: null, items: [],
    preparedEquipment: { ...empty(), offHand1: equipped(5, [SAPPHIRE]), weaponSlot1: equipped(6, [ATT, RUBY]) } } });
  const plan = planGemInstances(input);
  assertDeletion(input, plan, { [SAPPHIRE]: 1, [ATT]: 1, [RUBY]: 1 });
  const reserved = plan.set['inventory.pendingReservation'].preparedEquipment;
  assert.deepEqual([socketsOf(reserved.offHand1), socketsOf(reserved.weaponSlot1)], [[null], [null, null]]);
  assert.deepEqual([reserved.offHand1.instance.instanceId, reserved.weaponSlot1.instance.modifiers.gemSocketCount], [id(5), 2]);
  assert.deepEqual(plan.set['inventory.pendingReservation'].items, []);
});

test('buy-back: placeholder lines are removed; a loose Attunement line and other lines stay untouched', () => {
  const soldAt = new Date('2026-11-01T00:00:00Z');
  const line = (entryId, lootId, amount, unitPrice) => ({ entryId, lootId, amount, unitPrice, soldAt });
  const entries = [line('a', RUBY, 2, 50), line('b', 'CON_SELF_REVIVE', 2, 450), line('c', SAPPHIRE, 1, 60), line('d', ATT, 3, 75)];
  const input = character({ buyback: { sessionEpoch: 'town', entries } });
  const plan = planGemInstances(input);
  assert.equal(plan.status, 'planned', 'a placeholder line no longer aborts the character (it used to throw INVALID_BUYBACK)');
  assertDeletion(input, plan, {}, { [RUBY]: 2, [SAPPHIRE]: 1 });
  assert.deepEqual(plan.set['inventory.buyback.entries'], [entries[1], entries[3]]);
});

test('buy-back: placeholder sockets of a sold weapon become null, the socket stays and the frozen price is unchanged', () => {
  const soldAt = new Date('2026-11-01T00:00:00Z');
  const entry = { entryId: 'sale-1', lootId: 'arming_sword', amount: 1, unitPrice: 300, soldAt, instance: sword(0, 7, [RUBY, ATT]).instance };
  const input = character({ buyback: { sessionEpoch: 'town', entries: [entry, { entryId: 'sale-2', lootId: 'arming_sword', amount: 1, unitPrice: 310, soldAt, instance: sword(0, 8, [FORT, null]).instance }] } });
  const plan = planGemInstances(input);
  assertDeletion(input, plan, {}, { [RUBY]: 1, [ATT]: 1 });
  const [converted, untouched] = plan.set['inventory.buyback.entries'];
  assert.deepEqual({ ...converted, instance: undefined }, { ...entry, instance: undefined });
  assert.deepEqual([converted.unitPrice, converted.instance.instanceId, converted.instance.modifiers.gemSocketCount, socketsOf(converted)], [300, id(7), 2, [null, null]]);
  assert.deepEqual(socketsOf(untouched).map(gem => gem && [gem.lootId, gem.origin]), [[FORT, 'town'], null], 'a catalog gem in a sold weapon is still converted');
  assert.deepEqual(plan.set['inventory.loadout'], []); assert.deepEqual(plan.set['inventory.stash'], []);
  assert.equal(planGemInstances(character({})).set['inventory.buyback.entries'], undefined, 'no ledger, nothing to write');
});

test('a v3 weapon without placeholders migrates as before: catalog gem stacks and installed catalog gems become instances', () => {
  const input = character({ stash: [stack(5, FORT, 3), stack(0, BONE, 2)], loadout: [sword(1, 1, [FORT, null])] });
  const plan = planGemInstances(input);
  assert.deepEqual(plan.deletedPlaceholders, { owned: {}, buyback: {}, results: {} });
  assert.deepEqual(plan.set['inventory.stash'].map(item => [item.slot, item.lootId, item.amount, item.instance?.origin]),
    [[5, FORT, 1, 'town'], [0, BONE, 2, undefined], [1, FORT, 1, 'town'], [2, FORT, 1, 'town']], 'first unit keeps the slot, the rest the lowest free slots');
  assert.deepEqual(socketsOf(plan.set['inventory.loadout'][0]).map(gem => gem && [gem.lootId, gem.origin]), [[FORT, 'town'], null]);
  const result = v4(input, plan); assert.equal(validInventory(result), true);
  assert.deepEqual(units(result), units(input.inventory));
  const ids = allIds(result); assert.equal(ids.length, 5); assert.equal(new Set(ids).size, 5);
});

test('counts: owned units after equal before minus deleted placeholders, per lootId, across a mixed character; every id stays unique', () => {
  const input = character({
    stash: [stack(0, RUBY, 4), sword(1, 1, [RUBY, ATT]), stack(2, BONE, 9), stack(3, ATT, 2), stack(4, FORT, 2)],
    loadout: [stack(0, SAPPHIRE, 3), sword(1, 2, [SAPPHIRE, SAPPHIRE]), stack(2, ATT, 3)],
    preparedEquipment: { ...empty(), weaponSlot1: equipped(3, [RUBY, ATT]), helmet: { lootId: 'placeholder_helmet', instance: { instanceId: id(4) } } },
    pendingReservation: { reservationId: 'r', admittedAt: null, items: [stack(0, RUBY, 2), sword(1, 5, [ATT, SAPPHIRE])], preparedEquipment: { ...empty(), offHand1: equipped(6, [RUBY, null]) } },
    buyback: { sessionEpoch: 'town', entries: [{ entryId: 'sold', lootId: 'arming_sword', amount: 1, unitPrice: 10, instance: sword(0, 8, [SAPPHIRE, ATT]).instance },
      { entryId: 'line', lootId: RUBY, amount: 5, unitPrice: 10 }] }
  });
  const plan = planGemInstances(input);
  const result = assertDeletion(input, plan, { [RUBY]: 4 + 1 + 1 + 2 + 1, [SAPPHIRE]: 3 + 2 + 1, [ATT]: 1 + 1 + 1 }, { [SAPPHIRE]: 1, [ATT]: 1, [RUBY]: 5 });
  // Survivors: the 5 loose Attunement units (2 + 3), 9 bones and the two catalog Fortitude fragments (now instances).
  assert.equal(units(result)[ATT], 5); assert.equal(units(result)[BONE], 9); assert.equal(units(result)[FORT], 2);
  assert.equal(JSON.stringify(plan.set).includes(RUBY), false); assert.equal(JSON.stringify(plan.set).includes(SAPPHIRE), false);
  assert.equal(plan.set['inventory.preparedEquipment'].helmet.instance.instanceId, id(4));
});

test('equipment keeps its value shape: the migrated weapon is valued by the v4 path as base plus socket, with no gem contribution', () => {
  const input = character({ stash: [sword(0, 1, [RUBY, null])] });
  const legacy = input.inventory.stash[0];
  // v3 path (read tolerance, decision D3): a placeholder installed in the weapon still adds its flat 70.
  assert.equal(objectValue(legacy.lootId, legacy.instance), 190);
  const plan = planGemInstances(input);
  const migrated = plan.set['inventory.stash'][0];
  assert.equal(objectValue(migrated.lootId, migrated.instance), 120, 'arming_sword 60 + first socket 60, gem 0');
  assert.deepEqual(Object.keys(migrated.instance).sort(), ['instanceId', 'modifiers'], 'the instance stores no cached derived value');
  assert.deepEqual(Object.keys(migrated.instance.modifiers).sort(), ['gemSocketCount', 'gems']);
  const plain = planGemInstances(character({ stash: [sword(0, 2, [null, null])] })).set['inventory.stash'][0];
  assert.equal(objectValue(plain.lootId, plain.instance), 120, 'identical to a weapon that never had a gem');
});

test('malformed, already migrated, older and unknown data are skipped or aborted without a plan', () => {
  assert.deepEqual(planGemInstances({ ...character({}), inventory: { ...character({}).inventory, inventorySchemaVersion: 4 } }), { status: 'skipped', reason: 'ALREADY_V4' });
  assert.deepEqual(planGemInstances({ ...character({}), inventory: { ...character({}).inventory, inventorySchemaVersion: 2 } }), { status: 'skipped', reason: 'UNSUPPORTED_VERSION' });
  assert.deepEqual(planGemInstances({ ...character({}), inventory: { inventorySchemaVersion: 1 } }), { status: 'skipped', reason: 'UNSUPPORTED_VERSION' });
  for (const stash of [[stack(0, RUBY, 0)], [stack(0, RUBY, 1.5)], [{ lootId: RUBY, amount: 1 }], [stack(0, RUBY, 1), stack(0, BONE, 1)],
    [{ slot: 0, lootId: RUBY, amount: 1, instance: { instanceId: id(1) } }], [{ ...sword(0, 1, ['RES_FIRE_GEM']) }], [sword(0, 1, [{ instanceId: id(9) }])]]) {
    assert.equal(planGemInstances(character({ stash })).status, 'aborted', JSON.stringify(stash));
  }
  assert.equal(planGemInstances(character({ stash: [sword(0, 1), sword(1, 1)] })).status, 'aborted', 'duplicate ids in the source are not repaired');
  assert.equal(planGemInstances(character({ preparedEquipment: { ...empty(), weaponSlot1: 'arming_sword' } })).status, 'aborted');
  assert.equal(planGemInstances(character({ buyback: { sessionEpoch: 'town', entries: [{ entryId: 'x', lootId: 3, amount: 1, unitPrice: 1 }] } })).status, 'aborted');
});

test('stored extraction results: placeholder items and sockets are deleted, nothing is appended, the Attunement material stays', () => {
  const result = { _id: 'r1', accountId: 'account', consumed: false,
    items: [{ lootId: RUBY, amount: 2 }, { lootId: ATT, amount: 1 }, { lootId: 'arming_sword', amount: 1, modifiers: { gemSocketCount: 2, gems: [RUBY, ATT] } }, { lootId: BONE, amount: 4 }],
    preparedEquipment: { ...empty(), weaponSlot1: { lootId: 'arming_sword', modifiers: { gemSocketCount: 1, gems: [SAPPHIRE] } },
      weaponSlot2: { lootId: 'arming_sword', modifiers: { gemSocketCount: 1, gems: [ATT] } }, offHand1: { lootId: 'arming_sword', modifiers: { gemSocketCount: 2, gems: [null, FORT] } } } };
  const before = structuredClone(result); const set = planStoredResult(result);
  assert.deepEqual(result, before);
  assert.deepEqual(set.items, [{ lootId: ATT, amount: 1 }, { lootId: 'arming_sword', amount: 1, modifiers: { gemSocketCount: 2, gems: [null, null] } }, { lootId: BONE, amount: 4 }],
    'the RUBY stack is gone, the sockets are null and no material is returned (the loose Attunement stays at its own amount)');
  assert.deepEqual(set.preparedEquipment.weaponSlot1, { lootId: 'arming_sword', modifiers: { gemSocketCount: 1, gems: [null] } });
  assert.deepEqual(set.preparedEquipment.weaponSlot2, { lootId: 'arming_sword', modifiers: { gemSocketCount: 1, gems: [null] } });
  assert.deepEqual(set.preparedEquipment.offHand1, { lootId: 'arming_sword', modifiers: { gemSocketCount: 2, gems: [null, FORT] } }, 'catalog gems in results are untouched');
  assert.deepEqual(validateResultItems(set.items), set.items); assert.deepEqual(validateResultEquipment(set.preparedEquipment), set.preparedEquipment);
  assert.equal(JSON.stringify(set).includes('instanceId'), false);
  assert.equal(planStoredResult({ items: [], preparedEquipment: undefined }).preparedEquipment, undefined, 'a result without equipment stays without it');
  for (const broken of [{ items: [{ lootId: RUBY, amount: 0 }] }, { items: 'x' }, { items: [null] }, { items: [], preparedEquipment: { weaponSlot1: 'arming_sword' } },
    { items: [{ lootId: 'arming_sword', amount: 1, modifiers: { gemSocketCount: 1, gems: [{ instanceId: id(1) }] } }] }]) assert.throws(() => planStoredResult(broken), Error, JSON.stringify(broken));
});

test('a stored result whose items all were placeholders becomes an empty list that still validates', () => {
  const set = planStoredResult({ items: [{ lootId: RUBY, amount: 3 }, { lootId: SAPPHIRE, amount: 1 }], preparedEquipment: undefined });
  assert.deepEqual(set.items, []);
  assert.deepEqual(validateResultItems(set.items), []);
  assert.equal('preparedEquipment' in set, false);
});

// Driver: results first (independently idempotent), then one revision-guarded character update.
function fakeStore(initial, storedResults = []) {
  const state = { character: structuredClone(initial), results: structuredClone(storedResults), writes: 0, resultWrites: 0 };
  const characters = { async *find() { yield structuredClone(state.character); }, async findOne() { return structuredClone(state.character); },
    async updateOne(filter, update) {
      if (filter['inventory.inventorySchemaVersion'] !== state.character.inventory.inventorySchemaVersion || filter.revision !== state.character.revision) return { matchedCount: 0 };
      state.writes++; for (const [path, value] of Object.entries(update.$set)) {
        const keys = path.split('.'); let object = state.character; for (const key of keys.slice(0, -1)) object = object[key]; object[keys.at(-1)] = structuredClone(value);
      }
      state.character.revision += update.$inc.revision; return { matchedCount: 1 };
    } };
  const results = { async *find() { for (const result of state.results) yield structuredClone(result); },
    async updateOne(filter, update) { const result = state.results.find(item => item._id === filter._id); if (!result) return { matchedCount: 0 };
      state.resultWrites++; Object.assign(result, structuredClone(update.$set)); return { matchedCount: 1 }; } };
  return { state, characters, results };
}
const run = (store, options = {}) => { const records = []; return migrateGemInstances(store.characters, store.results, { report: record => records.push(record), ...options }).then(summary => ({ summary, records })); };

test('migrating deletes placeholders in the character and its results, writes v4 with revision + 1, and a dry-run writes nothing', async () => {
  const input = character({ stash: [stack(5, RUBY, 2), sword(1, 1, [RUBY, ATT]), stack(6, ATT, 1)], buyback: { sessionEpoch: 'town', entries: [{ entryId: 'line', lootId: SAPPHIRE, amount: 2, unitPrice: 5 }] } });
  const stored = [{ _id: 'r1', accountId: 'account', consumed: false, items: [{ lootId: RUBY, amount: 3 }], preparedEquipment: undefined },
    { _id: 'r2', accountId: 'account', consumed: false, items: [{ lootId: 'arming_sword', amount: 1, modifiers: { gemSocketCount: 1, gems: [ATT] } }, { lootId: BONE, amount: 1 }] },
    { _id: 'r3', accountId: 'account', consumed: false, items: [{ lootId: BONE, amount: 1 }] }];
  const store = fakeStore(input, stored);
  const expected = { owned: { [RUBY]: 3, [ATT]: 1 }, buyback: { [SAPPHIRE]: 2 }, results: { [RUBY]: 3, [ATT]: 1 } };
  const dry = await run(store, { dryRun: true });
  assert.deepEqual([dry.summary.planned, dry.summary.migrated, dry.summary.exitCode], [1, 0, 0]);
  assert.deepEqual(dry.records[0].deletedPlaceholders, expected, 'the dry run reports the same deletion counts');
  assert.equal(dry.records[0].results, 2, 'results counts the stored result documents to rewrite');
  assert.equal(dry.records[0].droppedBuybackMaterials, undefined);
  assert.deepEqual(store.state.character, input); assert.equal(store.state.writes + store.state.resultWrites, 0);
  const first = await run(store);
  assert.deepEqual([first.summary.scanned, first.summary.migrated, first.summary.skipped, first.summary.aborted, first.summary.exitCode], [1, 1, 0, 0, 0]);
  assert.deepEqual(first.records[0].deletedPlaceholders, expected);
  const after = store.state.character;
  assert.equal(after.revision, 8); assert.equal(after.inventory.inventorySchemaVersion, 4); assert.equal(after.inventory.currency, 321);
  assert.deepEqual(shape(after.inventory.stash.map(item => ({ ...item }))), [[1, 'arming_sword', 1], [6, ATT, 1]]);
  assert.deepEqual(socketsOf(after.inventory.stash[0]), [null, null]); assert.deepEqual(after.inventory.buyback.entries, []);
  assert.equal(validInventory(after.inventory), true);
  assert.equal(store.state.writes, 1); assert.equal(store.state.resultWrites, 2);
  assert.deepEqual(store.state.results.map(result => result.items), [[], [{ lootId: 'arming_sword', amount: 1, modifiers: { gemSocketCount: 1, gems: [null] } }, { lootId: BONE, amount: 1 }], [{ lootId: BONE, amount: 1 }]]);
  assert.equal(JSON.stringify(first.records).includes('instanceId'), false, 'reports never print inventory data');
});

test('idempotent: the second run reports ALREADY_V4 and writes nothing', async () => {
  const input = character({ stash: [stack(0, RUBY, 2), sword(1, 1, [SAPPHIRE, ATT])] });
  const store = fakeStore(input, [{ _id: 'r1', accountId: 'account', consumed: false, items: [{ lootId: RUBY, amount: 1 }] }]);
  const first = await run(store);
  assert.deepEqual([first.records[0].status, first.summary.migrated], ['migrated', 1]);
  const snapshot = structuredClone(store.state); const second = await run(store);
  assert.deepEqual([second.records[0].status, second.records[0].reason, second.records[0].deletedPlaceholders, second.summary.migrated, second.summary.skipped], ['skipped', 'ALREADY_V4', undefined, 0, 1]);
  assert.deepEqual(store.state, snapshot); assert.equal(store.state.writes, 1); assert.equal(store.state.resultWrites, 1);
});

test('a character without placeholders migrates and reports empty deletion counts', async () => {
  const store = fakeStore(character({ stash: [stack(0, BONE, 1), stack(1, ATT, 2)] }));
  const { records } = await run(store);
  assert.deepEqual([records[0].status, records[0].deletedPlaceholders], ['migrated', { owned: {}, buyback: {}, results: {} }]);
  assert.deepEqual(store.state.character.inventory.stash, [stack(0, BONE, 1), stack(1, ATT, 2)]);
});

test('a revision conflict re-reads and re-plans; bounded conflicts abort without applying anything; invalid revisions abort', async () => {
  const input = character({ stash: [stack(0, RUBY, 2)] });
  const store = fakeStore(input); let attempts = 0; const updateOne = store.characters.updateOne;
  store.characters.updateOne = async (filter, update) => {
    if (++attempts === 1) { store.state.character.revision += 1; store.state.character.inventory.currency += 1; }
    return updateOne(filter, update);
  };
  const { summary } = await run(store);
  assert.deepEqual([summary.migrated, summary.conflicts, summary.exitCode], [1, 1, 0]);
  assert.equal(store.state.character.revision, 9); assert.equal(store.state.character.inventory.currency, 322); assert.equal(store.state.character.inventory.inventorySchemaVersion, 4);
  assert.deepEqual(store.state.character.inventory.stash, []);
  const stuck = fakeStore(input); stuck.characters.updateOne = async () => ({ matchedCount: 0 });
  const aborted = await run(stuck);
  assert.deepEqual([aborted.summary.aborted, aborted.summary.conflicts, aborted.summary.exitCode], [1, 4, 1]); assert.deepEqual(stuck.state.character, input);
  for (const revision of [-1, 1.5, Number.MAX_SAFE_INTEGER]) {
    const bad = fakeStore({ ...input, revision }); const outcome = await run(bad);
    assert.deepEqual([outcome.summary.aborted, outcome.summary.exitCode], [1, 1]); assert.equal(bad.state.writes, 0);
  }
  const missing = fakeStore((({ revision, ...rest }) => rest)(input));
  missing.characters.updateOne = async (filter, update) => { assert.deepEqual(filter.revision, { $exists: false }); missing.state.character.revision = 0; missing.state.character.inventory.inventorySchemaVersion = 4; return { matchedCount: 1 }; };
  assert.equal((await run(missing)).summary.migrated, 1);
});

test('a result conflict or a malformed result aborts before the character cutover and leaves both untouched', async () => {
  const input = character({ stash: [stack(0, RUBY, 2)] });
  const stored = { _id: 'r1', accountId: 'account', items: [{ lootId: RUBY, amount: 1 }] };
  const conflict = fakeStore(input, [stored]); conflict.results.updateOne = async () => ({ matchedCount: 0 });
  const first = await run(conflict);
  assert.deepEqual([first.summary.aborted, first.summary.conflicts, first.summary.exitCode], [1, 1, 1]); assert.deepEqual(conflict.state.character, input);
  const malformed = fakeStore(input, [{ _id: 'r2', accountId: 'account', items: [{ lootId: RUBY, amount: 0 }] }]);
  const second = await run(malformed);
  assert.deepEqual([second.summary.aborted, second.summary.exitCode], [1, 1]); assert.deepEqual(malformed.state.character, input); assert.equal(malformed.state.resultWrites, 0);
  const unchanged = fakeStore(input, [{ _id: 'r3', accountId: 'account', items: [{ lootId: BONE, amount: 1 }, { lootId: ATT, amount: 1 }] }]);
  await run(unchanged); assert.equal(unchanged.state.resultWrites, 0, 'results without placeholders (a loose Attunement included) are not rewritten');
});

test('the CLI validates arguments before touching a database and its help states the deletion rule', async () => {
  assert.equal(await main(['--nope']), 2);
  const lines = []; const log = console.log; console.log = line => lines.push(line);
  try { assert.equal(await main(['--dry-run', '--help']), 0); } finally { console.log = log; }
  const help = lines.join('\n');
  assert.match(help, /delet/i); assert.doesNotMatch(help, /gemMigrationMap|mapping/i);
  await assert.rejects(() => migrateGemInstances(fakeStore(character({})).characters, null, { maxRetries: -1 }), RangeError);
});
