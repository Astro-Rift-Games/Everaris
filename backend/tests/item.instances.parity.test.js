'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const catalog = require('../src/config/shopCatalog');
const root = path.resolve(__dirname, '../../Project Grimhold/Assets/Scriptable Objects/Loot');
const attributes = ['vitality', 'resistance', 'strength', 'dexterity', 'intelligence', 'luck'];
const categories = { 5: 'Weapon', 6: 'Helmet', 7: 'Armor', 8: 'Gloves', 9: 'Boots', 10: 'Shield', 12: 'Necklace' };
// Serialized values of Unity's GemType / GemSize enums (Player/Equipment/GemType.cs, GemSize.cs); family derives from the type.
const gemTypes = { 1: 'SWIFTNESS', 2: 'FORTITUDE', 3: 'PHYSICAL_PROTECTION', 4: 'MAGIC_PROTECTION', 5: 'GUARDIAN', 6: 'ENERGY', 7: 'MANA', 8: 'AGILITY', 9: 'FOCUS',
  20: 'FIRE', 21: 'ICE', 22: 'LIGHTNING', 23: 'TOXIC', 30: 'STABILITY', 31: 'HEALING', 32: 'RECOVERY' };
const gemSizes = { 1: 'FRAGMENT', 2: 'SHARD', 3: 'GEM', 4: 'PERFECT' };
const gemFamily = value => value < 20 ? 'conventional' : value < 30 ? 'elemental' : 'special';

test('instance templates and gem catalog mirror Unity categories, natural scaling, legacy coefficients and gem assets', t => {
  if (!fs.existsSync(root)) return t.skip('Unity assets absent in backend-only deployment.');
  const directory = path.join(root, 'Definitions');
  const files = fs.readdirSync(directory).filter(name => name.endsWith('.asset'));
  const byGuid = new Map(files.map(name => {
    const file = path.join(directory, name);
    return [fs.readFileSync(`${file}.meta`, 'utf8').match(/^guid: (\w+)/m)?.[1], fs.readFileSync(file, 'utf8')];
  }));
  const expectedEquipment = {}; const expectedGems = {};
  for (const name of files) {
    const text = fs.readFileSync(path.join(directory, name), 'utf8');
    const lootId = text.match(/^\s*_id: (\S+)/m)?.[1]; if (!lootId) continue;
    const category = categories[text.match(/^\s*_category: (\d+)/m)?.[1]];
    const sellValue = Number(text.match(/^\s*_sellValuePerUnit: (\d+)/m)?.[1] || 0);
    const objectValue = Number(text.match(/^\s*_objectValue: (\d+)/m)?.[1] || 0);
    if (category) {
      const template = { category, sellValue };
      if (category === 'Weapon') {
        const guid = text.match(/_weaponDefinition:.*guid: (\w+)/)?.[1];
        const weapon = byGuid.get(guid); assert.ok(weapon, `${lootId} weapon reference`);
        template.naturalAttribute = attributes[Number(weapon.match(/_naturalScalingAttribute: (\d+)/)?.[1])];
        template.legacyCoefficient = Number(weapon.match(/_offensiveScaling:\s*\n\s*_attribute: \d+\s*\n\s*_coefficient: ([\d.]+)/)?.[1]);
      }
      expectedEquipment[lootId] = template;
    }
    const gemGuid = text.match(/_gemDefinition:.*guid: (\w+)/)?.[1];
    if (gemGuid) {
      const gems = fs.readdirSync(path.join(root, 'Gems')).filter(file => file.endsWith('.asset'));
      const gemFile = gems.find(file => fs.readFileSync(path.join(root, 'Gems', `${file}.meta`), 'utf8').includes(`guid: ${gemGuid}`));
      assert.ok(gemFile, `${lootId} GemDefinition`);
      const gem = fs.readFileSync(path.join(root, 'Gems', gemFile), 'utf8');
      const typeValue = Number(gem.match(/^\s*_type: (\d+)/m)?.[1]);
      const type = gemTypes[typeValue];
      const size = gemSizes[Number(gem.match(/^\s*_size: (\d+)/m)?.[1])];
      assert.ok(type && size, `${lootId} GemDefinition declares _type and _size`);
      assert.equal(lootId, `GEM_${type}_${size}`, 'LootDefinition id is derived from its GemDefinition');
      const family = gemFamily(typeValue);
      expectedGems[lootId] = { type, size, family, socketable: family !== 'elemental', sellValue, objectValue };
    }
  }
  assert.deepEqual(catalog.EQUIPMENT_TEMPLATES, expectedEquipment);
  assert.deepEqual(catalog.GEM_CATALOG, expectedGems);
  for (const lootId of Object.keys(expectedEquipment)) {
    assert.equal(catalog.isBuybackEligible(lootId), (expectedEquipment[lootId].sellValue > 0), `${lootId} v3 buyback enabled`);
    assert.equal(catalog.isBuybackEligible(lootId, 2), true, `${lootId} v2 buyback preserved`);
  }
});
