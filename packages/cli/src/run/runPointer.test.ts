import { mkdir, mkdtemp, rm, stat, symlink, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { dirname, join } from 'node:path';

import { afterEach, beforeEach, describe, expect, it } from 'vitest';

import { captureCliErrorAsync } from '../commands/cliSpec.testing.js';
import {
  deletePointer,
  pointerDirectory,
  preparePointerDirectory,
  readPointer,
  writePointer,
} from './runPointer.js';

import type { RunPointer } from './runPointer.js';

const pointer: RunPointer = {
  manifestId: '11111111-1111-4111-8111-111111111111',
  manifestHash: `sha256:${'ab'.repeat(32)}`,
  idempotencyKey: 'cd'.repeat(32),
  selected: 3,
  planned: 7,
  selection: 'ef'.repeat(32),
  disabledKinds: ['video', 'trace'],
};
const created: RunPointer = { ...pointer, runId: '22222222-2222-4222-8222-222222222222' };

describe('run pointer', () => {
  let spool: string;
  let directory: string;

  beforeEach(async () => {
    spool = await mkdtemp(join(tmpdir(), 'evidgate-pointer-'));
    directory = pointerDirectory(spool, 'https://api.example.test', 'shop');
    await preparePointerDirectory(directory);
  });

  afterEach(async () => {
    await rm(spool, { recursive: true, force: true });
  });

  const file = (): string => join(directory, 'pointer.json');

  it('ReadPointer_NothingWritten_ReturnsUndefined', async () => {
    expect(await readPointer(directory)).toBeUndefined();
  });

  it.each([
    ['before the create request is answered', pointer],
    ['after it', created],
  ])('WritePointer_Pointer_%s_RoundTripsOwnerOnly', async (_when, value) => {
    await writePointer(directory, value);

    expect(await readPointer(directory)).toEqual(value);
    expect((await stat(file())).mode & 0o777).toBe(0o600);
    expect((await stat(directory)).mode & 0o777).toBe(0o700);
  });

  it('WritePointer_SecondWrite_ReplacesTheFirst', async () => {
    await writePointer(directory, pointer);
    await writePointer(directory, created);

    expect(await readPointer(directory)).toEqual(created);
  });

  it('DeletePointer_AfterWrite_ReadsAsNoRunAndTolerantOfAMissingFile', async () => {
    await writePointer(directory, created);

    await deletePointer(directory);
    await deletePointer(directory);

    expect(await readPointer(directory)).toBeUndefined();
  });

  const damaged: ReadonlyArray<readonly [string, string]> = [
    ['not JSON', '{"manifestId":'],
    ['a JSON array', '[]'],
    ['null', 'null'],
    ['a number', '7'],
    ['an empty object', '{}'],
    ['a manifest id that is not a UUID', JSON.stringify({ ...created, manifestId: 'm-1' })],
    [
      'a manifest hash without the prefix',
      JSON.stringify({ ...created, manifestHash: 'ab'.repeat(32) }),
    ],
    [
      'an idempotency key of the wrong length',
      JSON.stringify({ ...created, idempotencyKey: 'cd' }),
    ],
    ['a selected count that is text', JSON.stringify({ ...created, selected: '3' })],
    ['no planned count', JSON.stringify({ ...created, planned: undefined })],
    ['no selection digest', JSON.stringify({ ...created, selection: undefined })],
    ['no disabled kinds', JSON.stringify({ ...created, disabledKinds: undefined })],
    [
      'a disabled kind that is not text',
      JSON.stringify({ ...created, disabledKinds: ['video', 4] }),
    ],
    ['a run id that is not a UUID', JSON.stringify({ ...created, runId: 'run-9' })],
    ['a run id that is a number', JSON.stringify({ ...created, runId: 9 })],
    ['more than 64 KiB', JSON.stringify({ ...created, padding: 'x'.repeat(65 * 1024) })],
  ];

  it.each(damaged)('ReadPointer_Damaged_%s_RefusesWithRunMismatch', async (_what, text) => {
    await writeFile(file(), text);

    const error = await captureCliErrorAsync(() => readPointer(directory));

    expect(error.code).toBe('run_mismatch');
    expect(error.hint).toContain('pointer.json');
  });

  it('ReadPointer_PointerThatIsASymlink_RefusesWithRunMismatch', async () => {
    const target = join(spool, 'real.json');
    await writeFile(target, JSON.stringify(created));
    await symlink(target, file());

    const error = await captureCliErrorAsync(() => readPointer(directory));

    expect(error.code).toBe('run_mismatch');
  });

  it('PreparePointerDirectory_DirectoryReplacedByASymlink_Refuses', async () => {
    const elsewhere = join(spool, 'elsewhere');
    await mkdir(elsewhere);
    await rm(directory, { recursive: true });
    await symlink(elsewhere, directory);

    const error = await captureCliErrorAsync(() => preparePointerDirectory(directory));

    expect(error.code).toBe('spool_unsafe_path');
  });

  it('PointerDirectory_SameServerAndProject_IsStableInsideTheSpool', () => {
    const again = pointerDirectory(spool, 'https://api.example.test', 'shop');

    expect(again).toBe(directory);
    expect(dirname(again)).toBe(spool);
  });

  it.each([
    ['another server', 'https://other.example.test', 'shop'],
    ['another project', 'https://api.example.test', 'Shop'],
    ['a shifted boundary', 'https://api.example.test/s', 'hop'],
  ])('PointerDirectory_%s_IsAnotherDirectory', async (_what, apiUrl, project) => {
    const other = pointerDirectory(spool, apiUrl, project);
    await preparePointerDirectory(other);
    await writePointer(directory, created);

    expect(other).not.toBe(directory);
    expect(await readPointer(other)).toBeUndefined();
  });

  it('PointerDirectory_ProjectWithPathCharacters_StaysInsideTheSpool', () => {
    const escaping = pointerDirectory(spool, 'https://api.example.test', '../../etc');

    expect(dirname(escaping)).toBe(spool);
  });
});
