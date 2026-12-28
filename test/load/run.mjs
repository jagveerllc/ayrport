#!/usr/bin/env node
// Catalog load test (test/load/README.md). Node 22+, no dependencies. Sends GET requests to the API for a while per
// scenario, from a fixed number of concurrent connections, each request from one of many simulated visitors (its own
// X-Forwarded-For, which the backend trusts from the Docker networks), and prints latency percentiles and error rates.
//
//   node test/load/run.mjs [--base http://127.0.0.1:8082] [--seconds 20] [--concurrency 8] [--games 2000]
//                          [--visitors 2000] [--scenarios first-page,last-page,any-page,details]
//                          [--json results.json]
//   node test/load/run.mjs --teams [--accounts http://127.0.0.1:8181]    the 200 Teams that seed.sql's games belong to
import { createHash } from 'node:crypto';
import { writeFileSync } from 'node:fs';
import { parseArgs } from 'node:util';

const { values } = parseArgs({
  options: {
    base: { type: 'string', default: process.env.LOAD_BASE || 'http://127.0.0.1:8082' },
    teams: { type: 'boolean', default: false },
    accounts: { type: 'string', default: 'http://127.0.0.1:8181' },
    seconds: { type: 'string', default: '20' },
    warmup: { type: 'string', default: '3' },
    concurrency: { type: 'string', default: '8' },
    games: { type: 'string', default: '2000' },
    visitors: { type: 'string', default: '2000' },
    scenarios: { type: 'string', default: 'first-page,last-page,any-page,details' },
    json: { type: 'string' },
  },
});
const seconds = Number(values.seconds);
const warmup = Number(values.warmup);
const concurrency = Number(values.concurrency);
const games = Number(values.games);
const visitors = Number(values.visitors);

/** The seeded game ids (seed.sql: md5('load-game-<n>')::uuid). */
const gameId = (n) => {
  const hex = createHash('md5').update(`load-game-${n}`).digest('hex');
  return `${hex.slice(0, 8)}-${hex.slice(8, 12)}-${hex.slice(12, 16)}-${hex.slice(16, 20)}-${hex.slice(20)}`;
};

// The stand-in for Accounts makes up the ids of its Teams, so it makes them first, and seed.sql reads them from a table.
if (values.teams) {
  const make = async (path, body) => {
    const response = await fetch(`${values.accounts}/test/${path}`, {
      method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body),
    });
    if (!response.ok) throw new Error(`${path}: ${response.status} ${await response.text()}`);
    return response.json();
  };
  await make('people', { username: 'load-owner' });
  const rows = [];
  for (let n = 1; n <= 200; n++) {
    const { id } = await make('teams', { name: `Load studio ${n}`, slug: `load-studio-${n}`, owner: 'load-owner', members: {} });
    rows.push(`(${n}, '${id}')`);
  }
  console.log(`CREATE TABLE load_teams (n int PRIMARY KEY, id text NOT NULL);\nINSERT INTO load_teams VALUES ${rows.join(', ')};`);
  process.exit(0);
}

const random = (n) => Math.floor(Math.random() * n);

/** A visitor's address: 10.x.y.z, one of `visitors`. */
const visitor = () => {
  const n = random(visitors);
  return `10.${(n >> 16) & 255}.${(n >> 8) & 255}.${n & 255 || 1}`;
};

/** Every page of the catalog, found by following its cursors once. */
const pages = ['/api/games'];
for (;;) {
  const response = await fetch(values.base + pages.at(-1), { headers: { 'X-Forwarded-For': visitor() } });
  if (!response.ok) throw new Error(`${pages.at(-1)}: ${response.status} ${await response.text()}`);
  const { nextCursor } = await response.json();
  if (!nextCursor) break;
  pages.push(`/api/games?cursor=${encodeURIComponent(nextCursor)}`);
}

const scenarios = {
  'first-page': () => pages[0],
  'last-page': () => pages.at(-1),
  'any-page': () => pages[random(pages.length)],
  details: () => `/api/games/${gameId(1 + random(games))}`,
};

function percentile(sorted, p) {
  if (sorted.length === 0) return NaN;
  return sorted[Math.min(sorted.length - 1, Math.ceil((p / 100) * sorted.length) - 1)];
}

async function run(name) {
  const path = scenarios[name];
  if (!path) throw new Error(`unknown scenario ${name}`);
  const latencies = [];
  const statuses = new Map();
  let failures = 0;
  const start = performance.now();
  const recordFrom = start + warmup * 1000;
  const end = recordFrom + seconds * 1000;
  async function worker() {
    while (performance.now() < end) {
      const sent = performance.now();
      let status = 0;
      try {
        const response = await fetch(values.base + path(), { headers: { 'X-Forwarded-For': visitor() } });
        await response.arrayBuffer();
        status = response.status;
      } catch {
        failures++;
      }
      const done = performance.now();
      if (sent < recordFrom) continue;
      latencies.push(done - sent);
      statuses.set(status, (statuses.get(status) ?? 0) + 1);
    }
  }
  await Promise.all(Array.from({ length: concurrency }, worker));
  latencies.sort((a, b) => a - b);
  const total = latencies.length;
  const ok = statuses.get(200) ?? 0;
  return {
    scenario: name,
    requests: total,
    rps: Math.round((total / seconds) * 10) / 10,
    p50: Math.round(percentile(latencies, 50) * 10) / 10,
    p95: Math.round(percentile(latencies, 95) * 10) / 10,
    p99: Math.round(percentile(latencies, 99) * 10) / 10,
    max: Math.round(latencies[total - 1] * 10) / 10,
    errorRate: total === 0 ? 1 : Math.round(((total - ok) / total) * 10000) / 100,
    statuses: Object.fromEntries(statuses),
    failures,
  };
}

const results = [];
console.log(`${values.base}, ${pages.length} catalog pages, ${concurrency} connections, ${seconds} s per scenario after ${warmup} s of warm-up`);
console.log('scenario       requests   req/s    p50 ms    p95 ms    p99 ms    max ms   errors %  statuses');
for (const name of values.scenarios.split(',')) {
  const result = await run(name.trim());
  results.push(result);
  console.log(
    [
      result.scenario.padEnd(13),
      String(result.requests).padStart(9),
      String(result.rps).padStart(7),
      String(result.p50).padStart(9),
      String(result.p95).padStart(9),
      String(result.p99).padStart(9),
      String(result.max).padStart(9),
      String(result.errorRate).padStart(10),
      ' ' + JSON.stringify(result.statuses),
    ].join(' ')
  );
}
if (values.json) writeFileSync(values.json, JSON.stringify(results, null, 2));
