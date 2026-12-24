// Record of one manual result in the fixture scenario: the body is validated and its files are
// checked before the idempotent write, so a refusal stores nothing. The result is appended; the
// latest one is what the case shows.
//
// Dev-only, like the rest of `core/dev-fixtures`.

import type { HttpRequest } from '@angular/common/http';
import type { FixtureEntry } from './fixture-catalog';
import { commonRefusal, refuse } from './fixture-manual-run-answers';
import { invalidField, isUuid, withVariantLatency } from './fixture-manual-run-checks';
import { keyedWrite } from './fixture-manual-run-keyed';
import {
  closeRunState,
  nextInstant,
  type ArtifactRecord,
  type ManualRunState,
  type StoredAnswer,
} from './fixture-manual-run-state';
import {
  MANUAL_RUN_EXECUTOR,
  syntheticId,
  type RunCase,
  type RunRecord,
} from './fixture-manual-run-seed';
import type { ManualResultDto } from './fixture-manual-run-types';
import { objectBody } from './fixture-requirements';

const STATUSES: readonly string[] = ['passed', 'failed', 'blocked', 'skipped'];
const NOTE_MAX = 4_000;
const FILES_MAX = 10;

interface ResultInput {
  readonly runCase: RunCase;
  readonly status: ManualResultDto['status'];
  readonly note: string | null;
  readonly artifacts: readonly ArtifactRecord[];
}

function isStatus(value: unknown): value is ManualResultDto['status'] {
  return typeof value === 'string' && STATUSES.includes(value);
}

/** The files a result may link: ready, of this case, and not yet used by another result. */
function linkableFiles(
  state: ManualRunState,
  run: RunRecord,
  runCase: RunCase,
  ids: readonly string[],
): ArtifactRecord[] | undefined {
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
      return undefined;
    }
    artifacts.push(artifact);
  }
  return artifacts;
}

function readResultInput(
  state: ManualRunState,
  request: HttpRequest<unknown>,
  operation: string,
  run: RunRecord,
): ResultInput | FixtureEntry {
  const body = objectBody(request);
  const caseId = body['run_case_id'];
  const status = body['status'];
  const note = body['note'];
  const artifactIds = body['artifact_ids'];
  if (!isUuid(caseId)) return invalidField(request, operation, '/run_case_id', 'invalid');
  if (!isStatus(status)) return invalidField(request, operation, '/status', 'invalid');
  if (
    note !== undefined &&
    note !== null &&
    (typeof note !== 'string' || Array.from(note).length > NOTE_MAX)
  ) {
    return invalidField(request, operation, '/note', 'too_long');
  }
  const ids = Array.isArray(artifactIds) ? artifactIds : [];
  if (ids.length > FILES_MAX || !ids.every((id): id is string => typeof id === 'string')) {
    return invalidField(request, operation, '/artifact_ids', 'too_many');
  }
  const runCase = run.cases.find((row) => row.runCaseId === caseId);
  if (runCase === undefined) return refuse(request, operation, 404, 'not_found');
  const artifacts =
    ids.length === new Set(ids).size ? linkableFiles(state, run, runCase, ids) : undefined;
  if (artifacts === undefined) {
    return invalidField(request, operation, '/artifact_ids', 'artifact_unavailable');
  }
  return { runCase, status, note: typeof note === 'string' ? note : null, artifacts };
}

function appendResult(state: ManualRunState, run: RunRecord, input: ResultInput): StoredAnswer {
  const { runCase, artifacts } = input;
  state.counter += 1;
  const sequence = runCase.history.length + 1;
  const resultId = syntheticId(
    '018f0000-0000-7000-8c00',
    `${run.runId}:${runCase.runCaseId}:${sequence}:${state.counter}`,
    state.counter,
  );
  const result: ManualResultDto = {
    result_id: resultId,
    status: input.status,
    run_case_id: runCase.runCaseId,
    note: input.note,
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
  return { status: 201, body: result };
}

function variantRefusal(
  state: ManualRunState,
  request: HttpRequest<unknown>,
  run: RunRecord,
  variant: string,
  operation: string,
): FixtureEntry | undefined {
  if (variant === 'closed-by-other') {
    closeRunState(state, run);
    return refuse(request, operation, 409, 'manual_run_closed');
  }
  if (variant === 'artifact-unavailable') {
    return invalidField(request, operation, '/artifact_ids', 'artifact_unavailable');
  }
  if (variant === 'refused') return invalidField(request, operation, '/note', 'invalid');
  const common = commonRefusal(request, operation, variant);
  if (common !== undefined) return common;
  if (run.state === 'closed') return refuse(request, operation, 409, 'manual_run_closed');
  return undefined;
}

export function handleRecord(
  state: ManualRunState,
  request: HttpRequest<unknown>,
  run: RunRecord,
  variant: string,
  operation: string,
): FixtureEntry {
  const refused = variantRefusal(state, request, run, variant, operation);
  if (refused !== undefined) return refused;
  const input = readResultInput(state, request, operation, run);
  if ('document' in input) return input;
  const entry = keyedWrite(
    state,
    request,
    { operation, scope: `result:${run.runId}`, variant, lostOnce: variant === 'lost-once' },
    () => appendResult(state, run, input),
  );
  return withVariantLatency(entry, variant);
}
