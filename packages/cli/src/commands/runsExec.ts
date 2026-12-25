// `evidgate runs exec` — runs one shard command in a customer's CI under the run's cancel
// poll and optional shard time limit. No shell, the CLI adds no credential, the command line
// is never printed, and the child's exit code passes through; the two stop reasons win.
import { constants as osConstants } from 'node:os';

import { resolveSpoolDir } from '../config.js';
import { CliError } from '../errors.js';
import { childExitCode, ExitCode, type ProcessExitCode } from '../exitCodes.js';
import { readExecManifestLimit } from '../run/execManifest.js';
import { runChild } from '../run/childProcess.js';
import { startShardGuard } from '../run/shardGuard.js';
import { writeStoppedBy } from '../spoolStopMarker.js';

import { flagValue, requiredFlag, uuidPattern } from './eventsSendArgs.js';
import { parseShard } from './runsFinalize.js';

import type { CommandContext, CommandDefinition } from './index.js';
import type { ChildRunResult } from '../run/childProcess.js';
import type { ChildExitCode } from '../exitCodes.js';

const helpHint = "run 'evidgate --help' for usage";
const noLimitLine = 'evidgate: no time limit applies to this shard (cancel poll only)\n';

function usage(message: string): CliError {
  return new CliError(message, { code: 'usage', hint: helpHint });
}

interface ExecArgs {
  readonly runId: string;
  readonly shard: number;
  readonly manifestPath: string | undefined;
  readonly command: string;
  readonly args: readonly string[];
}

interface ExecLimit {
  readonly limitSeconds: number | undefined;
  readonly spoolDir: string | undefined;
}

/** `128 + signal` is the shell convention for a child killed by a signal. */
function signalExitCode(signal: NodeJS.Signals): ChildExitCode {
  return childExitCode(128 + (osConstants.signals[signal] ?? 0));
}

function parseExecArgs(context: CommandContext): ExecArgs {
  const { values, positionals, commandArgv } = context;
  // Flags and the command line first: nothing here reaches the network or spawns.
  const runId = requiredFlag(values, 'run');
  if (!uuidPattern.test(runId)) {
    throw usage('--run must be a UUID');
  }
  const shard = parseShard(requiredFlag(values, 'shard'));
  const manifestPath = flagValue(values, 'manifest');
  if (manifestPath === '') {
    throw usage('--manifest must not be empty');
  }
  if (commandArgv === undefined || commandArgv.length === 0) {
    throw usage('runs exec requires -- before the command');
  }
  // Any positional before `--` would have let the parser read a command word as ours.
  if (positionals.length !== commandArgv.length) {
    throw usage('runs exec takes flags before --, then the command');
  }
  const [command, ...args] = commandArgv;
  if (command === undefined || command.length === 0) {
    throw usage('runs exec requires a command after --');
  }
  return { runId, shard, manifestPath, command, args };
}

async function resolveExecLimit(args: ExecArgs, context: CommandContext): Promise<ExecLimit> {
  const limitSeconds =
    args.manifestPath === undefined
      ? undefined
      : (await readExecManifestLimit(args.manifestPath, args.shard)).limitSeconds;
  if (limitSeconds === undefined) {
    context.io.stderr(noLimitLine);
    return { limitSeconds: undefined, spoolDir: undefined };
  }
  const spoolDir = context.config.spoolSettings().spoolDir ?? resolveSpoolDir(context.env);
  return { limitSeconds, spoolDir };
}

async function runExecChild(
  args: ExecArgs,
  limit: ExecLimit,
  context: CommandContext,
): Promise<ChildRunResult> {
  const { config, deps, io } = context;
  try {
    return await runChild({
      command: args.command,
      args: args.args,
      cwd: process.cwd(),
      // The CI job's environment as is (including any token set there); only the run id is added.
      env: { ...context.env, EVIDGATE_RUN_ID: args.runId },
      output: (text) => io.stdout(text),
      errorOutput: (text) => io.stderr(text),
      beforeTimeoutStop: async () => {
        if (limit.spoolDir === undefined) return;
        try {
          await writeStoppedBy({
            spoolDir: limit.spoolDir,
            runId: args.runId,
            producerId: `shard-${String(args.shard)}`,
          });
        } catch {
          io.stderr(
            'evidgate: warning: the shard time limit fired but its marker could not be written; ' +
              "run 'runs finalize' with --stopped-by shard_timeout\n",
          );
        }
      },
      guard: (stop) => {
        const guard = startShardGuard({
          config,
          deps,
          io,
          runId: args.runId,
          ...(limit.limitSeconds === undefined ? {} : { limitSeconds: limit.limitSeconds }),
          onStop: stop,
        });
        return () => guard.stop();
      },
    });
  } catch (error) {
    if (error instanceof CliError) throw error;
    // Never echo the command line or the child's environment.
    throw new CliError('the shard command could not be started', { code: 'child_spawn_failed' });
  }
}

function reportExecStop(
  result: ChildRunResult,
  context: CommandContext,
): ProcessExitCode | undefined {
  const { io } = context;
  if (result.stoppedBy === 'canceled') {
    io.stderr('evidgate: the run was canceled; the shard was stopped\n');
    return ExitCode.Canceled;
  }
  if (result.stoppedBy !== 'shard_timeout') return undefined;
  io.stderr('evidgate: the shard ran past its time limit and was stopped\n');
  return ExitCode.ShardTimeout;
}

function childStatus(result: ChildRunResult): ProcessExitCode {
  if (result.code !== null) return childExitCode(result.code);
  if (result.signal !== null) return signalExitCode(result.signal);
  return ExitCode.Error;
}

export const runsExecCommand: CommandDefinition = {
  name: 'runs exec',
  summary: 'run a shard command under the run cancel poll and optional shard time limit',
  requireToken: true,
  positionals: '-- <command> [args...]',
  options: {
    run: { type: 'string', multiple: true },
    shard: { type: 'string', multiple: true },
    manifest: { type: 'string', multiple: true },
  },
  run: async (context) => {
    const args = parseExecArgs(context);
    const limit = await resolveExecLimit(args, context);
    const result = await runExecChild(args, limit, context);
    return reportExecStop(result, context) ?? childStatus(result);
  },
};
