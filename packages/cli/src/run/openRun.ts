// Everything up to a run the server knows: select, declare, upload, create. The pointer is
// written before the create request, so a crash anywhere later reaches the same run again.
import { randomBytes } from 'node:crypto';

import type { CreateRunRequest, ScriptRevisionPin } from '@evidgate/sdk';

import { getToken } from '../auth/getToken.js';
import { fetchExecutionPlan, planManifest } from '../commands/manifestsBuild.js';
import { uploadManifest } from '../commands/manifestsUpload.js';
import { requestRun } from '../commands/runsCreate.js';
import { parseCreatedCaptureConfig } from '../captureConfig.js';
import { CliError } from '../errors.js';

import { buildChildEnv } from './childEnv.js';
import { locatePlaywright } from './playwrightLocate.js';
import { pinRunScripts, samePins } from './runPins.js';
import { selectionDigest, writePointer } from './runPointer.js';
import { localManifestRefusal, selectTests } from './selection.js';

import type { PlaywrightInstall } from './playwrightLocate.js';
import type { RunArgs } from './runArgs.js';
import type { RunPointer } from './runPointer.js';
import type { Selection } from './selection.js';
import type { CommandContext } from '../commands/index.js';

/** One invocation of `run`, with its configuration resolved. */
export interface RunJob {
  readonly context: CommandContext;
  readonly args: RunArgs;
  readonly cwd: string;
  readonly spoolDir: string;
  /** Holds the pointer of the unfinished run. */
  readonly directory: string;
}

/** A pointer this invocation declared before any create: it carries the delivery members. */
type PinnedPointer = RunPointer & {
  readonly origin: 'local';
  readonly pins: readonly ScriptRevisionPin[];
};

export type CreatedPointer = RunPointer & { readonly runId: string };

export interface OpenedRun {
  readonly pointer: CreatedPointer;
  readonly install: PlaywrightInstall;
  readonly selection: Selection;
  /** The approved script pins the create request carried. */
  readonly pins: readonly ScriptRevisionPin[];
  /** The run already existed: an earlier invocation started it. */
  readonly resumed: boolean;
}

export function childSettings(job: RunJob): {
  apiUrl: string;
  project: string;
  spoolDir: string;
  targetEnv: string;
  spoolMaxBytes: number;
} {
  const { config } = job.context;
  return {
    apiUrl: config.apiUrl,
    project: config.project,
    spoolDir: job.spoolDir,
    targetEnv: job.args.targetEnv,
    spoolMaxBytes: config.spoolSettings().spoolMaxBytes,
  };
}

/** Builds and uploads the manifest of exactly the selected tests. */
async function declare(
  job: RunJob,
  selection: Selection,
  token: string,
  pins: readonly ScriptRevisionPin[],
): Promise<PinnedPointer> {
  const { config, deps } = job.context;
  const plan = await fetchExecutionPlan(config, token, job.args.suiteRevision, deps);
  let manifest: { text: string; executions: number };
  try {
    manifest = planManifest(plan, selection.tests, job.args.build, 'selected-members');
  } catch (error) {
    throw localManifestRefusal(error);
  }
  const body = new TextEncoder().encode(manifest.text);
  const accepted = await uploadManifest(config, token, body, deps);
  return {
    manifestId: accepted.manifestId,
    manifestHash: accepted.manifestHash,
    idempotencyKey: randomBytes(32).toString('hex'),
    selected: manifest.executions,
    planned: plan.members.length,
    selection: selectionDigest(job.args, job.cwd),
    disabledKinds: [],
    origin: 'local',
    pins,
  };
}

/** The create body; member order matches the one `runs create` sends. */
function createBody(pointer: PinnedPointer): CreateRunRequest {
  return {
    manifest_id: pointer.manifestId,
    origin: pointer.origin,
    ...(pointer.pins.length === 0 ? {} : { script_revisions: [...pointer.pins] }),
  };
}

/** The kinds the run's capture configuration switches off; a foreign or bad one refuses. */
function disabledKinds(data: unknown, runId: string): readonly string[] {
  if (typeof data !== 'object' || data === null || !('config' in data)) return [];
  const parsed = parseCreatedCaptureConfig(data, runId);
  if (parsed.ok) return [...parsed.config.disabledKinds];
  throw new CliError('the run create response carried no usable capture config', {
    code: 'run_not_created',
  });
}

/** Creates the run, or replays the create of an unfinished one and gets the same run. */
async function create(job: RunJob, pointer: PinnedPointer, token: string): Promise<CreatedPointer> {
  const { config, deps } = job.context;
  const body = createBody(pointer);
  const key = pointer.idempotencyKey;
  const created = await requestRun(config, token, body, key, deps, 'run_not_created');
  const foreign = pointer.runId !== undefined && pointer.runId !== created.runId;
  if (foreign || created.state !== 'queued') {
    throw new CliError('the run create answer names a run this spool did not open', {
      code: 'run_mismatch',
      hint: `delete '${job.directory}/pointer.json' to start a new run`,
    });
  }
  return {
    ...pointer,
    runId: created.runId,
    disabledKinds: disabledKinds(created.data, created.runId),
  };
}

export async function openRun(job: RunJob, previous: RunPointer | undefined): Promise<OpenedRun> {
  const { config, deps, env, io } = job.context;
  const childEnv = buildChildEnv(env, childSettings(job));
  const install = await locatePlaywright(job.cwd, job.args.config, childEnv);
  const selection = await selectTests({
    install,
    args: job.args,
    cwd: job.cwd,
    env: childEnv,
    errorOutput: (text) => io.stderr(text),
  });
  const pins = await pinRunScripts(selection.files, selection.rootDir, (text) => io.stderr(text));
  const { token } = await getToken(config, deps);
  const declared = await declare(job, selection, token, pins);
  // A pointer of an older CLI that recorded no pins is never replayed with the new body.
  const sameDelivery = previous?.origin === 'local' && samePins(previous.pins, pins);
  const same = previous?.manifestHash === declared.manifestHash && sameDelivery;
  if (!same && previous?.runId !== undefined) {
    io.stderr(
      `evidgate: warning: the selection changed, so the unfinished run ${previous.runId} is ` +
        'left for the server deadline to close\n',
    );
  }
  // A legacy pointer never resumes a create, so the key is never reused with the new body.
  const pending: PinnedPointer =
    same && previous !== undefined
      ? { ...previous, selection: declared.selection, origin: declared.origin, pins: declared.pins }
      : declared;
  await writePointer(job.directory, pending);
  const pointer = await create(job, pending, token);
  await writePointer(job.directory, pointer);
  return { pointer, install, selection, pins, resumed: same };
}
