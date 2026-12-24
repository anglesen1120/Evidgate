// `runs exec --manifest` checks the shard by position in `shard_plan.shards`; a manifest's
// own `shard_id` may be any id because the server's producer is positional.
import { readFile, writeFile } from 'node:fs/promises';
import { join } from 'node:path';

import { describe, expect, it } from 'vitest';

import {
  jsonResponse,
  member,
  page,
  stubFetch,
  useBuildSpec,
} from '../commands/manifestsBuild.testing.js';

import { readExecManifestLimit } from './execManifest.js';

describe('readExecManifestLimit', () => {
  const { setup, run } = useBuildSpec('evidgate-exec-manifest-');

  it('ReadExecManifestLimit_UsesShardPositionNotItsShardId', async () => {
    const fixture = await setup();
    const plan = stubFetch(() => jsonResponse(200, page([member(1)]))).fetchImpl;
    const built = await run(fixture, plan, [...fixture.args, '--shard-max-duration', '60']);
    expect(built.code).toBe(0);
    const document = JSON.parse(await readFile(fixture.out, 'utf8')) as {
      shard_plan: { shards: { shard_id: string }[] };
    };
    const first = document.shard_plan.shards[0];
    expect(first).toBeDefined();
    if (first === undefined) return;
    first.shard_id = 'alpha-1';
    const path = join(fixture.root, 'custom-id.json');
    await writeFile(path, JSON.stringify(document));

    expect(await readExecManifestLimit(path, 1)).toEqual({ limitSeconds: 60 });
    await expect(readExecManifestLimit(path, 2)).rejects.toMatchObject({
      code: 'manifest_shard_missing',
    });
    await expect(readExecManifestLimit(path, 0)).rejects.toMatchObject({
      code: 'manifest_shard_missing',
    });
  });
});
