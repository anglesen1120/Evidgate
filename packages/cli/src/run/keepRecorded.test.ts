import { mkdtemp, rm, stat } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

import { afterEach, beforeEach, describe, expect, it } from 'vitest';

import { resolveConfig } from '../configResolve.js';
import { ProducerSpool, defaultSpoolMaxBytes } from '../spool.js';
import { readStoppedBy, writeStoppedBy } from '../spoolStopMarker.js';
import { makeLine, runId } from '../spool.testing.js';
import { keepRecorded, localProducerId } from './executeRun.js';
import { readRunArgs } from './runArgs.js';

import type { RunJob } from './openRun.js';

function makeJob(root: string, spoolDir: string): RunJob {
  const config = resolveConfig({
    env: {
      EVIDGATE_API_URL: 'http://127.0.0.1:8080',
      EVIDGATE_PROJECT: 'local-project',
      EVIDGATE_SPOOL_DIR: spoolDir,
    },
  });
  const args = readRunArgs(
    {
      'suite-revision': ['aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa'],
      'environment-revision-id': ['bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb'],
    },
    [],
    {},
  );
  return {
    context: {
      config,
      io: { stdout: () => {}, stderr: () => {} },
      env: {},
      values: {},
      positionals: [],
      deps: {},
      maskSecret: () => {},
    },
    args,
    cwd: root,
    spoolDir,
    directory: join(root, 'runs'),
  };
}

describe('keepRecorded', () => {
  let root = '';
  let spoolDir = '';

  beforeEach(async () => {
    root = await mkdtemp(join(tmpdir(), 'evidgate-keep-'));
    spoolDir = join(root, 'spool');
  });

  afterEach(async () => {
    await rm(root, { recursive: true, force: true });
  });

  it('KeepRecorded_MarkerWithOnlyNotes_DropsTheNotesAndKeepsTheMarker', async () => {
    const spool = await ProducerSpool.open({
      spoolDir,
      runId,
      producerId: localProducerId,
      maxBytes: defaultSpoolMaxBytes,
      createIfMissing: true,
    });
    const note = JSON.parse(makeLine(1)) as Record<string, unknown>;
    note['producer_id'] = localProducerId;
    await spool.append([JSON.stringify(note)]);
    await writeStoppedBy({ spoolDir, runId, producerId: localProducerId });
    const chunk = join(spool.directory, '000001.jsonl');
    await expect(stat(chunk)).resolves.toBeDefined();

    expect(await keepRecorded(makeJob(root, spoolDir), runId)).toBe(true);
    await expect(stat(chunk)).rejects.toMatchObject({ code: 'ENOENT' });
    expect(await readStoppedBy(spool.directory)).toBe('shard_timeout');
  });
});
