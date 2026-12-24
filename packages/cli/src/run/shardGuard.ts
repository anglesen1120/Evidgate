// Builds the shard stop guard from one command's resolved configuration and its injected
// transport/clock seams, so `run` and `runs exec` poll and stop the same way.
import { getToken } from '../auth/getToken.js';
import type { ResolvedConfig } from '../config.js';
import type { Io } from '../redact.js';

import { startGuard, type Guard, type GuardStopReason } from './guard.js';

import type { CliDeps } from '../commands/index.js';

export interface ShardGuardInput {
  readonly config: ResolvedConfig;
  readonly deps: CliDeps;
  readonly io: Io;
  readonly runId: string;
  /** `shard_plan.shard_max_duration`, in seconds; absent polls for cancel only. */
  readonly limitSeconds?: number;
  readonly onStop: (reason: GuardStopReason) => void;
}

export function startShardGuard(input: ShardGuardInput): Guard {
  const { config, deps, io } = input;
  return startGuard({
    runId: input.runId,
    apiUrl: config.apiUrl,
    token: async (signal) => (await getToken(config, { ...deps, signal })).token,
    ...(input.limitSeconds === undefined ? {} : { limitSeconds: input.limitSeconds }),
    onStop: input.onStop,
    onNotice: (line) => io.stderr(line),
    ...(deps.fetch === undefined ? {} : { fetch: deps.fetch }),
    ...(deps.random === undefined ? {} : { random: deps.random }),
    ...(deps.now === undefined ? {} : { now: deps.now }),
    ...(deps.setTimer === undefined ? {} : { setTimer: deps.setTimer }),
    ...(deps.clearTimer === undefined ? {} : { clearTimer: deps.clearTimer }),
    ...(deps.pollIntervalMs === undefined ? {} : { pollIntervalMs: deps.pollIntervalMs }),
    ...(deps.requestTimeoutMs === undefined ? {} : { requestTimeoutMs: deps.requestTimeoutMs }),
  });
}
