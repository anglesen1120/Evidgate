// Runs the developer's tests for an opened run. The process gets no credential: the reporter
// spools events to disk and asks this process to upload attachments.
import { mkdtemp, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { delimiter, join, resolve } from 'node:path';

import { createAttachmentUploader } from '../attachmentUpload.js';
import { CliError } from '../errors.js';
import { listProducers } from '../spool.js';
import { delegationEnvName } from '../uploadDelegation.js';
import { envNames } from '../configEnv.js';

import { createUploadBroker } from './attachmentBroker.js';
import { buildChildEnv } from './childEnv.js';
import { runChild } from './childProcess.js';
import { childSettings } from './openRun.js';
import { writeReporterShim } from './reporterShim.js';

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
  });
  await broker.close(result.interrupted || result.signal !== null);
  return result;
}

/** Refuses a child that was stopped, or that recorded nothing under this run. */
async function checkRecorded(job: RunJob, runId: string, result: ChildRunResult): Promise<void> {
  if (result.interrupted || result.signal !== null) {
    throw new CliError(`the test run ${runId} was stopped before it finished`, {
      code: 'interrupted',
      hint: resumeHint,
    });
  }
  const producers = await listProducers(job.spoolDir, runId);
  if (producers.some((producer) => producer !== localProducerId)) {
    throw new CliError(`run ${runId} was recorded under another producer id`, {
      code: 'invalid_config',
      hint: 'remove producer_id and run_id from the Evidgate reporter options for local runs',
    });
  }
  if (producers.length === 0) {
    throw new CliError(
      `Playwright exited with code ${String(result.code)} and recorded nothing for run ${runId}`,
      { code: 'spool_missing', hint: 'fix the error above and run the same command again' },
    );
  }
}

export async function executeRun(job: RunJob, opened: OpenedRun): Promise<void> {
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
    const result = await spawnTests(job, opened, shim);
    await checkRecorded(job, runId, result);
  } finally {
    await rm(directory, { recursive: true, force: true });
  }
}
