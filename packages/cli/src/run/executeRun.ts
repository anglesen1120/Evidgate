// Runs the developer's tests for an opened run. The process gets no credential: the reporter
// spools events to disk and asks this process to upload attachments.
import { mkdtemp, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { delimiter, join, resolve } from 'node:path';

import { createAttachmentUploader } from '../attachmentUpload.js';
import { CliError } from '../errors.js';
import { listProducers, ProducerSpool } from '../spool.js';
import { readStoppedBy, writeStoppedBy } from '../spoolStopMarker.js';
import { delegationEnvName } from '../uploadDelegation.js';
import { envNames } from '../configEnv.js';

import { createUploadBroker } from './attachmentBroker.js';
import { buildChildEnv } from './childEnv.js';
import { runChild } from './childProcess.js';
import { type GuardStopReason } from './guard.js';
import { childSettings } from './openRun.js';
import { writeReporterShim } from './reporterShim.js';
import { requireSentPins } from './runPins.js';
import { startShardGuard } from './shardGuard.js';

import type { AttachmentUploader } from '../attachmentUpload.js';
import type { ChildRunResult } from './childProcess.js';
import type { OpenedRun, RunJob } from './openRun.js';

/** The reporter's slot for an unsharded run. */
export const localProducerId = 'shard-1';

export const resumeHint = 'run the same command again to send what was recorded';

/** Uploads with this process's credential, from the directories Playwright writes to. */
function uploaderFor(job: RunJob, opened: OpenedRun): AttachmentUploader {
  const { config, env, deps } = job.context;
  const { rootDir, outputDirs } = opened.selection;
  const extra = (env['EVIDGATE_ATTACHMENT_DIRS'] ?? '')
    .split(delimiter)
    .map((directory) => directory.trim())
    .filter((directory) => directory.length > 0)
    .map((directory) => resolve(rootDir, directory));
  return createAttachmentUploader({
    env: {
      ...env,
      [envNames.apiUrl]: config.apiUrl,
      [envNames.project]: config.project,
      [envNames.spoolDir]: job.spoolDir,
      [delegationEnvName]: undefined,
    },
    dirs: [...outputDirs, ...extra],
    cwd: rootDir,
    ...(deps.fetch === undefined ? {} : { fetch: deps.fetch }),
  });
}

async function spawnTests(job: RunJob, opened: OpenedRun, shim: string): Promise<ChildRunResult> {
  const { config, env, io } = job.context;
  const { runId, disabledKinds } = opened.pointer;
  const broker = createUploadBroker({
    uploader: uploaderFor(job, opened),
    runId,
    producerId: localProducerId,
    disabledKinds: new Set(disabledKinds),
  });
  const result = await runChild({
    args: [opened.install.cliPath, 'test', ...opened.selection.testArgs, `--add-reporter=${shim}`],
    cwd: job.cwd,
    env: buildChildEnv(env, { ...childSettings(job), runId }),
    // `--json` owns stdout, so the developer's reporters write to stderr there.
    output: (text) => (config.json ? io.stderr(text) : io.stdout(text)),
    errorOutput: (text) => io.stderr(text),
    onMessage: broker.handle,
    guard: (stop) => {
      const guard = startShardGuard({
        config,
        deps: job.context.deps,
        io,
        runId,
        ...(job.args.build.shardMaxDuration === undefined
          ? {}
          : { limitSeconds: job.args.build.shardMaxDuration }),
        onStop: (reason) => {
          // A canceled run accepts no further attachment uploads.
          if (reason === 'canceled') void broker.close();
          stop(reason);
        },
      });
      return () => guard.stop();
    },
  });
  await broker.close();
  return result;
}

async function hasTestResults(spool: ProducerSpool): Promise<boolean> {
  for await (const { line } of spool.readAll()) {
    const event: unknown = JSON.parse(line);
    if (typeof event !== 'object' || event === null || !('type' in event)) continue;
    if (typeof event.type === 'string' && event.type.startsWith('test.')) return true;
  }
  return false;
}

/**
 * Whether the run's spool holds something to send. Run notes alone (a failed global setup or web
 * server) name no planned test, so the server would refuse them for ever: they are discarded and
 * the tests run again.
 */
export async function keepRecorded(job: RunJob, runId: string): Promise<boolean> {
  if (!(await listProducers(job.spoolDir, runId)).includes(localProducerId)) return false;
  const { spoolMaxBytes } = job.context.config.spoolSettings();
  const spool = await ProducerSpool.open({
    spoolDir: job.spoolDir,
    runId,
    producerId: localProducerId,
    maxBytes: spoolMaxBytes,
  });
  return await spool.withLock(
    async () => {
      if (await hasTestResults(spool)) return true;
      const stopped = await readStoppedBy(spool.directory);
      await spool.purge();
      if (stopped === undefined) return false;
      // Notes alone are dropped, but a timed-out shard stays timed-out on resume.
      await writeStoppedBy({ spoolDir: job.spoolDir, runId, producerId: localProducerId });
      return true;
    },
    { requireNoLiveWriter: true },
  );
}

/** Refuses a child that was stopped, or that recorded no test result under this run. */
async function checkRecorded(job: RunJob, runId: string, result: ChildRunResult): Promise<void> {
  if (result.interrupted || result.signal !== null) {
    const kept = await keepRecorded(job, runId);
    throw new CliError(`the test run ${runId} was stopped before it finished`, {
      code: 'interrupted',
      hint: kept ? resumeHint : 'no test result was recorded; run the same command again',
    });
  }
  const producers = await listProducers(job.spoolDir, runId);
  if (producers.some((producer) => producer !== localProducerId)) {
    throw new CliError(`run ${runId} was recorded under another producer id`, {
      code: 'invalid_config',
      hint: 'remove producer_id and run_id from the Evidgate reporter options for local runs',
    });
  }
  if (!(await keepRecorded(job, runId))) {
    const exit = `Playwright exited with code ${String(result.code)}`;
    throw new CliError(`${exit} and recorded no test result for run ${runId}`, {
      code: 'spool_missing',
      hint: 'fix the error above and run the same command again',
    });
  }
}

export interface ExecuteRunResult {
  /** Set when the guard stopped the child (cancel or shard time limit). */
  readonly stoppedBy?: GuardStopReason;
}

export async function executeRun(job: RunJob, opened: OpenedRun): Promise<ExecuteRunResult> {
  const { io } = job.context;
  const { runId, disabledKinds } = opened.pointer;
  // The reporter declares `capture_control: false`, so the run cannot stop Playwright
  // recording; only the upload of a disabled kind is withheld.
  io.stderr(
    'evidgate: capture follows your Playwright config, not the run; kinds the run disables ' +
      `are not uploaded: ${disabledKinds.length === 0 ? 'none' : disabledKinds.join(', ')}\n`,
  );
  const directory = await mkdtemp(join(tmpdir(), 'evidgate-run-'));
  try {
    const shim = await writeReporterShim(directory, opened.install.reporterPath);
    await requireSentPins(opened.selection.files, opened.selection.rootDir, opened.pins);
    const result = await spawnTests(job, opened, shim);
    if (result.stoppedBy === 'canceled') {
      // A canceled run sends nothing more: no spool send, no finalize, no uploads.
      return { stoppedBy: 'canceled' };
    }
    if (result.stoppedBy === 'shard_timeout') {
      // Persisted first so a resumed delivery still names the reason; the marker goes with
      // the spool purge after finalize. Run notes alone (global setup or web server, before
      // any test) cannot be finalized, so keepRecorded then purges them and keeps the marker.
      try {
        await writeStoppedBy({
          spoolDir: job.spoolDir,
          runId,
          producerId: localProducerId,
        });
      } catch {
        io.stderr(
          'evidgate: warning: the shard time limit fired but its marker could not be written\n',
        );
      }
      await keepRecorded(job, runId);
      return { stoppedBy: 'shard_timeout' };
    }
    await checkRecorded(job, runId, result);
    return {};
  } finally {
    await rm(directory, { recursive: true, force: true });
  }
}
