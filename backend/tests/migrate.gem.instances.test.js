'use strict';
// TASK-343 S4/S5: explicit, idempotent v3 -> v4 migration of placeholder gems into gem instances.
const test = require('node:test');
const assert = require('node:assert/strict');
const { EQUIPMENT_SLOTS } = require('../src/config/equipmentSlots');
const { LEGACY_GEM_MIGRATION_MAP } = require('../src/config/gemMigrationMap');
const { validInventory, validateResultItems, validateResultEquipment } = require('../src/services/ItemInstances');
const { planGemInstances, planStoredResult, validateMigrationMap, migrateGemInstances, main } = require('../scripts/migrate_gem_instances');

const id = n => n.toString(16).padStart(24, '0');
const RUBY = 'RES_RUBY_GEM'; const SAPPHIRE = 'RES_SAPPHIRE_GEM'; const ATT = 'RES_ATTUNEMENT_GEM';
const FORT = 'GEM_FORTITUDE_FRAGMENT'; const MANA = 'GEM_MANA_FRAGMENT';
const empty = () => Object.fromEntries(EQUIPMENT_SLOTS.map(slot => [slot, null]));
const sword = (slot, n, gems = [null, null]) => ({ slot, amount: 1, lootId: 'arming_sword', instance: { instanceId: id(n), modifiers: { gemSocketCount: gems.length, gems } } });
const equipped = (n, gems) => ({ lootId: 'arming_sword', instance: sword(0, n, gems).instance });
const stack = (slot, lootId, amount) => ({ slot, lootId, amount });
const character = (inventory, extra = {}) => ({ _id: 'character', revision: 7, accountId: 'account',
  inventory: { inventorySchemaVersion: 3, currency: 321, stash: [], loadout: [], preparedEquipment: empty(), pendingReservation: null, ...inventory }, ...extra });
const socketsOf = entry => entry.instance.modifiers.gems;
const gemEntries = (list, lootId) => list.filter(item => item.lootId === lootId);

// Conservation oracle written independently of the script: OWNED units per lootId after applying a mapping table.
// Buy-back entries are sold items, not owned units: they are counted separately by `buybackUnits`.
function units(inventory, map = LEGACY_GEM_MIGRATION_MAP) {
  const counts = {};
  const add = (lootId, amount = 1) => { const target = map[lootId] ?? lootId; counts[target] = (counts[target] ?? 0) + amount; };
  const entry = item => { if (!item) return; add(item.lootId, item.amount ?? 1); for (const gem of item.instance?.modifiers?.gems ?? []) if (gem) add(typeof gem === 'string' ? gem : gem.lootId); };
  for (const item of [...inventory.stash, ...inventory.loadout, ...(inventory.pendingReservation?.items ?? [])]) entry(item);
  for (const slot of EQUIPMENT_SLOTS) { entry(inventory.preparedEquipment?.[slot]); entry(inventory.pendingReservation?.preparedEquipment?.[slot]); }
  return counts;
}
function buybackUnits(inventory, map = LEGACY_GEM_MIGRATION_MAP) {
  const counts = {};
  const add = (lootId, amount = 1) => { const target = map[lootId] ?? lootId; counts[target] = (counts[target] ?? 0) + amount; };
  for (const item of inventory.buyback?.entries ?? []) { add(item.lootId, item.amount); for (const gem of item.instance?.modifiers?.gems ?? []) if (gem) add(typeof gem === 'string' ? gem : gem.lootId); }
  return counts;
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

test('a stacked placeholder gem becomes one instance per unit: first keeps the slot, the rest the lowest free slots, origin town', () => {
  const input = character({ stash: [stack(5, RUBY, 3), stack(0, 'RES_WITHERED_BONE', 2)], loadout: [stack(1, SAPPHIRE, 2), stack(2, ATT, 3)] });
  const before = structuredClone(input); const plan = planGemInstances(input);
  assert.equal(plan.status, 'planned'); assert.equal(plan.set['inventory.inventorySchemaVersion'], 4);
  assert.deepEqual(input, before, 'planning never mutates the stored character');
  const stash = plan.set['inventory.stash'];
  assert.deepEqual(stash.map(item => [item.slot, item.lootId, item.amount, item.instance?.origin]),
    [[5, FORT, 1, 'town'], [0, 'RES_WITHERED_BONE', 2, undefined], [1, FORT, 1, 'town'], [2, FORT, 1, 'town']]);
  const loadout = plan.set['inventory.loadout'];
  assert.deepEqual(loadout.map(item => [item.slot, item.lootId, item.amount]), [[1, MANA, 1], [2, ATT, 3], [0, MANA, 1]],
    'the Attunement Gem stack stays a material stack; the second sapphire takes the lowest free slot');
  assert.equal(loadout[1].instance, undefined);
  const ids = allIds(v4(input, plan)); assert.equal(ids.length, 5); assert.equal(new Set(ids).size, 5);
  for (const value of ids) assert.match(value, /^[a-f0-9]{24}$/);
  assert.equal(validInventory(v4(input, plan)), true);
  assert.deepEqual(units(v4(input, plan)), units(input.inventory));
});

test('installed placeholder gems become socket instances on the same weapon in every ownership location', () => {
  const input = character({
    stash: [sword(3, 1, [RUBY, null])], loadout: [sword(4, 2, [SAPPHIRE, RUBY])],
    preparedEquipment: { ...empty(), weaponSlot1: equipped(3, [null, SAPPHIRE]) },
    pendingReservation: { reservationId: 'r', raidId: 'raid', admittedAt: null, items: [sword(0, 4, [RUBY])], preparedEquipment: { ...empty(), offHand1: equipped(5, [SAPPHIRE]) } }
  });
  const plan = planGemInstances(input); assert.equal(plan.status, 'planned');
  const gems = entry => socketsOf(entry).map(gem => gem && [gem.lootId, gem.origin]);
  assert.deepEqual(gems(plan.set['inventory.stash'][0]), [[FORT, 'town'], null]);
  assert.deepEqual(gems(plan.set['inventory.loadout'][0]), [[MANA, 'town'], [FORT, 'town']]);
  assert.deepEqual(gems(plan.set['inventory.preparedEquipment'].weaponSlot1), [null, [MANA, 'town']]);
  const reservation = plan.set['inventory.pendingReservation'];
  assert.deepEqual(gems(reservation.items[0]), [[FORT, 'town']]); assert.deepEqual(gems(reservation.preparedEquipment.offHand1), [[MANA, 'town']]);
  assert.equal(reservation.reservationId, 'r'); assert.equal(reservation.raidId, 'raid'); assert.equal(reservation.admittedAt, null);
  // Weapon identity, slots and socket counts never change.
  assert.deepEqual([plan.set['inventory.stash'][0].instance.instanceId, plan.set['inventory.loadout'][0].instance.instanceId, plan.set['inventory.preparedEquipment'].weaponSlot1.instance.instanceId],
    [id(1), id(2), id(3)]);
  assert.equal(plan.set['inventory.loadout'][0].instance.modifiers.gemSocketCount, 2);
  const result = v4(input, plan); assert.equal(validInventory(result), true);
  const ids = allIds(result); assert.equal(ids.length, new Set(ids).size); assert.equal(ids.length, 5 + 6, '5 weapons and 6 installed gems');
  assert.deepEqual(units(result), units(input.inventory));
});

test('an installed Attunement Gem leaves the socket and returns to the Inventory list, then overflow, never discarded', () => {
  const full = Array.from({ length: 30 }, (_, slot) => stack(slot, 'RES_WITHERED_BONE', 1));
  const input = character({ stash: [sword(0, 1, [ATT, null])], loadout: full, preparedEquipment: { ...empty(), weaponSlot1: equipped(2, [ATT, ATT]) } });
  const plan = planGemInstances(input); assert.equal(plan.status, 'planned');
  assert.deepEqual(socketsOf(plan.set['inventory.stash'][0]), [null, null], 'sockets stay, now empty');
  assert.deepEqual(socketsOf(plan.set['inventory.preparedEquipment'].weaponSlot1), [null, null]);
  const returned = gemEntries(plan.set['inventory.loadout'], ATT);
  assert.deepEqual(returned.map(item => [item.slot, item.amount, item.instance]), [[30, 1, undefined], [31, 1, undefined], [32, 1, undefined]], 'full Inventory: overflow addresses, one unit each');
  assert.equal(plan.set['inventory.loadout'].length, 33); assert.deepEqual(plan.set['inventory.loadout'].slice(0, 30), full);
  const roomy = planGemInstances(character({ loadout: [stack(0, 'RES_WITHERED_BONE', 1), stack(2, 'RES_WITHERED_BONE', 1)], preparedEquipment: { ...empty(), weaponSlot1: equipped(2, [ATT, null]) } }));
  assert.deepEqual(roomy.set['inventory.loadout'].map(item => [item.slot, item.lootId]), [[0, 'RES_WITHERED_BONE'], [2, 'RES_WITHERED_BONE'], [1, ATT]], 'lowest free slot');
  assert.equal(validInventory(v4(input, plan)), true); assert.deepEqual(units(v4(input, plan)), units(input.inventory));
});

test('Attunement Gems installed in a reservation weapon return to the reservation, never to a loadout that extraction requires empty', () => {
  const input = character({ pendingReservation: { reservationId: 'r', admittedAt: null, items: [sword(0, 1, [ATT])], preparedEquipment: { ...empty(), weaponSlot1: equipped(2, [ATT]) } } });
  const plan = planGemInstances(input);
  assert.deepEqual(plan.set['inventory.loadout'], []);
  assert.deepEqual(plan.set['inventory.pendingReservation'].items.map(item => [item.slot, item.lootId, item.amount]), [[0, 'arming_sword', 1], [1, ATT, 1], [2, ATT, 1]]);
  assert.deepEqual(units(v4(input, plan)), units(input.inventory));
});

test('buy-back entries keep their weapon instance and gain socket instances; a sold Attunement is dropped, never returned', () => {
  const soldAt = new Date('2026-11-01T00:00:00Z');
  const entry = { entryId: 'sale-1', lootId: 'arming_sword', amount: 1, unitPrice: 300, soldAt, instance: sword(0, 7, [RUBY, ATT]).instance };
  const input = character({ buyback: { sessionEpoch: 'town', entries: [entry, { entryId: 'sale-2', lootId: 'CON_SELF_REVIVE', amount: 2, unitPrice: 450, soldAt }] } });
  const plan = planGemInstances(input);
  const [converted, other] = plan.set['inventory.buyback.entries'];
  assert.deepEqual({ ...converted, instance: undefined }, { ...entry, instance: undefined });
  assert.equal(converted.instance.instanceId, id(7)); assert.deepEqual(socketsOf(converted).map(gem => gem && gem.lootId), [FORT, null]);
  assert.deepEqual(other, { entryId: 'sale-2', lootId: 'CON_SELF_REVIVE', amount: 2, unitPrice: 450, soldAt });
  // The sale already paid for the Attunement (frozen price): returning it would duplicate value, so it only leaves the socket.
  assert.deepEqual(plan.set['inventory.loadout'], []); assert.deepEqual(plan.set['inventory.stash'], []);
  assert.equal(plan.droppedBuybackMaterials, 1); assert.equal(converted.unitPrice, 300);
  assert.deepEqual(units(v4(input, plan)), units(input.inventory), 'owned units are untouched');
  assert.deepEqual(buybackUnits(input.inventory), { arming_sword: 1, [FORT]: 1, [ATT]: 1, CON_SELF_REVIVE: 2 });
  assert.deepEqual(buybackUnits(v4(input, plan)), { arming_sword: 1, [FORT]: 1, CON_SELF_REVIVE: 2 }, 'the ledger lost exactly the one dropped Attunement');
  const withoutMaterial = planGemInstances(character({ buyback: { sessionEpoch: 'town', entries: [{ ...entry, instance: sword(0, 7, [RUBY, null]).instance }] } }));
  assert.equal(withoutMaterial.droppedBuybackMaterials, 0);
  const elsewhere = planGemInstances(character({ stash: [sword(0, 1, [ATT])], buyback: input.inventory.buyback }));
  assert.deepEqual([elsewhere.droppedBuybackMaterials, elsewhere.set['inventory.loadout'].map(item => item.lootId)], [1, [ATT]], 'owned weapons still return theirs');
  assert.equal(planGemInstances(character({})).set['inventory.buyback.entries'], undefined, 'no ledger, nothing to write');
});

test('the mapping table is configurable: gems, materials and unknown targets', () => {
  const input = character({ stash: [stack(0, RUBY, 2), stack(1, SAPPHIRE, 1), stack(2, ATT, 1)], loadout: [sword(0, 1, [RUBY, SAPPHIRE])] });
  const map = { RES_RUBY_GEM: 'GEM_FIRE_SHARD', RES_SAPPHIRE_GEM: 'RES_RUNE_FRAGMENT', RES_ATTUNEMENT_GEM: 'GEM_FOCUS_GEM' };
  const plan = planGemInstances(input, { map });
  assert.deepEqual(plan.set['inventory.stash'].map(item => [item.slot, item.lootId, item.amount, Boolean(item.instance)]),
    [[0, 'GEM_FIRE_SHARD', 1, true], [1, 'RES_RUNE_FRAGMENT', 1, false], [2, 'GEM_FOCUS_GEM', 1, true], [3, 'GEM_FIRE_SHARD', 1, true]]);
  assert.deepEqual(socketsOf(plan.set['inventory.loadout'][0]).map(gem => gem && gem.lootId), [null, null], 'a target that cannot be socketed leaves the socket');
  assert.deepEqual(plan.set['inventory.loadout'].slice(1).map(item => item.lootId).sort(), ['GEM_FIRE_SHARD', 'RES_RUNE_FRAGMENT']);
  assert.deepEqual(units(v4(input, plan), map), units(input.inventory, map));
  assert.equal(validInventory(v4(input, plan)), true);
  assert.equal(validateMigrationMap(LEGACY_GEM_MIGRATION_MAP), true);
  for (const bad of [{ ...LEGACY_GEM_MIGRATION_MAP, RES_RUBY_GEM: 'GEM_NOPE_GEM' }, { ...LEGACY_GEM_MIGRATION_MAP, RES_RUBY_GEM: '' }, { RES_SAPPHIRE_GEM: MANA, RES_ATTUNEMENT_GEM: ATT },
    { ...LEGACY_GEM_MIGRATION_MAP, RES_SAPPHIRE_GEM: undefined }, null]) assert.throws(() => validateMigrationMap(bad), RangeError, JSON.stringify(bad));
});

test('counts are conserved with no duplicate or lost unit across a mixed character, and every id is unique', () => {
  const input = character({
    stash: [stack(0, RUBY, 4), sword(1, 1, [RUBY, ATT]), stack(2, 'RES_WITHERED_BONE', 9), stack(3, ATT, 2)],
    loadout: [stack(0, SAPPHIRE, 3), sword(1, 2, [SAPPHIRE, SAPPHIRE]), stack(2, ATT, 3)],
    preparedEquipment: { ...empty(), weaponSlot1: equipped(3, [RUBY, ATT]), helmet: { lootId: 'placeholder_helmet', instance: { instanceId: id(4) } } },
    pendingReservation: { reservationId: 'r', admittedAt: null, items: [stack(0, RUBY, 2), sword(1, 5, [ATT, SAPPHIRE])], preparedEquipment: { ...empty(), offHand1: equipped(6, [RUBY, null]) } },
    buyback: { sessionEpoch: 'town', entries: [{ entryId: 'sold', lootId: 'arming_sword', amount: 1, unitPrice: 10, instance: sword(0, 8, [SAPPHIRE, ATT]).instance }] }
  });
  const plan = planGemInstances(input); assert.equal(plan.status, 'planned');
  const result = v4(input, plan);
  assert.deepEqual(units(result), units(input.inventory));
  assert.equal(plan.droppedBuybackMaterials, 1);
  assert.deepEqual(buybackUnits(input.inventory), { arming_sword: 1, [MANA]: 1, [ATT]: 1 });
  assert.deepEqual(buybackUnits(result), { arming_sword: 1, [MANA]: 1 }, 'only the sold Attunement left the ledger');
  const ids = allIds(result); assert.equal(new Set(ids).size, ids.length); assert.equal(validInventory(result), true);
  // Legacy ids survive nowhere.
  assert.equal(JSON.stringify(plan.set).includes(RUBY), false); assert.equal(JSON.stringify(plan.set).includes(SAPPHIRE), false);
  // Equipment and unrelated data are carried over unchanged.
  assert.deepEqual(plan.set['inventory.preparedEquipment'].helmet, input.inventory.preparedEquipment.helmet);
  assert.deepEqual(plan.set['inventory.stash'].find(item => item.lootId === 'RES_WITHERED_BONE'), stack(2, 'RES_WITHERED_BONE', 9));
});

test('malformed, already migrated, older and unknown data are skipped or aborted without a plan', () => {
  assert.deepEqual(planGemInstances({ ...character({}), inventory: { ...character({}).inventory, inventorySchemaVersion: 4 } }), { status: 'skipped', reason: 'ALREADY_V4' });
  assert.deepEqual(planGemInstances({ ...character({}), inventory: { ...character({}).inventory, inventorySchemaVersion: 2 } }), { status: 'skipped', reason: 'UNSUPPORTED_VERSION' });
  assert.deepEqual(planGemInstances({ ...character({}), inventory: { inventorySchemaVersion: 1 } }), { status: 'skipped', reason: 'UNSUPPORTED_VERSION' });
  for (const stash of [[stack(0, RUBY, 0)], [stack(0, RUBY, 1.5)], [{ lootId: RUBY, amount: 1 }], [stack(0, RUBY, 1), stack(0, 'RES_WITHERED_BONE', 1)],
    [{ slot: 0, lootId: RUBY, amount: 1, instance: { instanceId: id(1) } }], [{ ...sword(0, 1, ['RES_FIRE_GEM']) }], [sword(0, 1, [{ instanceId: id(9) }])]]) {
    assert.equal(planGemInstances(character({ stash })).status, 'aborted', JSON.stringify(stash));
  }
  assert.equal(planGemInstances(character({ stash: [sword(0, 1), sword(1, 1)] })).status, 'aborted', 'duplicate ids in the source are not repaired');
  assert.equal(planGemInstances(character({ preparedEquipment: { ...empty(), weaponSlot1: 'arming_sword' } })).status, 'aborted');
});

test('stored extraction results keep ID-free lootIds: stacks map, sockets map and returned materials become items', () => {
  const result = { _id: 'r1', accountId: 'account', consumed: false,
    items: [{ lootId: RUBY, amount: 2 }, { lootId: ATT, amount: 1 }, { lootId: 'arming_sword', amount: 1, modifiers: { gemSocketCount: 2, gems: [RUBY, ATT] } }, { lootId: 'RES_WITHERED_BONE', amount: 4 }],
    preparedEquipment: { ...Object.fromEntries(EQUIPMENT_SLOTS.map(slot => [slot, null])), weaponSlot1: { lootId: 'arming_sword', modifiers: { gemSocketCount: 1, gems: [SAPPHIRE] } },
      weaponSlot2: { lootId: 'arming_sword', modifiers: { gemSocketCount: 1, gems: [ATT] } } } };
  const before = structuredClone(result); const set = planStoredResult(result);
  assert.deepEqual(result, before);
  assert.deepEqual(set.items, [{ lootId: FORT, amount: 2 }, { lootId: ATT, amount: 1 }, { lootId: 'arming_sword', amount: 1, modifiers: { gemSocketCount: 2, gems: [FORT, null] } },
    { lootId: 'RES_WITHERED_BONE', amount: 4 }, { lootId: ATT, amount: 2 }]);
  assert.deepEqual(set.preparedEquipment.weaponSlot1, { lootId: 'arming_sword', modifiers: { gemSocketCount: 1, gems: [MANA] } });
  assert.deepEqual(set.preparedEquipment.weaponSlot2, { lootId: 'arming_sword', modifiers: { gemSocketCount: 1, gems: [null] } });
  assert.deepEqual(validateResultItems(set.items), set.items); assert.deepEqual(validateResultEquipment(set.preparedEquipment), set.preparedEquipment);
  assert.equal(JSON.stringify(set).includes('instanceId'), false);
  assert.equal(planStoredResult({ items: [], preparedEquipment: undefined }).preparedEquipment, undefined, 'a result without equipment stays without it');
  for (const broken of [{ items: [{ lootId: RUBY, amount: 0 }] }, { items: 'x' }, { items: [null] }, { items: [], preparedEquipment: { weaponSlot1: 'arming_sword' } },
    { items: [{ lootId: 'arming_sword', amount: 1, modifiers: { gemSocketCount: 1, gems: [{ instanceId: id(1) }] } }] }]) assert.throws(() => planStoredResult(broken), Error, JSON.stringify(broken));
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

test('migrating writes v4 with revision + 1, converts results first, is idempotent and a dry-run writes nothing', async () => {
  const input = character({ stash: [stack(5, RUBY, 2), sword(1, 1, [RUBY, ATT])] });
  const stored = { _id: 'r1', accountId: 'account', consumed: false, items: [{ lootId: RUBY, amount: 3 }], preparedEquipment: undefined };
  const store = fakeStore(input, [stored]);
  const dry = await run(store, { dryRun: true });
  assert.equal(dry.summary.planned, 1); assert.equal(dry.summary.migrated, 0); assert.equal(dry.summary.exitCode, 0);
  assert.deepEqual(store.state.character, input); assert.equal(store.state.writes + store.state.resultWrites, 0);
  const first = await run(store);
  assert.deepEqual([first.summary.scanned, first.summary.migrated, first.summary.skipped, first.summary.aborted, first.summary.exitCode], [1, 1, 0, 0, 0]);
  const after = store.state.character;
  assert.equal(after.revision, 8); assert.equal(after.inventory.inventorySchemaVersion, 4); assert.equal(after.inventory.currency, 321);
  assert.equal(store.state.writes, 1); assert.deepEqual(store.state.results[0].items, [{ lootId: FORT, amount: 3 }]); assert.equal(store.state.resultWrites, 1);
  assert.equal(validInventory(after.inventory), true);
  assert.deepEqual(units(after.inventory), units(input.inventory));
  const snapshot = structuredClone(after); const second = await run(store);
  assert.deepEqual([second.summary.migrated, second.summary.skipped, second.summary.exitCode], [0, 1, 0]);
  assert.deepEqual(store.state.character, snapshot); assert.equal(store.state.writes, 1); assert.equal(store.state.resultWrites, 1);
  assert.equal(JSON.stringify(first.records).includes('instanceId'), false, 'reports never print inventory data');
});

test('the per-character report counts dropped buy-back Attunements; a rerun neither repeats nor changes anything', async () => {
  const entry = { entryId: 'sold', lootId: 'arming_sword', amount: 1, unitPrice: 300, instance: sword(0, 7, [RUBY, ATT]).instance };
  const input = character({ stash: [stack(0, 'RES_WITHERED_BONE', 1)], loadout: [stack(0, ATT, 2)], buyback: { sessionEpoch: 'town', entries: [entry] } });
  const store = fakeStore(input);
  const dry = await run(store, { dryRun: true });
  assert.equal(dry.records[0].droppedBuybackMaterials, 1); assert.deepEqual(store.state.character, input);
  const first = await run(store);
  assert.deepEqual([first.records[0].status, first.records[0].droppedBuybackMaterials], ['migrated', 1]);
  const after = store.state.character.inventory;
  assert.deepEqual(after.loadout, input.inventory.loadout, 'the Inventory is unchanged: nothing was returned');
  assert.deepEqual(after.buyback.entries[0].instance.modifiers.gems.map(gem => gem && gem.lootId), [FORT, null]);
  assert.equal(after.buyback.entries[0].unitPrice, 300); assert.equal(after.buyback.entries[0].instance.instanceId, id(7));
  const snapshot = structuredClone(store.state.character); const second = await run(store);
  assert.deepEqual([second.records[0].status, second.records[0].droppedBuybackMaterials], ['skipped', undefined]);
  assert.deepEqual(store.state.character, snapshot); assert.equal(store.state.writes, 1);
  const none = await run(fakeStore(character({})));
  assert.equal(none.records[0].droppedBuybackMaterials, 0, 'the count is always reported for planned characters');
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
  const unchanged = fakeStore(input, [{ _id: 'r3', accountId: 'account', items: [{ lootId: 'RES_WITHERED_BONE', amount: 1 }] }]);
  await run(unchanged); assert.equal(unchanged.state.resultWrites, 0, 'results without legacy gems are not rewritten');
});

test('the CLI validates arguments and the mapping table before touching a database', async () => {
  assert.equal(await main(['--nope']), 2);
  assert.equal(await main(['--dry-run', '--help']), 0);
  await assert.rejects(() => migrateGemInstances(fakeStore(character({})).characters, null, { maxRetries: -1 }), RangeError);
  await assert.rejects(() => migrateGemInstances(fakeStore(character({})).characters, null, { map: { RES_RUBY_GEM: 'nope' } }), RangeError);
});
