// Runs the container command line: an argument array and no shell, output bounded and never logged.
import { spawn, type ChildProcess } from 'node:child_process';

import type { CommandOptions, CommandResult, ContainerRuntime, RuntimeName } from './types.js';

const outputLimit = 256 * 1024;
const killAfterMs = 1000;
// For a command that brings neither a limit nor a signal: an unresponsive engine must not hang a job.
const defaultTimeoutMs = 30_000;

// What the command line needs to find its daemon; nothing else of the agent's environment.
const passedVariables = [
  'PATH',
  'HOME',
  'DOCKER_HOST',
  'DOCKER_CONFIG',
  'DOCKER_CONTEXT',
  'DOCKER_CERT_PATH',
  'DOCKER_TLS_VERIFY',
  'XDG_RUNTIME_DIR',
] as const;

export function runtimeEnvironment(env: NodeJS.ProcessEnv): NodeJS.ProcessEnv {
  const passed: NodeJS.ProcessEnv = {};
  for (const name of passedVariables) {
    const value = env[name];
    if (value !== undefined) {
      passed[name] = value;
    }
  }
  return passed;
}

export function commandLineRuntime(
  name: RuntimeName,
  env: NodeJS.ProcessEnv,
  binary: string = name,
  timeoutMs: number = defaultTimeoutMs,
): ContainerRuntime {
  const environment = runtimeEnvironment(env);
  return {
    name,
    run: (args, options = {}) => {
      const bounded = options.signal !== undefined || options.timeoutMs !== undefined;
      return runCommand(binary, args, environment, bounded ? options : { ...options, timeoutMs });
    },
  };
}

/** Never rejects: a command that cannot start or is ended has `code` -1. */
function runCommand(
  binary: string,
  args: readonly string[],
  env: NodeJS.ProcessEnv,
  options: CommandOptions,
): Promise<CommandResult> {
  if (options.signal?.aborted === true) {
    return Promise.resolve({ code: -1, stdout: '' });
  }
  const child = spawn(binary, args, {
    env,
    shell: false,
    // A process group of its own: a terminal's Ctrl-C then reaches the agent only, not a
    // `docker start --attach`, which would forward it into the job's containers.
    detached: true,
    stdio: [
      options.input === undefined ? 'ignore' : 'pipe',
      options.discardOutput === true ? 'ignore' : 'pipe',
      'ignore',
    ],
  });
  return outcome(child, options);
}

function outcome(child: ChildProcess, options: CommandOptions): Promise<CommandResult> {
  const chunks: Buffer[] = [];
  let kept = 0;
  let ended = false;
  child.stdout?.on('data', (chunk: Buffer) => {
    const part = chunk.subarray(0, outputLimit - kept);
    kept += part.length;
    if (part.length > 0) {
      chunks.push(part);
    }
  });
  const stopTimer = endOnRequest(child, options, () => {
    ended = true;
  });
  // A command that exits before reading its input closes the pipe; the exit code tells why.
  child.stdin?.on('error', () => undefined);
  child.stdin?.end(options.input);
  // The executor form: the workspace targets ES2022, which has no `Promise.withResolvers`.
  return new Promise((resolve) => {
    const settle = (code: number): void => {
      stopTimer();
      resolve({ code: ended ? -1 : code, stdout: Buffer.concat(chunks).toString('utf8') });
    };
    child.once('error', () => {
      settle(-1);
    });
    child.once('close', (code) => {
      settle(code ?? -1);
    });
  });
}

/** Ends the child on abort or timeout. Returns what removes both watches. */
function endOnRequest(child: ChildProcess, options: CommandOptions, onEnd: () => void): () => void {
  let force: NodeJS.Timeout | undefined;
  const end = (): void => {
    onEnd();
    child.kill('SIGTERM');
    force ??= setTimeout(() => child.kill('SIGKILL'), killAfterMs);
  };
  const timer = options.timeoutMs === undefined ? undefined : setTimeout(end, options.timeoutMs);
  options.signal?.addEventListener('abort', end, { once: true });
  return () => {
    clearTimeout(timer);
    clearTimeout(force);
    options.signal?.removeEventListener('abort', end);
  };
}
