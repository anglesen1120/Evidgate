// How a job's result becomes the shard's close (`stopped_by`) and the heartbeat's reason.
// The order is the contract's: a refusal, setup problem, limit or runner error wins over a test
// failure, which wins over the artifact policy, which wins over a clean completion.
import type { JobReason } from '../lease.js';
import type { EngineResult, LimitName } from '../sandbox/types.js';

export type JobResult =
  | EngineResult
  | { readonly kind: 'refused'; readonly reason: 'jobspec_invalid' | 'secret_unavailable' }
  | { readonly kind: 'runner_error' };

/** A job result that reached delivery: `aborted` sends nothing and never asks for an ending. */
export type SettledJobResult = Exclude<JobResult, { readonly kind: 'aborted' }>;

export type StoppedBy = 'shard_timeout' | 'setup_error' | undefined;

export interface TestOutcome {
  readonly failed: boolean;
  readonly unfinished: boolean;
}

export interface Ending {
  /** Sent with the finalize only; `undefined` for a shard that ran to its end. */
  readonly stoppedBy: StoppedBy;
  /** Sent with the heartbeat `finished`. */
  readonly reason: JobReason;
}

/**
 * `broken` means the spool could not be trusted: no event was sent, and a job that otherwise
 * finished is a runner error. A limit or setup failure is already the reason.
 */
export function endingOf(o: {
  readonly result: SettledJobResult;
  readonly tests: TestOutcome;
  readonly brokenSpool: boolean;
  readonly violations: number;
}): Ending {
  const { result } = o;
  switch (result.kind) {
    case 'refused':
      return { stoppedBy: 'setup_error', reason: result.reason };
    case 'runner_error':
      return { stoppedBy: 'setup_error', reason: 'runner_error' };
    case 'setup_failed':
      return { stoppedBy: 'setup_error', reason: 'setup_failed' };
    case 'limit':
      return {
        stoppedBy: limitStoppedBy(result.limit),
        reason: 'limit_reached',
      };
    case 'finished':
      return finishedEnding(o, result.exitCode);
  }
}

/** A time limit stops the shard at its own time; a resource limit means the tests could not finish. */
function limitStoppedBy(limit: LimitName): StoppedBy {
  switch (limit) {
    case 'wall_clock':
    case 'execution_time':
    case 'cpu_time':
      return 'shard_timeout';
    case 'memory':
    case 'processes':
    case 'workspace_size':
      return 'setup_error';
  }
}

function finishedEnding(
  o: {
    readonly tests: TestOutcome;
    readonly brokenSpool: boolean;
    readonly violations: number;
  },
  exitCode: number,
): Ending {
  if (o.brokenSpool) {
    return { stoppedBy: 'setup_error', reason: 'runner_error' };
  }
  if (o.tests.failed || o.tests.unfinished) {
    return { stoppedBy: undefined, reason: 'tests_failed' };
  }
  if (exitCode !== 0) {
    return { stoppedBy: 'setup_error', reason: 'setup_failed' };
  }
  if (o.violations > 0) {
    return { stoppedBy: undefined, reason: 'artifact_policy' };
  }
  return { stoppedBy: undefined, reason: 'completed' };
}
