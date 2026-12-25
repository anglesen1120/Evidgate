// The agent put together from its configuration: sign in with the enrolment key, then claim and run jobs
// with the runner the caller supplies.
import { CliError } from '@evidgate/cli/shared';

import { loadEnrolmentKey } from './assertion.js';
import { createAgentClient } from './client.js';
import { systemClock, type Clock } from './clock.js';
import type { AgentConfig } from './config.js';
import type { Log } from './log.js';
import { pollJobs } from './pollLoop.js';
import type { JobRunner } from './runJob.js';
import { maskSecrets } from './secrets.js';
import { createSession } from './session.js';

export interface AgentOptions {
  readonly config: AgentConfig;
  /** What runs a job. The package has none of its own. */
  readonly runner: JobRunner;
  readonly env: NodeJS.ProcessEnv;
  readonly log: Log;
  /** Aborting it stops polling and aborts the running job. */
  readonly stop: AbortSignal;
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
  const clock = options.clock ?? systemClock();
  const client = createAgentClient(config.apiUrl, options.fetch);
  const key = await loadEnrolmentKey(config.keyFile, log);
  const session = createSession({ client, identityId: config.identityId, key, clock });
  const secrets = { sources: config.secrets, env: options.env, log };
  await maskSecrets(secrets);
  await pollJobs(
    {
      client,
      session,
      clock,
      log,
      runner: options.runner,
      secrets,
      stopGraceMs: options.stopGraceMs ?? defaultStopGraceMs,
    },
    stop,
  );
}

/** A signal that aborts on the first SIGINT or SIGTERM; a second one ends the process at once. */
export function stopOnSignals(host: NodeJS.EventEmitter = process): AbortSignal {
  const controller = new AbortController();
  const stop = (): void => {
    host.removeListener('SIGINT', stop);
    host.removeListener('SIGTERM', stop);
    controller.abort();
  };
  host.once('SIGINT', stop);
  host.once('SIGTERM', stop);
  return controller.signal;
}

/**
 * Runs the agent as a process: stops on a signal and returns the exit code, 0 after a requested stop and 3
 * when the agent cannot go on. The caller must exit with it, because a job that did not end still holds the
 * process open.
 */
export async function runAgentProcess(
  options: Omit<AgentOptions, 'stop'>,
  host: NodeJS.EventEmitter = process,
): Promise<number> {
  try {
    await runAgent({ ...options, stop: stopOnSignals(host) });
    return 0;
  } catch (error) {
    options.log('agent_stopped', {
      code: error instanceof CliError ? error.code : 'internal_error',
    });
    return 3;
  }
}
