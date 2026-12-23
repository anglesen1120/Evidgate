// `evidgate run` — a developer's local Playwright run, delivered as evidence: manifest, run,
// tests, events, attachments and finalize in one command. It holds the credential; the test
// process gets none. An unfinished run is resumed by the same command.
import { resolveSpoolDir, spoolDirMissingError } from '../config.js';
import { ExitCode } from '../exitCodes.js';
import { CliError } from '../errors.js';
import { withSpoolLock } from '../spoolLockAcquire.js';

import { deliverRun } from '../run/deliverRun.js';
import { executeRun, keepRecorded } from '../run/executeRun.js';
import { openRun } from '../run/openRun.js';
import { readRunArgs, runOptions } from '../run/runArgs.js';
import {
  pointerDirectory,
  preparePointerDirectory,
  readPointer,
  selectionDigest,
} from '../run/runPointer.js';

import type { RunJob } from '../run/openRun.js';
import type { CommandContext, CommandDefinition } from './index.js';

async function resumeOrStart(job: RunJob): Promise<void> {
  const previous = await readPointer(job.directory);
  const runId = previous?.runId;
  // Recorded results are only sent: the tests never run twice for one run.
  if (previous !== undefined && runId !== undefined && (await keepRecorded(job, runId))) {
    if (previous.selection !== selectionDigest(job.args, job.cwd)) {
      throw new CliError(`the unfinished run ${runId} holds results of a different selection`, {
        code: 'run_mismatch',
        hint:
          `run with the same flags to send them, or delete '${job.directory}/pointer.json' ` +
          'to abandon that run',
      });
    }
    await deliverRun(job, { ...previous, runId }, true);
    return;
  }
  const opened = await openRun(job, previous);
  await executeRun(job, opened);
  await deliverRun(job, opened.pointer, opened.resumed);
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
  await withSpoolLock(directory, () => resumeOrStart(job));
  return ExitCode.Ok;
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
