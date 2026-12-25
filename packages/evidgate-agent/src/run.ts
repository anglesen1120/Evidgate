// `evidgate-agent run`: preflight the sandbox, remove what an earlier crash left, sign in and claim
// one job at a time until a signal drains the agent. Exit codes are those of `check`.
import { CliError } from '@evidgate/cli/shared';

import { runAgent } from './agent.js';
import { systemClock, type Clock } from './clock.js';
import { loadConfig } from './config.js';
import { failureText } from './failure.js';
import { createLog } from './log.js';
import { hostFacts, startSandbox, type Sandbox } from './sandbox/start.js';
import { stopSignals, type StopSignals } from './signals.js';

export interface RunOptions {
  readonly configPath: string;
  readonly env: NodeJS.ProcessEnv;
  readonly stdout: (text: string) => void;
  readonly stderr: (text: string) => void;
  /** Where SIGINT/SIGTERM arrive; the process by default. */
  readonly signals?: NodeJS.EventEmitter;
  readonly clock?: Clock;
  readonly fetch?: typeof fetch;
  /** Starts the sandbox; tests inject a double so no container runtime is needed. */
  readonly openSandbox?: typeof startSandbox;
}

export async function run(options: RunOptions): Promise<number> {
  const log = createLog(options.stderr);
  const clock = options.clock ?? systemClock();
  let sandbox: Sandbox | undefined;
  let signals: StopSignals | undefined;
  try {
    const config = await loadConfig(options.configPath);
    if (config.sandbox === undefined) {
      throw new CliError('run needs a sandbox section in the configuration', {
        code: 'invalid_config',
      });
    }
    sandbox = await (options.openSandbox ?? startSandbox)({
      config: config.sandbox,
      agentId: config.identityId,
      secrets: { sources: config.secrets, env: options.env, log },
      facts: hostFacts(options.env),
      clock,
      log,
    });
    signals = stopSignals(options.signals ?? process, config.stopTimeoutS * 1000, clock);
    await runAgent({
      config,
      sandbox,
      env: options.env,
      log,
      stop: signals.stop,
      abort: signals.abort,
      clock,
      ...(options.fetch === undefined ? {} : { fetch: options.fetch }),
    });
    return 0;
  } catch (error) {
    options.stderr(failureText(error));
    return 3;
  } finally {
    signals?.dispose();
    await sandbox?.close();
  }
}
