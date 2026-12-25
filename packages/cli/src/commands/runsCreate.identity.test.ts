// `evidgate runs create --commit` and `--component`: the body and derived key they produce,
// the unchanged bytes without them, and the refusals raised before any token work
// (contracts/cli.md §9 "Build identity" and "Derived key"). The key literals are SHA-256
// values of the documented pre-image, written out so a change of derivation is visible.
import { describe, expect, it } from 'vitest';

import {
  apiCalls,
  capture,
  createArgv,
  created,
  invoke,
  manifestId,
  stubDevFetch,
  stubFetch,
  useRunsCreateSpec,
} from './runsCreate.testing.js';

const commit = '1'.repeat(40);
const otherCommit = '2'.repeat(40);
const apiDigest = `sha256:${'c'.repeat(64)}`;
const webDigest = `sha256:${'d'.repeat(64)}`;
/** A marker no usage message may repeat; lowercase so only the tested rule can refuse it. */
const marker = 'zzmarker';

const { devEnv, ingestEnv } = useRunsCreateSpec();

/** Runs one accepted create and returns the raw body and the `Idempotency-Key` it sent. */
async function send(flags: ReadonlyArray<string>) {
  const stub = stubDevFetch(() => created());
  const out = capture();
  const code = await invoke(createArgv(flags), await devEnv(), out, stub.fetchImpl);
  expect(out.stderr.join('')).toBe('');
  expect(code).toBe(0);
  const [call] = apiCalls(stub);
  return {
    body: call?.body.toString('utf8'),
    key: call?.request.headers.get('idempotency-key'),
  };
}

/** Asserts `flags` exit 3 `usage` with no request at all, and returns the stderr text. */
async function refused(flags: ReadonlyArray<string>): Promise<string> {
  const stub = stubFetch(() => created());
  const out = capture();
  const code = await invoke(createArgv(flags), await ingestEnv(), out, stub.fetchImpl);
  const text = out.stderr.join('');
  expect(code, text).toBe(3);
  expect(text).toContain('evidgate: error usage: ');
  expect(out.stdout.join('')).toBe('');
  expect(stub.calls).toHaveLength(0);
  return text;
}

/** `--component` flags for names of the given lengths, every one distinct. */
function componentFlags(lengths: ReadonlyArray<number>): string[] {
  return lengths.flatMap((length, index) => {
    const name = `c${String(index).padStart(3, '0')}`.slice(0, length).padEnd(length, 'x');
    return ['--component', `${name}=${apiDigest}`];
  });
}

/** 59 names whose `components` JSON is exactly 8192 bytes. */
const atByteCap = [...Array<number>(56).fill(64), 20, 22, 22];

describe('runs create without build identity', () => {
  it('sends the same body bytes and derived key as before the flags existed', async () => {
    await expect(send([])).resolves.toEqual({
      body: `{"manifest_id":"${manifestId}"}`,
      key: 'b61b591c20ab31e792bac21d5b9e0eef3399a08a48ec5875c6e6e879bd8c3a4a',
    });
    await expect(send(['--release', 'rel-1', '--ci-ref', 'refs/heads/main'])).resolves.toEqual({
      body: `{"manifest_id":"${manifestId}","release":"rel-1","ref":{"kind":"branch","name":"main"}}`,
      key: 'a5e140fc080af3e16d95a980b18c0b3bea713926503f5beb66d2a88ed7108ec1',
    });
  });
});

describe('runs create with build identity', () => {
  it('merges head_sha into --ci-ref, sends components by name and keys on both', async () => {
    const sent = await send([
      ...['--ci-ref', 'refs/heads/main', '--commit', commit],
      ...['--component', `web=${webDigest}`, '--component', `api=${apiDigest}`],
    ]);
    expect(sent).toEqual({
      body:
        `{"manifest_id":"${manifestId}",` +
        `"ref":{"kind":"branch","name":"main","head_sha":"${commit}"},` +
        `"components":{"api":"${apiDigest}","web":"${webDigest}"}}`,
      key: '84419a17f539003c30c0320112e2346e11f7742341f9d7c8c4a2263ed9be6855',
    });
  });

  it('sends head_sha as the only ref member without --ci-ref', async () => {
    await expect(send(['--commit', commit])).resolves.toEqual({
      body: `{"manifest_id":"${manifestId}","ref":{"head_sha":"${commit}"}}`,
      key: 'fe3555d6923dbcd5dd657a91ab6851decfb3dda69fb18c9493ee2262c76c7a51',
    });
    const sha256 = await send(['--commit', 'e'.repeat(64)]);
    expect(sha256.body).toContain(`"head_sha":"${'e'.repeat(64)}"`);
  });

  it('gives neither body nor key a dependence on flag order, integer-like names too', async () => {
    const flag = (name: string) => ['--component', `${name}=${apiDigest}`];
    const first = await send([...flag('2'), ...flag('a'), ...flag('10')]);
    const second = await send([...flag('10'), ...flag('2'), ...flag('a')]);
    expect(second).toEqual(first);
    // Integer-like names serialise first and numerically, whatever order they were given in.
    expect(first.body).toBe(
      `{"manifest_id":"${manifestId}",` +
        `"components":{"2":"${apiDigest}","10":"${apiDigest}","a":"${apiDigest}"}}`,
    );
  });

  it('never shares a key between two commits or two digests', async () => {
    const sent = [
      await send(['--commit', commit]),
      await send(['--commit', otherCommit]),
      await send(['--component', `api=${apiDigest}`]),
      await send(['--component', `api=${webDigest}`]),
      await send(['--commit', commit, '--component', `api=${apiDigest}`]),
    ];
    expect(new Set(sent.map(({ key }) => key)).size).toBe(sent.length);
  });

  it('accepts 100 components and a components object of exactly 8192 bytes', async () => {
    const hundred = await send(componentFlags(Array<number>(100).fill(4)));
    const all = JSON.parse(hundred.body ?? '') as { components: Record<string, string> };
    expect(Object.keys(all.components)).toHaveLength(100);
    const full = await send(componentFlags(atByteCap));
    const { components } = JSON.parse(full.body ?? '') as { components: Record<string, string> };
    expect(Buffer.byteLength(JSON.stringify(components), 'utf8')).toBe(8192);
  });
});

describe('runs create build identity refusals', () => {
  it.each([
    ['short sha', 'abc1234'],
    ['upper case sha', 'A'.repeat(40)],
    ['41 hex', 'a'.repeat(41)],
    ['not hex', marker],
  ])('refuses a --commit that is a %s without echoing it', async (_label, value) => {
    const text = await refused(['--commit', value]);
    expect(text).toContain('--commit must be 40 or 64 lowercase hex characters');
    expect(text).not.toContain(value);
  });

  it('refuses a repeated --commit', async () => {
    const text = await refused(['--commit', commit, '--commit', otherCommit]);
    expect(text).toContain('--commit may be given only once');
    expect(text).not.toContain(otherCommit);
  });

  it.each([
    ['digest without sha256:', `api=${'c'.repeat(64)}`],
    ['short digest', `api=sha256:${marker}`],
    ['upper case digest', `api=sha256:${'C'.repeat(64)}`],
    ['missing =', marker],
    ['upper case name', `Zzmarker=${apiDigest}`],
    ['name starting with a dash', `-${marker}=${apiDigest}`],
    ['empty name', `=${apiDigest}`],
    ['65 character name', `${'z'.repeat(65)}=${apiDigest}`],
  ])('refuses a --component with a %s without echoing it', async (_label, value) => {
    const text = await refused([`--component=${value}`]);
    expect(text).toContain('--component');
    expect(text).not.toContain(value);
  });

  it('refuses a repeated component name', async () => {
    const flags = ['--component', `${marker}=${apiDigest}`];
    const text = await refused([...flags, '--component', `${marker}=${webDigest}`]);
    expect(text).toContain('--component names must be distinct');
    expect(text).not.toContain(marker);
  });

  it('refuses 101 components', async () => {
    const text = await refused(componentFlags(Array<number>(101).fill(4)));
    expect(text).toContain('--component may be given at most 100 times');
  });

  it('refuses a components object of 8193 bytes', async () => {
    const text = await refused(componentFlags([...atByteCap.slice(0, -1), 23]));
    expect(text).toContain('may not exceed 8192 bytes of JSON');
  });
});
