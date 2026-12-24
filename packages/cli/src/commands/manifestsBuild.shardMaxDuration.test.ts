// `manifests build --shard-max-duration`: the shared bounds rule, before any request, and the
// optional `shard_plan.shard_max_duration` key (absent by default leaves the bytes unchanged).
import { readFile, stat } from 'node:fs/promises';

import { describe, expect, it } from 'vitest';

import { jsonResponse, member, page, stubFetch, useBuildSpec } from './manifestsBuild.testing.js';

const planFetch = (): typeof fetch =>
  stubFetch(() => jsonResponse(200, page([member(1)]))).fetchImpl;

describe('manifests build shard time limit', () => {
  const { setup, run } = useBuildSpec('evidgate-build-limit-');

  it('ManifestsBuild_ShardMaxDuration_EmitsSecondsAndOmitsByDefault', async () => {
    const plain = await setup();
    const plainOut = await run(plain, planFetch());
    expect(plainOut.code).toBe(0);
    const plainText = await readFile(plain.out, 'utf8');
    const plainJson = JSON.parse(plainText) as { shard_plan: Record<string, unknown> };
    expect(Object.keys(plainJson.shard_plan)).toEqual(['shards']);
    expect(plainText).not.toContain('shard_max_duration');

    const limited = await setup();
    const limitedOut = await run(limited, planFetch(), [
      ...limited.args,
      '--shard-max-duration',
      '30m',
    ]);
    expect(limitedOut.code).toBe(0);
    const text = await readFile(limited.out, 'utf8');
    const json = JSON.parse(text) as {
      shard_plan: { shard_max_duration: number; shards: unknown[] };
    };
    expect(json.shard_plan.shard_max_duration).toBe(1800);
    expect(Object.keys(json.shard_plan)).toEqual(['shards', 'shard_max_duration']);
    expect(text).not.toBe(plainText);
  });

  it('ManifestsBuild_ShardMaxDurationOutOfBounds_RefusesBeforeAnyFetch', async () => {
    for (const raw of ['59', '86401', '2h1m', '1.5h']) {
      const fixture = await setup();
      const withFlag = stubFetch(() => {
        throw new Error('fetch must not be called');
      });
      const bad = await run(fixture, withFlag.fetchImpl, [
        ...fixture.args,
        '--shard-max-duration',
        raw,
      ]);
      expect(bad.code).toBe(3);
      expect(bad.stderr.join('')).toContain('evidgate: error shard_max_duration_invalid:');
      expect(bad.stdout).toEqual([]);
      expect(withFlag.calls).toHaveLength(0);
      await expect(stat(fixture.out)).rejects.toMatchObject({ code: 'ENOENT' });
    }
  });
});
