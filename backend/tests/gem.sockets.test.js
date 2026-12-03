'use strict';
// TASK-344 T1 (S1, S3): pure gem socket rules of Doc 25 section 6 - max sockets per piece, which sockets
// the NPC unlocks, their Gold cost and the merchant that performs the unlock.
const test = require('node:test');
const assert = require('node:assert/strict');
const sockets = require('../src/config/gemSockets');

const KINDS = ['weapon', 'shield', 'chest', 'gloves', 'helmet', 'boots'];
const MAX = { weapon: 4, shield: 4, chest: 5, gloves: 2, helmet: 1, boots: 2 };
const NPC_UNLOCKABLE = { weapon: 2, shield: 2, chest: 2, gloves: 1, helmet: 0, boots: 1 };

test('piece kinds are exactly the six equipment pieces that exist in code (no necklace)', () => {
  assert.deepEqual([...sockets.PIECE_KINDS], KINDS);
  assert.equal(Object.isFrozen(sockets.PIECE_KINDS), true);
});

test('maxSockets matches the Doc 25 table for every piece kind', () => {
  for (const kind of KINDS) assert.equal(sockets.maxSockets(kind), MAX[kind], kind);
});

test('npcUnlockableSocketCount matches the Doc 25 table for every piece kind and never exceeds the max', () => {
  for (const kind of KINDS) {
    assert.equal(sockets.npcUnlockableSocketCount(kind), NPC_UNLOCKABLE[kind], kind);
    assert.ok(sockets.npcUnlockableSocketCount(kind) <= sockets.maxSockets(kind), kind);
  }
});

test('an unknown piece kind is rejected instead of silently getting a default', () => {
  assert.throws(() => sockets.maxSockets('necklace'), { name: 'TypeError' });
  assert.throws(() => sockets.npcUnlockableSocketCount('necklace'), { name: 'TypeError' });
});

test('npcUnlockGoldCost is 100 for the first socket and 250 for the second, nothing else', () => {
  assert.equal(sockets.npcUnlockGoldCost(1), 100);
  assert.equal(sockets.npcUnlockGoldCost(2), 250);
  assert.equal(sockets.npcUnlockGoldCost(0), null);
  assert.equal(sockets.npcUnlockGoldCost(3), null);
  assert.equal(sockets.npcUnlockGoldCost(-1), null);
  assert.equal(sockets.npcUnlockGoldCost(1.5), null);
});

test('nextNpcUnlock returns the next ordinal and its cost while the NPC can still unlock sockets', () => {
  assert.deepEqual(sockets.nextNpcUnlock('weapon', 0), { socketOrdinal: 1, gold: 100 });
  assert.deepEqual(sockets.nextNpcUnlock('weapon', 1), { socketOrdinal: 2, gold: 250 });
  assert.deepEqual(sockets.nextNpcUnlock('chest', 1), { socketOrdinal: 2, gold: 250 });
  assert.deepEqual(sockets.nextNpcUnlock('shield', 0), { socketOrdinal: 1, gold: 100 });
  assert.deepEqual(sockets.nextNpcUnlock('gloves', 0), { socketOrdinal: 1, gold: 100 });
  assert.deepEqual(sockets.nextNpcUnlock('boots', 0), { socketOrdinal: 1, gold: 100 });
});

test('nextNpcUnlock rejects a piece whose NPC sockets are all unlocked (the rest belong to the Dungeon Altar)', () => {
  assert.equal(sockets.nextNpcUnlock('weapon', 2), null);
  assert.equal(sockets.nextNpcUnlock('weapon', 3), null);
  assert.equal(sockets.nextNpcUnlock('chest', 2), null);
  assert.equal(sockets.nextNpcUnlock('gloves', 1), null);
  assert.equal(sockets.nextNpcUnlock('boots', 1), null);
});

test('nextNpcUnlock never offers a socket for a helmet and rejects a negative or fractional count', () => {
  assert.equal(sockets.nextNpcUnlock('helmet', 0), null);
  assert.equal(sockets.nextNpcUnlock('weapon', -1), null);
  assert.equal(sockets.nextNpcUnlock('weapon', 0.5), null);
});

test('resolveUnlockMerchant: Arcanist only for a magic weapon, Blacksmith for every other unlockable piece', () => {
  assert.equal(sockets.resolveUnlockMerchant('weapon', true), 'arcanist');
  assert.equal(sockets.resolveUnlockMerchant('weapon', false), 'blacksmith');
  for (const kind of ['shield', 'chest', 'gloves', 'boots']) {
    assert.equal(sockets.resolveUnlockMerchant(kind, false), 'blacksmith', kind);
    assert.equal(sockets.resolveUnlockMerchant(kind, true), 'blacksmith', `${kind} ignores the magic flag`);
  }
});

test('resolveUnlockMerchant returns null for the helmet, which has no NPC unlock', () => {
  assert.equal(sockets.resolveUnlockMerchant('helmet', false), null);
  assert.equal(sockets.resolveUnlockMerchant('helmet', true), null);
});

// TASK-344 T2 (S2): gem effect category by type and which pieces accept each category (Doc 25 sections 6 and 9).
// Categories come from Doc 25 section 8 (conventional gems, Game Design 2026-12-02) and section 9 (special gems).
const { GEM_FAMILIES } = require('../src/config/shopCatalog');

const EXPECTED_CATEGORY = {
  SWIFTNESS: 'offensive', FOCUS: 'utility',
  FORTITUDE: 'defensive', PHYSICAL_PROTECTION: 'defensive', MAGIC_PROTECTION: 'defensive', GUARDIAN: 'defensive',
  ENERGY: 'utility', MANA: 'utility', AGILITY: 'utility',
  STABILITY: 'defensive', HEALING: 'defensive', RECOVERY: 'utility'
};
const EXPECTED_PIECES = {
  offensive: ['weapon', 'shield', 'gloves'],
  defensive: ['shield', 'chest', 'gloves', 'helmet', 'boots'],
  utility: ['weapon', 'shield', 'chest', 'gloves', 'helmet', 'boots']
};

test('effect categories are exactly offensive, defensive and utility', () => {
  assert.deepEqual([...sockets.EFFECT_CATEGORIES], ['offensive', 'defensive', 'utility']);
  assert.equal(Object.isFrozen(sockets.EFFECT_CATEGORIES), true);
});

test('the classification table has one entry per conventional and special gem type and no elemental', () => {
  assert.deepEqual({ ...sockets.GEM_EFFECT_CATEGORY }, EXPECTED_CATEGORY);
  assert.deepEqual(Object.keys(sockets.GEM_EFFECT_CATEGORY).sort(),
    [...GEM_FAMILIES.conventional, ...GEM_FAMILIES.special].sort());
  assert.equal(Object.isFrozen(sockets.GEM_EFFECT_CATEGORY), true);
});

test('gemEffectCategory returns the approved category of every socketable gem type', () => {
  for (const [type, category] of Object.entries(EXPECTED_CATEGORY)) {
    assert.equal(sockets.gemEffectCategory(type), category, type);
  }
});

test('Focus is a Utility gem (Doc 25 section 8): it fits every piece, chest, helmet and boots included', () => {
  assert.equal(sockets.gemEffectCategory('FOCUS'), 'utility');
  for (const kind of KINDS) assert.equal(sockets.canSocket('FOCUS', kind), true, `FOCUS on ${kind}`);
});

test('gemEffectCategory returns null for elemental gems and unknown types', () => {
  for (const type of GEM_FAMILIES.elemental) assert.equal(sockets.gemEffectCategory(type), null, type);
  assert.equal(sockets.gemEffectCategory('NOT_A_GEM'), null);
  assert.equal(sockets.gemEffectCategory(undefined), null);
});

test('the compatibility table lists the accepted pieces of each category per Doc 25 section 6', () => {
  assert.deepEqual(Object.fromEntries(Object.entries(sockets.CATEGORY_PIECES).map(([c, p]) => [c, [...p]])), EXPECTED_PIECES);
  assert.equal(Object.isFrozen(sockets.CATEGORY_PIECES), true);
});

test('isCompatible matches every category against every piece kind', () => {
  for (const category of ['offensive', 'defensive', 'utility']) {
    for (const kind of KINDS) {
      assert.equal(sockets.isCompatible(kind, category), EXPECTED_PIECES[category].includes(kind), `${category} on ${kind}`);
    }
  }
});

test('isCompatible rejects an unknown piece kind and an unknown category', () => {
  assert.throws(() => sockets.isCompatible('necklace', 'utility'), { name: 'TypeError' });
  assert.throws(() => sockets.isCompatible('weapon', 'elemental'), { name: 'TypeError' });
});

test('canSocket accepts a gem exactly on the pieces its category allows, for every gem type and piece kind', () => {
  for (const [type, category] of Object.entries(EXPECTED_CATEGORY)) {
    for (const kind of KINDS) {
      assert.equal(sockets.canSocket(type, kind), EXPECTED_PIECES[category].includes(kind), `${type} on ${kind}`);
    }
  }
});

test('canSocket rejects every elemental gem on every piece kind', () => {
  for (const type of GEM_FAMILIES.elemental) {
    for (const kind of KINDS) assert.equal(sockets.canSocket(type, kind), false, `${type} on ${kind}`);
  }
});

test('canSocket gives the Doc 25 examples: an offensive gem never goes on a helmet, a utility gem goes anywhere', () => {
  assert.equal(sockets.canSocket('SWIFTNESS', 'helmet'), false);
  assert.equal(sockets.canSocket('SWIFTNESS', 'chest'), false);
  assert.equal(sockets.canSocket('FORTITUDE', 'weapon'), false);
  assert.equal(sockets.canSocket('MANA', 'helmet'), true);
  assert.equal(sockets.canSocket('RECOVERY', 'weapon'), true);
  assert.equal(sockets.canSocket('STABILITY', 'chest'), true);
});
