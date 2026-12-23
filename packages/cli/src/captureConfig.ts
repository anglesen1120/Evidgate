// The run's capture configuration document (`config.v1`, contracts/adapter/config.v1.json)
// as the CLI handles it: the answer of `runs create` and the file `artifacts upload` reads
// are both server-assembled text, so each is validated against the packaged schema and tied
// to ONE run id before anything is used. The CLI reads only the per-kind `capture_enabled`
// switch; it applies no redaction rule and never builds a pattern from `name_pattern`.
import { readFileBounded } from './boundedFile.js';
import { loadPackagedContractSchemas } from './packagedSchemas.js';

/** The schema's own `x-max-bytes`: a larger file or document is refused before it is parsed. */
export const maxCaptureConfigBytes = 131_072;

/** A validated document: its canonical text, its run and which kinds are switched off. */
export interface CaptureConfig {
  readonly text: string;
  readonly runId: string;
  readonly disabledKinds: ReadonlySet<string>;
}

/** Why a document was refused. No server text is carried. */
export type CaptureConfigRefusal = 'invalid' | 'foreign_run' | 'unreadable';

export type CaptureConfigResult =
  | { readonly ok: true; readonly config: CaptureConfig }
  | { readonly ok: false; readonly refusal: CaptureConfigRefusal };

/**
 * Validates `body` as `config.v1` and requires its `run_id` to equal `expectedRunId`
 * (case-insensitive: a UUID has no canonical case on the wire).
 */
export function parseCaptureConfig(
  body: string | Uint8Array,
  expectedRunId: string,
): CaptureConfigResult {
  const result = loadPackagedContractSchemas().validate('config.v1', body);
  if (result.errors.length > 0) {
    return { ok: false, refusal: 'invalid' };
  }
  const text = typeof body === 'string' ? body : new TextDecoder().decode(body);
  const document = JSON.parse(text) as {
    run_id: string;
    kinds: Record<string, { capture_enabled: boolean }>;
  };
  if (document.run_id.toLowerCase() !== expectedRunId.toLowerCase()) {
    return { ok: false, refusal: 'foreign_run' };
  }
  const disabledKinds = new Set(
    Object.entries(document.kinds)
      .filter(([, policy]) => !policy.capture_enabled)
      .map(([kind]) => kind),
  );
  return { ok: true, config: { text, runId: document.run_id, disabledKinds } };
}

/** The 201 body's `config` member, re-serialised: it arrives as parsed JSON, or not at all. */
export function parseCreatedCaptureConfig(data: unknown, runId: string): CaptureConfigResult {
  const member =
    typeof data === 'object' && data !== null ? (data as Record<string, unknown>)['config'] : null;
  if (typeof member !== 'object' || member === null || Array.isArray(member)) {
    return { ok: false, refusal: 'invalid' };
  }
  return parseCaptureConfig(JSON.stringify(member), runId);
}

/** Reads and validates a config file for `runId`, capped at `maxCaptureConfigBytes`. */
export async function readCaptureConfigFile(
  path: string,
  runId: string,
): Promise<CaptureConfigResult> {
  const read = await readFileBounded(path, maxCaptureConfigBytes);
  if (!read.ok) {
    return { ok: false, refusal: 'unreadable' };
  }
  return parseCaptureConfig(read.bytes, runId);
}
