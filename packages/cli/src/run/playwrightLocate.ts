// Finds what `npx playwright test` would use from the developer's directory: the config, the
// runner installed next to it and the Evidgate reporter. Every miss refuses before a request.
import { realpath, stat } from 'node:fs/promises';
import { createRequire } from 'node:module';
import { dirname, join, resolve } from 'node:path';
import { pathToFileURL } from 'node:url';

import { CliError } from '../errors.js';

const configNames = ['ts', 'js', 'mts', 'mjs', 'cts', 'cjs'].map(
  (extension) => `playwright.config.${extension}`,
);

export interface PlaywrightInstall {
  readonly configPath: string;
  /** The runner's command-line entry, run with this Node binary. */
  readonly cliPath: string;
  /** The Evidgate reporter the developer installed. */
  readonly reporterPath: string;
}

async function isFile(path: string): Promise<boolean> {
  return stat(path).then(
    (entry) => entry.isFile(),
    () => false,
  );
}

async function findConfig(cwd: string, flag: string | undefined): Promise<string> {
  const target = resolve(cwd, flag ?? '.');
  if (flag !== undefined && (await isFile(target))) return await realpath(target);
  for (const name of configNames) {
    const candidate = join(target, name);
    if (await isFile(candidate)) return await realpath(candidate);
  }
  throw new CliError(
    flag === undefined
      ? 'no Playwright config in the current directory'
      : `no Playwright config at '${flag}'`,
    { code: 'config_missing', hint: 'run it next to playwright.config.ts or pass --config' },
  );
}

function missing(message: string, hint: string): CliError {
  return new CliError(message, { code: 'playwright_missing', hint });
}

function readVersion(manifest: unknown): string | undefined {
  if (typeof manifest !== 'object' || manifest === null || !('version' in manifest)) {
    return undefined;
  }
  return typeof manifest.version === 'string' ? manifest.version : undefined;
}

type EngineCheck = (version: string) => void;

function hasEngineCheck(module: unknown): module is { assertSupportedEngine: EngineCheck } {
  return (
    typeof module === 'object' &&
    module !== null &&
    'assertSupportedEngine' in module &&
    typeof module.assertSupportedEngine === 'function'
  );
}

export async function locatePlaywright(
  cwd: string,
  configFlag: string | undefined,
): Promise<PlaywrightInstall> {
  const configPath = await findConfig(cwd, configFlag);
  const require = createRequire(configPath);
  let cliPath: string;
  let version: string | undefined;
  try {
    const manifestPath = require.resolve('@playwright/test/package.json');
    version = readVersion(require(manifestPath));
    cliPath = join(dirname(manifestPath), 'cli.js');
  } catch {
    throw missing(
      '@playwright/test is not installed next to the Playwright config',
      'npm install --save-dev @playwright/test',
    );
  }
  let reporterPath: string;
  try {
    reporterPath = require.resolve('@evidgate/playwright-reporter');
  } catch {
    throw missing(
      '@evidgate/playwright-reporter is not installed next to the Playwright config',
      'npm install --save-dev @evidgate/playwright-reporter',
    );
  }
  // Imported at runtime because it is the developer's installed copy. It owns the supported
  // Playwright range, so asking it here refuses before anything is created.
  const reporter: unknown = await import(pathToFileURL(reporterPath).href);
  if (version === undefined || !hasEngineCheck(reporter)) {
    throw missing('the installed Playwright or reporter package is unusable', 'reinstall both');
  }
  try {
    reporter.assertSupportedEngine(version);
  } catch (error) {
    throw missing(
      error instanceof Error ? error.message : 'the installed Playwright is not supported',
      'upgrade @playwright/test',
    );
  }
  return { configPath, cliPath, reporterPath };
}
