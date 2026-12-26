// Mutable state of the manual-run fixture scenario: seeded runs, staged upload artifacts and the
// idempotency table every write shares. Dev-only, like the rest of `core/dev-fixtures`.

import type { ManualRunCloseDto } from '@evidgate/sdk';
import { GeneratedCaseRegistry } from './fixture-generated-cases';
import { seedRuns } from './fixture-manual-run-seed-runs';
import {
  MANUAL_RUN_PROJECT,
  countsOf,
  syntheticId,
  type FileSeed,
  type RunCase,
  type RunRecord,
} from './fixture-manual-run-seed';

export interface StoredAnswer {
  readonly status: number;
  readonly body: unknown;
  readonly headers?: Readonly<Record<string, string>>;
}

export interface IdempotencyEntry {
  readonly canonical: string;
  readonly answer: StoredAnswer;
}

export interface ArtifactRecord {
  readonly artifactId: string;
  readonly runId: string;
  readonly runCaseId: string;
  readonly kind: 'screenshot' | 'video' | 'trace';
  readonly mediaType: string;
  readonly bytes: number;
  readonly sha256: string;
  readonly fileName: string | null;
  state: 'pending' | 'ready' | 'rejected';
  scanState: 'pending' | 'clean' | 'flagged' | null;
  failureCode: string | null;
  usedByResultId: string | null;
}

export interface ManualRunState {
  readonly projectId: string;
  readonly runs: RunRecord[];
  readonly artifacts: Map<string, ArtifactRecord>;
  readonly keys: Map<string, IdempotencyEntry>;
  readonly closeReceipts: Map<string, ManualRunCloseDto>;
  readonly summaryCalls: Map<string, number>;
  /** Minutes past the seed base for anything a write creates; never goes backwards. */
  clock: number;
  /** Counter for ids of created runs, results and artifacts. */
  counter: number;
  /** Test cases this session accepted from generation. */
  readonly generated: GeneratedCaseRegistry;
}

const CLOCK_BASE = Date.UTC(2026, 11, 24, 9, 0, 0);

/** An instant for a row a write creates, strictly after every earlier created row. */
export function nextInstant(state: ManualRunState): string {
  state.clock += 1;
  return new Date(CLOCK_BASE + state.clock * 60_000).toISOString();
}

function registerFile(
  state: ManualRunState,
  run: RunRecord,
  runCase: RunCase,
  file: FileSeed,
): void {
  state.artifacts.set(file.artifactId, {
    artifactId: file.artifactId,
    runId: run.runId,
    runCaseId: runCase.runCaseId,
    kind: file.kind,
    mediaType:
      file.kind === 'screenshot'
        ? 'image/png'
        : file.kind === 'video'
          ? 'video/mp4'
          : 'application/zip',
    bytes: file.bytes ?? 0,
    sha256: 'sha256:' + '11'.repeat(32),
    fileName: file.fileName,
    state:
      file.state === 'ready' || file.state === 'uploaded'
        ? 'ready'
        : file.state === 'rejected'
          ? 'rejected'
          : 'pending',
    scanState: file.scanState,
    failureCode: file.state === 'rejected' ? 'checksum_mismatch' : null,
    usedByResultId: runCase.result?.result_id ?? null,
  });
}

const RECEIPT_HASH = 'sha256:' + 'a4'.repeat(32);

/** The stored receipt of a closed run; repeated closes answer these same values. */
export function receiptOf(state: ManualRunState, run: RunRecord): ManualRunCloseDto {
  const stored = state.closeReceipts.get(run.runId);
  if (stored !== undefined) return stored;
  const receipt: ManualRunCloseDto = {
    run_id: run.runId,
    manual_evidence_revision_id:
      run.evidenceRevisionId ?? syntheticId('018f0000-0000-7000-8900', run.runId, 1),
    release_id: run.releaseId,
    content_hash: run.contentHash ?? RECEIPT_HASH,
    case_count: run.cases.length,
    without_result_count: countsOf(run.cases).not_executed,
  };
  state.closeReceipts.set(run.runId, receipt);
  return receipt;
}

/** Closes an open run and freezes its receipt; an already closed run keeps its receipt. */
export function closeRunState(state: ManualRunState, run: RunRecord): ManualRunCloseDto {
  if (run.state === 'open') {
    run.state = 'closed';
    run.closedAt = nextInstant(state);
    run.evidenceRevisionId = syntheticId('018f0000-0000-7000-8900', run.runId, 1);
    run.contentHash = RECEIPT_HASH;
  }
  return receiptOf(state, run);
}

export function createManualRunState(
  projectId: string = MANUAL_RUN_PROJECT,
  generated = new GeneratedCaseRegistry(),
): ManualRunState {
  const runs = seedRuns(projectId);
  const state: ManualRunState = {
    projectId,
    runs,
    artifacts: new Map(),
    keys: new Map(),
    closeReceipts: new Map(),
    summaryCalls: new Map(),
    clock: 0,
    counter: 0,
    generated,
  };
  for (const run of runs) {
    for (const row of run.cases) {
      for (const result of row.history) {
        for (const file of result.files) {
          registerFile(state, run, row, {
            artifactId: file.artifact_id,
            kind: file.kind,
            bytes: file.bytes,
            state: file.state,
            scanState: file.scan_state,
            fileName: file.file_name,
          });
        }
      }
    }
  }
  return state;
}
