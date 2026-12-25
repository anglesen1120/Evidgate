// The agent put together from its configuration: sign in with the enrolment key, then claim and run jobs
// with the runner the caller supplies or the production one built over the sandbox.
import { CliError } from '@evidgate/cli/shared';

import { loadEnrolmentKey } from './assertion.js';
import { createAgentClient } from './client.js';
import { systemClock, type Clock } from './clock.js';
import type { AgentConfig } from './config.js';
import { createJobRunner } from './jobRunner.js';
import type { Log } from './log.js';
import { pollJobs } from './pollLoop.js';
import type { JobEnd, JobRunner, RefusedJob } from './runJob.js';
import type { Sandbox } from './sandbox/start.js';
import { maskSecrets } from './secrets.js';
import { createSession } from './session.js';
import { stopSignals } from './signals.js';

export interface AgentOptions {
  readonly config: AgentConfig;
  /** What runs a job; tests inject one. The run command supplies `sandbox` instead. */
  readonly runner?: JobRunner;
  readonly refused?: (job: RefusedJob) => Promise<JobEnd | void>;
  readonly sandbox?: Sandbox;
  readonly env: NodeJS.ProcessEnv;
  readonly log: Log;
  /** Aborting it stops claiming new jobs; a running job may finish. */
  readonly stop: AbortSignal;
  /** Aborting it aborts the running job at once; defaults to `stop`. */
  readonly abort?: AbortSignal;
  readonly stopGraceMs?: number;
  readonly clock?: Clock;
  readonly fetch?: typeof fetch;
}

const defaultStopGraceMs = 10_000;

/**
 * Resolves once `stop` has aborted and the running job has ended.
 * @throws {CliError} when the agent cannot go on: its key, its identity, the contract or a stuck job.
 */
export async function runAgent(options: AgentOptions): Promise<void> {
  const { config, log, stop } = options;
  const abort = options.abort ?? stop;
  const clock = options.clock ?? systemClock();
  if (options.runner === undefined && options.sandbox === undefined) {
    throw new CliError('the agent has nothing to run jobs with', { code: 'invalid_config' });
  }
  const client = createAgentClient(config.apiUrl, options.fetch);
  const key = await loadEnrolmentKey(config.keyFile, log);
  const session = createSession({ client, identityId: config.identityId, key, clock });
  const secrets = { sources: config.secrets, env: options.env, log };
  await maskSecrets(secrets);
  const built =
    options.runner === undefined && options.sandbox !== undefined
      ? createJobRunner({
          sandbox: options.sandbox,
          apiUrl: config.apiUrl,
          session,
          clock,
          log,
          deliveryTimeoutMs: config.deliveryTimeoutS * 1000,
          ...(options.fetch === undefined ? {} : { fetch: options.fetch }),
        })
      : undefined;
  const runner = built?.runner ?? options.runner;
  const refused = built?.refused ?? options.refused;
  if (runner === undefined) {
    throw new CliError('the agent has nothing to run jobs with', { code: 'invalid_config' });
  }
  await pollJobs(
    {
      client,
      session,
      clock,
      log,
      runner,
      ...(refused === undefined ? {} : { refused }),
      secrets,
      stopGraceMs: options.stopGraceMs ?? defaultStopGraceMs,
    },
    stop,
    abort,
  );
}

/**
 * Runs the agent as a process: the first signal drains it, a second or the stop timeout aborts the
 * running job, and the exit code is 0 after a requested stop and 3 when the agent cannot go on.
 */
export async function runAgentProcess(
  options: Omit<AgentOptions, 'stop' | 'abort'>,
  host: NodeJS.EventEmitter = process,
): Promise<number> {
  const clock = options.clock ?? systemClock();
  const signals = stopSignals(host, options.config.stopTimeoutS * 1000, clock);
  try {
    await runAgent({ ...options, stop: signals.stop, abort: signals.abort });
    return 0;
  } catch (error) {
    options.log('agent_stopped', {
      code: error instanceof CliError ? error.code : 'internal_error',
    });
    return 3;
  } finally {
    signals.dispose();
  }
}
