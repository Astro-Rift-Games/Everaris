'use strict';

const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');

const {
  TRACEABILITY_SCHEMA,
  validTraceability,
  validLots,
  mergeLots,
  takeLotsByPriority,
  legacyFromV7Provenance,
  legacyGemTraceability,
  legacyEquipmentTraceability
} = require('../src/services/LootTraceability');

const FIXTURE_PATH = path.join(__dirname, 'fixtures', 'loot-traceability-wire-contract.json');

test('loot traceability wire contract fixture matches backend domain rules', () => {
  const fixture = JSON.parse(fs.readFileSync(FIXTURE_PATH, 'utf8'));
  assert.equal(fixture.schema, TRACEABILITY_SCHEMA);
  assert.equal(fixture.protocol, 9);

  for (const row of fixture.validTraceabilities) {
    assert.equal(validTraceability(row.value), true, row.name);
  }
  for (const row of fixture.invalidTraceabilities) {
    assert.equal(validTraceability(row.value), false, row.name);
  }

  for (const row of fixture.prioritySplitCases) {
    assert.equal(validLots(row.inputLots, row.inputLots.reduce((s, l) => s + l.amount, 0)), true, row.name);
    const actual = takeLotsByPriority(row.inputLots, row.takeAmount);
    assert.deepEqual(actual.taken, row.expectedTaken, `${row.name} (taken)`);
    assert.deepEqual(actual.remaining, row.expectedRemaining, `${row.name} (remaining)`);
  }

  for (const row of fixture.mergeCases) {
    const merged = mergeLots(row.targetLots, row.incomingLots);
    assert.deepEqual(merged, row.expectedMerged, row.name);
  }

  for (const row of fixture.optionAMigrationCases) {
    if (row.kind === 'stackable') {
      assert.deepEqual(legacyFromV7Provenance(row.input), row.expected, row.name);
    } else if (row.kind === 'gem') {
      assert.deepEqual(legacyGemTraceability(row.input.origin), row.expected, row.name);
    } else if (row.kind === 'equipment') {
      assert.deepEqual(legacyEquipmentTraceability(), row.expected, row.name);
    }
  }
});
