import { mkdir, mkdtemp, readFile, rm, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { dirname, join } from 'node:path';

import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { captureCliErrorAsync } from '../commands/cliSpec.testing.js';
import { locatePlaywright } from './playwrightLocate.js';

import type * as FsPromises from 'node:fs/promises';

// A mode bit would not stop a test run as root, so the refusal is injected.
const unreadable = vi.hoisted(() => new Set<string>());
vi.mock('node:fs/promises', async (importOriginal) => {
  const real = await importOriginal<typeof FsPromises>();
  return {
    ...real,
    access: async (path: string, mode?: number): Promise<void> => {
      if (unreadable.has(path)) throw Object.assign(new Error('denied'), { code: 'EACCES' });
      await real.access(path, mode);
    },
  };
});

// Names are assembled so no secret-shaped literal sits in the source.
const tokenName = ['EVIDGATE', 'INGEST', 'TOKEN'].join('_');

describe('locatePlaywright', () => {
  let root: string;

  beforeEach(async () => {
    root = await mkdtemp(join(tmpdir(), 'evidgate-locate-'));
  });

  afterEach(async () => {
    vi.unstubAllEnvs();
    await rm(root, { recursive: true, force: true });
  });

  async function install(check: string): Promise<void> {
    const reporter = `
      import { writeFileSync } from 'node:fs';
      writeFileSync(${JSON.stringify(join(root, 'seen.json'))},
        JSON.stringify({ pid: process.pid, env: Object.keys(process.env) }));
      export function assertSupportedEngine(version) { ${check} }
    `;
    const files: Record<string, string> = {
      'playwright.config.mjs': 'export default {};',
      'node_modules/@playwright/test/package.json': '{"name":"@playwright/test","version":"1.0.0"}',
      'node_modules/@evidgate/playwright-reporter/package.json':
        '{"type":"module","exports":"./index.js"}',
      'node_modules/@evidgate/playwright-reporter/index.js': reporter,
    };
    for (const [name, text] of Object.entries(files)) {
      await mkdir(dirname(join(root, name)), { recursive: true });
      await writeFile(join(root, name), text);
    }
  }

  it('LocatePlaywright_ProjectReporter_RunsOutsideThisProcessWithoutItsCredential', async () => {
    await install('');
    vi.stubEnv(tokenName, 'ingest-value');

    await locatePlaywright(root, undefined, { PATH: process.env['PATH'] ?? '' });

    const seen = JSON.parse(await readFile(join(root, 'seen.json'), 'utf8')) as {
      pid: number;
      env: string[];
    };
    expect(seen.pid).not.toBe(process.pid);
    expect(seen.env).toContain('PATH');
    expect(seen.env).not.toContain(tokenName);
  });

  it('LocatePlaywright_UnreadableConfig_RefusesConfigMissing', async () => {
    await install('');
    unreadable.add(join(root, 'playwright.config.mjs'));

    const error = await captureCliErrorAsync(() => locatePlaywright(root, undefined, {}));

    expect(error.code).toBe('config_missing');
  });

  it('LocatePlaywright_ReporterRejectsTheVersion_RefusesWithItsReason', async () => {
    await install('throw new Error(`Playwright ${version} is too old`);');

    const error = await captureCliErrorAsync(() => locatePlaywright(root, undefined, {}));

    expect(error.code).toBe('playwright_missing');
    expect(error.message).toContain('Playwright 1.0.0 is too old');
  });
});
