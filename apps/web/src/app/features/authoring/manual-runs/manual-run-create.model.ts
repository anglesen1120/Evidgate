// Types and pure rules of the create-run form: draft shape, client validation, how a validation
// detail path names its field, and how a selection becomes the request member. No API calls.
import type {
  CreateManualRunRequest,
  ManualCaseListItemDto,
  ManualRunExcludedDto,
  ManualRunSelectionRequest,
} from '@evidgate/sdk';

import type { ApiError } from '../../../core/http/api-error';
import { KeyedIntent } from '../../../core/http/keyed-intent';
import {
  BUILD_LABEL_MAX,
  CASE_SELECT_MAX,
  NAME_MAX,
  codePointLength,
  isUuid,
  REF_IDLE,
  type RefCheck,
  type RunState,
} from './manual-run.model';

export type SelectionMode = 'feature_node' | 'requirements' | 'cases';

export interface CreateDraft {
  readonly name: string;
  readonly buildLabel: string;
  readonly mode: SelectionMode;
  readonly environmentId: string;
  readonly releaseId: string;
}

export type FieldError = 'required' | 'too-long' | 'format' | 'invalid';

export interface FieldErrors {
  readonly name?: FieldError;
  readonly buildLabel?: FieldError;
  readonly environmentId?: FieldError;
  readonly releaseId?: FieldError;
}

export type SelectionProblem =
  | { readonly kind: 'node-required' }
  | { readonly kind: 'requirements-range'; readonly min: number; readonly max: number }
  | { readonly kind: 'cases-range'; readonly min: number; readonly max: number }
  | { readonly kind: 'case-limit'; readonly max: number };

export type CreateRefusalPlace =
  'name' | 'buildLabel' | 'selection' | 'environment' | 'release' | 'form';

export interface CreateFailure {
  readonly kind: 'refused' | 'unknown' | 'not-found';
  readonly place: CreateRefusalPlace;
  readonly error: ApiError;
}

/** What the picker hands to `submit`: the chosen ids per mode (only the active mode is read). */
export interface CreateSelection {
  readonly nodeId?: string | null;
  readonly requirementIds?: readonly string[];
  readonly caseIds?: readonly string[];
}

export interface CreateResult {
  readonly runId: string;
  readonly caseCount: number;
  readonly excluded: ManualRunExcludedDto;
  readonly state: RunState;
  readonly cases: readonly { readonly runCaseId: string; readonly position: number }[];
}

export interface CreatePrefill {
  readonly nodeId?: string | null;
  readonly requirementId?: string | null;
}

/** True while an optional id is filled, unchecked and not already refused. */
export function uncheckedId(
  value: string,
  kind: RefCheck['kind'],
  refused: string | undefined,
): boolean {
  return value.trim() !== '' && kind === 'idle' && refused === undefined;
}

export const EMPTY_DRAFT: CreateDraft = {
  name: '',
  buildLabel: '',
  mode: 'feature_node',
  environmentId: '',
  releaseId: '',
};

/** The validation outcome of one submit press: field errors, a selection problem or the body. */
export interface SubmitValidation {
  readonly fieldErrors: FieldErrors;
  readonly selectionProblem: SelectionProblem | null;
  readonly body: CreateManualRunRequest | null;
}

/** An optional field word when `error` is set, omitted otherwise (no `undefined` members). */
function withField(
  errors: FieldErrors,
  field: keyof FieldErrors,
  error: FieldError | null,
): FieldErrors {
  if (error === null) return errors;
  return { ...errors, [field]: error };
}

/** Drops one field's error, so a corrected value clears its message. */
export function clearedField(errors: FieldErrors, field: keyof FieldErrors): FieldErrors {
  if (errors[field] === undefined) return errors;
  const next: { -readonly [K in keyof FieldErrors]: FieldErrors[K] } = { ...errors };
  delete next[field];
  return next;
}

/** The state a reference check starts in for the entered id; `run` says whether to read it. */
export function startRefCheck(
  rawId: string,
  field: 'releaseId' | 'environmentId',
  errors: FieldErrors,
): { readonly run: boolean; readonly check: RefCheck; readonly fieldErrors: FieldErrors } {
  const id = rawId.trim();
  if (id === '') {
    return { run: false, check: REF_IDLE, fieldErrors: clearedField(errors, field) };
  }
  if (!isUuid(id)) {
    return { run: false, check: REF_IDLE, fieldErrors: { ...errors, [field]: 'format' } };
  }
  return { run: true, check: { kind: 'checking' }, fieldErrors: clearedField(errors, field) };
}

/** A prefill read that was refused as hidden or unreadable shows as not found; else it failed. */
export function prefillErrorOf(error: ApiError): 'not-found' | 'failed' {
  return ['not_found', 'forbidden', 'unauthenticated'].includes(error.kind)
    ? 'not-found'
    : 'failed';
}

function uniqueIds(ids: readonly string[]): readonly string[] {
  const seen = new Set<string>();
  const unique: string[] = [];
  for (const raw of ids) {
    const id = raw.trim();
    if (id === '' || seen.has(id)) continue;
    seen.add(id);
    unique.push(id);
  }
  return unique;
}

/** Client validation before any request; the server stays authoritative. */
export function validateCreate(
  draft: CreateDraft,
  selection: CreateSelection,
  selectedCases: readonly string[],
): SubmitValidation {
  const name = draft.name.trim();
  const buildLabel = draft.buildLabel.trim();
  const environmentId = draft.environmentId.trim();
  const releaseId = draft.releaseId.trim();
  let fieldErrors: FieldErrors = {};
  fieldErrors = withField(
    fieldErrors,
    'name',
    name === '' ? 'required' : codePointLength(name) > NAME_MAX ? 'too-long' : null,
  );
  fieldErrors = withField(
    fieldErrors,
    'buildLabel',
    buildLabel === ''
      ? 'required'
      : codePointLength(buildLabel) > BUILD_LABEL_MAX
        ? 'too-long'
        : null,
  );
  fieldErrors = withField(
    fieldErrors,
    'environmentId',
    environmentId !== '' && !isUuid(environmentId) ? 'format' : null,
  );
  fieldErrors = withField(
    fieldErrors,
    'releaseId',
    releaseId !== '' && !isUuid(releaseId) ? 'format' : null,
  );
  const chosen = validatedSelection(draft.mode, selection, selectedCases);
  if (Object.keys(fieldErrors).length > 0 || chosen.problem !== null || chosen.body === null) {
    return { fieldErrors, selectionProblem: chosen.problem, body: null };
  }
  const body: CreateManualRunRequest = {
    name,
    build_label: buildLabel,
    selection: chosen.body,
    ...(environmentId === '' ? {} : { environment_revision_id: environmentId }),
    ...(releaseId === '' ? {} : { release_id: releaseId }),
  };
  return { fieldErrors, selectionProblem: null, body };
}

function validatedSelection(
  mode: SelectionMode,
  selection: CreateSelection,
  selectedCases: readonly string[],
): { readonly problem: SelectionProblem | null; readonly body: ManualRunSelectionRequest | null } {
  if (mode === 'feature_node') {
    const nodeId = (selection.nodeId ?? '').trim();
    return nodeId === ''
      ? { problem: { kind: 'node-required' }, body: null }
      : { problem: null, body: { feature_node_id: nodeId } };
  }
  if (mode === 'requirements') {
    const ids = uniqueIds(selection.requirementIds ?? []);
    if (ids.length < 1 || ids.length > 50) {
      return { problem: { kind: 'requirements-range', min: 1, max: 50 }, body: null };
    }
    return { problem: null, body: { requirement_ids: [...ids] } };
  }
  const ids = uniqueIds(selection.caseIds ?? selectedCases);
  if (ids.length < 1 || ids.length > CASE_SELECT_MAX) {
    return { problem: { kind: 'cases-range', min: 1, max: CASE_SELECT_MAX }, body: null };
  }
  return { problem: null, body: { case_ids: [...ids] } };
}

/** Where a 422 `request_invalid` of the create body points: the field a detail path names. */
export function placeOfValidation(error: ApiError): CreateRefusalPlace {
  for (const detail of error.details) {
    const path = detail.path ?? '';
    if (path === '/name') return 'name';
    if (path === '/build_label') return 'buildLabel';
    if (path === '/environment_revision_id') return 'environment';
    if (path === '/release_id') return 'release';
    if (path.startsWith('/selection')) return 'selection';
  }
  return 'form';
}

/** Reduces a definitive create refusal to the place its words appear. */
export function refusalFailure(error: ApiError): CreateFailure {
  if (error.status === 404) return { kind: 'not-found', place: 'form', error };
  if (error.code === 'release_not_active') return { kind: 'refused', place: 'release', error };
  if (error.status === 422) return { kind: 'refused', place: placeOfValidation(error), error };
  return { kind: 'refused', place: 'form', error };
}

export interface CreateState {
  readonly projectId: string | null;
  readonly draft: CreateDraft;
  readonly fieldErrors: FieldErrors;
  readonly selectionError: SelectionProblem | null;
  readonly submitState: 'idle' | 'sending' | 'unknown';
  readonly failure: CreateFailure | null;
  readonly mustCheckList: boolean;
  readonly releaseCheck: RefCheck;
  readonly environmentCheck: RefCheck;
  readonly caseItems: readonly ManualCaseListItemDto[];
  readonly caseStatus: 'idle' | 'loading' | 'ready' | 'error';
  readonly caseError: ApiError | null;
  readonly caseQuery: string;
  readonly caseHasMore: boolean;
  readonly selectedCaseIds: readonly string[];
  readonly prefillPath: readonly string[] | null;
  readonly prefillError: 'not-found' | 'failed' | null;
  readonly prefillNodeId: string | null;
  readonly prefillRequirementId: string | null;
}

export const CASE_PAGE_LIMIT = 100;
export const SEARCH_DEBOUNCE_MS = 250;

/** Sockets the create store holds outside its signals: intents, aborts and the cursor. */
export interface CreateIo {
  intent: KeyedIntent;
  submitAbort: AbortController | null;
  caseAbort: AbortController | null;
  caseCursor: string | null;
  caseTimer: ReturnType<typeof setTimeout> | null;
  releaseAbort: AbortController | null;
  envAbort: AbortController | null;
  prefillAbort: AbortController | null;
}

export function createCreateIo(): CreateIo {
  return {
    intent: new KeyedIntent(),
    submitAbort: null,
    caseAbort: null,
    caseCursor: null,
    caseTimer: null,
    releaseAbort: null,
    envAbort: null,
    prefillAbort: null,
  };
}

/** The field word a refusal at `place` shows under that field. */
export function refusalFields(errors: FieldErrors, place: CreateRefusalPlace): FieldErrors {
  if (place === 'name') return { ...errors, name: 'invalid' };
  if (place === 'buildLabel') return { ...errors, buildLabel: 'invalid' };
  if (place === 'environment') return { ...errors, environmentId: 'invalid' };
  if (place === 'release') return { ...errors, releaseId: 'invalid' };
  return errors;
}

export const EMPTY_CREATE_STATE: CreateState = {
  projectId: null,
  draft: EMPTY_DRAFT,
  fieldErrors: {},
  selectionError: null,
  submitState: 'idle',
  failure: null,
  mustCheckList: false,
  releaseCheck: { kind: 'idle' },
  environmentCheck: { kind: 'idle' },
  caseItems: [],
  caseStatus: 'idle',
  caseError: null,
  caseQuery: '',
  caseHasMore: false,
  selectedCaseIds: [],
  prefillPath: null,
  prefillError: null,
  prefillNodeId: null,
  prefillRequirementId: null,
};
