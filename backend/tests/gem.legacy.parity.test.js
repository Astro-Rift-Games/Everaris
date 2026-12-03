'use strict';

// Legacy placeholder gems: the Unity client tolerates schema < 4 weapon sockets only for the ids the backend
// still reads as legacy gems (gemMigrationMap.LEGACY_V3_GEM_IDS). Any other id in a socket stays invalid.
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { LEGACY_V3_GEM_IDS } = require('../src/config/gemMigrationMap');

const rulesPath = path.resolve(__dirname,
  '../../Project Grimhold/Assets/Scripts/Player/Equipment/GemCatalogRules.cs');
const source = fs.readFileSync(rulesPath, 'utf8');

function unityLegacyIds() {
  const declaration = source.match(/LegacyV3GemIds\s*=\s*new\[\]\s*\{([^}]*)\}/);
  assert.ok(declaration, 'GemCatalogRules.cs must declare LegacyV3GemIds');
  return [...declaration[1].matchAll(/"([^"]+)"/g)].map(match => match[1]);
}

test('the Unity legacy gem ids mirror the backend LEGACY_V3_GEM_IDS exactly', () => {
  const unity = unityLegacyIds();
  assert.equal(new Set(unity).size, unity.length, 'Unity legacy ids must be unique');
  assert.deepEqual([...unity].sort(), [...LEGACY_V3_GEM_IDS].sort());
});
