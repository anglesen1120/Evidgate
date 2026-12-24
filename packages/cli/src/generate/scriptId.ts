// The identity of a generated script, derived from what it was generated from. The server
// derives the same value from the registered body and refuses a mismatch, so the CLI and the
// server must agree byte for byte (contracts/openapi.yaml `registerGeneratedScript`).
import { createHash } from 'node:crypto';

/** Versioned and part of the preimage, so a later change cannot reuse an id for other bytes. */
const preimageVersion = 'evidgate.generated-script.v1';
/** The marker line of a generated script is this followed by its id. */
export const scriptMarkerPrefix = '// evidgate.script: ';

export interface ScriptIdentityInput {
  readonly orgId: string;
  readonly projectId: string;
  readonly caseId: string;
  readonly caseVersionNo: number;
  readonly environmentKey: string;
  readonly environmentRevisionHash: string;
  /** The script text after its first (header) line. */
  readonly body: string;
}

export interface ScriptIdentity {
  /** The registration `Idempotency-Key`: the SHA-256 of the preimage in lowercase hex. */
  readonly fingerprint: string;
  readonly scriptId: string;
  /** The full file text: the header line followed by the body. */
  readonly content: string;
  /** `sha256:` plus the lowercase hex SHA-256 of the UTF-8 content. */
  readonly contentHash: string;
}

function sha256Hex(data: string | Uint8Array): string {
  return createHash('sha256').update(data).digest('hex');
}

/** `sha256:` plus the lowercase hex SHA-256 of the bytes (a string counts as UTF-8). */
export function contentHashOf(data: string | Uint8Array): string {
  return `sha256:${sha256Hex(data)}`;
}

/** The id is the first 16 hash bytes as a version-8, variant-10 UUID (big-endian). */
function uuidFromFingerprint(fingerprint: string): string {
  const bytes = Buffer.from(fingerprint.slice(0, 32), 'hex');
  bytes[6] = ((bytes[6] ?? 0) & 0x0f) | 0x80;
  bytes[8] = ((bytes[8] ?? 0) & 0x3f) | 0x80;
  const hex = bytes.toString('hex');
  return [
    hex.slice(0, 8),
    hex.slice(8, 12),
    hex.slice(12, 16),
    hex.slice(16, 20),
    hex.slice(20, 32),
  ].join('-');
}

export function deriveScriptIdentity(input: ScriptIdentityInput): ScriptIdentity {
  const preimage = [
    preimageVersion,
    input.orgId.toLowerCase(),
    input.projectId.toLowerCase(),
    input.caseId.toLowerCase(),
    String(input.caseVersionNo),
    input.environmentKey,
    input.environmentRevisionHash,
    sha256Hex(input.body),
  ].join('\n');
  const fingerprint = sha256Hex(preimage);
  const scriptId = uuidFromFingerprint(fingerprint);
  const content = `${scriptMarkerPrefix}${scriptId}\n${input.body}`;
  return { fingerprint, scriptId, content, contentHash: contentHashOf(content) };
}
