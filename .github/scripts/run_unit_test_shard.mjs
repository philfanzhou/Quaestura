#!/usr/bin/env node
// Discover test classes, assign deterministic count-balanced shards, and run
// only this shard. Every test class that shares a PostgreSQL Testcontainers
// collection is kept in one shard, so splitting the suite never starts those
// container fixtures concurrently across shards. Process-wide console capture
// is isolated by the separate dotnet test processes each shard starts.
import { spawn } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
import process from 'node:process';
import { fileURLToPath } from 'node:url';

const REPOSITORY = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..', '..');
export const PROJECT = 'src/Tests/Quaestura.Tests.csproj';
export const TEST_NAMESPACE = 'Quaestura.Tests';
export const TESTCONTAINERS_CLASSES = [
  'Quaestura.Tests.Database.AdministratorStoreTests',
  'Quaestura.Tests.Database.HostStartupMigrationTests',
  'Quaestura.Tests.Database.HostStartupTargetPreparationTests',
  'Quaestura.Tests.Database.KnowledgeReferenceTests',
  'Quaestura.Tests.Database.MigrationExecutionTests',
  'Quaestura.Tests.Database.MigrationInspectionTests',
  'Quaestura.Tests.Database.MigrationOrchestrationTests',
  'Quaestura.Tests.Database.ServiceMantleHealthPostgreSqlTests',
  'Quaestura.Tests.Database.TagBindingTests',
  'Quaestura.Tests.Database.TargetPreparationTests',
];
const USAGE = 'usage: run_unit_test_shard.mjs --shard <n> --shards <count> '
  + '--results-directory <dir> [--configuration Release]';

function compareKeys(left, right) {
  return left < right ? -1 : left > right ? 1 : 0;
}

export function parseDiscoveredClasses(output) {
  const prefix = `${TEST_NAMESPACE}.`;
  const counts = new Map();
  for (const rawLine of output.split(/\r?\n/)) {
    const line = rawLine.trim();
    if (!line.startsWith(prefix)) {
      continue;
    }
    const beforeArguments = line.split('(', 1)[0];
    const separator = beforeArguments.lastIndexOf('.');
    if (separator < prefix.length || separator === beforeArguments.length - 1) {
      throw new Error('A discovered test name has no fully qualified class prefix.');
    }
    const className = beforeArguments.slice(0, separator);
    const methodName = beforeArguments.slice(separator + 1);
    if (className.length === 0 || methodName.length === 0) {
      throw new Error('A discovered test name has no fully qualified class prefix.');
    }
    counts.set(className, (counts.get(className) ?? 0) + 1);
  }
  if (counts.size === 0) {
    throw new Error(`Test discovery returned no tests for ${PROJECT}.`);
  }
  return counts;
}

export function assignShards(classCounts, shardCount, groupedClasses = TESTCONTAINERS_CLASSES) {
  if (!Number.isInteger(shardCount) || shardCount < 1) {
    throw new Error('Shard count must be a positive integer.');
  }
  if (!(classCounts instanceof Map) || classCounts.size === 0) {
    throw new Error('Discovered class counts must be a non-empty map.');
  }
  if (!Array.isArray(groupedClasses)) {
    throw new Error('Grouped classes must be an array.');
  }
  const grouped = [...new Set(groupedClasses)].sort(compareKeys);
  for (const className of grouped) {
    if (!classCounts.has(className)) {
      throw new Error(`Grouped class is missing from discovery: ${className}.`);
    }
  }
  for (const [className, count] of classCounts) {
    if (!Number.isInteger(count) || count < 1) {
      throw new Error(`Discovered count for ${className} must be a positive integer.`);
    }
  }
  const groupedSet = new Set(grouped);
  const units = [];
  if (grouped.length > 0) {
    units.push({
      key: 'group:testcontainers',
      classes: grouped,
      testCount: grouped.reduce((sum, className) => sum + classCounts.get(className), 0),
    });
  }
  for (const [className, count] of classCounts) {
    if (!groupedSet.has(className)) {
      units.push({ key: className, classes: [className], testCount: count });
    }
  }
  const ordered = [...units].sort((left, right) =>
    right.testCount - left.testCount || compareKeys(left.key, right.key));
  const shards = Array.from({ length: shardCount }, () => ({ classes: {}, testCount: 0 }));
  for (const unit of ordered) {
    let target = 0;
    for (let index = 1; index < shardCount; index += 1) {
      if (shards[index].testCount < shards[target].testCount) {
        target = index;
      }
    }
    const shard = shards[target];
    for (const className of unit.classes) {
      shard.classes[className] = classCounts.get(className);
      shard.testCount += classCounts.get(className);
    }
  }
  for (const shard of shards) {
    shard.classes = Object.fromEntries(
      Object.entries(shard.classes).sort((left, right) => compareKeys(left[0], right[0])),
    );
  }
  return shards;
}

export function buildFilterExpression(classes) {
  if (!Array.isArray(classes) || classes.length === 0) {
    throw new Error('A shard must contain at least one class.');
  }
  return classes.map((className) => {
    if (typeof className !== 'string' || className.length === 0) {
      throw new Error('A filter class name must be a non-empty string.');
    }
    return `FullyQualifiedName~${className}.`;
  }).join('|');
}

function discoverTests(configuration) {
  return new Promise((resolve, reject) => {
    const child = spawn('dotnet', [
      'test', PROJECT,
      '--configuration', configuration,
      '--no-build', '--no-restore',
      '--list-tests',
    ], {
      cwd: REPOSITORY,
      env: { ...process.env, DOTNET_CLI_UI_LANGUAGE: 'en-US' },
    });
    let stdout = '';
    let stderr = '';
    child.stdout.setEncoding('utf8');
    child.stderr.setEncoding('utf8');
    child.stdout.on('data', (chunk) => { stdout += chunk; });
    child.stderr.on('data', (chunk) => { stderr += chunk; });
    child.on('error', () => reject(new Error('Could not start test discovery.')));
    child.on('close', (code) => {
      if (code !== 0) {
        if (stdout) process.stderr.write(stdout);
        if (stderr) process.stderr.write(stderr);
        reject(new Error(`Test discovery failed with exit code ${code}.`));
        return;
      }
      try {
        resolve(parseDiscoveredClasses(stdout));
      } catch (error) {
        reject(error);
      }
    });
  });
}

function parseArguments(argv) {
  const options = { shard: null, shards: 2, configuration: 'Release', resultsDirectory: 'reports' };
  for (let index = 0; index < argv.length; index += 1) {
    const argument = argv[index];
    const value = argv[index + 1];
    if (argument === '--shard' && value !== undefined) {
      options.shard = Number(value);
      index += 1;
    } else if (argument === '--shards' && value !== undefined) {
      options.shards = Number(value);
      index += 1;
    } else if (argument === '--configuration' && value !== undefined) {
      options.configuration = value;
      index += 1;
    } else if (argument === '--results-directory' && value !== undefined) {
      options.resultsDirectory = value;
      index += 1;
    } else {
      throw new Error(USAGE);
    }
  }
  if (!Number.isInteger(options.shard) || !Number.isInteger(options.shards)
      || options.shards < 1 || options.shard < 1 || options.shard > options.shards) {
    throw new Error(USAGE);
  }
  return options;
}

function waitForProcess(child) {
  return new Promise((resolve) => {
    child.on('error', () => resolve(1));
    child.on('close', (code) => resolve(code ?? 1));
  });
}

async function main(argv) {
  const options = parseArguments(argv);
  const resultsRoot = path.resolve(options.resultsDirectory);
  const shardDirectory = path.join(resultsRoot, `shard-${options.shard}`);
  if (fs.existsSync(shardDirectory)) {
    throw new Error(`Refusing to reuse existing shard directory ${shardDirectory}.`);
  }
  fs.mkdirSync(shardDirectory, { recursive: true });

  const discovered = await discoverTests(options.configuration);
  const discoveredTotal = [...discovered.values()].reduce((left, right) => left + right, 0);
  const assignments = assignShards(discovered, options.shards);
  const assigned = assignments[options.shard - 1];
  const manifest = {
    shard: options.shard,
    shards: options.shards,
    configuration: options.configuration,
    discovered_total: discoveredTotal,
    classes: assigned.classes,
    test_count: assigned.testCount,
  };
  fs.writeFileSync(
    path.join(shardDirectory, 'manifest.json'),
    `${JSON.stringify(manifest, null, 2)}\n`,
    'utf8',
  );
  const classes = Object.keys(assigned.classes).sort(compareKeys);
  console.log(`Shard ${options.shard}/${options.shards} plan `
    + `(discovered ${discoveredTotal} tests): ${classes.length} classes, ${assigned.testCount} tests`);

  const args = [
    'test', PROJECT,
    '--configuration', options.configuration,
    '--no-build', '--no-restore',
    '--filter', buildFilterExpression(classes),
    '--logger', 'trx;LogFileName=quaestura-ut.trx',
    '--results-directory', shardDirectory,
  ];
  console.log(`Starting Quaestura.Tests with ${classes.length} classes...`);
  const child = spawn('dotnet', args, { cwd: REPOSITORY, stdio: ['ignore', 'inherit', 'inherit'] });
  const code = await waitForProcess(child);
  if (code !== 0) {
    console.error(`Unit test shard ${options.shard} failed with exit code ${code}.`);
    return 1;
  }
  console.log(`Unit test shard ${options.shard}/${options.shards} completed.`);
  return 0;
}

const entryPath = process.argv[1] ? path.resolve(process.argv[1]) : '';
const modulePath = process.argv[1] ? fileURLToPath(import.meta.url) : '';
if (entryPath === modulePath) {
  main(process.argv.slice(2)).then((code) => {
    process.exitCode = code;
  }).catch((error) => {
    console.error(`run_unit_test_shard: ${error.message}`);
    process.exitCode = 1;
  });
}
