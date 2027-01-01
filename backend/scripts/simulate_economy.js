'use strict';

// CLI of the economy stress simulator (TASK-402). Needs no database and no .env; the same arguments give the same bytes.
const fs = require('node:fs');
const { parseArgs } = require('node:util');
const { simulate, toMarkdown, DEFAULTS } = require('./economySimulator');

const USAGE = `Usage: node scripts/simulate_economy.js [options]
  --seed <n>          seed of the run, integer >= 0 (default ${DEFAULTS.seed})
  --players <n>       players per combination, 1 to 100000 (default ${DEFAULTS.players})
  --expeditions <n>   expeditions per player, 1 to 1000 (default ${DEFAULTS.expeditions})
  --format <f>        json (default) or markdown
  --out <file>        write the report to a file instead of the standard output
  --help`;
const LIMITS = { seed: [0, 0xFFFFFFFF], players: [1, 100000], expeditions: [1, 1000] };

function readOptions(argv) {
  const text = { type: 'string' };
  const { values } = parseArgs({ args: argv, options: { seed: text, players: text, expeditions: text, format: text, out: text, help: { type: 'boolean' } } });
  const run = {};
  for (const [name, [min, max]] of Object.entries(LIMITS)) {
    if (values[name] === undefined) continue;
    const value = Number(values[name]);
    if (!/^\d+$/.test(values[name]) || value < min || value > max) throw new Error(`--${name} must be an integer from ${min} to ${max}.`);
    run[name] = value;
  }
  const format = values.format ?? 'json';
  if (!['json', 'markdown'].includes(format)) throw new Error('--format must be json or markdown.');
  return { run, format, out: values.out, help: values.help };
}

try {
  const { run, format, out, help } = readOptions(process.argv.slice(2));
  if (help) {
    console.log(USAGE);
  } else {
    const report = simulate(run);
    const text = format === 'markdown' ? toMarkdown(report) : `${JSON.stringify(report, null, 2)}\n`;
    if (out) fs.writeFileSync(out, text);
    else process.stdout.write(text);
  }
} catch (error) {
  console.error(`[simulate_economy] ${error.message}\n${USAGE}`);
  process.exitCode = 1;
}
