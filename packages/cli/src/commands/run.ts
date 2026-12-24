// `evidgate run` — a developer's local Playwright run, delivered as evidence: manifest, run,
// tests, events, attachments and finalize in one command. It holds the credential; the test
// process gets none. An unfinished run is resumed by the same command.
import { join } from 'node:path';

import { resolveSpoolDir, spoolDirMissingError } from '../config.js';
import { ExitCode } from '../exitCodes.js';
import { CliError } from '../errors.js';
import { readStoppedBy } from '../spoolStopMarker.js';
import { withSpoolLock } from '../spoolLockAcquire.js';

import { deliverRun } from '../run/deliverRun.js';
import { executeRun, keepRecorded, localProducerId } from '../run/executeRun.js';
import { openRun } from '../run/openRun.js';
import { readRunArgs, runOptions } from '../run/runArgs.js';
import {
  deletePointer,
  pointerDirectory,
  preparePointerDirectory,
  readPointer,
  selectionDigest,
  type RunPointer,
} from '../run/runPointer.js';

import type { RunJob } from '../run/openRun.js';
import type { CommandContext, CommandDefinition } from './index.js';

const timeLimitLine = 'evidgate: the shard ran past its time limit; recorded results were sent\n';

async function resumeRecorded(
  job: RunJob,
  previous: RunPointer | undefined,
): Promise<ExitCode | undefined> {
  if (previous === undefined || previous.runId === undefined) return undefined;
  const runId = previous.runId;
  // Recorded results are only sent: the tests never run twice for one run.
  if (!(await keepRecorded(job, runId))) return undefined;
  if (previous.selection !== selectionDigest(job.args, job.cwd)) {
    throw new CliError(`the unfinished run ${runId} holds results of a different selection`, {
      code: 'run_mismatch',
      hint:
        `run with the same flags to send them, or delete '${job.directory}/pointer.json' ` +
        'to abandon that run',
    });
  }
  const marker = await readStoppedBy(join(job.spoolDir, runId, localProducerId));
  const stoppedBy = marker === 'shard_timeout' ? 'shard_timeout' : undefined;
  await deliverRun(job, { ...previous, runId }, true, stoppedBy);
  if (stoppedBy === 'shard_timeout') {
    job.context.io.stderr(timeLimitLine);
    return ExitCode.ShardTimeout;
  }
  return ExitCode.Ok;
}

async function resumeOrStart(job: RunJob): Promise<ExitCode> {
  const { io } = job.context;
  const previous = await readPointer(job.directory);
  const resumed = await resumeRecorded(job, previous);
  if (resumed !== undefined) return resumed;
  const opened = await openRun(job, previous);
  const result = await executeRun(job, opened);
  if (result.stoppedBy === 'canceled') {
    // The server canceled the run: send nothing more, and start fresh next time.
    await deletePointer(job.directory);
    io.stderr('evidgate: the run was canceled; the tests were stopped and nothing was sent\n');
    return ExitCode.Canceled;
  }
  await deliverRun(job, opened.pointer, opened.resumed, result.stoppedBy);
  if (result.stoppedBy === 'shard_timeout') {
    io.stderr(timeLimitLine);
    return ExitCode.ShardTimeout;
  }
  return ExitCode.Ok;
}

async function run(context: CommandContext): Promise<ExitCode> {
  const { config, env, values, positionals } = context;
  // Flags first, then local state: nothing here reaches the network.
  const args = readRunArgs(values, positionals, env);
  const spoolDir = config.spoolSettings().spoolDir ?? resolveSpoolDir(env);
  const directory = pointerDirectory(spoolDir, config.apiUrl, config.project);
  await preparePointerDirectory(directory);
  const job: RunJob = { context, args, cwd: process.cwd(), spoolDir, directory };
  // One invocation at a time per server and project.
  return await withSpoolLock(directory, () => resumeOrStart(job));
}

export const runCommand: CommandDefinition = {
  name: 'run',
  summary:
    'run local Playwright tests as evidence (exit 0 once delivered, even with failing tests; ' +
    'a subset run is not a regression verdict)',
  requireToken: true,
  options: { ...runOptions },
  validateConfig: (config) => {
    if (config.spoolSettings().spoolDir === undefined) {
      throw spoolDirMissingError();
    }
  },
  run,
};
