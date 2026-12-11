'use strict';

// TASK-344 T1: the Unity socket rules mirror the backend rules (Doc 25 section 6).
// Parses GemSocketPieceKind.cs and GemSocketRules.cs and checks them against config/gemSockets.js.
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const sockets = require('../src/config/gemSockets');

const equipmentDir = path.resolve(__dirname, '../../Project Grimhold/Assets/Scripts/Player/Equipment');
const kindSource = fs.readFileSync(path.join(equipmentDir, 'GemSocketPieceKind.cs'), 'utf8');
const rulesSource = fs.readFileSync(path.join(equipmentDir, 'GemSocketRules.cs'), 'utf8');

// Body of a member from its name up to the first closing "};" (switch expression or array initializer).
function block(name) {
  const start = rulesSource.indexOf(name);
  assert.ok(start >= 0, `GemSocketRules.cs must declare ${name}`);
  const open = rulesSource.indexOf('{', start);
  return rulesSource.slice(open, rulesSource.indexOf('};', open));
}

const switchTable = name => Object.fromEntries(
  [...block(name).matchAll(/GemSocketPieceKind\.(\w+) => (\d+)/g)].map(([, kind, value]) => [kind.toLowerCase(), Number(value)]));

test('piece kinds match the backend list in the same order', () => {
  const enumBody = kindSource.slice(kindSource.indexOf('{'), kindSource.indexOf('}'));
  const kinds = [...enumBody.matchAll(/^\s*(\w+) = (\d+)/gm)];
  assert.deepEqual(kinds.map(([, name]) => name.toLowerCase()), [...sockets.PIECE_KINDS]);
  assert.deepEqual(kinds.map(([, , value]) => Number(value)), sockets.PIECE_KINDS.map((_, index) => index));
});

test('max sockets per piece match the backend table', () => {
  assert.deepEqual(switchTable('MaxSockets('), { ...sockets.MAX_SOCKETS });
});

test('NPC-unlockable socket counts per piece match the backend table', () => {
  assert.deepEqual(switchTable('NpcUnlockableSocketCount('), { ...sockets.NPC_UNLOCKABLE_SOCKETS });
});

test('NPC unlock Gold per socket ordinal matches the backend table', () => {
  const gold = block('NpcUnlockGold =').match(/\d+/g).map(Number);
  assert.deepEqual(gold, [...sockets.NPC_UNLOCK_GOLD]);
  gold.forEach((value, index) => assert.equal(sockets.npcUnlockGoldCost(index + 1), value));
});

test('the unlock merchant rule matches the backend: the Blacksmith for every unlockable piece, none without NPC unlock (TASK-385)', () => {
  assert.match(rulesSource, /TryResolveUnlockMerchant\(GemSocketPieceKind kind, out TownMerchantType merchant\)/);
  assert.match(rulesSource, /NpcUnlockableSocketCount\(kind\) == 0\)\s*\{\s*merchant = TownMerchantType\.General;\s*return false;\s*\}\s*merchant = TownMerchantType\.Blacksmith;\s*return true;/);
  assert.doesNotMatch(rulesSource, /TownMerchantType\.Arcanist/, 'GemSocketRules.cs must not route any unlock to the Arcanist');
  for (const kind of ['weapon', 'shield', 'chest', 'gloves', 'boots']) assert.equal(sockets.resolveUnlockMerchant(kind), 'blacksmith', kind);
  assert.equal(sockets.resolveUnlockMerchant('helmet'), null);
});

// TASK-344 T2: gem effect classification and piece compatibility tables (Doc 25 sections 6, 8 and 9).
const compatibilitySource = fs.readFileSync(path.join(equipmentDir, 'GemSocketCompatibilityRules.cs'), 'utf8');
const categorySource = fs.readFileSync(path.join(equipmentDir, 'GemEffectCategory.cs'), 'utf8');

// Initializer of the named dictionary, up to its closing "};" (the inner arrays close with a plain "}").
function dictionary(name) {
  const start = compatibilitySource.indexOf(`${name} = new`);
  assert.ok(start >= 0, `GemSocketCompatibilityRules.cs must declare ${name}`);
  const open = compatibilitySource.indexOf('{', start);
  return compatibilitySource.slice(open, compatibilitySource.indexOf('};', open));
}

const snakeUpper = pascal => pascal.replace(/([a-z])([A-Z])/g, '$1_$2').toUpperCase();

test('effect categories match the backend list in the same order', () => {
  const body = categorySource.slice(categorySource.indexOf('{'), categorySource.indexOf('}'));
  const names = [...body.matchAll(/^\s*(\w+) = \d+/gm)].map(([, name]) => name);
  assert.deepEqual(names.map(name => name.toLowerCase()), [...sockets.EFFECT_CATEGORIES]);
});

test('the gem type to effect category table matches the backend classification', () => {
  const unity = Object.fromEntries([...dictionary('EffectCategoryByGemType').matchAll(
    /\[GemType\.(\w+)\] = GemEffectCategory\.(\w+)/g)].map(([, type, category]) => [snakeUpper(type), category.toLowerCase()]));
  assert.ok(Object.keys(unity).length > 0, 'the Unity classification table must not be empty');
  assert.deepEqual(unity, { ...sockets.GEM_EFFECT_CATEGORY });
});

test('the category to pieces table matches the backend compatibility table', () => {
  const unity = Object.fromEntries([...dictionary('PiecesByCategory').matchAll(
    /\[GemEffectCategory\.(\w+)\] = new\[\] \{(.+?)\}/g)].map(([, category, pieces]) =>
    [category.toLowerCase(), [...pieces.matchAll(/GemSocketPieceKind\.(\w+)/g)].map(([, kind]) => kind.toLowerCase())]));
  assert.ok(Object.keys(unity).length > 0, 'the Unity compatibility table must not be empty');
  assert.deepEqual(unity, Object.fromEntries(Object.entries(sockets.CATEGORY_PIECES).map(([c, p]) => [c, [...p]])));
});

test('both sides cite Doc 25 as the source of their compatibility tables', () => {
  const backendSource = fs.readFileSync(path.resolve(__dirname, '../src/config/gemSockets.js'), 'utf8');
  for (const [side, source] of [['Unity', compatibilitySource], ['backend', backendSource]]) {
    assert.match(source, /Doc 25 sections 8 \(conventional\) and 9 \(special\)/, `${side} must cite the category source`);
    assert.match(source, /Doc 25 section 6/, `${side} must cite the piece table source`);
    assert.doesNotMatch(source, /PROVISIONAL/, `${side} tables are no longer provisional`);
  }
});
