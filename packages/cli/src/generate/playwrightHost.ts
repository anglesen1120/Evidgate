// Loads the customer project's own @playwright/test install. A remote runner downloads
// nothing; an absent or older peer package is refused before any browser process exists.
import { readFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { dirname, join } from 'node:path';
import type * as PlaywrightModule from '@playwright/test';

import { CliError } from '../errors.js';

export type Playwright = typeof PlaywrightModule;

/** The oldest @playwright/test this CLI drives (the declared peer floor). */
export const MIN_PLAYWRIGHT_VERSION = '1.63.0';

/** Compares dotted numeric versions; a prerelease or unparseable version ranks below. */
export function compareVersions(left: string, right: string): number {
  const parse = (value: string): readonly number[] | undefined => {
    const match = /^(\d+)\.(\d+)\.(\d+)$/.exec(value);
    return match === null ? undefined : [Number(match[1]), Number(match[2]), Number(match[3])];
  };
  const a = parse(left);
  const b = parse(right);
  if (a === undefined || b === undefined) {
    return -1;
  }
  for (let index = 0; index < 3; index += 1) {
    const difference = (a[index] ?? 0) - (b[index] ?? 0);
    if (difference !== 0) {
      return difference;
    }
  }
  return 0;
}

interface PackageResolver {
  resolve(specifier: string): string;
}

/** Version of the resolved package; falls back to walking up from its entry point when a
 * package's exports map does not expose `package.json`. */
function readVersion(resolveFromProject: PackageResolver): string | undefined {
  const versionOf = (raw: unknown): string | undefined => {
    if (typeof raw !== 'object' || raw === null || !('version' in raw)) {
      return undefined;
    }
    return typeof raw.version === 'string' ? raw.version : undefined;
  };
  try {
    const manifestPath = resolveFromProject.resolve('@playwright/test/package.json');
    return versionOf(JSON.parse(readFileSync(manifestPath, 'utf8')));
  } catch {
    // Fall through to the entry-point walk below.
  }
  try {
    let directory = dirname(resolveFromProject.resolve('@playwright/test'));
    for (let depth = 0; depth < 6; depth += 1) {
      const raw: unknown = JSON.parse(readFileSync(join(directory, 'package.json'), 'utf8'));
      if (
        typeof raw === 'object' &&
        raw !== null &&
        'name' in raw &&
        raw.name === '@playwright/test'
      ) {
        return versionOf(raw);
      }
      directory = dirname(directory);
    }
  } catch {
    // An unreadable manifest is reported as unavailable by the caller.
  }
  return undefined;
}

/**
 * Resolves `@playwright/test` from the customer project at `cwd` and requires the declared
 * peer floor. Throws `playwright_unavailable` when it is absent, unreadable or too old.
 */
export function loadPlaywright(cwd: string): Promise<Playwright> {
  const resolveFromProject = createRequire(join(cwd, 'package.json'));
  try {
    resolveFromProject.resolve('@playwright/test');
  } catch {
    return Promise.reject(
      new CliError('@playwright/test is not installed in this project', {
        code: 'playwright_unavailable',
        hint: `add @playwright/test@>=${MIN_PLAYWRIGHT_VERSION} as a devDependency and run npx playwright install chromium`,
      }),
    );
  }
  try {
    const version = readVersion(resolveFromProject) ?? '';
    if (compareVersions(version, MIN_PLAYWRIGHT_VERSION) < 0) {
      return Promise.reject(
        new CliError(`@playwright/test ${version} is older than ${MIN_PLAYWRIGHT_VERSION}`, {
          code: 'playwright_unavailable',
          hint: `upgrade @playwright/test to >=${MIN_PLAYWRIGHT_VERSION}`,
        }),
      );
    }
    return Promise.resolve(resolveFromProject('@playwright/test') as Playwright);
  } catch (error) {
    if (error instanceof CliError) {
      return Promise.reject(error);
    }
    return Promise.reject(
      new CliError('@playwright/test could not be loaded from this project', {
        code: 'playwright_unavailable',
        hint: `reinstall @playwright/test@>=${MIN_PLAYWRIGHT_VERSION} in the project`,
      }),
    );
  }
}
