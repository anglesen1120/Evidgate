// Customer-project resolution of @playwright/test: absent, too old, boundary versions,
// and the real workspace install. Temp projects use a fake package; nothing is downloaded.
import { mkdir, mkdtemp, rm, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';

import { afterEach, describe, expect, it } from 'vitest';

import { CliError } from '../errors.js';
import { compareVersions, loadPlaywright, MIN_PLAYWRIGHT_VERSION } from './playwrightHost.js';

const directories: string[] = [];

afterEach(async () => {
  while (directories.length > 0) {
    await rm(directories.pop() ?? '', { recursive: true, force: true });
  }
});

async function tempProject(): Promise<string> {
  const directory = await mkdtemp(join(tmpdir(), 'evidgate-pw-'));
  directories.push(directory);
  await writeFile(join(directory, 'package.json'), JSON.stringify({ name: 'customer' }));
  return directory;
}

async function installFake(project: string, version: string): Promise<void> {
  const packageDir = join(project, 'node_modules', '@playwright', 'test');
  await mkdir(packageDir, { recursive: true });
  await writeFile(
    join(packageDir, 'package.json'),
    JSON.stringify({ name: '@playwright/test', version, main: 'index.js' }),
  );
  await writeFile(
    join(packageDir, 'index.js'),
    "exports.marker = 'fake'; exports.chromium = { launch: async function () { return {}; } };\n",
  );
}

async function expectUnavailable(project: string): Promise<CliError> {
  try {
    await loadPlaywright(project);
  } catch (error) {
    expect(error).toBeInstanceOf(CliError);
    const cli = error as CliError;
    expect(cli.code).toBe('playwright_unavailable');
    return cli;
  }
  throw new Error('expected playwright_unavailable');
}

describe('compareVersions', () => {
  it('orders major, minor and patch numerically', () => {
    expect(compareVersions('1.62.9', '1.63.0')).toBeLessThan(0);
    expect(compareVersions('1.63.0', '1.63.0')).toBe(0);
    expect(compareVersions('1.66.1', MIN_PLAYWRIGHT_VERSION)).toBeGreaterThan(0);
    expect(compareVersions('1.100.0', '1.63.0')).toBeGreaterThan(0);
  });

  it('ranks prereleases and unparseable versions below the floor', () => {
    expect(compareVersions('1.63.0-next', '1.63.0')).toBeLessThan(0);
    expect(compareVersions('', '1.63.0')).toBeLessThan(0);
    expect(compareVersions('unknown', '1.63.0')).toBeLessThan(0);
  });
});

describe('loadPlaywright', () => {
  it('refuses a project without @playwright/test', async () => {
    const project = await tempProject();
    const error = await expectUnavailable(project);
    expect(error.hint ?? '').toContain('@playwright/test');
  });

  it('refuses a version below the 1.63 floor', async () => {
    const project = await tempProject();
    await installFake(project, '1.62.9');
    const error = await expectUnavailable(project);
    expect(error.message).toContain('1.62.9');
  });

  it('refuses an unparseable version', async () => {
    const project = await tempProject();
    await installFake(project, 'not-a-version');
    await expectUnavailable(project);
  });

  it('loads the exact 1.63.0 boundary and newer versions', async () => {
    for (const version of ['1.63.0', '1.66.1']) {
      const project = await tempProject();
      await installFake(project, version);
      const loaded = await loadPlaywright(project);
      expect(typeof loaded.chromium.launch).toBe('function');
    }
  });

  it('loads the real workspace install', async () => {
    const repoRoot = fileURLToPath(new URL('../../../../', import.meta.url));
    const loaded = await loadPlaywright(repoRoot);
    expect(typeof loaded.chromium.launch).toBe('function');
  });
});
