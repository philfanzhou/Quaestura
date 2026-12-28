#!/usr/bin/env node
// Verify that the unit test shards cover every discovered test class exactly
// once, that all tests passed, and that only the known opt-in browser fixture
// test was skipped.
import fs from 'node:fs';
import path from 'node:path';
import process from 'node:process';
import { fileURLToPath } from 'node:url';

const NS = 'http://microsoft.com/schemas/VisualStudio/TeamTest/2010';
export const EXPECTED_SKIPPED_TESTS = new Set([
  'Quaestura.Tests.Authentication.BrowserHostFixture.ServeBrowserHost',
]);
const USAGE = 'usage: verify_unit_test_shards.mjs <results-dir> --shards <count> '
  + '--expected-total <n>';

export class InvalidReport extends Error {}

function decodeXml(value) {
  return value
    .replace(/&#x([0-9a-fA-F]+);/g, (_, hex) => String.fromCodePoint(Number.parseInt(hex, 16)))
    .replace(/&#([0-9]+);/g, (_, decimal) => String.fromCodePoint(Number.parseInt(decimal, 10)))
    .replace(/&quot;/g, '"')
    .replace(/&apos;/g, "'")
    .replace(/&lt;/g, '<')
    .replace(/&gt;/g, '>')
    .replace(/&amp;/g, '&');
}

function parseAttributes(text) {
  const attributes = {};
  const pattern = /([A-Za-z_][\w.:-]*)\s*=\s*"([^"]*)"/g;
  let match;
  while ((match = pattern.exec(text)) !== null) {
    if (Object.hasOwn(attributes, match[1])) {
      throw new InvalidReport();
    }
    attributes[match[1]] = decodeXml(match[2]);
  }
  return attributes;
}

function findElements(xml, tagName) {
  const elements = [];
  const pattern = new RegExp(`<${tagName}\\b`, 'g');
  let match;
  while ((match = pattern.exec(xml)) !== null) {
    let cursor = match.index + match[0].length;
    let quote = null;
    let tagEnd = -1;
    for (; cursor < xml.length; cursor += 1) {
      const character = xml[cursor];
      if (quote !== null) {
        if (character === quote) {
          quote = null;
        }
      } else if (character === '"' || character === "'") {
        quote = character;
      } else if (character === '>') {
        tagEnd = cursor;
        break;
      }
    }
    if (tagEnd < 0) {
      throw new InvalidReport();
    }
    let attributeText = xml.slice(match.index + match[0].length, tagEnd);
    const selfClosing = attributeText.trimEnd().endsWith('/');
    if (selfClosing) {
      attributeText = attributeText.trimEnd().slice(0, -1);
    }
    const attributes = parseAttributes(attributeText);
    if (selfClosing) {
      elements.push({ attributes, content: null });
      pattern.lastIndex = tagEnd + 1;
    } else {
      const closing = `</${tagName}>`;
      const closingIndex = xml.indexOf(closing, tagEnd + 1);
      if (closingIndex < 0) {
        throw new InvalidReport();
      }
      elements.push({ attributes, content: xml.slice(tagEnd + 1, closingIndex) });
      pattern.lastIndex = closingIndex + closing.length;
    }
  }
  return elements;
}

function readText(file) {
  try {
    return fs.readFileSync(file, 'utf8').replace(/^\uFEFF/, '');
  } catch {
    throw new InvalidReport();
  }
}

function parseInteger(value) {
  if (typeof value === 'number') {
    if (!Number.isInteger(value) || value < 0) {
      throw new InvalidReport();
    }
    return value;
  }
  if (typeof value !== 'string' || !/^[0-9]+$/.test(value)) {
    throw new InvalidReport();
  }
  return Number.parseInt(value, 10);
}

export function readTrx(file) {
  const xml = readText(file);
  if (!/^\s*(<\?xml[^>]*\?>\s*)?<TestRun\b/.test(xml) || !xml.trimEnd().endsWith('</TestRun>')) {
    throw new InvalidReport();
  }
  const roots = findElements(xml, 'TestRun');
  if (roots.length !== 1 || roots[0].attributes.xmlns !== NS) {
    throw new InvalidReport();
  }
  const definitions = new Map();
  for (const unit of findElements(xml, 'UnitTest')) {
    const id = unit.attributes.id;
    const methods = findElements(unit.content ?? '', 'TestMethod');
    if (!id || definitions.has(id) || methods.length === 0
        || !methods[0].attributes.className || !methods[0].attributes.name) {
      throw new InvalidReport();
    }
    definitions.set(id, {
      className: methods[0].attributes.className,
      methodName: methods[0].attributes.name,
    });
  }
  const results = findElements(xml, 'UnitTestResult');
  if (results.length === 0 || definitions.size !== results.length) {
    throw new InvalidReport();
  }
  const seen = new Set();
  const classCounts = new Map();
  const skipped = [];
  let passed = 0;
  for (const result of results) {
    const id = result.attributes.testId;
    if (!id || !definitions.has(id) || seen.has(id)) {
      throw new InvalidReport();
    }
    seen.add(id);
    const definition = definitions.get(id);
    const outcome = result.attributes.outcome;
    if (outcome === 'Passed') {
      passed += 1;
    } else if (outcome === 'NotExecuted' || outcome === 'Skipped') {
      skipped.push(`${definition.className}.${definition.methodName}`);
    } else {
      throw new InvalidReport();
    }
    classCounts.set(definition.className, (classCounts.get(definition.className) ?? 0) + 1);
  }
  const summaries = findElements(xml, 'ResultSummary');
  if (summaries.length !== 1
      || !['Completed', 'Passed'].includes(summaries[0].attributes.outcome)) {
    throw new InvalidReport();
  }
  const counters = findElements(summaries[0].content ?? '', 'Counters');
  if (counters.length !== 1) {
    throw new InvalidReport();
  }
  const rawTotals = {};
  for (const key of ['total', 'executed', 'passed', 'failed', 'notExecuted']) {
    rawTotals[key] = parseInteger(counters[0].attributes[key]);
  }
  if (rawTotals.total !== results.length
      || rawTotals.executed !== passed || rawTotals.passed !== passed
      || rawTotals.failed !== 0 || rawTotals.total !== passed + skipped.length) {
    throw new InvalidReport();
  }
  return {
    classCounts,
    skipped,
    totals: {
      total: rawTotals.total,
      executed: rawTotals.executed,
      passed: rawTotals.passed,
      failed: rawTotals.failed,
      skipped: skipped.length,
    },
  };
}

export function verify(resultsDirectory, shardCount, expectedTotal) {
  if (!Number.isInteger(shardCount) || shardCount < 1
      || !Number.isInteger(expectedTotal) || expectedTotal < 1) {
    throw new InvalidReport('invalid arguments');
  }
  const root = path.resolve(resultsDirectory);
  let entries;
  try {
    entries = fs.readdirSync(root, { withFileTypes: true });
  } catch {
    throw new InvalidReport('results directory is missing');
  }
  const shardEntries = entries
    .filter((entry) => entry.isDirectory() && entry.name.startsWith('shard-'))
    .map((entry) => entry.name)
    .sort();
  const expectedEntries = Array.from({ length: shardCount }, (_, index) => `shard-${index + 1}`);
  if (shardEntries.length !== expectedEntries.length
      || shardEntries.some((name, index) => name !== expectedEntries[index])) {
    throw new InvalidReport('shard directories do not match the expected shard count');
  }

  const assigned = new Map();
  const aggregate = { total: 0, executed: 0, passed: 0, failed: 0, skipped: 0 };
  const shardSummaries = [];
  const skippedSeen = new Set();
  for (let index = 1; index <= shardCount; index += 1) {
    const shardDirectory = path.join(root, `shard-${index}`);
    let manifest;
    try {
      manifest = JSON.parse(readText(path.join(shardDirectory, 'manifest.json')));
    } catch {
      throw new InvalidReport(`shard ${index} manifest is missing or unreadable`);
    }
    if (manifest.shard !== index || manifest.shards !== shardCount) {
      throw new InvalidReport(`shard ${index} manifest names the wrong shard`);
    }
    if (parseInteger(manifest.discovered_total) !== expectedTotal) {
      throw new InvalidReport(`shard ${index} discovery total does not match the expected total`);
    }
    const classes = manifest.classes;
    if (!classes || typeof classes !== 'object' || Array.isArray(classes)) {
      throw new InvalidReport(`shard ${index} manifest classes are invalid`);
    }
    const normalized = new Map();
    let manifestTotal = 0;
    for (const [className, rawCount] of Object.entries(classes)) {
      const count = parseInteger(rawCount);
      if (className.length === 0 || count === 0 || assigned.has(className)) {
        throw new InvalidReport(`shard ${index} class is empty or assigned twice`);
      }
      assigned.set(className, count);
      normalized.set(className, count);
      manifestTotal += count;
    }
    if (normalized.size === 0 || manifestTotal === 0
        || manifestTotal !== parseInteger(manifest.test_count)) {
      throw new InvalidReport(`shard ${index} manifest test count is inconsistent`);
    }
    let files;
    try {
      files = fs.readdirSync(shardDirectory);
    } catch {
      throw new InvalidReport(`shard ${index} results are missing`);
    }
    const trxFiles = files.filter((name) => name.endsWith('.trx')).sort();
    if (trxFiles.length !== 1) {
      throw new InvalidReport(`shard ${index} must produce one TRX file`);
    }
    const { classCounts, skipped, totals } = readTrx(path.join(shardDirectory, trxFiles[0]));
    if (classCounts.size !== normalized.size) {
      throw new InvalidReport(`shard ${index} TRX classes do not match the assigned classes`);
    }
    for (const [className, count] of normalized) {
      if (classCounts.get(className) !== count) {
        throw new InvalidReport(`shard ${index} TRX classes do not match the assigned classes`);
      }
    }
    for (const skippedTest of skipped) {
      if (!EXPECTED_SKIPPED_TESTS.has(skippedTest) || skippedSeen.has(skippedTest)) {
        throw new InvalidReport(`shard ${index} contains an unexpected skipped test`);
      }
      skippedSeen.add(skippedTest);
    }
    for (const key of Object.keys(aggregate)) {
      aggregate[key] += totals[key];
    }
    shardSummaries.push({ shard: index, ...totals });
  }
  if (skippedSeen.size !== EXPECTED_SKIPPED_TESTS.size
      || [...EXPECTED_SKIPPED_TESTS].some((key) => !skippedSeen.has(key))) {
    throw new InvalidReport('expected skipped test is missing from the shard reports');
  }
  if (aggregate.total !== expectedTotal || aggregate.executed !== aggregate.passed
      || aggregate.failed !== 0 || aggregate.total !== aggregate.passed + aggregate.skipped
      || aggregate.skipped !== EXPECTED_SKIPPED_TESTS.size) {
    throw new InvalidReport('aggregate test counts do not match the expected total');
  }
  return {
    shardTotals: shardSummaries.map((summary) => summary.total),
    shardSummaries,
    totals: aggregate,
  };
}

function parseArguments(argv) {
  const options = { resultsDirectory: null, shards: null, expectedTotal: null };
  for (let index = 0; index < argv.length; index += 1) {
    const argument = argv[index];
    const value = argv[index + 1];
    if (argument === '--shards' && value !== undefined) {
      options.shards = Number(value);
      index += 1;
    } else if (argument === '--expected-total' && value !== undefined) {
      options.expectedTotal = Number(value);
      index += 1;
    } else if (!argument.startsWith('--') && options.resultsDirectory === null) {
      options.resultsDirectory = argument;
    } else {
      throw new InvalidReport('invalid arguments');
    }
  }
  if (options.resultsDirectory === null || !Number.isInteger(options.shards)
      || options.shards < 1 || !Number.isInteger(options.expectedTotal)
      || options.expectedTotal < 1) {
    throw new InvalidReport('invalid arguments');
  }
  return options;
}

function main(argv) {
  try {
    const options = parseArguments(argv);
    const { shardSummaries, totals } = verify(
      options.resultsDirectory, options.shards, options.expectedTotal,
    );
    for (const summary of shardSummaries) {
      console.log(`Unit shard ${summary.shard}/${options.shards}: total=${summary.total} `
        + `executed=${summary.executed} passed=${summary.passed} skipped=${summary.skipped} status=passed`);
    }
    console.log(`Unit test shards: shards=${options.shards} total=${totals.total} `
      + `executed=${totals.executed} passed=${totals.passed} skipped=${totals.skipped} `
      + 'status=passed');
    return 0;
  } catch (error) {
    const reason = error instanceof InvalidReport && error.message
      ? ` (${error.message})` : '';
    console.error(`Unit test shards: status=invalid${reason}`);
    return 1;
  }
}

const entryPath = process.argv[1] ? path.resolve(process.argv[1]) : '';
const modulePath = fileURLToPath(import.meta.url);
if (entryPath === modulePath) {
  process.exitCode = main(process.argv.slice(2));
}
