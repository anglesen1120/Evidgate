// Seed runs, pinned cases, results and linked files of the manual-run fixture scenario. Synthetic
// data only: names, labels and notes are invented, and the two markup cases carry HTML-like text
// and bidi controls on purpose.
//
// Dev-only, like the rest of `core/dev-fixtures`: see the module comment of `fixture-toggles.ts`.

import type { ManualRunCaseContent, ManualRunCaseDto } from '@evidgate/sdk';
import type {
  ManualOutcomeCountsDto,
  ManualResultDto,
  ManualResultFileDto,
  OutcomeStatus,
} from './fixture-manual-run-types';

/** The project every seeded run belongs to (the Storefront fixture project). */
export const MANUAL_RUN_PROJECT = '018f0000-0000-7000-8000-000000000011';
/** The owner membership of `memberships-list`, so a recorded result names a listed member. */
export const MANUAL_RUN_EXECUTOR = '018f0000-0000-7000-8000-0000000000c1';
export const MANUAL_ENV_REVISION = '018f0000-0000-7000-8000-0000000000c1';
export const MANUAL_RELEASE_ACTIVE = '018f0000-0000-7000-8000-000000000091';
export const MANUAL_RELEASE_DRAFT = '018f0000-0000-7000-8000-0000000000d1';
export const MANUAL_RELEASE_UNKNOWN = '018f0000-0000-7000-8000-0000000000d2';
export const MANUAL_RELEASE_UNREADABLE = '018f0000-0000-7000-8000-0000000000d3';

/** Run ids the specs open directly; each names the state it seeds. */
export const RUN_OPEN = '018f0000-0000-7000-8100-000000000001';
export const RUN_CLOSED = '018f0000-0000-7000-8100-000000000002';
export const RUN_BOUND = '018f0000-0000-7000-8100-000000000003';
export const RUN_BIG = '018f0000-0000-7000-8100-000000000004';
export const RUN_MARKUP = '018f0000-0000-7000-8100-000000000005';
export const RUN_LINKED = '018f0000-0000-7000-8100-000000000006';
export const RUN_BIG_CLOSED = '018f0000-0000-7000-8100-000000000007';
export const RUN_EMPLOYEE_ANY = '018f0000-0000-7000-8100-000000000008';
export const RUN_DRAFT_BOUND = '018f0000-0000-7000-8100-000000000009';
export const RUN_CLOSED_BOUND = '018f0000-0000-7000-8100-000000000010';

export const SEED_HASH = 'sha256:' + 'c7'.repeat(32);
export const SEED_EVIDENCE_REVISION = '018f0000-0000-7000-8100-00000000e001';

/**
 * A deterministic RFC 4122-shaped id built from a seed string and a counter: the prefix is the
 * first four groups (8-4-4-4), the seed fills the last 12 hex digits.
 */
export function syntheticId(prefix: string, seed: string, n: number): string {
  let h1 = 0x811c9dc5;
  for (let i = 0; i < seed.length; i += 1) h1 = Math.imul(h1 ^ seed.charCodeAt(i), 0x01000193);
  let state = (h1 ^ (n * 0x9e3779b1)) >>> 0;
  let hex = '';
  for (let i = 0; i < 4; i += 1) {
    state = (Math.imul(state ^ (state >>> 15), 0x85ebca6b) + i) >>> 0;
    hex += state.toString(16).padStart(8, '0');
  }
  return `${prefix}-${hex.slice(0, 12)}`;
}

export function runCaseId(runId: string, position: number): string {
  return syntheticId('018f0000-0000-7000-8200', runId + ':' + position, position);
}

export interface CaseSeed {
  readonly title: string;
  readonly code?: string;
  readonly precondition?: string;
  readonly steps?: readonly {
    readonly action: string;
    readonly expected: string;
    readonly data?: string;
  }[];
}

export interface FileSeed {
  readonly artifactId: string;
  readonly kind: 'screenshot' | 'video' | 'trace';
  readonly bytes: number | null;
  readonly state: ManualResultFileDto['state'];
  readonly scanState: ManualResultFileDto['scan_state'];
  readonly fileName: string | null;
}

export interface ResultSeed {
  readonly status: OutcomeStatus;
  readonly note?: string;
  readonly at?: string;
  readonly files?: readonly FileSeed[];
}

export interface RunCase {
  readonly runCaseId: string;
  readonly manualTestCaseId: string;
  readonly authoringVersionId: string;
  readonly versionNo: number;
  readonly position: number;
  readonly content: ManualRunCaseContent;
  result: ManualResultDto | null;
  /** Every appended result, oldest first; `result` is the last one. */
  readonly history: ManualResultDto[];
}

export interface RunRecord {
  readonly runId: string;
  readonly projectId: string;
  readonly name: string;
  readonly buildLabel: string;
  state: 'open' | 'closed';
  readonly environmentRevisionId: string | null;
  releaseId: string | null;
  readonly createdAt: string;
  closedAt: string | null;
  evidenceRevisionId: string | null;
  contentHash: string | null;
  readonly cases: RunCase[];
}

const BASE = Date.UTC(2026, 11, 1, 8, 0, 0);
export const at = (minutes: number): string => new Date(BASE + minutes * 60_000).toISOString();

/** The stored `manual_test_case` content as the server serves it; a case has at least one step. */
export function contentOf(seed: CaseSeed, position: number): ManualRunCaseContent {
  const steps = seed.steps ?? stepsFor(position);
  return {
    checklist_item_id: syntheticId('018f0000-0000-7000-8700', seed.title, position),
    code: seed.code ?? `MR-${String(position).padStart(3, '0')}`,
    title: seed.title,
    description: null,
    precondition: seed.precondition ?? null,
    steps: { steps: steps.map((step, index) => ({ no: index + 1, ...step })) },
    priority: 'medium',
    state: 'approved',
  };
}

export function stepsFor(n: number) {
  return [
    {
      action: `Open the checkout page of store ${n}`,
      expected: 'The page loads with the cart summary',
      data: `cart-${n}`,
    },
    {
      action: `Apply the coupon from fixture ${n}`,
      expected: 'The discount line matches the coupon',
    },
  ];
}

function buildCase(runId: string, position: number, seed: CaseSeed): RunCase {
  return {
    runCaseId: runCaseId(runId, position),
    manualTestCaseId: syntheticId('018f0000-0000-7000-8300', runId + ':case:' + position, position),
    authoringVersionId: syntheticId(
      '018f0000-0000-7000-8400',
      runId + ':ver:' + position,
      position,
    ),
    versionNo: 1 + (position % 4),
    position,
    content: contentOf(seed, position),
    result: null,
    history: [],
  };
}

/** Appends one result to a seeded case, keeping the same sequence rules the scenario applies. */
export function appendResult(
  runCase: RunCase,
  runId: string,
  seed: ResultSeed,
  sequence: number,
): ManualResultDto {
  const resultId = syntheticId(
    '018f0000-0000-7000-8500',
    runId + ':' + runCase.position + ':' + sequence,
    sequence,
  );
  const files: ManualResultFileDto[] = (seed.files ?? []).map((file) => ({
    artifact_id: file.artifactId,
    kind: file.kind,
    bytes: file.bytes,
    state: file.state,
    scan_state: file.scanState,
    file_name: file.fileName,
  }));
  const dto: ManualResultDto = {
    result_id: resultId,
    run_case_id: runCase.runCaseId,
    status: seed.status,
    note: seed.note ?? null,
    executed_by: MANUAL_RUN_EXECUTOR,
    executed_at: seed.at ?? at(sequence * 3 + runCase.position),
    sequence,
    files,
  };
  runCase.history.push(dto);
  runCase.result = dto;
  return dto;
}

export function countsOf(cases: readonly RunCase[]): ManualOutcomeCountsDto {
  const counts: ManualOutcomeCountsDto = {
    total: cases.length,
    passed: 0,
    failed: 0,
    blocked: 0,
    skipped: 0,
    not_executed: 0,
  };
  for (const row of cases) {
    counts[row.result?.status ?? 'not_executed'] += 1;
  }
  return counts;
}

export function runDto(row: RunCase): ManualRunCaseDto {
  return {
    run_case_id: row.runCaseId,
    manual_test_case_id: row.manualTestCaseId,
    authoring_version_id: row.authoringVersionId,
    version_no: row.versionNo,
    position: row.position,
    content: row.content,
    latest_result: row.result,
  };
}

/** A seeded case pool for the explicit-cases selection mode; the codes match the picker's rows. */
export const POOL_CASE_IDS: readonly string[] = Array.from({ length: 40 }, (_, index) =>
  syntheticId('018f0000-0000-7000-8600', 'pool', index + 1),
);

export function seedPoolCases(runId: string, seeds: readonly CaseSeed[]): RunCase[] {
  return seeds.map((seed, index) => {
    const row = buildCase(runId, index + 1, seed);
    const poolId = POOL_CASE_IDS[index];
    return poolId === undefined ? row : { ...row, manualTestCaseId: poolId };
  });
}

export function seedResultFor(
  cases: readonly RunCase[],
  plans: ReadonlyMap<number, ResultSeed[]>,
  runId: string,
): void {
  for (const [position, results] of plans) {
    const row = cases.find((candidate) => candidate.position === position);
    if (!row) continue;
    for (const [index, result] of results.entries()) appendResult(row, runId, result, index + 1);
  }
}

const FILE_BASE = '018f0000-0000-7000-8700-';

export function file(n: number, overrides: Partial<FileSeed> = {}): FileSeed {
  return {
    artifactId: `${FILE_BASE}${String(n).padStart(12, '0')}`,
    kind: 'screenshot',
    bytes: 2048 + n * 17,
    state: 'ready',
    scanState: 'clean',
    fileName: `evidence-${n}.png`,
    ...overrides,
  };
}

export const LINKED_FILE_CLEAN = file(1).artifactId;
export const LINKED_FILE_PENDING = file(2).artifactId;
export const LINKED_FILE_FLAGGED = file(3).artifactId;
export const LINKED_FILE_REJECTED = file(4).artifactId;
export const LINKED_FILE_DELETED = file(5).artifactId;
export const LINKED_FILE_UPLOADED = file(6).artifactId;
export const LINKED_FILE_SENSITIVE = file(7).artifactId;
