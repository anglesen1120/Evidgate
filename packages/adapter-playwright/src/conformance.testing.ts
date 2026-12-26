// The adapter side of the golden corpus: runs a case's recorded Playwright project through the
// real reporter and compares the spooled results with the case's expected.json. The .NET
// harness checks the layout of the same cases and leaves their replay to this runner.
import { spawnSync } from 'node:child_process';
import { existsSync, readFileSync, readdirSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

import type { EventEnvelope } from './envelope.js';

export const PACKAGE_DIR = join(dirname(fileURLToPath(import.meta.url)), '..');
const REPO_ROOT = join(PACKAGE_DIR, '..', '..');
export const CORPUS_ROOT = join(REPO_ROOT, 'fixtures');
export const PRODUCER_KEY = 'playwright-reporter';
const RUNNER = 'adapter-playwright';
const RUN_ID = 'corpus';
const PLAYWRIGHT_CLI = join(REPO_ROOT, 'node_modules', '@playwright', 'test', 'cli.js');

export interface ConformanceEvent {
  producer_id: string;
  sequence: number;
  case_key: string;
  raw_status: string;
  normalised_status: string;
}

export interface ConformanceResult {
  raw_report_status: string;
  declared_count: number;
  events: ConformanceEvent[];
}

export interface AdapterCase {
  name: string;
  directory: string;
  shards: number;
  expected: ConformanceResult;
}

function readJson(label: string, path: string): unknown {
  if (!existsSync(path)) throw new Error(`${label}: ${path} is missing`);
  return JSON.parse(readFileSync(path, 'utf8'));
}

/** Reads one case, refusing one this runner does not own or cannot run. */
export function readCase(name: string, directory: string): AdapterCase {
  const label = `${PRODUCER_KEY}/${name}`;
  const meta = readJson(label, join(directory, 'case.json')) as {
    runner?: unknown;
    shards?: unknown;
  };
  if (meta.runner !== RUNNER) throw new Error(`${label}: case.json must name runner "${RUNNER}"`);
  const shards = meta.shards ?? 1;
  if (typeof shards !== 'number' || !Number.isInteger(shards) || shards < 1) {
    throw new Error(`${label}: case.json field "shards" must be a positive integer`);
  }
  const expected = readJson(label, join(directory, 'expected.json')) as ConformanceResult;
  return { name: label, directory, shards, expected };
}

/** Every case of this producer; a directory another runner could claim is refused, not skipped. */
export function adapterCases(corpusRoot: string): AdapterCase[] {
  const root = join(corpusRoot, PRODUCER_KEY);
  return readdirSync(root, { withFileTypes: true })
    .filter((entry) => entry.isDirectory())
    .map((entry) => readCase(entry.name, join(root, entry.name)))
    .sort((left, right) => left.name.localeCompare(right.name, 'en'));
}

function spooledEnvelopes(producerDir: string): EventEnvelope[] {
  return readdirSync(producerDir)
    .filter((entry) => entry.endsWith('.jsonl'))
    .sort()
    .flatMap((file) => readFileSync(join(producerDir, file), 'utf8').split('\n'))
    .filter((line) => line.length > 0)
    .map((line) => JSON.parse(line) as EventEnvelope);
}

/** The results of one spooled run; a gap or repeat in a producer's sequence is refused. */
export function readSpool(runDir: string): ConformanceResult {
  const events: ConformanceEvent[] = [];
  const executions = new Set<string>();
  for (const producer of readdirSync(runDir).sort()) {
    spooledEnvelopes(join(runDir, producer)).forEach((envelope, index) => {
      if (envelope.sequence !== index + 1 || envelope.producer_id !== producer) {
        throw new Error(
          `${producer}: envelope ${String(index + 1)} carries ${envelope.producer_id}/${String(envelope.sequence)}`,
        );
      }
      if (envelope.type === 'test.started') executions.add(envelope.execution_key);
      if (envelope.type !== 'test.finished') return;
      events.push({
        producer_id: producer,
        sequence: envelope.sequence,
        case_key: String(envelope.ext?.['case_id']),
        raw_status: String(envelope.status),
        normalised_status: String(envelope.ext?.['normalized']),
      });
    });
  }
  return { raw_report_status: 'parsed', declared_count: executions.size, events };
}

/**
 * Runs the case's Playwright project, shards last-first so the result cannot depend on the order
 * in which shards finish. A failing test is the point of a case, so only a run that could not
 * report (a status other than 0 or 1) is an error.
 */
export function runCase(testCase: AdapterCase, workDir: string): ConformanceResult {
  const spool = join(workDir, 'spool');
  const inherited = Object.entries(process.env).filter(([name]) => !name.startsWith('EVIDGATE_'));
  for (let shard = testCase.shards; shard >= 1; shard -= 1) {
    const shardArgs =
      testCase.shards === 1 ? [] : [`--shard=${String(shard)}/${String(testCase.shards)}`];
    const run = spawnSync(process.execPath, [PLAYWRIGHT_CLI, 'test', ...shardArgs], {
      cwd: testCase.directory,
      env: {
        ...Object.fromEntries(inherited),
        EVIDGATE_SPOOL_DIR: spool,
        EVIDGATE_RUN_ID: RUN_ID,
        EVIDGATE_TARGET_ENV: 'corpus',
        EVIDGATE_CORPUS_OUTPUT_DIR: join(workDir, `output-${String(shard)}`),
      },
      encoding: 'utf8',
      timeout: 45_000,
    });
    if (run.status !== 0 && run.status !== 1) {
      throw new Error(
        `${testCase.name}: playwright test ended with ${String(run.status)}: ${run.stdout}\n${run.stderr}`,
      );
    }
  }
  return readSpool(join(spool, RUN_ID));
}

function eventId(event: ConformanceEvent): string {
  return `${event.producer_id}#${String(event.sequence)}`;
}

/** One line per difference, each naming the case, the event and the field. */
export function diffCase(
  name: string,
  expected: ConformanceResult,
  observed: ConformanceResult,
): string[] {
  const diffs: string[] = [];
  const report = (where: string, field: string, wanted: unknown, got: unknown): void => {
    if (wanted !== got) {
      diffs.push(
        `${name}: ${where} field ${field} expected=${String(wanted)} observed=${String(got)}`,
      );
    }
  };
  report('document', 'raw_report_status', expected.raw_report_status, observed.raw_report_status);
  report('document', 'declared_count', expected.declared_count, observed.declared_count);

  const unseen = new Map(observed.events.map((event) => [eventId(event), event]));
  for (const wanted of expected.events) {
    const where = `event ${eventId(wanted)}`;
    const got = unseen.get(eventId(wanted));
    unseen.delete(eventId(wanted));
    if (got === undefined) {
      report(where, 'event', wanted.case_key, 'missing');
      continue;
    }
    report(where, 'case_key', wanted.case_key, got.case_key);
    report(where, 'raw_status', wanted.raw_status, got.raw_status);
    report(where, 'normalised_status', wanted.normalised_status, got.normalised_status);
  }
  for (const extra of unseen.values()) {
    report(`event ${eventId(extra)}`, 'event', 'none', extra.case_key);
  }
  return diffs;
}
