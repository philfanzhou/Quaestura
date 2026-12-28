// Synthetic acceptance tests for unit test sharding; no build, Docker or database required.
import test from 'node:test';
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

import {
  TESTCONTAINERS_CLASSES,
  assignShards,
  buildFilterExpression,
  loadWeights,
  parseDiscoveredClasses,
} from './run_unit_test_shard.mjs';
import { InvalidReport, verify } from './verify_unit_test_shards.mjs';

const VERIFY = fileURLToPath(new URL('./verify_unit_test_shards.mjs', import.meta.url));
const NS = 'http://microsoft.com/schemas/VisualStudio/TeamTest/2010';
const SKIP_CLASS = 'Quaestura.Tests.Authentication.BrowserHostFixture';
const SKIP_METHOD = 'ServeBrowserHost';

function escapeXml(value) {
  return value.replace(/&/g, '&amp;').replace(/"/g, '&quot;')
    .replace(/</g, '&lt;').replace(/>/g, '&gt;');
}

function buildTrx(cases) {
  const definitions = cases.map(([className, methodName], index) =>
    `<UnitTest name="${escapeXml(`${className}.${methodName}`)}" id="id-${index}">`
    + `<TestMethod className="${escapeXml(className)}" name="${escapeXml(methodName)}" />`
    + '</UnitTest>').join('');
  const results = cases.map(([, , outcome], index) =>
    `<UnitTestResult testId="id-${index}" testName="test-${index}" `
    + `outcome="${escapeXml(outcome)}" duration="00:00:01" />`).join('');
  const passed = cases.filter(([, , outcome]) => outcome === 'Passed').length;
  const failed = cases.filter(([, , outcome]) => outcome === 'Failed').length;
  const outcome = failed > 0 ? 'Failed' : 'Completed';
  return '<?xml version="1.0" encoding="utf-8"?>'
    + `<TestRun xmlns="${NS}"><Results>${results}</Results>`
    + `<TestDefinitions>${definitions}</TestDefinitions>`
    + `<ResultSummary outcome="${outcome}"><Counters total="${cases.length}" `
    + `executed="${passed}" passed="${passed}" failed="${failed}" `
    + 'notExecuted="0" error="0" timeout="0" warning="0" /></ResultSummary></TestRun>';
}

function withTemporaryDirectory(callback) {
  const directory = fs.mkdtempSync(path.join(os.tmpdir(), 'quaestura-shards-'));
  try {
    return callback(directory);
  } finally {
    fs.rmSync(directory, { recursive: true, force: true });
  }
}

function writeReport(root, distributions, mutate = null) {
  const discoveredTotal = distributions.reduce((total, distribution) =>
    total + Object.values(distribution).reduce((sum, spec) => sum + spec.count, 0), 0);
  for (const [position, distribution] of distributions.entries()) {
    const shardDirectory = path.join(root, `shard-${position + 1}`);
    fs.mkdirSync(shardDirectory, { recursive: true });
    const classes = {};
    const cases = [];
    for (const [className, spec] of Object.entries(distribution)) {
      classes[className] = spec.count;
      for (let number = 0; number < spec.count; number += 1) {
        if (spec.skipped) {
          cases.push([className, SKIP_METHOD, 'NotExecuted']);
        } else {
          cases.push([className, `Test${number}`, 'Passed']);
        }
      }
    }
    fs.writeFileSync(path.join(shardDirectory, 'quaestura-ut.trx'), buildTrx(cases));
    fs.writeFileSync(path.join(shardDirectory, 'manifest.json'), JSON.stringify({
      shard: position + 1,
      shards: distributions.length,
      discovered_total: discoveredTotal,
      classes,
      test_count: Object.values(classes).reduce((left, right) => left + right, 0),
    }));
  }
  if (mutate !== null) {
    mutate(root);
  }
}

const validDistributions = () => [
  {
    'Quaestura.Tests.Database.Alpha': { count: 2 },
    [SKIP_CLASS]: { count: 1, skipped: true },
  },
  {
    'Quaestura.Tests.Database.Beta': { count: 3 },
    'Quaestura.Tests.Services.Gamma': { count: 2 },
  },
];

function runVerifier(root, shards, total) {
  return spawnSync(process.execPath, [
    VERIFY, root,
    '--shards', String(shards),
    '--expected-total', String(total),
  ], { encoding: 'utf8' });
}

function listSourceFiles(directory) {
  const files = [];
  for (const entry of fs.readdirSync(directory, { withFileTypes: true })) {
    if (entry.name === 'bin' || entry.name === 'obj') {
      continue;
    }
    const fullPath = path.join(directory, entry.name);
    if (entry.isDirectory()) {
      files.push(...listSourceFiles(fullPath));
    } else if (entry.name.endsWith('.cs')) {
      files.push(fullPath);
    }
  }
  return files;
}

test('shard assignment is deterministic, complete and count-balanced', () => {
  const counts = new Map();
  for (let index = 0; index < 3; index += 1) counts.set(`Ns.Alpha.Test${index}`, 5);
  for (let index = 0; index < 4; index += 1) counts.set(`Ns.Beta.Test${index}`, 3);
  for (let index = 0; index < 3; index += 1) counts.set(`Ns.Gamma.Test${index}`, 2);
  const first = assignShards(counts, 4, []);
  const second = assignShards(counts, 4, []);
  assert.deepEqual(first, second);
  const assigned = first.flatMap((shard) => Object.keys(shard.classes));
  assert.equal(new Set(assigned).size, assigned.length);
  assert.deepEqual(assigned.sort(), [...counts.keys()].sort());
  assert.equal(first.reduce((sum, shard) => sum + shard.testCount, 0),
    [...counts.values()].reduce((left, right) => left + right, 0));
  const totals = first.map((shard) => shard.testCount);
  assert.ok(Math.max(...totals) - Math.min(...totals) <= 5);
  for (const shard of first) {
    assert.equal(shard.testCount,
      Object.values(shard.classes).reduce((left, right) => left + right, 0));
  }
});

test('Testcontainers collections stay together on one shard', () => {
  const counts = new Map();
  for (const className of TESTCONTAINERS_CLASSES) counts.set(className, 1);
  counts.set('Ns.Big', 40);
  counts.set('Ns.Other', 30);
  const first = assignShards(counts, 2);
  const second = assignShards(counts, 2);
  assert.deepEqual(first, second);
  const containerShards = new Set();
  for (const shard of first) {
    for (const className of TESTCONTAINERS_CLASSES) {
      if (Object.hasOwn(shard.classes, className)) containerShards.add(shard);
    }
  }
  assert.equal(containerShards.size, 1);
  const containerShard = [...containerShards][0];
  for (const className of TESTCONTAINERS_CLASSES) {
    assert.equal(containerShard.classes[className], 1);
  }
  const assigned = first.flatMap((shard) => Object.keys(shard.classes)).sort();
  assert.equal(assigned.length, counts.size);
  assert.equal(new Set(assigned).size, counts.size);
  assert.throws(() => assignShards(new Map([['Ns.A', 1]]), 2, ['Ns.Missing']));
});

test('weighted shard assignment balances recorded durations and keeps grouped classes together', () => {
  const counts = new Map();
  for (const className of TESTCONTAINERS_CLASSES) counts.set(className, 2);
  counts.set('Ns.Heavy', 1);
  counts.set('Ns.Medium', 1);
  counts.set('Ns.Light', 1);
  const weights = {
    classes: {
      ...Object.fromEntries(TESTCONTAINERS_CLASSES.map((className) => [className, 1000])),
      'Ns.Heavy': 44000,
      'Ns.Medium': 15000,
      'Ns.Light': 1000,
    },
  };
  const first = assignShards(counts, 2, TESTCONTAINERS_CLASSES, weights);
  const second = assignShards(counts, 2, TESTCONTAINERS_CLASSES, weights);
  assert.deepEqual(first, second);
  assert.deepEqual(first.map((shard) => shard.weight).sort((left, right) => left - right),
    [26000, 44000]);
  const assigned = first.flatMap((shard) => Object.keys(shard.classes)).sort();
  assert.deepEqual(assigned, [...counts.keys()].sort());
  assert.equal(first.reduce((sum, shard) => sum + shard.testCount, 0),
    [...counts.values()].reduce((left, right) => left + right, 0));
  const containerShards = new Set();
  for (const shard of first) {
    for (const className of TESTCONTAINERS_CLASSES) {
      if (Object.hasOwn(shard.classes, className)) containerShards.add(shard);
    }
  }
  assert.equal(containerShards.size, 1);

  const fallback = assignShards(counts, 2, TESTCONTAINERS_CLASSES, {
    classes: { 'Ns.Heavy': 1000 },
  });
  const fallbackTotal = [...counts.entries()].reduce((sum, [className, count]) => sum
    + (className === 'Ns.Heavy' ? 1000 : count * 500), 0);
  assert.equal(fallback.reduce((sum, shard) => sum + shard.weight, 0), fallbackTotal);
  assert.throws(() => assignShards(counts, 2, TESTCONTAINERS_CLASSES, { classes: { 'Ns.Heavy': -1 } }));
  assert.throws(() => assignShards(counts, 2, TESTCONTAINERS_CLASSES, { wrong: {} }));
  assert.throws(() => assignShards(counts, 2, TESTCONTAINERS_CLASSES, { classes: [] }));
});

test('checked-in unit weights parse as non-negative class durations', () => {
  const weights = loadWeights(
    fileURLToPath(new URL('./unit-test-weights.json', import.meta.url)));
  const entries = Object.entries(weights.classes);
  assert.equal(entries.length >= 50, true);
  for (const [className, value] of entries) {
    assert.match(className, /^Quaestura\.Tests\./);
    assert.equal(Number.isInteger(value), true);
    assert.equal(value >= 0, true);
  }
  assert.equal(assignShards(new Map([['Quaestura.Tests.A', 1]]), 1, [], weights).length, 1);
});

test('filter expression combines whole-class filters', () => {
  assert.equal(buildFilterExpression(['Quaestura.Tests.A', 'Quaestura.Tests.B']),
    'FullyQualifiedName~Quaestura.Tests.A.|FullyQualifiedName~Quaestura.Tests.B.');
  assert.throws(() => buildFilterExpression([]));
  assert.throws(() => buildFilterExpression(['']));
});

test('Testcontainers class list matches source collections', () => {
  const testRoot = fileURLToPath(new URL('../../src/Tests', import.meta.url));
  const pattern = /\[Collection\((MigrationIntegrationCollection|TargetPreparationIntegrationCollection)\.Name\)\][\s\S]{0,200}?\bpublic\s+(?:sealed\s+|partial\s+|abstract\s+)*class\s+(\w+)/g;
  const scanned = [];
  for (const file of listSourceFiles(testRoot)) {
    const text = fs.readFileSync(file, 'utf8');
    const namespaceMatch = text.match(/namespace\s+([\w.]+)\s*[;{]/);
    assert.ok(namespaceMatch, file);
    let match;
    while ((match = pattern.exec(text)) !== null) {
      scanned.push(`${namespaceMatch[1]}.${match[2]}`);
    }
    pattern.lastIndex = 0;
  }
  assert.ok(scanned.length > 0);
  assert.deepEqual(scanned.sort(), [...TESTCONTAINERS_CLASSES].sort());
});

test('discovery parsing strips theory arguments and counts duplicate display names', () => {
  const output = [
    'The following Tests are available:',
    '    Quaestura.Tests.Alpha.Plain',
    '    Quaestura.Tests.Alpha.Theory(kind: "same")',
    '    Quaestura.Tests.Alpha.Theory(kind: "same")',
    '    Quaestura.Tests.Alpha.Theory2(kind: "same")',
    '    Quaestura.Tests.Beta.Nested.Other(value: 1, text: "a, b")',
    '',
  ].join('\n');
  const counts = parseDiscoveredClasses(output);
  assert.deepEqual([...counts.entries()], [
    ['Quaestura.Tests.Alpha', 4],
    ['Quaestura.Tests.Beta.Nested', 1],
  ]);
});

test('discovery parsing rejects empty or unqualified input', () => {
  assert.throws(() => parseDiscoveredClasses('The following Tests are available:'));
  assert.throws(() => parseDiscoveredClasses('Quaestura.Tests.OnlyMethod'));
});

test('complete passing shards verify with the single expected skip', () => {
  withTemporaryDirectory((directory) => {
    writeReport(directory, validDistributions());
    const result = runVerifier(directory, 2, 8);
    assert.equal(result.status, 0, result.stderr);
    assert.match(result.stdout, /Unit test shards: shards=2 total=8 executed=7 passed=7 skipped=1 status=passed/);
    assert.match(result.stdout, /Unit shard 1\/2: total=3 executed=2 passed=2 skipped=1 status=passed/);
    const { shardTotals, totals } = verify(directory, 2, 8);
    assert.deepEqual(shardTotals, [3, 5]);
    assert.equal(totals.total, 8);
    assert.equal(totals.passed, 7);
    assert.equal(totals.skipped, 1);
  });
});

test('wrong totals, missing TRX and missing shard fail', () => {
  withTemporaryDirectory((directory) => {
    writeReport(directory, validDistributions());
    const wrongTotal = runVerifier(directory, 2, 9);
    assert.notEqual(wrongTotal.status, 0);
    assert.match(wrongTotal.stderr, /status=invalid/);
    fs.rmSync(path.join(directory, 'shard-2', 'quaestura-ut.trx'));
    const missingTrx = runVerifier(directory, 2, 8);
    assert.notEqual(missingTrx.status, 0);
    assert.match(missingTrx.stderr, /status=invalid/);
  });
  withTemporaryDirectory((directory) => {
    writeReport(directory, validDistributions());
    fs.rmSync(path.join(directory, 'shard-2'), { recursive: true, force: true });
    assert.throws(() => verify(directory, 2, 8), InvalidReport);
  });
});

test('duplicate classes across shards fail', () => {
  const duplicate = [
    { 'Quaestura.Tests.Database.Alpha': { count: 1 } },
    { 'Quaestura.Tests.Database.Alpha': { count: 1 }, [SKIP_CLASS]: { count: 1, skipped: true } },
  ];
  withTemporaryDirectory((directory) => {
    writeReport(directory, duplicate);
    assert.throws(() => verify(directory, 2, 3), InvalidReport);
  });
});

test('unexpected skips, missing expected skip and failed tests fail', () => {
  withTemporaryDirectory((directory) => {
    writeReport(directory, [
      { 'Quaestura.Tests.Database.Alpha': { count: 1, skipped: true } },
      { 'Quaestura.Tests.Database.Beta': { count: 1 } },
    ]);
    assert.throws(() => verify(directory, 2, 2), InvalidReport);
  });
  withTemporaryDirectory((directory) => {
    writeReport(directory, [
      { 'Quaestura.Tests.Database.Alpha': { count: 2 } },
      { 'Quaestura.Tests.Database.Beta': { count: 2 } },
    ]);
    assert.throws(() => verify(directory, 2, 4), InvalidReport);
  });
  withTemporaryDirectory((directory) => {
    writeReport(directory, validDistributions());
    fs.writeFileSync(
      path.join(directory, 'shard-2', 'quaestura-ut.trx'),
      buildTrx([['Quaestura.Tests.Database.Beta', 'Test0', 'Failed']]),
    );
    assert.throws(() => verify(directory, 2, 8), InvalidReport);
  });
});

test('class count mismatches, bad counters, malformed XML and discovery totals fail', () => {
  withTemporaryDirectory((directory) => {
    writeReport(directory, validDistributions());
    const trxPath = path.join(directory, 'shard-2', 'quaestura-ut.trx');
    const valid = fs.readFileSync(trxPath, 'utf8');
    for (const broken of [
      valid.replace('executed="5"', 'executed="6"'),
      valid.replace('total="5"', 'total="6"'),
      valid.slice(0, valid.indexOf('</ResultSummary>')),
      valid.replace('</TestRun>', '</NotTestRun>'),
      buildTrx([['Quaestura.Tests.Database.File', 'Test0', 'Passed']]),
    ]) {
      fs.writeFileSync(trxPath, broken);
      assert.throws(() => verify(directory, 2, 8), InvalidReport);
    }
    fs.writeFileSync(trxPath, valid);
    const manifestPath = path.join(directory, 'shard-2', 'manifest.json');
    const manifest = JSON.parse(fs.readFileSync(manifestPath, 'utf8'));
    manifest.discovered_total = 9;
    fs.writeFileSync(manifestPath, JSON.stringify(manifest));
    assert.throws(() => verify(directory, 2, 8), InvalidReport);
  });
});

test('invalid reports never echo raw values or stack traces', () => {
  const canary = 'SYNTHETIC_SECRET_VALUE';
  withTemporaryDirectory((directory) => {
    writeReport(directory, [
      { 'Quaestura.Tests.Database.Alpha': { count: 1 } },
      { [SKIP_CLASS]: { count: 1, skipped: true } },
    ]);
    fs.writeFileSync(
      path.join(directory, 'shard-1', 'quaestura-ut.trx'),
      `<TestRun xmlns="${NS}"><broken ${canary}/></TestRun>`,
    );
    const result = runVerifier(directory, 2, 2);
    assert.notEqual(result.status, 0);
    assert.match(result.stderr, /status=invalid/);
    assert.doesNotMatch(result.stdout + result.stderr, new RegExp(canary));
    assert.doesNotMatch(result.stdout + result.stderr, /verify_unit_test_shards\.mjs:/);
  });
});
