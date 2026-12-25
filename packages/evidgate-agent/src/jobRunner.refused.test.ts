// A job the runner refuses: its shard is still opened, delivered and released, or left untouched.
import { readFile, writeFile } from 'node:fs/promises';
import { join } from 'node:path';

import { afterEach, describe, expect, it } from 'vitest';

import { invalidJobSpec, useAgentDouble, type AgentDouble } from './agentFixture.testing.js';
import { emptyCollection } from './delivery/types.js';
import { createJobRunner } from './jobRunner.js';
import {
  claimed,
  jobId,
  missing,
  options,
  recordingDeliver,
  runId,
  watchSandbox,
  type Watch,
} from './jobRunnerFixture.testing.js';
import type { RefusedJob } from './runJob.js';

describe('createJobRunner.refused', () => {
  const world: AgentDouble = useAgentDouble();
  const cleanup: (() => Promise<void>)[] = [];

  afterEach(async () => {
    while (cleanup.length > 0) {
      await cleanup.pop()?.();
    }
  });

  async function watched(): Promise<Watch> {
    const watch = await watchSandbox(world);
    cleanup.push(() => watch.close());
    return watch;
  }

  function refusedJob(
    spec: unknown,
    reason: RefusedJob['reason'] = 'jobspec_invalid',
    signal?: AbortSignal,
  ): RefusedJob {
    return {
      claim: { ...claimed(), spec },
      reason,
      signal: signal ?? new AbortController().signal,
    };
  }

  it('refused_ReadableRunNamespace_DeliversARefusedShardWithNoSpoolAndReleasesDirs', async () => {
    const watch = await watched();
    const deliver = recordingDeliver(() => ({ end: { reason: 'jobspec_invalid' }, kept: false }));
    const runner = createJobRunner(options(world, watch, deliver.deliver));
    const end = await runner.refused(refusedJob(invalidJobSpec('not-a-list')));
    expect(end).toEqual({ reason: 'jobspec_invalid' });
    expect(watch.runs).toHaveLength(0);
    expect(deliver.calls[0]?.result).toEqual({ kind: 'refused', reason: 'jobspec_invalid' });
    expect(deliver.calls[0]?.runId).toBe(runId);
    expect(deliver.calls[0]?.collection).toEqual(emptyCollection);
    expect(deliver.calls[0] !== undefined && 'spoolDirectory' in deliver.calls[0]).toBe(false);
    expect(await missing(join(watch.root, 'outbound', jobId))).toBe(true);
  });

  it('refused_UnreadableRunNamespace_ReportsOnlyTheReasonAndTouchesNoDirectory', async () => {
    const watch = await watched();
    const deliver = recordingDeliver(() => ({ end: { reason: 'jobspec_invalid' }, kept: false }));
    const runner = createJobRunner(options(world, watch, deliver.deliver));
    const end = await runner.refused(refusedJob({ nonsense: true }));
    expect(end).toEqual({ reason: 'jobspec_invalid' });
    expect(watch.opens).toBe(0);
    expect(deliver.calls).toHaveLength(0);
  });

  it('refused_AbortedSignal_IsSilentAndSendsNothing', async () => {
    const watch = await watched();
    const deliver = recordingDeliver(() => ({ end: { reason: 'jobspec_invalid' }, kept: false }));
    const runner = createJobRunner(options(world, watch, deliver.deliver));
    const stop = new AbortController();
    stop.abort();
    const end = await runner.refused(
      refusedJob(invalidJobSpec('x'), 'jobspec_invalid', stop.signal),
    );
    expect(end).toEqual({ silent: true });
    expect(watch.opens).toBe(0);
    expect(deliver.calls).toHaveLength(0);
  });

  it('refused_KeptOutbound_MovesTheRedactedCopyToUnsent', async () => {
    const watch = await watched();
    const deliver = recordingDeliver(async (input) => {
      await writeFile(join(input.outboundDirectory, 'events.jsonl'), 'redacted');
      return { end: { reason: 'secret_unavailable' }, kept: true };
    });
    const runner = createJobRunner(options(world, watch, deliver.deliver));
    const end = await runner.refused(
      refusedJob({ run_namespace: 'run-0123456789abcdef0123456789abcdef' }, 'secret_unavailable'),
    );
    expect(end).toEqual({ reason: 'secret_unavailable' });
    expect(await readFile(join(watch.root, 'unsent', `${jobId}-1`, 'events.jsonl'), 'utf8')).toBe(
      'redacted',
    );
    expect(await missing(join(watch.root, 'outbound', jobId))).toBe(true);
  });
});
