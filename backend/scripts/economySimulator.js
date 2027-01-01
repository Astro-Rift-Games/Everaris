'use strict';

/**
 * Economy stress simulator (TASK-402, Doc 22 section 10). Pure and deterministic: no database, clock or Math.random; the same options
 * always give the same report. Prices come from the shop rules of the backend, so a price change moves the results. It is an analysis
 * tool: nothing in the server reads it and its output is a hypothesis, never a balance value.
 */
const { getBuyOffer, getSellOffer, isGemLootId } = require('../src/config/shopCatalog');
const { gemSellValue } = require('../src/services/ItemInstances');
const { saleOfferType } = require('../src/services/EconomyTelemetry');

/*
 * Declared assumptions. Starting Gold, success rates, consumable spend and the stress ranges are the ones of Doc 22 section 10. The
 * backend has no loot tables, so each profile declares the loot of one extraction and its kit with real items; at the prices of
 * TASK-402 they add up to the Doc 22 figures (loot 180 / 330 / 650 and kit 0 / 200 / 800 Gold).
 */
const ASSUMPTIONS = Object.freeze({
  startingGold: 2000,
  successScenarios: Object.freeze({ unfavorable: -20, standard: 0, favorable: 15 }), // percentage points
  lootPercents: Object.freeze([75, 100, 125]),
  strategies: Object.freeze(['sell', 'keep']),
  defeatStreaks: Object.freeze([1, 3, 5]),
  recoveryLimit: 200, // expeditions after which a player counts as not recovered
  basicKitProfile: 'budget',
  profiles: Object.freeze({
    naked: Object.freeze({
      successPercent: 35, consumablesGold: 0, kit: Object.freeze([]),
      loot: Object.freeze([['RES_SLIME_GEL', 4], ['RES_WITHERED_BONE', 5], ['RES_SLIME_CORE', 1], ['RES_GOBLIN_SCRAP', 2],
        ['RES_RUNE_FRAGMENT', 2], ['RES_BLACK_IRON', 1], ['GEM_SWIFTNESS_FRAGMENT', 1]])
    }),
    budget: Object.freeze({
      successPercent: 55, consumablesGold: 25, kit: Object.freeze(['arming_sword', 'fire_mage_gloves']),
      loot: Object.freeze([['RES_WITHERED_BONE', 5], ['RES_SLIME_CORE', 2], ['RES_CORRUPT_MARROW', 1], ['RES_BLACK_IRON', 3],
        ['RES_ETHER_DUST', 2], ['RES_RUNE_FRAGMENT', 4], ['GEM_SWIFTNESS_FRAGMENT', 1], ['GEM_SWIFTNESS_SHARD', 1]])
    }),
    geared: Object.freeze({
      successPercent: 70, consumablesGold: 70,
      kit: Object.freeze(['magic_sword', 'heavy_armor_breastplate', 'light_armor_chain_mail_trousers', 'light_armor_gloves']),
      loot: Object.freeze([['RES_SPECTRAL_ESSENCE', 3], ['RES_SOUL_FRAGMENT', 1], ['RES_ANCIENT_ARMOR', 2], ['RES_RUNE_FRAGMENT', 5],
        ['RES_ETHER_DUST', 3], ['RES_BLACK_IRON', 3], ['RES_GOBLIN_INSIGNIA', 1], ['RES_GOLEM_CORE', 1], ['RES_ATTUNEMENT_GEM', 1],
        ['GEM_SWIFTNESS_FRAGMENT', 1], ['GEM_SWIFTNESS_SHARD', 1]])
    })
  })
});
const DEFAULTS = Object.freeze({ seed: 1, players: 1000, expeditions: 20 });

const sum = values => values.reduce((total, value) => total + value, 0);
const emptySales = () => ({ gem: 0, upgrade_material: 0, other: 0 });
const saleValue = lootId => (isGemLootId(lootId) ? gemSellValue(lootId) : getSellOffer(lootId).sellValue);

/** Current price of each profile: { kitGold, lootGold, lootLines: [{ type, gold }] }, without the weekly demand bonus. */
function priceProfiles() {
  return Object.fromEntries(Object.entries(ASSUMPTIONS.profiles).map(([name, { kit, loot }]) => {
    const lootLines = loot.map(([lootId, amount]) => ({ type: saleOfferType(lootId) ?? 'other', gold: saleValue(lootId) * amount }));
    return [name, { kitGold: sum(kit.map(lootId => getBuyOffer(lootId).buyPrice)), lootGold: sum(lootLines.map(line => line.gold)), lootLines }];
  }));
}

/** mulberry32: 32-bit integer arithmetic only, so a seed gives the same draws on every platform. Returns values in [0, 1). */
function createRandom(seed) {
  let state = seed >>> 0;
  return () => {
    state = (state + 0x6D2B79F5) >>> 0;
    let t = Math.imul(state ^ (state >>> 15), state | 1);
    t = (t + Math.imul(t ^ (t >>> 7), t | 61)) ^ t;
    return ((t ^ (t >>> 14)) >>> 0) / 0x100000000;
  };
}

/** One draw table for the whole run: every combination replays the same luck, so two cells differ only by what they vary. */
function drawTable({ seed, players }, length) {
  const random = createRandom(seed);
  return Array.from({ length: players }, () => Array.from({ length }, random));
}

/**
 * Plays one expedition on `state` { gold, hasKit, retainedValue, soldGold, kitSpend, consumablesSpend, extractions, kitEntries }.
 * A missing kit is bought when the Gold allows; otherwise the player enters with the free training weapon and the naked odds and loot
 * (Doc 22 section 8). Consumables the player cannot pay are skipped.
 */
function playExpedition(state, { prices, profile, deltaPoints, lootPercent, strategy }, draw) {
  const { kitGold } = prices[profile];
  if (!state.hasKit && state.gold >= kitGold) {
    state.gold -= kitGold;
    state.kitSpend += kitGold;
    state.hasKit = true;
  }
  const entry = state.hasKit ? profile : 'naked';
  const { successPercent, consumablesGold } = ASSUMPTIONS.profiles[entry];
  if (state.hasKit) state.kitEntries += 1;
  if (state.gold >= consumablesGold) {
    state.gold -= consumablesGold;
    state.consumablesSpend += consumablesGold;
  }
  if (draw * 100 >= successPercent + deltaPoints) {
    state.hasKit = false;
    return;
  }
  state.extractions += 1;
  for (const { type, gold } of prices[entry].lootLines) {
    const value = Math.floor(gold * lootPercent / 100);
    if (strategy === 'keep') {
      state.retainedValue += value;
    } else {
      state.soldGold[type] += value;
      state.gold += value;
    }
  }
}

const newPlayer = (gold, hasKit) => ({ gold, hasKit, retainedValue: 0, soldGold: emptySales(), kitSpend: 0, consumablesSpend: 0, extractions: 0, kitEntries: 0 });

/** Plays one expedition per draw, starting with the kit for free. */
function simulatePlayer({ draws, startingGold = ASSUMPTIONS.startingGold, ...rules }) {
  const state = newPlayer(startingGold, true);
  for (const draw of draws) playExpedition(state, rules, draw);
  const { gold, hasKit: _hasKit, ...result } = state;
  return { ...result, finalGold: gold };
}

/** Expeditions until `recovered(state)`, or null when the draws run out first. */
function expeditionsUntil(state, rules, draws, recovered) {
  for (let count = 0; ; count += 1) {
    if (recovered(state)) return count;
    if (count === draws.length) return null;
    playExpedition(state, rules, draws[count]);
  }
}

// Nearest-rank percentile of an ascending list; null when it is empty.
const percentile = (sorted, percent) => (sorted.length === 0 ? null : sorted[Math.max(0, Math.ceil(sorted.length * percent / 100) - 1)]);
const ascending = values => [...values].sort((a, b) => a - b);
const round = value => Math.round(value * 100) / 100;

function summarizeCell(results, expeditions) {
  const total = key => sum(results.map(result => result[key]));
  const players = results.length;
  const gold = ascending(results.map(result => result.finalGold));
  const totals = {
    extractions: total('extractions'), kitEntries: total('kitEntries'),
    soldGold: Object.fromEntries(Object.keys(emptySales()).map(type => [type, sum(results.map(result => result.soldGold[type]))])),
    kitSpend: total('kitSpend'), consumablesSpend: total('consumablesSpend'), finalGold: total('finalGold'), retainedValue: total('retainedValue')
  };
  return {
    extractionPercent: round(100 * totals.extractions / (players * expeditions)),
    kitEntryPercent: round(100 * totals.kitEntries / (players * expeditions)),
    finalGold: { mean: round(totals.finalGold / players), p10: percentile(gold, 10), p50: percentile(gold, 50), p90: percentile(gold, 90) },
    meanRetainedValue: round(totals.retainedValue / players),
    meanWealth: round((totals.finalGold + totals.retainedValue) / players),
    totals
  };
}

function summarizeRecovery(counts) {
  const recovered = ascending(counts.filter(count => count !== null));
  return { p50: percentile(recovered, 50), p90: percentile(recovered, 90), unrecoveredPercent: round(100 * (counts.length - recovered.length) / counts.length) };
}

/**
 * Runs the whole matrix. Options: { seed, players, expeditions }. Returns
 *  - cells: profile x success scenario x loot value x sell/keep. `keep` never sells: its Gold and the value it retains are apart.
 *  - recovery.streaks: selling everything, expeditions after N straight defeats until the Gold is back to the starting one.
 *  - recovery.bankruptcy: from 0 Gold and no kit, expeditions until the basic equipment can be bought.
 *  Recovery percentiles only count the players who recovered within the limit; the others are `unrecoveredPercent`.
 */
function simulate(options = {}) {
  const run = { ...DEFAULTS, ...options };
  const { startingGold, successScenarios, lootPercents, strategies, defeatStreaks, recoveryLimit, basicKitProfile, profiles } = ASSUMPTIONS;
  const prices = priceProfiles();
  const draws = drawTable(run, run.expeditions);
  const recoveryDraws = drawTable(run, recoveryLimit);
  const cells = [];
  const streaks = [];
  const bankruptcy = [];
  const conditions = Object.entries(successScenarios).flatMap(([scenario, deltaPoints]) => lootPercents.map(lootPercent => ({ scenario, deltaPoints, lootPercent })));

  for (const profile of Object.keys(profiles)) {
    for (const { scenario, deltaPoints, lootPercent } of conditions) {
      const rules = { prices, profile, deltaPoints, lootPercent };
      for (const strategy of strategies) {
        const results = draws.map(playerDraws => simulatePlayer({ ...rules, strategy, draws: playerDraws }));
        cells.push({ profile, scenario, lootPercent, strategy, ...summarizeCell(results, run.expeditions) });
      }
      for (const defeats of defeatStreaks) {
        const counts = recoveryDraws.map(playerDraws => {
          const state = newPlayer(startingGold, true);
          for (let n = 0; n < defeats; n += 1) playExpedition(state, { ...rules, strategy: 'sell' }, 1);
          return expeditionsUntil(state, { ...rules, strategy: 'sell' }, playerDraws, ({ gold }) => gold >= startingGold);
        });
        streaks.push({ profile, scenario, lootPercent, defeats, ...summarizeRecovery(counts) });
      }
    }
  }
  for (const { scenario, deltaPoints, lootPercent } of conditions) {
    const rules = { prices, profile: 'naked', deltaPoints, lootPercent, strategy: 'sell' };
    const basicKitGold = prices[basicKitProfile].kitGold;
    bankruptcy.push({ scenario, lootPercent, ...summarizeRecovery(recoveryDraws.map(playerDraws =>
      expeditionsUntil(newPlayer(0, false), rules, playerDraws, ({ gold }) => gold >= basicKitGold))) });
  }
  return {
    run, assumptions: ASSUMPTIONS,
    prices: Object.fromEntries(Object.entries(prices).map(([name, { kitGold, lootGold }]) => [name, { kitGold, lootGold }])),
    cells, recovery: { streaks, bankruptcy }
  };
}

const table = (headers, rows) => [`| ${headers.join(' | ')} |`, `|${' --- |'.repeat(headers.length)}`, ...rows.map(row => `| ${row.map(value => value ?? '-').join(' | ')} |`)].join('\n');

/** The report as Markdown tables. */
function toMarkdown({ run, prices, cells, recovery, assumptions }) {
  const recoveryCells = ({ p50, p90, unrecoveredPercent }) => [p50, p90, unrecoveredPercent];
  return [
    '# Economy stress simulation',
    `Seed ${run.seed}, ${run.players} players per cell, ${run.expeditions} expeditions each, ${assumptions.startingGold} starting Gold. Hypotheses of Doc 22 section 10, not balance values.`,
    '## Inputs at current prices',
    table(['Profile', 'Success %', 'Kit Gold', 'Consumables Gold', 'Loot Gold per extraction'], Object.entries(prices).map(([name, { kitGold, lootGold }]) =>
      [name, assumptions.profiles[name].successPercent, kitGold, assumptions.profiles[name].consumablesGold, lootGold])),
    '## Results',
    table(['Profile', 'Scenario', 'Loot %', 'Strategy', 'Extraction %', 'Entries with kit %', 'Gold mean', 'p10', 'p50', 'p90', 'Retained value', 'Wealth'], cells.map(row =>
      [row.profile, row.scenario, row.lootPercent, row.strategy, row.extractionPercent, row.kitEntryPercent, row.finalGold.mean, row.finalGold.p10,
        row.finalGold.p50, row.finalGold.p90, row.meanRetainedValue, row.meanWealth])),
    '## Recovery after consecutive defeats',
    `Expeditions until the Gold is back to ${assumptions.startingGold}, selling everything. Limit: ${assumptions.recoveryLimit}.`,
    table(['Profile', 'Scenario', 'Loot %', 'Defeats', 'p50', 'p90', 'Not recovered %'], recovery.streaks.map(row =>
      [row.profile, row.scenario, row.lootPercent, row.defeats, ...recoveryCells(row)])),
    '## Recovery from bankruptcy',
    `Expeditions from 0 Gold and no equipment until the basic kit (${prices[assumptions.basicKitProfile].kitGold} Gold) can be bought.`,
    table(['Scenario', 'Loot %', 'p50', 'p90', 'Not recovered %'], recovery.bankruptcy.map(row => [row.scenario, row.lootPercent, ...recoveryCells(row)]))
  ].join('\n\n') + '\n';
}

module.exports = { ASSUMPTIONS, DEFAULTS, priceProfiles, simulatePlayer, simulate, toMarkdown };
