// Drives the real Playwright CLI on the real-chromium fixture under test-fixtures/browser
// and checks `ext.failed_locator` on the four failing shapes, plus that no expected,
// received or typed text reaches any spooled line.
import { execFileSync, spawnSync } from 'node:child_process';
import { mkdtempSync, readFileSync, readdirSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

import { afterAll, beforeAll, describe, expect, it } from 'vitest';

import type { EventEnvelope } from './envelope.js';

const packageDir = join(dirname(fileURLToPath(import.meta.url)), '..');
const repoRoot = join(packageDir, '..', '..');
const browserFixtureDir = join(packageDir, 'test-fixtures', 'browser');
const playwrightCli = join(repoRoot, 'node_modules', '@playwright', 'test', 'cli.js');
const tscBin = join(repoRoot, 'node_modules', 'typescript', 'bin', 'tsc');

const RUN_ID = 'run-browser-e2e';
const PRODUCER_ID = 'pw-browser-0';
const FORBIDDEN_TEXT = ['expected-text-zq', 'received-text-zq', 'typed-text-zq'] as const;

let spool = '';
let outputDir = '';
let rawSpool = '';
let cliOutput = '';
let runFailure: string | null = null;

beforeAll(() => {
  execFileSync(process.execPath, [tscBin, '-b'], { cwd: packageDir, stdio: 'pipe' });
  spool = mkdtempSync(join(tmpdir(), 'evidgate-browser-e2e-'));
  outputDir = mkdtempSync(join(tmpdir(), 'evidgate-browser-out-'));
  const run = spawnSync(
    process.execPath,
    [playwrightCli, 'test', '--config', join(browserFixtureDir, 'playwright.config.mjs')],
    {
      cwd: browserFixtureDir,
      env: {
        ...process.env,
        EVIDGATE_SPOOL_DIR: spool,
        EVIDGATE_RUN_ID: RUN_ID,
        EVIDGATE_E2E_OUTPUT_DIR: outputDir,
        EVIDGATE_TARGET_ENV: 'e2e-local',
      },
      encoding: 'utf8',
      timeout: 170_000,
    },
  );
  cliOutput = `${run.stdout ?? ''}\n${run.stderr ?? ''}`;
  if (run.status !== 1) {
    runFailure = `expected playwright test to fail with status 1, got ${String(run.status)}: ${cliOutput}`;
  }
  const dir = join(spool, RUN_ID, PRODUCER_ID);
  const files = readdirSync(dir)
    .filter((entry) => entry.endsWith('.jsonl'))
    .sort();
  rawSpool = files.map((file) => readFileSync(join(dir, file), 'utf8')).join('\n');
}, 180_000);

afterAll(() => {
  for (const dir of [spool, outputDir]) {
    if (dir.length > 0) rmSync(dir, { recursive: true, force: true });
  }
});

function readEnvelopes(): EventEnvelope[] {
  if (rawSpool.length === 0) return [];
  return rawSpool
    .split('\n')
    .filter((line) => line.length > 0)
    .map((line) => JSON.parse(line) as EventEnvelope);
}

function finished(title: string): EventEnvelope | undefined {
  return readEnvelopes().find(
    (event) => event.type === 'test.finished' && event.ext.title === title,
  );
}

describe('failed_locator e2e (real chromium, real Playwright CLI)', () => {
  it('runs the four failing browser fixture tests without skipping', () => {
    if (runFailure !== null) throw new Error(`playwright test run failed: ${runFailure}`);
    expect(cliOutput).toContain('4 failed');
    expect(readEnvelopes().filter((event) => event.type === 'test.finished')).toHaveLength(4);
  });

  it('sets the exact role/name/click/none member for a missing button with default config', () => {
    if (runFailure !== null) throw new Error(`playwright test run failed: ${runFailure}`);
    expect(finished('missing button')?.ext.failed_locator).toEqual({
      strategy: 'role',
      value: 'button',
      name: 'Missing',
      action: 'click',
      match: 'none',
    });
  });

  it('sets many for a strict mode violation', () => {
    if (runFailure !== null) throw new Error(`playwright test run failed: ${runFailure}`);
    expect(finished('strict mode violation')?.ext.failed_locator).toEqual({
      strategy: 'role',
      value: 'button',
      name: 'Save',
      action: 'click',
      match: 'many',
    });
  });

  it('sets testid/toHaveText/one for a failed toHaveText', () => {
    if (runFailure !== null) throw new Error(`playwright test run failed: ${runFailure}`);
    expect(finished('failed toHaveText')?.ext.failed_locator).toEqual({
      strategy: 'testid',
      value: 'title',
      action: 'toHaveText',
      match: 'one',
    });
  });

  it('sets label/fill/one for fill with a typed value', () => {
    if (runFailure !== null) throw new Error(`playwright test run failed: ${runFailure}`);
    expect(finished('fill with a typed value')?.ext.failed_locator).toEqual({
      strategy: 'label',
      value: 'Name',
      action: 'fill',
      match: 'one',
    });
  });

  it('never spools expected, received or typed text and keeps the member on test.finished only', () => {
    if (runFailure !== null) throw new Error(`playwright test run failed: ${runFailure}`);
    for (const text of FORBIDDEN_TEXT) {
      expect(rawSpool).not.toContain(text);
    }
    for (const event of readEnvelopes()) {
      if (event.type !== 'test.finished') expect(event.ext).not.toHaveProperty('failed_locator');
    }
  });
});
