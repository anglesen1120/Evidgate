// The request spool is untrusted input: links, special files, oversize and malformed requests are
// skipped with one code-only log, and only this run and shard's well-formed requests are kept.
import { mkdir, symlink, writeFile } from 'node:fs/promises';
import { join } from 'node:path';

import { maxAttachmentRequestBytes } from '@evidgate/cli/shared';
import { describe, expect, it } from 'vitest';

import { PRODUCER_ID, RUN_ID, createWorld } from './collect.testing.js';
import type { CollectWorld } from './collect.testing.js';
import { readRequestSpool } from './requestSpool.js';

function read(world: CollectWorld) {
  return readRequestSpool(
    world.requestsDirectory,
    { runId: RUN_ID, producerId: PRODUCER_ID },
    (event, fields) => world.log.log(event, fields),
  );
}

describe('readRequestSpool', () => {
  it('reads_a_well_formed_request_for_this_run_and_shard', async () => {
    const world = await createWorld();
    const placeholder = await world.request('/workspace/checkout/test-results/trace.zip', {
      kind: 'trace',
    });

    const spool = await read(world);

    expect(spool.requests).toHaveLength(1);
    expect(spool.requests[0]?.request).toMatchObject({
      placeholderId: placeholder,
      runId: RUN_ID,
      producerId: PRODUCER_ID,
      kind: 'trace',
      file: '/workspace/checkout/test-results/trace.zip',
    });
  });

  it('ignores_names_that_are_not_request_files', async () => {
    const world = await createWorld();
    await world.writeRawRequest('notes.txt', 'not a request');
    await world.writeRawRequest('.DS_Store', 'x');

    const spool = await read(world);

    expect(spool.requests).toEqual([]);
    expect(world.log.events()).toEqual([]);
  });

  it('skips_a_malformed_request_file', async () => {
    const world = await createWorld();
    await world.writeRawRequest('broken.json', '{not json');

    const spool = await read(world);

    expect(spool.requests).toEqual([]);
    expect(world.logWithCode('request_invalid')).toEqual([
      expect.objectContaining({
        event: 'attachment_request_skipped',
        code: 'request_invalid',
        name: 'broken.json',
      }),
    ]);
  });

  it('skips_a_request_file_that_is_a_link', async () => {
    const world = await createWorld();
    const target = join(world.root, 'outside.json');
    await writeFile(
      target,
      JSON.stringify({
        protocol: 'evidgate.attachment-request.v1',
        placeholderId: '11111111-1111-4111-8111-111111111111',
        runId: RUN_ID,
        producerId: PRODUCER_ID,
        executionKey: 'a3'.repeat(32),
        attemptNo: 1,
        kind: 'trace',
        mediaType: 'application/zip',
        file: '/workspace/checkout/test-results/trace.zip',
      }),
    );
    await mkdir(world.requestsDirectory, { recursive: true });
    await symlink(target, join(world.requestsDirectory, 'linked.json'));

    const spool = await read(world);

    expect(spool.requests).toEqual([]);
    expect(world.logWithCode('request_link')).toHaveLength(1);
  });

  it('skips_a_request_file_that_is_not_a_regular_file', async () => {
    const world = await createWorld();
    await mkdir(join(world.requestsDirectory, 'directory.json'), { recursive: true });

    const spool = await read(world);

    expect(spool.requests).toEqual([]);
    expect(world.logWithCode('request_not_regular')).toEqual([
      expect.objectContaining({ code: 'request_not_regular', name: 'directory.json' }),
    ]);
  });

  it('skips_a_request_file_over_the_request_cap', async () => {
    const world = await createWorld();
    await world.writeRawRequest('huge.json', 'x'.repeat(maxAttachmentRequestBytes + 1));

    const spool = await read(world);

    expect(spool.requests).toEqual([]);
    expect(world.logWithCode('request_too_large')).toHaveLength(1);
  });

  it('skips_requests_that_name_another_run_or_producer', async () => {
    const world = await createWorld();
    const file = '/workspace/checkout/test-results/trace.zip';
    await world.request(file, { runId: '00000000-0000-4000-8000-00000000eeee' });
    await world.request(file, { producerId: 'shard-2' });

    const spool = await read(world);

    expect(spool.requests).toEqual([]);
    expect(world.logWithCode('request_other_run')).toHaveLength(1);
    expect(world.logWithCode('request_other_producer')).toHaveLength(1);
  });

  it('refuses_a_requests_directory_that_is_a_link', async () => {
    const world = await createWorld();
    const real = join(world.root, 'real-requests');
    await mkdir(real, { recursive: true });
    await writeFile(
      join(real, 'one.json'),
      JSON.stringify({
        protocol: 'evidgate.attachment-request.v1',
        placeholderId: '11111111-1111-4111-8111-111111111111',
        runId: RUN_ID,
        producerId: PRODUCER_ID,
        executionKey: 'a3'.repeat(32),
        attemptNo: 1,
        kind: 'trace',
        mediaType: 'application/zip',
        file: '/workspace/checkout/test-results/trace.zip',
      }),
    );
    await mkdir(world.spoolDirectory, { recursive: true });
    await symlink(real, world.requestsDirectory);

    const spool = await read(world);

    expect(spool.requests).toEqual([]);
    expect(world.logWithCode('requests_directory_refused')).toHaveLength(1);
  });

  it('answers_no_requests_when_the_directory_does_not_exist', async () => {
    const world = await createWorld();

    const spool = await read(world);

    expect(spool.requests).toEqual([]);
    expect(world.log.events()).toEqual([]);
  });
});
