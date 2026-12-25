// Sends what the reporter spooled, finalizes the slot and prints the result. A fresh run and
// a resumed one take the same path, so neither can report what the other would not.
import { createEnvelopeValidator } from '../batchEnvelope.js';
import { ciBearer } from '../bearer.js';
import { CliError } from '../errors.js';
import { finalizeProducer } from '../slotFinalize.js';
import { ProducerSpool } from '../spool.js';
import { drainProducers } from '../spoolDrain.js';

import { localProducerId, resumeHint } from './executeRun.js';
import { deletePointer } from './runPointer.js';
import { countRun, formatRunReport } from './runSummary.js';

import type { GuardStopReason } from './guard.js';
import type { CreatedPointer, RunJob } from './openRun.js';
import type { RunCounts } from './runSummary.js';

/** Keeps the server's or the spool's own code, and says how to go on from here. */
function resumable(error: unknown, directory: string): unknown {
  if (!(error instanceof CliError)) return error;
  return new CliError(error.message, {
    code: error.code,
    hint:
      `${error.hint === undefined ? '' : `${error.hint}; `}${resumeHint}, or delete ` +
      `'${directory}/pointer.json' to abandon the run`,
    ...(error.requestId === undefined ? {} : { requestId: error.requestId }),
    ...(error.details === undefined ? {} : { details: error.details }),
  });
}

async function send(
  job: RunJob,
  pointer: CreatedPointer,
  stoppedBy: GuardStopReason | undefined,
): Promise<RunCounts & { duplicates: number }> {
  const { config, io, deps } = job.context;
  const { runId, manifestHash } = pointer;
  const { spoolMaxBytes, sendDeadlineMs } = config.spoolSettings();
  const producer = { spoolDir: job.spoolDir, runId, maxBytes: spoolMaxBytes };
  const spool = await ProducerSpool.open({
    ...producer,
    producerId: localProducerId,
    // A timeout with nothing recorded still finalizes with stopped_by, so there may be no
    // spool directory yet.
    ...(stoppedBy === undefined ? {} : { createIfMissing: true }),
  });
  // Counted before the finalize removes the spool.
  const counts = await countRun(spool.readAll());
  const delivery = { server: config, bearer: ciBearer(config, deps) };
  const reports = await drainProducers({
    ...producer,
    ...delivery,
    onlyProducer: localProducerId,
    sendDeadlineMs,
    validate: createEnvelopeValidator(),
    seams: deps,
  });
  await finalizeProducer({
    ...delivery,
    deps,
    io,
    spool,
    runId,
    producerId: localProducerId,
    shard: 1,
    manifestHash,
    keepSpool: false,
    ...(stoppedBy === undefined ? {} : { stoppedBy: 'shard_timeout' }),
    report: () => undefined,
  });
  return { ...counts, duplicates: reports.reduce((sum, report) => sum + report.duplicates, 0) };
}

export async function deliverRun(
  job: RunJob,
  pointer: CreatedPointer,
  resumed: boolean,
  stoppedBy?: GuardStopReason,
): Promise<void> {
  const { config, io } = job.context;
  const stopped = stoppedBy === 'shard_timeout' ? stoppedBy : undefined;
  let sent: RunCounts & { duplicates: number };
  try {
    sent = await send(job, pointer, stopped);
  } catch (error) {
    // A closed run takes nothing more, so the next invocation starts a new one.
    if (error instanceof CliError && error.code === 'run_closed') {
      await deletePointer(job.directory);
      throw error;
    }
    throw resumable(error, job.directory);
  }
  await deletePointer(job.directory);
  const { runId, selected, planned } = pointer;
  io.stdout(formatRunReport({ ...sent, runId, selected, planned, resumed }, config.json));
}
