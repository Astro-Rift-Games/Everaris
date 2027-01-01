'use strict';

// TASK-402 S7/S8: the economy stress simulator (Doc 22 section 10) is deterministic, uses the real prices and keeps an exact Gold ledger.
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { spawnSync } = require('node:child_process');
const { simulate, simulatePlayer, priceProfiles, ASSUMPTIONS } = require('../scripts/economySimulator');
const InventoryService = require('../src/services/InventoryService');
const EconomyTelemetry = require('../src/services/EconomyTelemetry');
const { getBuyOffer } = require('../src/config/shopCatalog');

const CLI = path.join(__dirname, '..', 'scripts', 'simulate_economy.js');
const SMALL = { seed: 7, players: 40, expeditions: 20 };
const prices = priceProfiles();
const WIN = 0; // below every success rate
const LOSE = 0.999999; // above every success rate
const player = (overrides = {}) => simulatePlayer({ prices, profile: 'budget', deltaPoints: 0, lootPercent: 100, strategy: 'sell', draws: [], ...overrides });
const cell = (report, match) => {
  const found = report.cells.filter(row => Object.entries(match).every(([key, value]) => row[key] === value));
  assert.equal(found.length, 1);
  return found[0];
};

test('kits and loot are valued with the real shop rules', () => {
  for (const [name, profile] of Object.entries(ASSUMPTIONS.profiles)) {
    assert.equal(prices[name].kitGold, profile.kit.reduce((sum, lootId) => sum + getBuyOffer(lootId).buyPrice, 0));
    assert.equal(prices[name].lootGold, profile.loot.reduce((sum, [lootId, amount]) => sum + InventoryService.saleUnitValue(lootId) * amount, 0));
    assert.equal(EconomyTelemetry.classifyEntryProfile(prices[name].kitGold), name);
  }
});

test('the assumptions are the ones of Doc 22 section 10', () => {
  assert.equal(ASSUMPTIONS.startingGold, 2000);
  assert.deepEqual(ASSUMPTIONS.successScenarios, { unfavorable: -20, standard: 0, favorable: 15 });
  assert.deepEqual(ASSUMPTIONS.lootPercents, [75, 100, 125]);
  const of = key => Object.values(ASSUMPTIONS.profiles).map(profile => profile[key]);
  assert.deepEqual(of('successPercent'), [35, 55, 70]);
  assert.deepEqual(of('consumablesGold'), [0, 25, 70]);
});

test('a player pays consumables every expedition and replaces the kit at the next entry after a defeat', () => {
  const { kitGold, lootGold } = prices.budget;
  const { soldGold, ...result } = player({ draws: [WIN, LOSE, WIN, LOSE] }); // the last defeat is not replaced: there is no next expedition
  assert.deepEqual(result, { extractions: 2, kitEntries: 4,
    kitSpend: kitGold, consumablesSpend: 100, finalGold: 2000 + 2 * lootGold - kitGold - 100, retainedValue: 0 });
  assert.equal(soldGold.gem + soldGold.upgrade_material + soldGold.other, 2 * lootGold);
});

test('keeping the loot moves its value from Gold to the stash', () => {
  const draws = [WIN, LOSE, WIN];
  const sold = player({ draws });
  const kept = player({ draws, strategy: 'keep' });
  assert.equal(kept.retainedValue, 2 * prices.budget.lootGold);
  assert.deepEqual(kept.soldGold, { gem: 0, upgrade_material: 0, other: 0 });
  assert.equal(kept.finalGold + kept.retainedValue, sold.finalGold);
});

test('a player who cannot replace the kit enters with the free weapon and the naked odds and loot, and buys it back when possible', () => {
  const poor = { startingGold: 30, draws: [LOSE, 0.4, WIN, WIN, WIN] };
  // 1: defeat with the kit (25 Gold of consumables). 2: no kit, and 0.4 loses at 35% although it would win at 55%. 3, 4: naked wins. 5: kit again.
  const result = player(poor);
  const beforeReturn = 5 + 2 * prices.naked.lootGold;
  assert.ok(beforeReturn >= prices.budget.kitGold);
  assert.equal(result.extractions, 3);
  assert.equal(result.kitSpend, prices.budget.kitGold);
  assert.ok(result.finalGold >= 0);
  assert.equal(result.kitEntries < 5, true);
});

test('the loot factor scales the sale value', () => {
  const [low, base, high] = [75, 100, 125].map(lootPercent => player({ lootPercent, draws: [WIN] }));
  const total = ({ soldGold }) => soldGold.gem + soldGold.upgrade_material + soldGold.other;
  assert.ok(total(low) < total(base) && total(base) < total(high));
  assert.equal(total(base), prices.budget.lootGold);
  assert.ok(Math.abs(total(high) - prices.budget.lootGold * 1.25) < ASSUMPTIONS.profiles.budget.loot.length); // one floor per line
});

test('the report covers every combination, and its Gold balances exactly', () => {
  const report = simulate(SMALL);
  assert.equal(report.cells.length, 3 * 3 * 3 * 2);
  for (const row of report.cells) {
    const sold = row.totals.soldGold.gem + row.totals.soldGold.upgrade_material + row.totals.soldGold.other;
    assert.equal(row.totals.finalGold, 2000 * SMALL.players + sold - row.totals.kitSpend - row.totals.consumablesSpend);
    assert.ok(row.finalGold.p10 <= row.finalGold.p50 && row.finalGold.p50 <= row.finalGold.p90);
  }
});

test('the success scenarios are paired: more success never means fewer extractions', () => {
  const report = simulate(SMALL);
  for (const profile of ['naked', 'budget', 'geared']) {
    const of = scenario => cell(report, { profile, scenario, lootPercent: 100, strategy: 'sell' }).extractionPercent;
    assert.ok(of('unfavorable') < of('standard') && of('standard') < of('favorable'), profile);
  }
});

test('recovery counts the expeditions after a defeat streak and keeps the unrecovered players apart', () => {
  const report = simulate(SMALL);
  const { streaks, bankruptcy } = report.recovery;
  assert.equal(streaks.length, 3 * 3 * 3 * ASSUMPTIONS.defeatStreaks.length);
  assert.equal(bankruptcy.length, 3 * 3);
  const naked = streaks.find(row => row.profile === 'naked' && row.scenario === 'standard' && row.lootPercent === 100);
  assert.equal(naked.p50, 0); // a naked defeat costs nothing
  const geared = streaks.filter(row => row.profile === 'geared' && row.scenario === 'favorable' && row.lootPercent === 125);
  assert.ok(geared[0].p50 > 0 && geared.at(-1).p50 > geared[0].p50);
  for (const row of [...streaks, ...bankruptcy]) {
    assert.ok(row.unrecoveredPercent >= 0 && row.unrecoveredPercent <= 100);
    assert.equal(row.p50 === null, row.unrecoveredPercent === 100);
  }
  // One naked extraction (180 Gold) pays the basic kit (200 Gold) only with the better loot.
  const fewest = Math.ceil(prices.budget.kitGold / prices.naked.lootGold);
  assert.ok(bankruptcy.filter(row => row.lootPercent === 100).every(row => row.p50 >= fewest));
});

test('the same seed gives the same report and another seed a different one', () => {
  assert.deepEqual(simulate(SMALL), simulate(SMALL));
  assert.notDeepEqual(simulate(SMALL).cells, simulate({ ...SMALL, seed: 8 }).cells);
});

// The CLI runs as an analyst would: from any folder, without the test configuration and with an unusable database address.
const cli = (...args) => spawnSync(process.execPath, [CLI, '--players', '20', ...args], { cwd: os.tmpdir(), encoding: 'utf8', env: { PATH: process.env.PATH, MONGODB_URI: 'invalid' } });

test('the CLI writes the same bytes for the same arguments, as JSON and as Markdown', () => {
  for (const format of ['json', 'markdown']) {
    const [first, second] = [cli('--seed', '11', '--format', format), cli('--seed', '11', '--format', format)];
    assert.equal(first.status, 0, first.stderr);
    assert.equal(first.stderr, '');
    assert.ok(first.stdout.length > 1000);
    assert.equal(first.stdout, second.stdout);
    assert.notEqual(first.stdout, cli('--seed', '12', '--format', format).stdout);
  }
  const report = JSON.parse(cli('--seed', '11').stdout);
  assert.deepEqual(report.run, { seed: 11, players: 20, expeditions: 20 });
  assert.deepEqual([...new Set(report.cells.map(row => row.scenario))], ['unfavorable', 'standard', 'favorable']);
});

test('the CLI writes to a file and rejects invalid arguments', t => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'economy-sim-'));
  t.after(() => fs.rmSync(dir, { recursive: true }));
  const out = path.join(dir, 'report.json');
  assert.equal(cli('--out', out).status, 0);
  assert.equal(fs.readFileSync(out, 'utf8'), cli().stdout);
  for (const args of [['--players', '0'], ['--seed', 'x'], ['--expeditions', '1.5'], ['--format', 'xml'], ['--unknown'], ['--seed']]) {
    const result = cli(...args);
    assert.equal(result.status, 1, args.join(' '));
    assert.match(result.stderr, /simulate_economy/);
    assert.equal(result.stdout, '');
  }
  assert.equal(cli('--help').status, 0);
});
