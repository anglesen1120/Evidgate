// Seed module loading: a valid seed runs, and every unreadable, oversized, malformed or
// throwing seed becomes a code-carrying CliError that never reveals the seed's content.
import { mkdir, mkdtemp, rm, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

import type { Page } from '@playwright/test';
import { afterEach, describe, expect, it } from 'vitest';

import { CliError } from '../errors.js';
import { loadSeed, MAX_SEED_BYTES } from './seed.js';

const directories: string[] = [];
afterEach(async () => {
  while (directories.length > 0) {
    await rm(directories.pop() ?? '', { recursive: true, force: true });
  }
});

async function tempDir(): Promise<string> {
  const directory = await mkdtemp(join(tmpdir(), 'evidgate-seed-'));
  directories.push(directory);
  return directory;
}

async function writeSeed(directory: string, name: string, content: string): Promise<string> {
  const path = join(directory, name);
  await writeFile(path, content);
  return path;
}

// The seed only needs an opaque value passed through; these seeds never touch the page.
const pageStub = {} as Page;

async function expectSeedUnreadable(seedPath: string): Promise<CliError> {
  try {
    await loadSeed(seedPath);
  } catch (error) {
    expect(error).toBeInstanceOf(CliError);
    const cli = error as CliError;
    expect(cli.code).toBe('seed_unreadable');
    return cli;
  }
  throw new Error('expected seed_unreadable');
}

describe('loadSeed', () => {
  it('imports a default async function and runs it with the page', async () => {
    const directory = await tempDir();
    const seed = await loadSeed(
      await writeSeed(
        directory,
        'seed.mjs',
        'export default async function (page) { return page; }\n',
      ),
    );
    await expect(seed(pageStub)).resolves.toBeUndefined();
  });

  it('accepts a seed of exactly 256 KiB and refuses one byte more', async () => {
    const directory = await tempDir();
    const prefix = 'export default async function () {}\n// ';
    const exact = prefix + 'x'.repeat(MAX_SEED_BYTES - prefix.length);
    expect(Buffer.byteLength(exact, 'utf8')).toBe(MAX_SEED_BYTES);
    const accepted = await loadSeed(await writeSeed(directory, 'exact.mjs', exact));
    await expect(accepted(pageStub)).resolves.toBeUndefined();
    const tooBig = await expectSeedUnreadable(await writeSeed(directory, 'big.mjs', `${exact}x`));
    expect(tooBig.message).toContain('256 KiB');
  });

  it('refuses a missing file and a directory', async () => {
    const directory = await tempDir();
    await expectSeedUnreadable(join(directory, 'missing.mjs'));
    const nested = join(directory, 'folder');
    await mkdir(nested);
    await expectSeedUnreadable(nested);
  });

  it('refuses an empty file, a module without a default export and a non-function default', async () => {
    const directory = await tempDir();
    await expectSeedUnreadable(await writeSeed(directory, 'empty.mjs', ''));
    await expectSeedUnreadable(
      await writeSeed(directory, 'named.mjs', 'export async function seed() {}\n'),
    );
    await expectSeedUnreadable(
      await writeSeed(directory, 'value.mjs', "export default 'not a function';\n"),
    );
  });

  it('refuses a module that cannot be imported without echoing its source', async () => {
    const directory = await tempDir();
    const error = await expectSeedUnreadable(
      await writeSeed(
        directory,
        'broken.mjs',
        'export default async function () { const = SECRET_VALUE;\n',
      ),
    );
    expect(error.message).not.toContain('SECRET_VALUE');
    expect(error.hint ?? '').not.toContain('SECRET_VALUE');
  });

  it('reports a throwing seed as exploration_failed without its message or content', async () => {
    const directory = await tempDir();
    const seed = await loadSeed(
      await writeSeed(
        directory,
        'throws.mjs',
        "export default async function () { throw new Error('TOP_SECRET_SEED_VALUE'); }\n",
      ),
    );
    try {
      await seed(pageStub);
      throw new Error('expected the seed run to reject');
    } catch (error) {
      expect(error).toBeInstanceOf(CliError);
      const cli = error as CliError;
      expect(cli.code).toBe('exploration_failed');
      expect(cli.message).not.toContain('TOP_SECRET_SEED_VALUE');
      expect(JSON.stringify(cli)).not.toContain('TOP_SECRET_SEED_VALUE');
    }
  });
});
