// One batch through the CLI's sender, which owns retry, backoff and ack verification.
import { SendFailedError } from '@evidgate/cli/shared';

import type { Batch } from '../../../packages/cli/dist/batchPack.js';
import { sendBatches } from '../../../packages/cli/dist/sender.js';

import { observedFetch, type Attempt } from './attempts.js';
import { asAsync } from './batches.js';
import { cliDeps } from './runtime.js';
import type { OpenRun, RunContext } from './session.js';

export interface Delivery {
  readonly accepted: number;
  readonly duplicates: number;
  /** The server's code (or the sender's) when the batch was not acknowledged. */
  readonly failureCode?: string;
  readonly attempts: readonly Attempt[];
}

export async function deliver(
  context: RunContext,
  run: OpenRun,
  batch: Batch,
  deadlineMs: number,
): Promise<Delivery> {
  const attempts: Attempt[] = [];
  const origin = new URL(context.apiUrl).origin;
  const fetchImpl = observedFetch(context.runtime.fetch, origin, (attempt) => {
    attempts.push(attempt);
    context.tally.count(attempt);
  });
  try {
    const sent = await sendBatches(
      asAsync([batch]),
      { config: run.config, token: run.token, runId: run.runId, deadlineMs },
      cliDeps(context.runtime, fetchImpl),
      () => Promise.resolve(),
    );
    return { accepted: sent.accepted, duplicates: sent.duplicates, attempts };
  } catch (error) {
    const lastCode = attempts.at(-1)?.code;
    const code = error instanceof SendFailedError ? error.code : 'send_failed';
    return { accepted: 0, duplicates: 0, failureCode: lastCode ?? code, attempts };
  }
}
