// The shard guard's stop must abort an in-flight CI token exchange, so a hanging token
// endpoint cannot keep the CLI open after the child has already ended.
import { mkdtemp, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

import { afterEach, describe, expect, it } from 'vitest';

import { resolveConfig } from '../config.js';
import { resetSecrets } from '../redact.js';

import { FakeSchedule, flushTurn } from './guard.testing.js';
import { startShardGuard } from './shardGuard.js';

function configFor(cacheDir: string): ReturnType<typeof resolveConfig> {
  return resolveConfig({
    env: {
      EVIDGATE_API_URL: 'https://api.evidgate.test',
      EVIDGATE_PROJECT: 'proj-1',
      EVIDGATE_CACHE_DIR: cacheDir,
      EVIDGATE_INGEST_TOKEN: 'ingest-value',
    },
  });
}

describe('shard guard token exchange abort', { timeout: 5_000 }, () => {
  let cacheDir: string | undefined;
  afterEach(async () => {
    resetSecrets();
    if (cacheDir !== undefined) await rm(cacheDir, { recursive: true, force: true });
  });

  it('ShardGuard_Stop_AbortsAHangingTokenFetch', async () => {
    cacheDir = await mkdtemp(join(tmpdir(), 'evidgate-shard-guard-'));
    const config = configFor(cacheDir);
    const schedule = new FakeSchedule();
    let signal: AbortSignal | undefined;
    let seen!: () => void;
    let aborted!: () => void;
    const requestSeen = new Promise<void>((resolve) => {
      seen = resolve;
    });
    const fetchAborted = new Promise<void>((resolve) => {
      aborted = resolve;
    });
    const fetchImpl: typeof fetch = (input, init) => {
      const request = input instanceof Request ? input : new Request(input, init);
      signal = request.signal;
      seen();
      return new Promise<Response>((_resolve, reject) => {
        request.signal.addEventListener('abort', () => {
          aborted();
          reject(new DOMException('aborted', 'AbortError'));
        });
      });
    };
    const guard = startShardGuard({
      config,
      deps: {
        fetch: fetchImpl,
        now: schedule.now,
        setTimer: schedule.setTimer,
        clearTimer: schedule.clearTimer,
        random: () => 0.5,
        pollIntervalMs: 10_000,
      },
      io: { stdout: () => undefined, stderr: () => undefined },
      runId: '3f1c2b4a-5d6e-4f70-8192-a3b4c5d6e7f8',
      onStop: () => undefined,
    });

    await requestSeen;
    expect(signal?.aborted).toBe(false);
    guard.stop();
    await fetchAborted;
    await flushTurn();

    expect(signal?.aborted).toBe(true);
    expect(schedule.pending()).toBe(0);
  });
});
