// The three answers a producer must get right under load: a used-up quota, a resent batch and
// an oversize batch.
import { createEnvelopeValidator } from '@evidgate/cli/shared';
import { isErrorEnvelope } from '@evidgate/sdk';

import { attemptSignal } from '../../../packages/cli/dist/sender.js';
import { transportError } from '../../../packages/cli/dist/serverError.js';

import type { Command } from './args.js';
import { observedFetch, Tally, type Attempt } from './attempts.js';
import { packOneBatch } from './batches.js';
import { deliver, type Delivery } from './deliver.js';
import { atStep, Refusal } from './errors.js';
import { credentialsFor, loadFixture, type Credential } from './fixture.js';
import { eventLines, type ProducerPlan } from './plan.js';
import type { Runtime } from './runtime.js';
import { openRun, type OpenRun, type RunContext } from './session.js';

type RefusalsCommand = Extract<Command, { name: 'refusals' }>;

/** 251 results give the 502 planned lines the oversize case cuts 501 from. */
const probeResults = 251;
const fullBatchEvents = 500;
const oversizeEvents = 501;
const duplicateEvents = 10;
/** A quota wait is days, so the sender gives up after the first answer. */
const probeDeadlineMs = 30_000;

export async function runRefusals(runtime: Runtime, command: RefusalsCommand) {
  const tenants = await loadFixture(runtime, command.fixture);
  const quota = tenants.find((tenant) => tenant.role === 'quota');
  const burst = tenants.find((tenant) => tenant.role === 'burst');
  if (quota === undefined || burst === undefined) {
    throw new Refusal('refusals need one tenant with role "quota" and one with role "burst"');
  }
  const [quotaCredential, burstCredential] = credentialsFor(runtime, [quota, burst]);
  if (quotaCredential === undefined || burstCredential === undefined) {
    throw new Refusal('refusals need both tenant tokens');
  }
  const context: RunContext = { runtime, apiUrl: command.apiUrl, tally: new Tally() };
  const probes = {
    quota: await probeQuota(context, quotaCredential),
    ...(await probeBatches(context, burstCredential)),
  };
  const ok =
    probes.quota.ok &&
    probes.duplicate.ok &&
    probes.oversize.ok &&
    context.tally.serverErrors === 0;
  return { ...probes, httpStatus: context.tally.httpStatus, ok };
}

export function probeFailureLines(report: Awaited<ReturnType<typeof runRefusals>>): string[] {
  const { quota, duplicate, oversize } = report;
  const { first, second } = duplicate;
  const resent = [first, second].map((r) => r.code ?? `${r.accepted}/${r.duplicates}`);
  return [
    {
      ok: quota.ok,
      line: `quota, tenant ${quota.tenant}): status ${quota.status}, code ${quota.code}`,
    },
    {
      ok: duplicate.ok,
      line: `duplicate, tenant ${duplicate.tenant}): answers ${resent.join(' then ')}`,
    },
    {
      ok: oversize.ok,
      line: `oversize, tenant ${oversize.tenant}): status ${oversize.status}, code ${oversize.code}`,
    },
  ]
    .filter((probe) => !probe.ok)
    .map((probe) => `probe (${probe.line}`);
}

async function probeRun(context: RunContext, credential: Credential) {
  const run = await openRun(context, credential, [probeResults]);
  const [producer] = run.producers;
  if (producer === undefined) {
    throw new Refusal('the probe run has no producer');
  }
  const occurredAt = new Date(context.runtime.clock.now()).toISOString();
  return { run, producer, lines: eventLines(producer, context.runtime.uuid, occurredAt) };
}

function sourceOf(run: OpenRun, producer: ProducerPlan) {
  const validate = createEnvelopeValidator();
  return { runId: run.runId, producerId: producer.producerId, validate };
}

async function probeQuota(context: RunContext, credential: Credential) {
  const { run, producer, lines } = await probeRun(context, credential);
  const batch = await packOneBatch(sourceOf(run, producer), lines.slice(0, fullBatchEvents));
  const delivery = await deliver(context, run, batch, probeDeadlineMs);
  const [first] = delivery.attempts;
  return {
    tenant: run.name,
    runId: run.runId,
    attempts: delivery.attempts.length,
    status: first?.status ?? null,
    code: first?.code ?? null,
    retryAfter: first?.retryAfter ?? null,
    ok: delivery.attempts.length === 1 && first?.status === 429 && first.retryAfter !== undefined,
  };
}

/** The duplicate and the oversize case share one burst-tenant run. */
async function probeBatches(context: RunContext, credential: Credential) {
  const { run, producer, lines } = await probeRun(context, credential);
  const source = sourceOf(run, producer);
  const batch = await packOneBatch(source, lines.slice(0, duplicateEvents));
  const first = await deliver(context, run, batch, probeDeadlineMs);
  const second = await deliver(context, run, batch, probeDeadlineMs);
  const oversize = lines.slice(0, oversizeEvents);
  let builderRefusal: string | null = null;
  try {
    await packOneBatch(source, oversize);
  } catch (error) {
    if (!(error instanceof Refusal)) {
      throw error;
    }
    builderRefusal = error.message;
  }
  // The builder refused, so this body is assembled by hand to show the server refuses it too.
  const body = `{"events":[${oversize.map((e) => e.line).join(',')}]}`;
  const answer = await atStep('probe', run.name, () => postRaw(context, run, body));
  return {
    duplicate: {
      tenant: run.name,
      runId: run.runId,
      events: duplicateEvents,
      first: counts(first),
      second: counts(second),
      ok:
        first.accepted === duplicateEvents &&
        second.accepted === 0 &&
        second.duplicates === duplicateEvents,
    },
    oversize: {
      tenant: run.name,
      events: oversizeEvents,
      builderRefusal,
      ...answer,
      ok: builderRefusal !== null && answer.status === 413,
    },
  };
}

function counts({ accepted, duplicates, failureCode }: Delivery) {
  return { accepted, duplicates, code: failureCode ?? null };
}

async function postRaw(context: RunContext, run: OpenRun, body: string) {
  const attempts: Attempt[] = [];
  const origin = new URL(context.apiUrl).origin;
  const fetchImpl = observedFetch(context.runtime.fetch, origin, (attempt) => {
    attempts.push(attempt);
    context.tally.count(attempt);
  });
  const request: RequestInit = {
    method: 'POST',
    redirect: 'error',
    headers: { Authorization: `Bearer ${run.token}`, 'Content-Type': 'application/json' },
    body,
    signal: attemptSignal(
      context.runtime.clock.now() + probeDeadlineMs,
      context.runtime.clock.now(),
    ),
  };
  let response: Response;
  try {
    response = await fetchImpl(`${context.apiUrl}/v1/runs/${run.runId}/events`, request);
  } catch (error) {
    throw transportError(error);
  }
  let answer: unknown;
  try {
    answer = await response.json();
  } catch {
    answer = undefined;
  }
  return { status: response.status, code: isErrorEnvelope(answer) ? answer.error.code : null };
}
