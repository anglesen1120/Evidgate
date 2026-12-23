import {
  lstat,
  mkdir,
  mkdtemp,
  readFile,
  realpath,
  rm,
  symlink,
  writeFile,
} from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

import { afterEach, beforeEach, describe, expect, it } from 'vitest';

import { CliError } from '../errors.js';

import { writeGeneratedScript } from './writeScript.js';

const scriptId = '713233ce-1ddb-82e0-a9ec-1ddd1af577f2';

describe('writeGeneratedScript', () => {
  let root: string;

  beforeEach(async () => {
    root = await mkdtemp(join(tmpdir(), 'evidgate-write-script-'));
  });

  afterEach(async () => {
    await rm(root, { recursive: true, force: true });
  });

  it('writes <script_id>.spec.ts inside the real output directory', async () => {
    const out = join(root, 'out');
    await mkdir(out);
    const file = await writeGeneratedScript(out, scriptId, 'script;\n');
    expect(file).toBe(join(await realpath(out), `${scriptId}.spec.ts`));
    expect(await readFile(file, 'utf8')).toBe('script;\n');
    expect((await lstat(file)).isSymbolicLink()).toBe(false);
  });

  it('replaces a symlink at the target instead of writing through it', async () => {
    const out = join(root, 'out');
    await mkdir(out);
    const victim = join(root, 'victim.txt');
    await writeFile(victim, 'untouched');
    await symlink(victim, join(out, `${scriptId}.spec.ts`));
    const file = await writeGeneratedScript(out, scriptId, 'script;\n');
    expect(await readFile(file, 'utf8')).toBe('script;\n');
    expect((await lstat(file)).isSymbolicLink()).toBe(false);
    expect(await readFile(victim, 'utf8')).toBe('untouched');
  });

  it('resolves a symlinked --out directory to its real path', async () => {
    const real = join(root, 'real');
    await mkdir(real);
    const link = join(root, 'link');
    await symlink(real, link);
    const file = await writeGeneratedScript(link, scriptId, 'script;\n');
    expect(file).toBe(join(await realpath(real), `${scriptId}.spec.ts`));
  });

  it('refuses a missing directory, a non-uuid id and a directory at the target name', async () => {
    await expect(writeGeneratedScript(join(root, 'missing'), scriptId, 'x')).rejects.toMatchObject({
      code: 'write_failed',
    });
    await expect(writeGeneratedScript(root, '../evil', 'x')).rejects.toBeInstanceOf(CliError);
    const out = join(root, 'out');
    await mkdir(join(out, `${scriptId}.spec.ts`), { recursive: true });
    await expect(writeGeneratedScript(out, scriptId, 'x')).rejects.toMatchObject({
      code: 'write_failed',
    });
  });
});
