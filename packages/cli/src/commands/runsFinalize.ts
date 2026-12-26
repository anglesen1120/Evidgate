// `evidgate runs finalize` declares one producer slot done and prints the 202
// reconcile-accepted state. The arbitrated values come from the CLI's own ack cursor, never
// from flags, so a finalize can never declare a sequence the server has not acknowledged.
// It runs under the same producer lock as `events send`, refuses a live writer before the
// cursor is read, and purges only after a 202.
import { ciBearer } from '../bearer.js';
import { resolveSpoolDir, spoolDirMissingError } from '../config.js';
import { CliError } from '../errors.js';
import { ExitCode } from '../exitCodes.js';
import { finalizeProducer } from '../slotFinalize.js';
import { ProducerSpool } from '../spool.js';
import { flagValue, requiredFlag } from './eventsSendArgs.js';

import type { StoppedByValue } from '../spoolStopMarker.js';
import type { CommandDefinition, ParsedValues } from './index.js';

/**
 * The usage-error hint `main.ts` attaches to its parse-level usage errors (`helpHint`
 * there, module-private). Repeated here so the command-level flag usage errors carry the
 * same pointer (contracts/cli.md §5 `usage` row); keep the two literals in sync.
 */
const helpHint = "run 'evidgate --help' for usage";
/** openapi `RunId`: path parameter `r`, `format: uuid`. */
const uuidPattern = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
/**
 * openapi `finalizeRun` `producer_id`: `^[A-Za-z0-9][A-Za-z0-9_.-]{0,127}$`. The same
 * shape is a safe spool path segment (`spool.ts` `assertValidSpoolId` is broader).
 */
const producerPattern = /^[A-Za-z0-9][A-Za-z0-9_.-]{0,127}$/;
/** openapi `finalizeRun` `shard`: an integer 1..256 (the 1-based manifest shard index). */
const minShard = 1;
const maxShard = 256;
/** Decimal digits with no leading zero and no sign; the range check follows. */
const shardDigitsPattern = /^[1-9][0-9]{0,2}$/;
/** openapi `finalizeRun` `manifest_hash`: `sha256:` + 64 lowercase hex (RFC 8785). */
const manifestHashPattern = /^sha256:[0-9a-f]{64}$/;
/** The `state` a 202 means: the slot is closed and reconciliation runs asynchronously. */
const reconcileAcceptedState = 'reconcile_accepted';

export const runsFinalizeCommand: CommandDefinition = {
  name: 'runs finalize',
  summary: 'finalize a producer slot once its events are acked',
  requireToken: true,
  // The spool root is required by the spool commands. Refusing it here — before the
  // `--verbose` config dump and before any token work — is the `quickstart` project-guard
  // pattern (contracts/cli.md §1/§10). Forcing the lazy `spoolSettings()` is what
  // makes a malformed `EVIDGATE_SPOOL_MAX_BYTES` this command's `invalid_config` and never
  // `runs create`'s or `auth login`'s.
  validateConfig: (config) => {
    if (config.spoolSettings().spoolDir === undefined) {
      throw spoolDirMissingError();
    }
  },
  options: {
    // `multiple: true` is what makes a repetition observable: with the default `false`
    // `parseArgs` keeps the last value and reports nothing, so `--producer a --producer b`
    // would quietly send `b` (contracts/cli.md §11).
    run: { type: 'string', multiple: true },
    producer: { type: 'string', multiple: true },
    shard: { type: 'string', multiple: true },
    'manifest-hash': { type: 'string', multiple: true },
    'keep-spool': { type: 'boolean', multiple: true },
    'stopped-by': { type: 'string', multiple: true },
  },
  run: async ({ config, io, values, deps, env }) => {
    // Flags first, token second: an invalid flag must not reach the network, and a
    // repeated flag (an array of two or more entries from `parseArgs`) is refused rather
    // than silently taking the last value.
    const runId = requiredFlag(values, 'run');
    if (!uuidPattern.test(runId)) {
      throw usageError('--run must be a UUID');
    }
    const producerId = requiredFlag(values, 'producer');
    if (!producerPattern.test(producerId)) {
      throw usageError('--producer must be 1..128 of [A-Za-z0-9_.-], starting alphanumeric');
    }
    const shard = parseShard(requiredFlag(values, 'shard'));
    const manifestHash = requiredFlag(values, 'manifest-hash');
    if (!manifestHashPattern.test(manifestHash)) {
      throw usageError('--manifest-hash must be sha256:<64 lowercase hex>');
    }
    const keepSpool = flagSwitch(values, 'keep-spool');
    const stoppedBy = stoppedByFlag(values);

    // Configuration before the token too: a missing spool directory is `missing_config`
    // (refused already in `validateConfig`) and costs no token exchange. The settings are
    // memoised by that pre-flight, and `resolveSpoolDir` makes a relative value
    // absolute, so the spool path never depends on a later `chdir` — the fallback
    // only narrows the type here.
    const settings = config.spoolSettings();
    const spoolDir = settings.spoolDir ?? resolveSpoolDir(env);
    const spool = await ProducerSpool.open({
      spoolDir,
      runId,
      producerId,
      // The run-directory cap is resolved by `validateConfig`; finalize never appends,
      // but `ProducerSpool` validates the value it is opened with.
      maxBytes: settings.spoolMaxBytes,
    });

    await finalizeProducer({
      server: config,
      bearer: ciBearer(config, deps),
      deps,
      io,
      spool,
      runId,
      producerId,
      shard,
      manifestHash,
      keepSpool,
      ...(stoppedBy === undefined ? {} : { stoppedBy }),
      report: ({ lastSequence, count }) => {
        if (config.json) {
          io.stdout(
            `${JSON.stringify({
              run_id: runId,
              producer_id: producerId,
              shard,
              last_sequence: lastSequence,
              count,
              manifest_hash: manifestHash,
              state: reconcileAcceptedState,
            })}\n`,
          );
        } else {
          io.stdout(
            `evidgate: finalized run=${runId} producer=${producerId} shard=${shard} ` +
              `last_sequence=${lastSequence} count=${count}; ` +
              'reconcile accepted (asynchronous)\n',
          );
        }
      },
    });
    return ExitCode.Ok;
  },
};

function usageError(message: string): CliError {
  return new CliError(message, { code: 'usage', hint: helpHint });
}

/** `--stopped-by` is the closed value `shard_timeout`; a repetition or another word refuses. */
function stoppedByFlag(values: ParsedValues): StoppedByValue | undefined {
  const raw = flagValue(values, 'stopped-by');
  if (raw === undefined) {
    return undefined;
  }
  if (raw !== 'shard_timeout') {
    throw usageError('--stopped-by must be shard_timeout');
  }
  return raw;
}

export function flagSwitch(values: ParsedValues, flag: string): boolean {
  const value = values[flag];
  if (value === undefined) {
    return false;
  }
  if (typeof value === 'boolean') {
    return value;
  }
  if (!Array.isArray(value)) {
    throw usageError(`--${flag} must be a flag without a value`);
  }
  if (value.length !== 1) {
    throw usageError(`--${flag} may be given only once`);
  }
  const [only] = value;
  if (typeof only !== 'boolean') {
    throw usageError(`--${flag} must be a flag without a value`);
  }
  return only;
}

/**
 * `--shard` is the slot's own 1-based manifest index: decimal digits with no sign and no
 * leading zero, then the openapi range 1..256. `Number` of the digits is exact here
 * because the pattern caps the value at three digits.
 */
export function parseShard(raw: string): number {
  if (!shardDigitsPattern.test(raw)) {
    throw usageError(`--shard must be an integer from ${minShard} to ${maxShard}`);
  }
  const shard = Number(raw);
  if (shard < minShard || shard > maxShard) {
    throw usageError(`--shard must be an integer from ${minShard} to ${maxShard}`);
  }
  return shard;
}

/** The errno code of a filesystem failure, or `unknown` — never the message or a path. */
