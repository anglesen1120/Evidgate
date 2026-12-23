// Finds what `npx playwright test` would use from the developer's directory: the config, the
// runner installed next to it and the Evidgate reporter. Every miss refuses before a request.
import { execFile } from 'node:child_process';
import { constants } from 'node:fs';
import { access, readFile, realpath, stat } from 'node:fs/promises';
import { createRequire } from 'node:module';
import { dirname, join, resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
import { promisify } from 'node:util';

import { CliError } from '../errors.js';

const execFileAsync = promisify(execFile);
const engineCheckMs = 60_000;
/** Exit code of `engineCheck` when the reporter rejects the version; its reason is on stdout. */
const unsupportedExit = 3;
const engineCheck = `
const [url, version] = process.argv.slice(1);
const reporter = await import(url);
if (typeof reporter.assertSupportedEngine !== 'function') process.exit(1);
try {
  reporter.assertSupportedEngine(version);
} catch (error) {
  process.stdout.write(error instanceof Error ? error.message : '');
  process.exitCode = ${String(unsupportedExit)};
}
`;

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

async function isReadableFile(path: string): Promise<boolean> {
  try {
    await access(path, constants.R_OK);
    return (await stat(path)).isFile();
  } catch {
    return false;
  }
}

async function findConfig(cwd: string, flag: string | undefined): Promise<string> {
  const target = resolve(cwd, flag ?? '.');
  if (flag !== undefined && (await isReadableFile(target))) return await realpath(target);
  for (const name of configNames) {
    const candidate = join(target, name);
    if (await isReadableFile(candidate)) return await realpath(candidate);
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

/**
 * The installed reporter owns the supported Playwright range. It is the project's code, so it is
 * asked in a process of its own that has the test environment and no credential.
 */
async function assertEngine(
  reporterPath: string,
  version: string,
  env: Readonly<Record<string, string>>,
): Promise<void> {
  const reporter = pathToFileURL(reporterPath).href;
  try {
    await execFileAsync(
      process.execPath,
      ['--input-type=module', '--eval', engineCheck, reporter, version],
      { env, timeout: engineCheckMs },
    );
  } catch (error) {
    const failed: Record<string, unknown> = error instanceof Error ? { ...error } : {};
    const { code, stdout } = failed;
    if (code === unsupportedExit && typeof stdout === 'string') {
      throw missing(stdout, 'upgrade @playwright/test');
    }
    throw missing('the installed Playwright or reporter package is unusable', 'reinstall both');
  }
}

export async function locatePlaywright(
  cwd: string,
  configFlag: string | undefined,
  env: Readonly<Record<string, string>>,
): Promise<PlaywrightInstall> {
  const configPath = await findConfig(cwd, configFlag);
  const require = createRequire(configPath);
  let cliPath: string;
  let version: string | undefined;
  try {
    const manifestPath = require.resolve('@playwright/test/package.json');
    version = readVersion(JSON.parse(await readFile(manifestPath, 'utf8')));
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
  if (version === undefined) {
    throw missing('the installed Playwright package is unusable', 'reinstall it');
  }
  await assertEngine(reporterPath, version, env);
  return { configPath, cliPath, reporterPath };
}
