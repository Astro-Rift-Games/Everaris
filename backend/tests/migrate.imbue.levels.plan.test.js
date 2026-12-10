'use strict';
// TASK-363 S7 (decision D1, "Conservar elemento"): the pure plan of scripts/migrate_imbue_levels.js. A stored imbuing { element, level } becomes
// { element } wherever a character or a stored extraction result carries one; the profile keeps its element (15% resistance, 180 ObjectValue),
// nothing is refunded and nothing else is rewritten. The plan is idempotent, aborts what it cannot read and never repairs it.
// The CLI against a real Mongo is covered by tests/integration/migrate.imbue.levels.test.js.
const test = require('node:test');
const assert = require('node:assert/strict');
const { EQUIPMENT_SLOTS } = require('../src/config/equipmentSlots');
const { validInventory } = require('../src/services/ItemInstances');
const { planImbueLevels, planStoredResult } = require('../scripts/migrate_imbue_levels');

const id = n => n.toString(16).padStart(24, '0');
const emptyEquipment = () => Object.fromEntries(EQUIPMENT_SLOTS.map(slot => [slot, null]));
const piece = (slot, n, lootId, modifiers) => ({ slot, amount: 1, lootId, instance: { instanceId: id(n), ...(modifiers === undefined ? {} : { modifiers }) } });
const sword = (slot, n, imbue) => piece(slot, n, 'arming_sword', { gemSocketCount: 1, gems: [null], ...(imbue === undefined ? {} : { imbue }) });
const character = (inventory = {}, version = 6) => ({ _id: 'c1', revision: 3, inventory: { inventorySchemaVersion: version, currency: 500, weeklyStock: {}, appliedExtractionReceipts: [],
  stash: [], loadout: [], preparedEquipment: emptyEquipment(), pendingReservation: null, buyback: { sessionEpoch: 'town', entries: [] }, ...inventory } });
const apply = (doc, set) => { // mirrors what the Mongo $set does for dotted paths with array indexes
  const next = structuredClone(doc);
  for (const [path, value] of Object.entries(set)) {
    const keys = path.split('.'); let object = next;
    for (const key of keys.slice(0, -1)) object = object[key];
    object[keys.at(-1)] = structuredClone(value);
  }
  return next;
};

test('a legacy { element, level } becomes { element } in the stash, the loadout, the prepared equipment, the reservation and the buy-back ledger', () => {
  const doc = character({
    stash: [sword(0, 1, { element: 'FIRE', level: 3 }), piece(1, 2, 'shield', { imbue: { element: 'ICE', level: 1 } }), sword(2, 3)],
    loadout: [piece(0, 4, 'placeholder_armor', { upgradeLevel: 1, imbue: { element: 'TOXIC', level: 4 } })],
    preparedEquipment: { ...emptyEquipment(), weaponSlot1: { lootId: 'arming_sword', instance: sword(0, 5, { element: 'LIGHTNING', level: 2 }).instance } },
    pendingReservation: { reservationId: 'r', items: [piece(0, 6, 'placeholder_boots', { upgradeLevel: 0, imbue: { element: 'FIRE', level: 1 } })],
      preparedEquipment: { ...emptyEquipment(), helmet: { lootId: 'placeholder_helmet', instance: piece(0, 7, 'placeholder_helmet', { upgradeLevel: 0, imbue: { element: 'ICE', level: 2 } }).instance } } },
    buyback: { sessionEpoch: 'town', entries: [{ entryId: 'b1', lootId: 'arming_sword', amount: 1, unitPrice: 5, instance: sword(0, 8, { element: 'TOXIC', level: 3 }).instance }] }
  });
  assert.equal(validInventory(doc.inventory), false, 'the legacy document is invalid for the level-less validators: that is why the migration exists');
  const plan = planImbueLevels(doc);
  assert.equal(plan.status, 'planned'); assert.equal(plan.stripped, 7);
  assert.deepEqual(Object.keys(plan.set).sort(), [
    'inventory.buyback.entries.0.instance.modifiers.imbue',
    'inventory.loadout.0.instance.modifiers.imbue',
    'inventory.pendingReservation.items.0.instance.modifiers.imbue',
    'inventory.pendingReservation.preparedEquipment.helmet.instance.modifiers.imbue',
    'inventory.preparedEquipment.weaponSlot1.instance.modifiers.imbue',
    'inventory.stash.0.instance.modifiers.imbue',
    'inventory.stash.1.instance.modifiers.imbue'].sort());
  assert.deepEqual(plan.set['inventory.stash.0.instance.modifiers.imbue'], { element: 'FIRE' });
  const migrated = apply(doc, plan.set);
  assert.equal(validInventory(migrated.inventory), true, 'the profile is valid again after the migration (S7)');
  assert.equal(JSON.stringify(migrated).includes('"level":'), false, 'no imbuing level remains in the document');
  // Only the imbuings changed: the element survives, and every other field is exactly as it was.
  assert.deepEqual(migrated.inventory.stash[0].instance.modifiers, { gemSocketCount: 1, gems: [null], imbue: { element: 'FIRE' } });
  assert.deepEqual(migrated.inventory.stash[2], doc.inventory.stash[2]);
  assert.equal(migrated.inventory.currency, 500, 'no refund');
  assert.equal(migrated.revision, 3, 'the plan itself does not bump the revision; the guarded write does');
});

test('idempotent: a migrated document, a level-less imbuing and a character without any imbuing are unchanged', () => {
  const legacy = character({ stash: [sword(0, 1, { element: 'FIRE', level: 3 })] });
  const migrated = apply(legacy, planImbueLevels(legacy).set);
  assert.deepEqual(planImbueLevels(migrated), { status: 'unchanged', stripped: 0 });
  assert.equal(planImbueLevels(character({ stash: [sword(0, 1)] })).status, 'unchanged');
  assert.equal(planImbueLevels(character({ stash: [sword(0, 1, { element: 'ICE' })] }, 7)).status, 'unchanged');
  assert.equal(planImbueLevels(character({ stash: [piece(0, 1, 'arming_sword')] })).status, 'unchanged', 'a piece without modifiers');
  assert.equal(planImbueLevels({ _id: 'x' }).status, 'unchanged', 'a character with no inventory block');
});

test('schemas 6 and 7 are both migrated and keep their version (the schema does not change)', () => {
  for (const version of [6, 7]) {
    const doc = character({ stash: [sword(0, 1, { element: 'TOXIC', level: 2 })] }, version);
    const plan = planImbueLevels(doc);
    assert.equal(plan.status, 'planned', `v${version}`);
    assert.equal(Object.keys(plan.set).some(path => path.includes('inventorySchemaVersion')), false);
    assert.equal(apply(doc, plan.set).inventory.inventorySchemaVersion, version);
    assert.equal(validInventory(apply(doc, plan.set).inventory), true, `v${version}`);
  }
});

test('magic weapons carrying a legacy imbuing cannot exist before this task, but a level-less one is unchanged and a stored one is stripped like any other', () => {
  const doc = character({ stash: [piece(0, 1, 'magic_staff', { gemSocketCount: 0, gems: [], imbue: { element: 'FIRE', level: 3 } })] });
  const plan = planImbueLevels(doc);
  assert.equal(plan.status, 'planned');
  assert.equal(validInventory(apply(doc, plan.set).inventory), true);
});

test('what it cannot read is aborted and never repaired: unknown element, bad or missing level, extra keys, non-objects, bad lists', () => {
  const bad = [{ element: 'WIND', level: 3 }, { element: 'FIRE', level: 0 }, { element: 'FIRE', level: 5 }, { element: 'FIRE', level: '3' }, { element: 'FIRE', level: 1.5 },
    { element: 'FIRE', level: 3, percent: 0.12 }, { level: 3 }, { element: 'FIRE', extra: 1 }, {}, null, 'FIRE', ['FIRE', 3], 7];
  for (const imbue of bad) {
    const plan = planImbueLevels(character({ stash: [sword(0, 1, { element: 'ICE', level: 2 }), sword(1, 2, imbue)] }));
    assert.equal(plan.status, 'aborted', JSON.stringify(imbue));
    assert.equal(plan.reason, 'INVALID_IMBUE'); assert.equal(plan.field, 'stash');
    assert.equal(plan.set, undefined, 'an aborted character plans nothing, not even its readable imbuings');
  }
  assert.deepEqual([planImbueLevels(character({ stash: 'x' })).reason, planImbueLevels(character({ loadout: [null] })).reason], ['INVALID_LIST', 'INVALID_ENTRY']);
  const broken = character({ stash: [piece(0, 1, 'arming_sword', { gemSocketCount: 5, gems: Array(5).fill(null), imbue: { element: 'FIRE', level: 1 } })] });
  const plan = planImbueLevels(broken);
  assert.equal(plan.status, 'aborted'); assert.equal(plan.reason, 'INVALID_INVENTORY', 'a document that would still be invalid after the strip is reported, not written');
});

const result = (items, preparedEquipment) => ({ _id: 'r1', items, ...(preparedEquipment === undefined ? {} : { preparedEquipment }) });

test('stored extraction results carry the imbuing in the ID-free shape and are stripped the same way, in the items and the prepared equipment', () => {
  const doc = result([{ lootId: 'arming_sword', amount: 1, modifiers: { gemSocketCount: 0, gems: [], imbue: { element: 'FIRE', level: 3 } } },
    { lootId: 'RES_WITHERED_BONE', amount: 2 }, { lootId: 'shield', amount: 1, modifiers: { imbue: { element: 'ICE' } } }],
  { ...emptyEquipment(), armor: { lootId: 'placeholder_armor', modifiers: { upgradeLevel: 1, imbue: { element: 'TOXIC', level: 1 } } }, helmet: null });
  const plan = planStoredResult(doc);
  assert.equal(plan.status, 'planned'); assert.equal(plan.stripped, 2);
  assert.deepEqual(plan.set, { 'items.0.modifiers.imbue': { element: 'FIRE' }, 'preparedEquipment.armor.modifiers.imbue': { element: 'TOXIC' } });
  assert.deepEqual(plan.guard, { 'items.0.modifiers.imbue': { element: 'FIRE', level: 3 }, 'preparedEquipment.armor.modifiers.imbue': { element: 'TOXIC', level: 1 } },
    'the write is guarded by the exact value read');
  assert.equal(planStoredResult(apply(doc, plan.set)).status, 'unchanged', 'idempotent');
  assert.equal(planStoredResult(result([{ lootId: 'RES_WITHERED_BONE', amount: 1 }])).status, 'unchanged');
  assert.equal(planStoredResult({ _id: 'x' }).status, 'unchanged', 'a result without items');
  assert.equal(planStoredResult(result([{ lootId: 'arming_sword', amount: 1, modifiers: { gemSocketCount: 0, gems: [], imbue: { element: 'WIND', level: 1 } } }])).reason, 'INVALID_IMBUE');
  assert.equal(planStoredResult(result([{ lootId: 'training_dagger', amount: 1, modifiers: { gemSocketCount: 0, gems: [], imbue: { element: 'FIRE', level: 1 } } }])).reason, 'INVALID_RESULT',
    'a piece that still could not carry the imbuing after the strip is reported');
});
