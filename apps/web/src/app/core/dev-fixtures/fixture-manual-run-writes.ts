// Create, close, bind and summary of the manual-run fixture scenario. Validation runs before
// the idempotent write so a refusal stores nothing; a closed run answers its stored receipt on
// every later close.
//
// Dev-only, like the rest of `core/dev-fixtures`.

import type { HttpRequest } from '@angular/common/http';
import type { FixtureEntry } from './fixture-catalog';
import { commonRefusal, refuse, reply } from './fixture-manual-run-answers';
import {
  invalidField,
  isUuid,
  readCreateFields,
  releaseRefusal,
  withVariantLatency,
  type CreateFields,
} from './fixture-manual-run-checks';
import { keyedWrite } from './fixture-manual-run-keyed';
import {
  closeRunState,
  nextInstant,
  type ManualRunState,
  type StoredAnswer,
} from './fixture-manual-run-state';
import {
  MANUAL_RELEASE_DRAFT,
  MANUAL_RELEASE_UNKNOWN,
  MANUAL_RELEASE_UNREADABLE,
  countsOf,
  runCaseId,
  syntheticId,
  type RunCase,
  type RunRecord,
} from './fixture-manual-run-seed';
import { poolCaseContent } from './fixture-manual-run-seed-runs';
import type { ManualOutcomeCountsDto } from './fixture-manual-run-types';
import { objectBody } from './fixture-requirements';

function pinnedCases(runId: string, taken: readonly string[]): RunCase[] {
  return taken.map((caseId, index) => {
    const position = index + 1;
    return {
      runCaseId: runCaseId(runId, position),
      manualTestCaseId: caseId,
      authoringVersionId: syntheticId('018f0000-0000-7000-8400', `${runId}:${position}`, position),
      versionNo: 1,
      position,
      content: poolCaseContent(caseId, position),
      result: null,
      history: [],
    };
  });
}

function createRun(state: ManualRunState, projectId: string, fields: CreateFields): StoredAnswer {
  state.counter += 1;
  const runId = syntheticId(
    '018f0000-0000-7000-8b00',
    `${projectId}:${state.counter}`,
    state.counter,
  );
  const cases = pinnedCases(runId, fields.selection.taken);
  state.runs.push({
    runId,
    projectId,
    name: fields.name,
    buildLabel: fields.buildLabel,
    state: 'open',
    environmentRevisionId: fields.environmentId,
    releaseId: fields.releaseId,
    createdAt: nextInstant(state),
    closedAt: null,
    evidenceRevisionId: null,
    contentHash: null,
    cases,
  });
  return {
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
      excluded: { retired: fields.selection.retired, not_approved: fields.selection.notApproved },
    },
  };
}

export function handleCreate(
  state: ManualRunState,
  request: HttpRequest<unknown>,
  projectId: string,
  variant: string,
  operation: string,
): FixtureEntry {
  if (variant === 'invalid') {
    return invalidField(request, operation, '/selection', 'empty_or_large');
  }
  const common = commonRefusal(request, operation, variant);
  if (common !== undefined) return common;
  const fields = readCreateFields(request, operation, objectBody(request));
  if ('document' in fields) return fields;
  const entry = keyedWrite(
    state,
    request,
    {
      operation,
      scope: `create:${projectId}`,
      variant,
      lostOnce: variant === 'lost-once' || variant === 'unknown',
    },
    () => createRun(state, projectId, fields),
  );
  return withVariantLatency(entry, variant);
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
      return invalidField(request, operation, '/release_id', 'release_not_active');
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
  return withVariantLatency(entry, variant);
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
    return invalidField(request, operation, '/release_id', 'invalid');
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
  return withVariantLatency(entry, variant);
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
  return withVariantLatency(entry, variant);
}
