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
const pin = {
  script_id: '33333333-3333-4333-8333-333333333333',
  content_hash: `sha256:${'12'.repeat(32)}`,
};
const delivered: RunPointer = { ...created, origin: 'local', pins: [pin] };

function pins(count: number): readonly { script_id: string; content_hash: string }[] {
  return Array.from({ length: count }, (_, index) => ({
    script_id: `33333333-3333-4333-8333-${String(index + 1).padStart(12, '0')}`,
    content_hash: pin.content_hash,
  }));
}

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

  it('WritePointer_OriginAndPins_RoundTrip', async () => {
    await writePointer(directory, delivered);

    expect(await readPointer(directory)).toEqual(delivered);
  });

  it('WritePointer_TwoHundredPins_RoundTripInsideThePointerCap', async () => {
    const full: RunPointer = { ...created, origin: 'local', pins: pins(200) };
    await writePointer(directory, full);

    expect(await readPointer(directory)).toEqual(full);
  });

  it('ReadPointer_RecordWithoutDeliveryMembers_ParsesAsAnOlderCliPointer', async () => {
    await writeFile(file(), JSON.stringify(created));

    const read = await readPointer(directory);

    expect(read).toEqual(created);
    expect(read).not.toHaveProperty('origin');
    expect(read).not.toHaveProperty('pins');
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
    ['an origin without pins', JSON.stringify({ ...created, origin: 'local' })],
    ['pins without an origin', JSON.stringify({ ...created, pins: [pin] })],
    ['an origin other than local', JSON.stringify({ ...created, origin: 'ci', pins: [pin] })],
    [
      'pins that are not an array',
      JSON.stringify({ ...created, origin: 'local', pins: { a: pin } }),
    ],
    [
      'a pin with an extra member',
      JSON.stringify({ ...created, origin: 'local', pins: [{ ...pin, file: 'x' }] }),
    ],
    [
      'a pin without a content hash',
      JSON.stringify({
        ...created,
        origin: 'local',
        pins: [{ script_id: pin.script_id }],
      }),
    ],
    [
      'a pin with a script id that is not a UUID',
      JSON.stringify({ ...created, origin: 'local', pins: [{ ...pin, script_id: 'script-1' }] }),
    ],
    [
      'a pin with a hash of the wrong form',
      JSON.stringify({
        ...created,
        origin: 'local',
        pins: [{ ...pin, content_hash: 'sha256:zz' }],
      }),
    ],
    [
      'two pins for the same script',
      JSON.stringify({ ...created, origin: 'local', pins: [pin, pin] }),
    ],
    [
      'more pins than the 200 cap',
      JSON.stringify({ ...created, origin: 'local', pins: pins(201) }),
    ],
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
