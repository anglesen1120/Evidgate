// Create, record, close, bind and summary of the manual-run fixture scenario. Validation runs
// before the idempotent write so a refusal stores nothing; a closed run answers its stored
// receipt on every later close.
//
// Dev-only, like the rest of `core/dev-fixtures`.

import type { HttpRequest } from '@angular/common/http';
import type { FixtureEntry } from './fixture-catalog';
import { AUTHORING_CASES } from './fixture-authoring-cases';
import { commonRefusal, refuse, reply } from './fixture-manual-run-answers';
import { keyedWrite } from './fixture-manual-run-keyed';
import {
  closeRunState,
  nextInstant,
  type ArtifactRecord,
  type ManualRunState,
  type StoredAnswer,
} from './fixture-manual-run-state';
import {
  MANUAL_ENV_REVISION,
  MANUAL_RELEASE_ACTIVE,
  MANUAL_RELEASE_DRAFT,
  MANUAL_RELEASE_UNKNOWN,
  MANUAL_RELEASE_UNREADABLE,
  MANUAL_RUN_EXECUTOR,
  POOL_CASE_IDS,
  countsOf,
  runCaseId,
  syntheticId,
  type RunCase,
  type RunRecord,
} from './fixture-manual-run-seed';
import { poolCaseContent } from './fixture-manual-run-seed-runs';
import type { ManualOutcomeCountsDto, ManualResultDto } from './fixture-manual-run-types';
import { objectBody } from './fixture-requirements';

const STATUSES = ['passed', 'failed', 'blocked', 'skipped'] as const;
const NOTE_MAX = 4_000;
const CASE_MAX = 500;
const RELEASE_ACTIVE_SECOND = '018f0000-0000-7000-8000-000000000092';

function isUuid(value: unknown): value is string {
  return (
    typeof value === 'string' &&
    /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(value)
  );
}

function caseStateOf(id: string): 'approved' | 'draft' | 'retired' | 'unknown' {
  const known = AUTHORING_CASES.find((row) => row.case_id === id);
  if (known !== undefined) return known.state;
  const bulk = /^018f0000-0000-7000-8000-(\d{12})$/.exec(id);
  if (bulk?.[1]) {
    const index = Number(bulk[1]) - 1000;
    if (index >= 0 && index < 205)
      return AUTHORING_CASES[index % AUTHORING_CASES.length]?.state ?? 'unknown';
  }
  return 'unknown';
}

interface SelectionOutcome {
  readonly taken: string[];
  readonly retired: number;
  readonly notApproved: number;
  readonly refusal?: FixtureEntry;
}

function resolveSelection(
  request: HttpRequest<unknown>,
  operation: string,
  body: Readonly<Record<string, unknown>>,
): SelectionOutcome | FixtureEntry {
  const selection = body['selection'];
  if (selection === null || typeof selection !== 'object' || Array.isArray(selection)) {
    return refuse(request, operation, 422, 'request_invalid', [
      { path: '/selection', reason: 'required' },
    ]);
  }
  const record = selection as Readonly<Record<string, unknown>>;
  const node = record['feature_node_id'];
  const requirements = record['requirement_ids'];
  const cases = record['case_ids'];
  const chosen = [
    node !== undefined && node !== null,
    Array.isArray(requirements),
    Array.isArray(cases),
  ].filter(Boolean).length;
  if (chosen !== 1) {
    return refuse(request, operation, 422, 'request_invalid', [
      { path: '/selection', reason: 'invalid' },
    ]);
  }
  if (node !== undefined && node !== null) {
    if (!isUuid(node)) {
      return refuse(request, operation, 422, 'request_invalid', [
        { path: '/selection/feature_node_id', reason: 'invalid' },
      ]);
    }
    return { taken: POOL_CASE_IDS.slice(0, 4), retired: 1, notApproved: 1 };
  }
  if (Array.isArray(requirements)) {
    if (requirements.length < 1 || requirements.length > 50 || !requirements.every(isUuid)) {
      return refuse(request, operation, 422, 'request_invalid', [
        { path: '/selection/requirement_ids', reason: 'out_of_range' },
      ]);
    }
    const taken = [...POOL_CASE_IDS.slice(0, Math.min(50, requirements.length * 2))];
    return { taken, retired: 1, notApproved: 1 };
  }
  if (Array.isArray(cases)) {
    if (cases.length < 1 || cases.length > CASE_MAX || !cases.every(isUuid)) {
      return refuse(request, operation, 422, 'request_invalid', [
        { path: '/selection/case_ids', reason: 'out_of_range' },
      ]);
    }
    const taken: string[] = [];
    let retired = 0;
    let notApproved = 0;
    for (const id of cases as readonly string[]) {
      const state = caseStateOf(id);
      if (state === 'unknown') return refuse(request, operation, 404, 'not_found');
      if (state === 'approved') taken.push(id);
      else if (state === 'retired') retired += 1;
      else notApproved += 1;
    }
    if (taken.length === 0) {
      return refuse(request, operation, 422, 'request_invalid', [
        { path: '/selection', reason: 'empty' },
      ]);
    }
    return { taken, retired, notApproved };
  }
  return refuse(request, operation, 422, 'request_invalid', [
    { path: '/selection', reason: 'invalid' },
  ]);
}

function releaseRefusal(
  request: HttpRequest<unknown>,
  operation: string,
  releaseId: string,
): FixtureEntry | undefined {
  if (releaseId === MANUAL_RELEASE_DRAFT) {
    return refuse(request, operation, 422, 'release_not_active', [
      { path: '/release_id', reason: 'release_not_active' },
    ]);
  }
  if (releaseId === MANUAL_RELEASE_UNKNOWN) return refuse(request, operation, 404, 'not_found');
  if (releaseId === MANUAL_RELEASE_UNREADABLE) return refuse(request, operation, 403, 'forbidden');
  if (releaseId !== MANUAL_RELEASE_ACTIVE && releaseId !== RELEASE_ACTIVE_SECOND) {
    return refuse(request, operation, 404, 'not_found');
  }
  return undefined;
}

export function handleCreate(
  state: ManualRunState,
  request: HttpRequest<unknown>,
  projectId: string,
  variant: string,
  operation: string,
): FixtureEntry {
  if (variant === 'invalid') {
    return refuse(request, operation, 422, 'request_invalid', [
      { path: '/selection', reason: 'empty_or_large' },
    ]);
  }
  const common = commonRefusal(request, operation, variant);
  if (common !== undefined) return common;
  const body = objectBody(request);
  const name = body['name'];
  const buildLabel = body['build_label'];
  if (typeof name !== 'string' || name.trim() === '' || Array.from(name).length > 200) {
    return refuse(request, operation, 422, 'request_invalid', [
      { path: '/name', reason: 'invalid' },
    ]);
  }
  if (
    typeof buildLabel !== 'string' ||
    buildLabel.trim() === '' ||
    Array.from(buildLabel).length > 128
  ) {
    return refuse(request, operation, 422, 'request_invalid', [
      { path: '/build_label', reason: 'invalid' },
    ]);
  }
  const releaseId = body['release_id'];
  if (releaseId !== undefined && releaseId !== null) {
    if (!isUuid(releaseId)) {
      return refuse(request, operation, 422, 'request_invalid', [
        { path: '/release_id', reason: 'invalid' },
      ]);
    }
    const refused = releaseRefusal(request, operation, releaseId);
    if (refused !== undefined) return refused;
  }
  const environmentId = body['environment_revision_id'];
  if (environmentId !== undefined && environmentId !== null) {
    if (!isUuid(environmentId)) {
      return refuse(request, operation, 422, 'request_invalid', [
        { path: '/environment_revision_id', reason: 'invalid' },
      ]);
    }
    if (environmentId !== MANUAL_ENV_REVISION) return refuse(request, operation, 404, 'not_found');
  }
  const selection = resolveSelection(request, operation, body);
  if ('document' in selection) return selection;
  const entry = keyedWrite(
    state,
    request,
    {
      operation,
      scope: `create:${projectId}`,
      variant,
      lostOnce: variant === 'lost-once' || variant === 'unknown',
    },
    () => {
      state.counter += 1;
      const runId = syntheticId(
        '018f0000-0000-7000-8b00',
        `${projectId}:${state.counter}`,
        state.counter,
      );
      const cases: RunCase[] = selection.taken.map((caseId, index) => {
        const position = index + 1;
        return {
          runCaseId: runCaseId(runId, position),
          manualTestCaseId: caseId,
          authoringVersionId: syntheticId(
            '018f0000-0000-7000-8400',
            `${runId}:${position}`,
            position,
          ),
          versionNo: 1,
          position,
          content: poolCaseContent(caseId, position),
          result: null,
          history: [],
        };
      });
      const run: RunRecord = {
        runId,
        projectId,
        name,
        buildLabel,
        state: 'open',
        environmentRevisionId: typeof environmentId === 'string' ? environmentId : null,
        releaseId: typeof releaseId === 'string' ? releaseId : null,
        createdAt: nextInstant(state),
        closedAt: null,
        evidenceRevisionId: null,
        contentHash: null,
        cases,
      };
      state.runs.push(run);
      const answer: StoredAnswer = {
        status: 201,
        body: {
          run_id: runId,
          state: 'open',
          cases: cases.map((row) => ({
            run_case_id: row.runCaseId,
            manual_test_case_id: row.manualTestCaseId,
            authoring_version_id: row.authoringVersionId,
            position: row.position,
          })),
          excluded: { retired: selection.retired, not_approved: selection.notApproved },
        },
      };
      return answer;
    },
  );
  return variant === 'slow' || variant === 'loading'
    ? withLatency(entry, variant === 'slow' ? 1200 : 60_000)
    : entry;
}

function withLatency(entry: FixtureEntry, latency: number): FixtureEntry {
  return { ...entry, document: { ...entry.document, latency_ms: latency } };
}

export function handleRecord(
  state: ManualRunState,
  request: HttpRequest<unknown>,
  run: RunRecord,
  variant: string,
  operation: string,
): FixtureEntry {
  if (variant === 'closed-by-other') {
    closeRunState(state, run);
    return refuse(request, operation, 409, 'manual_run_closed');
  }
  if (variant === 'artifact-unavailable') {
    return refuse(request, operation, 422, 'request_invalid', [
      { path: '/artifact_ids', reason: 'artifact_unavailable' },
    ]);
  }
  if (variant === 'refused') {
    return refuse(request, operation, 422, 'request_invalid', [
      { path: '/note', reason: 'invalid' },
    ]);
  }
  const common = commonRefusal(request, operation, variant);
  if (common !== undefined) return common;
  if (run.state === 'closed') return refuse(request, operation, 409, 'manual_run_closed');
  const body = objectBody(request);
  const runCaseIdValue = body['run_case_id'];
  const status = body['status'];
  const note = body['note'];
  const artifactIds = body['artifact_ids'];
  if (!isUuid(runCaseIdValue)) {
    return refuse(request, operation, 422, 'request_invalid', [
      { path: '/run_case_id', reason: 'invalid' },
    ]);
  }
  if (typeof status !== 'string' || !STATUSES.includes(status as (typeof STATUSES)[number])) {
    return refuse(request, operation, 422, 'request_invalid', [
      { path: '/status', reason: 'invalid' },
    ]);
  }
  if (
    note !== undefined &&
    note !== null &&
    (typeof note !== 'string' || Array.from(note).length > NOTE_MAX)
  ) {
    return refuse(request, operation, 422, 'request_invalid', [
      { path: '/note', reason: 'too_long' },
    ]);
  }
  const ids = Array.isArray(artifactIds) ? artifactIds : [];
  if (ids.length > 10 || !ids.every((id): id is string => typeof id === 'string')) {
    return refuse(request, operation, 422, 'request_invalid', [
      { path: '/artifact_ids', reason: 'too_many' },
    ]);
  }
  const runCase = run.cases.find((row) => row.runCaseId === runCaseIdValue);
  if (runCase === undefined) return refuse(request, operation, 404, 'not_found');
  const distinct = new Set(ids);
  if (ids.length !== distinct.size) {
    return refuse(request, operation, 422, 'request_invalid', [
      { path: '/artifact_ids', reason: 'artifact_unavailable' },
    ]);
  }
  const artifacts: ArtifactRecord[] = [];
  for (const id of ids) {
    const artifact = state.artifacts.get(id);
    if (
      artifact === undefined ||
      artifact.runId !== run.runId ||
      artifact.runCaseId !== runCase.runCaseId ||
      artifact.state !== 'ready' ||
      artifact.usedByResultId !== null
    ) {
      return refuse(request, operation, 422, 'request_invalid', [
        { path: '/artifact_ids', reason: 'artifact_unavailable' },
      ]);
    }
    artifacts.push(artifact);
  }
  const entry = keyedWrite(
    state,
    request,
    { operation, scope: `result:${run.runId}`, variant, lostOnce: variant === 'lost-once' },
    () => {
      state.counter += 1;
      const sequence = runCase.history.length + 1;
      const resultId = syntheticId(
        '018f0000-0000-7000-8c00',
        `${run.runId}:${runCase.runCaseId}:${sequence}:${state.counter}`,
        state.counter,
      );
      const result: ManualResultDto = {
        result_id: resultId,
        status: status as ManualResultDto['status'],
        run_case_id: runCase.runCaseId,
        note: typeof note === 'string' ? note : null,
        executed_by: MANUAL_RUN_EXECUTOR,
        executed_at: nextInstant(state),
        sequence,
        files: artifacts.map((artifact) => ({
          artifact_id: artifact.artifactId,
          kind: artifact.kind,
          bytes: artifact.bytes,
          state: 'ready' as const,
          scan_state: artifact.scanState,
          file_name: artifact.fileName,
        })),
      };
      for (const artifact of artifacts) artifact.usedByResultId = resultId;
      runCase.history.push(result);
      runCase.result = result;
      return { status: 200, body: result };
    },
  );
  return variant === 'slow' || variant === 'loading'
    ? withLatency(entry, variant === 'slow' ? 1200 : 60_000)
    : entry;
}

export function handleClose(
  state: ManualRunState,
  request: HttpRequest<unknown>,
  run: RunRecord,
  variant: string,
  operation: string,
): FixtureEntry {
  const common = commonRefusal(request, operation, variant);
  if (common !== undefined) return common;
  if (run.state === 'open') {
    if (run.releaseId === MANUAL_RELEASE_DRAFT) {
      return refuse(request, operation, 422, 'release_not_active', [
        { path: '/release_id', reason: 'release_not_active' },
      ]);
    }
    if (run.releaseId === MANUAL_RELEASE_UNKNOWN)
      return refuse(request, operation, 404, 'not_found');
    if (run.releaseId === MANUAL_RELEASE_UNREADABLE)
      return refuse(request, operation, 403, 'forbidden');
  }
  const entry = keyedWrite(
    state,
    request,
    { operation, scope: `close:${run.runId}`, variant, lostOnce: variant === 'lost-once' },
    () => ({ status: 200, body: closeRunState(state, run) }),
  );
  return variant === 'slow' || variant === 'loading'
    ? withLatency(entry, variant === 'slow' ? 1200 : 60_000)
    : entry;
}

export function handleBind(
  state: ManualRunState,
  request: HttpRequest<unknown>,
  run: RunRecord,
  variant: string,
  operation: string,
): FixtureEntry {
  if (variant === 'closed-by-other') {
    closeRunState(state, run);
    return refuse(request, operation, 409, 'manual_run_closed');
  }
  const common = commonRefusal(request, operation, variant);
  if (common !== undefined) return common;
  if (run.state === 'closed') return refuse(request, operation, 409, 'manual_run_closed');
  const body = objectBody(request);
  const releaseId = body['release_id'];
  if (!isUuid(releaseId)) {
    return refuse(request, operation, 422, 'request_invalid', [
      { path: '/release_id', reason: 'invalid' },
    ]);
  }
  const refused = releaseRefusal(request, operation, releaseId);
  if (refused !== undefined) return refused;
  const entry = keyedWrite(
    state,
    request,
    { operation, scope: `bind:${run.runId}`, variant, lostOnce: variant === 'lost-once' },
    () => {
      run.releaseId = releaseId;
      return { status: 200, body: { run_id: run.runId, release_id: releaseId } };
    },
  );
  return variant === 'slow' || variant === 'loading'
    ? withLatency(entry, variant === 'slow' ? 1200 : 60_000)
    : entry;
}

function countsFor(
  cases: readonly RunCase[],
  predicate: (row: RunCase, index: number) => boolean,
): ManualOutcomeCountsDto {
  const subset = cases.filter(predicate);
  return countsOf(subset);
}

export function handleSummary(
  state: ManualRunState,
  request: HttpRequest<unknown>,
  run: RunRecord,
  variant: string,
  operation: string,
): FixtureEntry {
  if (variant === 'stale') {
    const calls = (state.summaryCalls.get(run.runId) ?? 0) + 1;
    state.summaryCalls.set(run.runId, calls);
    if (calls > 1) return refuse(request, operation, 503, 'unavailable', [], { retryable: true });
  } else if (variant === 'error') {
    return refuse(request, operation, 503, 'unavailable', [], { retryable: true });
  }
  const common = commonRefusal(request, operation, variant);
  if (common !== undefined) return common;
  const cases = run.cases;
  const counts = countsOf(cases);
  const features = [
    {
      feature_node_id: syntheticId('018f0000-0000-7000-8d00', run.runId + ':f1', 1),
      title: 'Checkout',
      counts: countsFor(cases, (_row, index) => index % 2 === 0),
    },
    {
      feature_node_id: syntheticId('018f0000-0000-7000-8d00', run.runId + ':f2', 2),
      title: 'Account',
      counts: countsFor(cases, (_row, index) => index % 2 === 1),
    },
  ];
  const requirements =
    variant === 'no-requirements'
      ? []
      : [
          {
            requirement_id: syntheticId('018f0000-0000-7000-8e00', run.runId + ':r1', 1),
            title: 'Guest checkout completes',
            external_ref: 'SHOP-101',
            counts,
          },
          {
            requirement_id: syntheticId('018f0000-0000-7000-8e00', run.runId + ':r2', 2),
            title: 'Address book stores a second address',
            external_ref: null as string | null,
            counts: countsFor(cases, (_row, index) => index % 3 === 0),
          },
        ];
  const entry = reply(request, operation, {
    manual_run_id: run.runId,
    state: run.state,
    counts,
    features,
    requirements,
  });
  return variant === 'loading' || variant === 'slow'
    ? withLatency(entry, variant === 'slow' ? 1200 : 60_000)
    : entry;
}
