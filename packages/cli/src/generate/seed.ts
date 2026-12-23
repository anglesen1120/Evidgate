// The customer's local `--seed` module: read within a hard size bound, imported from disk
// and checked for a default async function before a browser starts. Nothing from the file
// (path contents, source, thrown message) ever enters an error message.
import { pathToFileURL } from 'node:url';
import type { Page } from '@playwright/test';

import { readFileBounded } from '../boundedFile.js';
import { CliError } from '../errors.js';

/** Upper bound for a seed module; over this the file is refused before it is read. */
export const MAX_SEED_BYTES = 256 * 1024;

export type SeedFunction = (page: Page) => Promise<void>;

function seedUnreadable(message: string): CliError {
  return new CliError(message, {
    code: 'seed_unreadable',
    hint: 'pass --seed with a readable local module (<= 256 KiB) whose default export is an async function taking the Playwright page',
  });
}

/**
 * Reads and imports `seedPath`, returning its default-export function. Any unreadable,
 * oversized, malformed or non-function export is `seed_unreadable`; messages carry no path
 * text, source or module error detail.
 */
export async function loadSeed(seedPath: string): Promise<SeedFunction> {
  const read = await readFileBounded(seedPath, MAX_SEED_BYTES);
  if (!read.ok) {
    const message =
      read.failure.kind === 'too_large'
        ? 'the seed file is larger than 256 KiB'
        : read.failure.kind === 'not_regular_file'
          ? 'the seed path is not a regular file'
          : read.failure.kind === 'empty'
            ? 'the seed file is empty'
            : 'the seed file cannot be read';
    throw seedUnreadable(message);
  }
  // A query keyed by the descriptor identity keeps a rewritten seed from hitting the ESM
  // module cache within one process.
  const url = `${pathToFileURL(seedPath).href}?dev=${read.dev}&ino=${read.ino}`;
  // Dynamic import of a runtime-selected local file: the specifier is the customer's
  // seed path, so a static import cannot name it.
  let module: unknown;
  try {
    module = await import(url);
  } catch {
    throw seedUnreadable('the seed module could not be imported');
  }
  let exported: unknown;
  if (typeof module === 'object' && module !== null && 'default' in module) {
    exported = module.default;
  }
  if (typeof exported !== 'function') {
    throw seedUnreadable('the seed module has no default exported function');
  }
  // The default export was just checked to be a function; the caller invokes it with
  // the guarded page and it may be sync or async.
  const run: (target: Page) => unknown = exported as (target: Page) => unknown;
  return async (page: Page) => {
    try {
      await run(page);
    } catch (error) {
      if (error instanceof CliError) {
        throw error;
      }
      // The thrown value is the seed's own data; only the fact of failure is reported.
      throw new CliError('the seed script did not complete', { code: 'exploration_failed' });
    }
  };
}
