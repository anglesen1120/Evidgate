// The agent's reader of the job's (untrusted) spool: only the claim's own producer directory,
// only regular owned files with a terminated final line, and a corrupt line or gap refused
// before anything is sent.
import { execFileSync } from 'node:child_process';
import { randomUUID } from 'node:crypto';
import { chmod, mkdir, rm, symlink, writeFile } from 'node:fs/promises';
import { join } from 'node:path';

import { defaultSpoolMaxBytes, ProducerSpool } from '@evidgate/cli/shared';
import { describe, expect, it } from 'vitest';

import { useScratchDirectory } from '../scratchDirectory.testing.js';
import { maxSpoolEntries, readJobSpool, type SpoolVerdict } from './spoolReader.js';

const scratch = useScratchDirectory();
const runId = 'run-s809';
const producerId = 'shard-1';

function eventLine(sequence: number, producer = producerId): string {
  return JSON.stringify({
    schema_version: 1,
    event_id: randomUUID(),
    producer_id: producer,
    sequence,
    execution_key: 'a'.repeat(64),
    attempt_no: 1,
    type: 'run.log',
    occurred_at: '2031-06-01T12:00:00.000Z',
    ext: { schema: 'evidgate.ext.v1' },
  });
}

async function seed(
  spool: string,
  producer: string,
  lines: readonly string[],
  seedRun = runId,
): Promise<string> {
  const handle = await ProducerSpool.open({
    spoolDir: spool,
    runId: seedRun,
    producerId: producer,
    maxBytes: defaultSpoolMaxBytes,
    createIfMissing: true,
  });
  await handle.append(lines);
  return join(spool, seedRun, producer);
}

async function linesOf(verdict: SpoolVerdict): Promise<string[]> {
  if (verdict.kind !== 'events') {
    return [];
  }
  const lines: string[] = [];
  for await (const event of verdict.events) {
    lines.push(event.line);
  }
  return lines;
}

function freshSpool(): string {
  return join(scratch.path(), `spool-${randomUUID()}`);
}

describe('readJobSpool', () => {
  it('readJobSpool_ValidChunks_ReturnsEveryLineInOrder', async () => {
    const spool = freshSpool();
    const lines = [eventLine(1), eventLine(2), eventLine(3)];
    await seed(spool, producerId, lines);
    const verdict = await readJobSpool({
      spoolDirectory: spool,
      runId,
      producerId,
    });
    expect(await linesOf(verdict)).toEqual(lines);
  });

  it('readJobSpool_MissingProducerDirectory_ReportsEmpty', async () => {
    const verdict = await readJobSpool({
      spoolDirectory: freshSpool(),
      runId,
      producerId,
    });
    expect(verdict).toEqual({ kind: 'empty' });
  });

  it('readJobSpool_OtherProducerDirectory_ReadsOnlyTheClaimProducer', async () => {
    const spool = freshSpool();
    const mine = [eventLine(1)];
    await seed(spool, producerId, mine);
    await seed(spool, 'other-producer', [eventLine(1, 'other-producer')]);
    const verdict = await readJobSpool({
      spoolDirectory: spool,
      runId,
      producerId,
    });
    expect(await linesOf(verdict)).toEqual(mine);
  });

  it('readJobSpool_ChunkReplacedByLink_ReportsBroken', async () => {
    const spool = freshSpool();
    const line = eventLine(1);
    const directory = await seed(spool, producerId, [line]);
    const chunk = join(directory, '000001.jsonl');
    const target = join(scratch.path(), `target-${randomUUID()}.jsonl`);
    await writeFile(target, `${line}\n`, { mode: 0o600 });
    await rm(chunk);
    await symlink(target, chunk);
    const verdict = await readJobSpool({ spoolDirectory: spool, runId, producerId });
    expect(verdict).toEqual({ kind: 'broken', reason: 'spool_unsafe_file' });
  });

  it('readJobSpool_RunDirectoryIsLink_ReportsBroken', async () => {
    const spool = freshSpool();
    const elsewhere = freshSpool();
    await seed(elsewhere, producerId, [eventLine(1)]);
    await mkdir(spool, { recursive: true, mode: 0o700 });
    await symlink(join(elsewhere, runId), join(spool, runId));
    const verdict = await readJobSpool({ spoolDirectory: spool, runId, producerId });
    expect(verdict).toEqual({ kind: 'broken', reason: 'spool_unsafe_path' });
  });

  it('readJobSpool_MoreNamesThanTheLimit_ReportsBrokenBeforeListing', async () => {
    const spool = freshSpool();
    const directory = await seed(spool, producerId, [eventLine(1)]);
    const extra = join(directory, '..', 'extra');
    await mkdir(extra, { mode: 0o700 });
    // The producer directory, its chunk and `extra` count too, so this is over by a few.
    for (let next = 0; next < maxSpoolEntries; next += 500) {
      await Promise.all(
        Array.from({ length: 500 }, (_, index) => writeFile(join(extra, String(next + index)), '')),
      );
    }
    const verdict = await readJobSpool({ spoolDirectory: spool, runId, producerId });
    expect(verdict).toEqual({ kind: 'broken', reason: 'spool_cap_exceeded' });
  }, 30_000);

  it('readJobSpool_ProducerDirectoryIsLink_ReportsBroken', async () => {
    const spool = freshSpool();
    const line = eventLine(1);
    const real = join(scratch.path(), `real-${randomUUID()}`);
    await mkdir(join(real, producerId), { recursive: true, mode: 0o700 });
    await writeFile(join(real, producerId, '000001.jsonl'), `${line}\n`, { mode: 0o600 });
    await chmod(join(real, producerId), 0o700);
    await mkdir(join(spool, runId), { recursive: true, mode: 0o700 });
    await symlink(join(real, producerId), join(spool, runId, producerId));
    const verdict = await readJobSpool({ spoolDirectory: spool, runId, producerId });
    expect(verdict).toEqual({ kind: 'broken', reason: 'spool_unsafe_path' });
  });

  it('readJobSpool_FinalLineWithoutNewline_ReportsBroken', async () => {
    const spool = freshSpool();
    const directory = await seed(spool, producerId, [eventLine(1)]);
    const chunk = join(directory, '000001.jsonl');
    const content = Buffer.from(`${eventLine(1)}`, 'utf8');
    await writeFile(chunk, content.subarray(0, content.length - 5));
    const verdict = await readJobSpool({ spoolDirectory: spool, runId, producerId });
    expect(verdict).toEqual({ kind: 'broken', reason: 'spool_torn_tail' });
  });

  it('readJobSpool_ChunkIsFifo_ReportsBrokenWithoutBlocking', async () => {
    if (process.platform === 'win32') {
      return;
    }
    const spool = freshSpool();
    const directory = await seed(spool, producerId, [eventLine(1)]);
    const chunk = join(directory, '000001.jsonl');
    await rm(chunk);
    execFileSync('mkfifo', ['-m', '600', chunk]);
    const verdict = await readJobSpool({ spoolDirectory: spool, runId, producerId });
    expect(verdict).toEqual({ kind: 'broken', reason: 'spool_unsafe_file' });
  });

  it('readJobSpool_ProducerDirectoryWidenedByTheJob_ReportsBroken', async () => {
    const spool = freshSpool();
    const directory = await seed(spool, producerId, [eventLine(1)]);
    await chmod(directory, 0o755);
    const verdict = await readJobSpool({ spoolDirectory: spool, runId, producerId });
    expect(verdict).toEqual({ kind: 'broken', reason: 'spool_mode_refused' });
  });
});
