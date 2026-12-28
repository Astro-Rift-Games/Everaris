'use strict';

const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { MISSION_CATALOG, getMissionDefinition } = require('../src/config/missionCatalog');
const { NARRATIVE_CHAIN_CATALOG, getNarrativeChain } = require('../src/config/narrativeChainCatalog');

const missionsDir = path.resolve(__dirname, '../../Project Grimhold/Assets/Scriptable Objects/Missions');
const TYPE_BY_ENUM = Object.freeze({ 0: 'Normal', 1: 'Unica', 2: 'Semanal' });
const RANK_BY_ENUM = Object.freeze({ 0: 'E', 1: 'D', 2: 'C', 3: 'B', 4: 'A', 5: 'S' });

function missionAssetFiles(directory) {
  return fs.readdirSync(directory, { withFileTypes: true }).flatMap(entry => {
    const file = path.join(directory, entry.name);
    if (entry.isDirectory()) return missionAssetFiles(file);
    return entry.name.startsWith('Mission_') && entry.name.endsWith('.asset') ? [file] : [];
  });
}

function narrativeChainAssetFiles(directory) {
  return fs.readdirSync(directory, { withFileTypes: true }).flatMap(entry => {
    const file = path.join(directory, entry.name);
    if (entry.isDirectory()) return narrativeChainAssetFiles(file);
    return entry.name.startsWith('NarrativeChain_') && entry.name.endsWith('.asset') ? [file] : [];
  });
}

function readMissionIdByGuidMap(directory) {
  const map = new Map();
  for (const file of missionAssetFiles(directory)) {
    const text = fs.readFileSync(file, 'utf8');
    const id = text.match(/^\s*_id:\s*(\S+)\s*$/m)?.[1];
    const metaPath = `${file}.meta`;
    if (!id || !fs.existsSync(metaPath)) continue;
    const meta = fs.readFileSync(metaPath, 'utf8');
    const guid = meta.match(/^guid:\s*([0-9a-f]+)\s*$/m)?.[1];
    if (guid) map.set(guid, id);
  }
  return map;
}

function parseGoldReward(yamlText) {
  const rewardsIdx = yamlText.indexOf('Rewards:');
  if (rewardsIdx === -1) return 0;
  const rewardsSection = yamlText.slice(rewardsIdx);
  let totalGold = 0;
  const matches = rewardsSection.matchAll(/- Type:\s*(\d+)\s*\r?\n\s*Amount:\s*(\d+)/g);
  for (const match of matches) {
    const rewardType = Number(match[1]);
    const amount = Number(match[2]);
    if (rewardType === 2) totalGold += amount; // RewardDefinition.RewardType.Gold == 2
  }
  return totalGold;
}

function parseGemReward(yamlText) {
  const rewardsIdx = yamlText.indexOf('Rewards:');
  if (rewardsIdx === -1) return null;
  const rewardsSection = yamlText.slice(rewardsIdx);
  const blocks = rewardsSection.split(/^[ \t]*-\s+Type:\s*/m).slice(1);
  for (const block of blocks) {
    const typeMatch = block.match(/^(\d+)/);
    const amountMatch = block.match(/^\s*Amount:\s*(\d+)/m);
    const refMatch = block.match(/^\s*ReferenceId:[ \t]*([^\r\n]*)/m);
    if (!typeMatch || !amountMatch) continue;
    const rewardType = Number(typeMatch[1]);
    const amount = Number(amountMatch[1]);
    const refId = (refMatch?.[1] || '').trim();
    if (rewardType === 6 && refId) { // RewardDefinition.RewardType.RandomGem == 6
      const [family, size] = refId.split(':');
      return { family, size, amount };
    }
  }
  return null;
}

function parseItemRewards(yamlText) {
  const rewardsIdx = yamlText.indexOf('Rewards:');
  if (rewardsIdx === -1) return null;
  const rewardsSection = yamlText.slice(rewardsIdx);
  const blocks = rewardsSection.split(/^[ \t]*-\s+Type:\s*/m).slice(1);
  const items = [];
  for (const block of blocks) {
    const typeMatch = block.match(/^(\d+)/);
    const amountMatch = block.match(/^\s*Amount:\s*(\d+)/m);
    const refMatch = block.match(/^\s*ReferenceId:[ \t]*([^\r\n]*)/m);
    if (!typeMatch || !amountMatch) continue;
    const rewardType = Number(typeMatch[1]);
    const amount = Number(amountMatch[1]);
    const refId = (refMatch?.[1] || '').trim();
    if (rewardType === 3 && refId) { // RewardDefinition.RewardType.Item == 3
      items.push({ lootId: refId, amount });
    }
  }
  return items.length > 0 ? items : null;
}

test('backend missionCatalog mirrors every Unity MissionDefinition gold reward, gem reward, itemRewards, type, and rank', t => {
  if (!fs.existsSync(missionsDir)) {
    t.skip('Unity Missions folder is absent (backend deployed alone); parity cannot be checked.');
    return;
  }

  const unityIds = new Set();
  const mismatches = [];

  for (const file of missionAssetFiles(missionsDir)) {
    const text = fs.readFileSync(file, 'utf8');
    const id = text.match(/^\s*_id:\s*(\S+)\s*$/m)?.[1];
    if (!id) continue;
    unityIds.add(id);

    const title = (text.match(/^\s*Title:[ \t]*([^\r\n]*)/m)?.[1] || '').trim();
    if (/_TEST_/i.test(id) || /\[TEST\]/i.test(title)) {
      mismatches.push(`${id}: placeholder [TEST] contract must not remain in productive mission assets (${path.basename(file)})`);
    }

    const typeEnum = Number(text.match(/^\s*Type:\s*(\d+)\s*$/m)?.[1] ?? 0);
    const rankEnum = Number(text.match(/^\s*RankRequired:\s*(\d+)\s*$/m)?.[1] ?? 0);
    const expectedType = TYPE_BY_ENUM[typeEnum];
    const expectedRank = RANK_BY_ENUM[rankEnum];
    const expectedGold = parseGoldReward(text);
    const expectedGem = parseGemReward(text);
    const expectedItemRewards = parseItemRewards(text);

    const entry = getMissionDefinition(id);
    if (!entry) {
      mismatches.push(`${id}: missing from backend/src/config/missionCatalog.js`);
      continue;
    }
    if (entry.type !== expectedType) mismatches.push(`${id}: type expected ${expectedType}, got ${entry.type}`);
    if (entry.rank !== expectedRank) mismatches.push(`${id}: rank expected ${expectedRank}, got ${entry.rank}`);
    if (entry.goldReward !== expectedGold) mismatches.push(`${id}: goldReward expected ${expectedGold}, got ${entry.goldReward}`);
    if (JSON.stringify(entry.gemReward || null) !== JSON.stringify(expectedGem)) {
      mismatches.push(`${id}: gemReward expected ${JSON.stringify(expectedGem)}, got ${JSON.stringify(entry.gemReward || null)}`);
    }
    if (JSON.stringify(entry.itemRewards || null) !== JSON.stringify(expectedItemRewards)) {
      mismatches.push(`${id}: itemRewards expected ${JSON.stringify(expectedItemRewards)}, got ${JSON.stringify(entry.itemRewards || null)}`);
    }
  }

  for (const backendId of Object.keys(MISSION_CATALOG)) {
    if (/_TEST_/i.test(backendId)) {
      mismatches.push(`${backendId}: placeholder [TEST] contract must not remain in missionCatalog.js`);
    }
    if (!unityIds.has(backendId)) {
      mismatches.push(`${backendId}: present in missionCatalog.js but missing in Unity assets`);
    }
  }

  const expectedCanonicalRankDC = [
    'CON_D_001', 'CON_D_002', 'CON_D_003', 'CON_D_004', 'CON_D_005', 'CON_D_006',
    'CON_C_001', 'CON_C_002', 'CON_C_003', 'CON_C_004', 'CON_C_005', 'CON_C_006'
  ];
  for (const id of expectedCanonicalRankDC) {
    if (!unityIds.has(id) || !getMissionDefinition(id)) {
      mismatches.push(`${id}: canonical GD-31 contract missing`);
    }
  }

  assert.ok(unityIds.size > 0, 'Expected at least one Unity MissionDefinition asset');
  assert.equal(mismatches.length, 0, `Mission catalog parity mismatches:\n${mismatches.join('\n')}`);
});

test('backend narrativeChainCatalog mirrors every Unity NarrativeChainDefinition asset (chainId, npcId, isPlaceholder, ordered steps)', t => {
  if (!fs.existsSync(missionsDir)) {
    t.skip('Unity Missions folder is absent (backend deployed alone); parity cannot be checked.');
    return;
  }

  const missionIdByGuid = readMissionIdByGuidMap(missionsDir);
  const unityChainIds = new Set();
  const mismatches = [];

  for (const file of narrativeChainAssetFiles(missionsDir)) {
    const text = fs.readFileSync(file, 'utf8');
    const chainId = text.match(/^\s*_chainId:\s*(\S+)\s*$/m)?.[1];
    if (!chainId) continue;
    unityChainIds.add(chainId);

    const npcId = (text.match(/^\s*_npcId:[ \t]*([^\r\n]*)/m)?.[1] || '').trim();
    const isPlaceholder = Number(text.match(/^\s*_isPlaceholder:\s*(\d+)\s*$/m)?.[1] ?? 0) === 1;
    const stepGuids = [...text.matchAll(/- _mission:\s*\{fileID:\s*\d+,\s*guid:\s*([0-9a-f]+)/g)].map(m => m[1]);
    const expectedSteps = stepGuids.map(guid => missionIdByGuid.get(guid) || `MISSING_GUID:${guid}`);

    const backendChain = getNarrativeChain(chainId);
    if (!backendChain) {
      mismatches.push(`${chainId}: missing from backend/src/config/narrativeChainCatalog.js`);
      continue;
    }

    if ((backendChain.npcId || '') !== npcId) {
      mismatches.push(`${chainId}: npcId expected '${npcId}', got '${backendChain.npcId}'`);
    }
    if (Boolean(backendChain.isPlaceholder) !== isPlaceholder) {
      mismatches.push(`${chainId}: isPlaceholder expected ${isPlaceholder}, got ${Boolean(backendChain.isPlaceholder)}`);
    }
    if (JSON.stringify(backendChain.steps) !== JSON.stringify(expectedSteps)) {
      mismatches.push(`${chainId}: steps expected ${JSON.stringify(expectedSteps)}, got ${JSON.stringify(backendChain.steps)}`);
    }
  }

  for (const backendChainId of Object.keys(NARRATIVE_CHAIN_CATALOG)) {
    if (!unityChainIds.has(backendChainId)) {
      mismatches.push(`${backendChainId}: present in narrativeChainCatalog.js but missing in Unity assets`);
    }
  }

  assert.ok(unityChainIds.size > 0, 'Expected at least one Unity NarrativeChainDefinition asset');
  assert.equal(mismatches.length, 0, `Narrative chain catalog parity mismatches:\n${mismatches.join('\n')}`);
});
