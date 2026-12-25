// `events send`'s drain: the shared drain signed with the CI ingest token, plus the command's own
// output.
import { ciBearer } from '../bearer.js';
import { ExitCode } from '../exitCodes.js';
import { drainProducers, type ProducerReport } from '../spoolDrain.js';

import type { ResolvedConfig } from '../config.js';
import type { ExchangeDeps } from '../auth/exchange.js';
import type { CommandContext } from './index.js';
import type { EventsSendSeams } from './eventsSendTypes.js';

/** Everything the drain needs; the command has already resolved the deadline and the cap. */
export interface DrainCommandOptions {
  readonly config: ResolvedConfig;
  readonly runId: string;
  readonly onlyProducer: string | undefined;
  readonly spoolDir: string;
  readonly maxBytes: number;
  /** The one send deadline, already resolved by the command's `validateConfig`. */
  readonly sendDeadlineMs: number;
  readonly validate: (line: string, sequence: number) => void;
  readonly io: CommandContext['io'];
  readonly seams: EventsSendSeams;
  readonly deps: ExchangeDeps;
}

/** The drain: one producer at a time, each send under that producer's exclusive lock. */
export async function drain(o: DrainCommandOptions): Promise<ExitCode> {
  const { config, deps, io, ...options } = o;
  const shared = { ...options, server: config, bearer: ciBearer(config, deps) };
  const reports = await drainProducers(shared, (report) => {
    if (!config.json) {
      io.stdout(
        `evidgate: sent run=${o.runId} producer=${report.producerId} batches=${report.batches} ` +
          `accepted=${report.accepted} duplicate=${report.duplicates}\n`,
      );
    }
  });
  reportSummary(o, reports);
  return ExitCode.Ok;
}

/** The invocation's summary: one JSON object, or the "nothing to send" line. */
function reportSummary(o: DrainCommandOptions, reports: readonly ProducerReport[]): void {
  const batches = reports.reduce((sum, report) => sum + report.batches, 0);
  const accepted = reports.reduce((sum, report) => sum + report.accepted, 0);
  const duplicates = reports.reduce((sum, report) => sum + report.duplicates, 0);
  if (o.config.json) {
    o.io.stdout(
      `${JSON.stringify({
        run_id: o.runId,
        producers: reports.map((report) => ({
          producer_id: report.producerId,
          batches: report.batches,
          accepted: report.accepted,
          duplicates: report.duplicates,
        })),
        batches,
        accepted,
        duplicates,
      })}\n`,
    );
    return;
  }
  if (reports.length === 0) {
    o.io.stdout(`evidgate: nothing to send run=${o.runId}\n`);
  }
}
