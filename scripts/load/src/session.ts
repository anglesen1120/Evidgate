// One tenant's run, opened and closed the way the CLI does it: exchange the ingest token,
// upload the manifest, create the run, and finalize each producer's slot.
import { createApiClient } from '@evidgate/cli/shared';
import { finalizeRun } from '@evidgate/sdk';

import { exchangeToken } from '../../../packages/cli/dist/auth/exchange.js';
import { callApi } from '../../../packages/cli/dist/callApi.js';
import { uploadManifest } from '../../../packages/cli/dist/commands/manifestsUpload.js';
import { requestRun } from '../../../packages/cli/dist/commands/runsCreate.js';
import { resolveConfig, type ResolvedConfig } from '../../../packages/cli/dist/config.js';
import { deriveFinalizeIdempotencyKey } from '../../../packages/cli/dist/slotFinalize.js';

import { observedFetch, type Tally } from './attempts.js';
import { atStep, type Step } from './errors.js';
import type { Credential } from './fixture.js';
import { planRun, type ProducerPlan } from './plan.js';
import { cliDeps, type Runtime } from './runtime.js';

export interface RunContext {
  readonly runtime: Runtime;
  readonly apiUrl: string;
  readonly tally: Tally;
}

export interface OpenRun {
  readonly name: string;
  readonly config: ResolvedConfig;
  readonly token: string;
  readonly runId: string;
  readonly manifestHash: string;
  readonly producers: readonly ProducerPlan[];
}

/** The fetch of setup and finalize calls: only a 5xx is counted. */
function controlFetch(context: RunContext): typeof fetch {
  const origin = new URL(context.apiUrl).origin;
  return observedFetch(context.runtime.fetch, origin, context.tally.observe);
}

export async function openRun(
  context: RunContext,
  credential: Credential,
  results: readonly number[],
): Promise<OpenRun> {
  const { tenant, ingestToken } = credential;
  const plan = planRun(tenant, results);
  const config = resolveConfig({
    env: {
      EVIDGATE_API_URL: context.apiUrl,
      EVIDGATE_PROJECT: tenant.projectId,
      EVIDGATE_INGEST_TOKEN: ingestToken,
    },
    requireToken: true,
  });
  const deps = cliDeps(context.runtime, controlFetch(context));
  const at = <T>(step: Step, work: () => Promise<T>) => atStep(step, tenant.name, work);
  const { token } = await at('token exchange', () => exchangeToken(config, deps));
  const manifest = await at('manifest upload', () =>
    uploadManifest(config, token, plan.manifest, deps),
  );
  // A fresh key per invocation: an identical manifest replays its id, and a derived key would
  // then replay the earlier run.
  const key = `load-${context.runtime.uuid()}`;
  const run = await at('run create', () =>
    requestRun(config, token, { manifest_id: manifest.manifestId }, key, deps),
  );
  return {
    name: tenant.name,
    config,
    token,
    runId: run.runId,
    manifestHash: manifest.manifestHash,
    producers: plan.producers,
  };
}

/** Closes a fully acknowledged slot; null when no answer came. */
export async function finalizeSlot(
  context: RunContext,
  run: OpenRun,
  producer: ProducerPlan,
  events: number,
): Promise<number | null> {
  const fetchImpl = controlFetch(context);
  const client = createApiClient(run.config, run.token, fetchImpl);
  const body = {
    producer_id: producer.producerId,
    shard: producer.shard,
    last_sequence: events,
    count: events,
    manifest_hash: run.manifestHash,
  };
  const idempotencyKey = deriveFinalizeIdempotencyKey({
    runId: run.runId,
    producerId: producer.producerId,
    shard: producer.shard,
    lastSequence: events,
    count: events,
    manifestHash: run.manifestHash,
  });
  const send = (signal: AbortSignal) =>
    finalizeRun({
      client,
      path: { r: run.runId },
      headers: { 'Idempotency-Key': idempotencyKey },
      body,
      signal,
    });
  const result = await atStep('finalize', run.name, () =>
    callApi(send, { policy: 'replay-safe', deps: cliDeps(context.runtime, fetchImpl) }),
  );
  return result.response?.status ?? null;
}
