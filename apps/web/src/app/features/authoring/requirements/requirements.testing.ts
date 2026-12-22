import { ChangeDetectionStrategy, Component, signal } from '@angular/core';
import type {
  RequirementDetailDto,
  RequirementListItemDto,
  RequirementVersionDto,
} from '@evidgate/sdk';
import { ApiRequestError } from '../../../core/http/api-error';
import type { RequirementHead } from '../../../core/data/requirements-data.service';
import type { RequirementPanel, RequirementScope } from './requirements.model';
import type { RequirementsMode } from './requirements-route';

/** Hosts a store under test so its resources run inside a component's injection context. */
@Component({ template: '', changeDetection: ChangeDetectionStrategy.OnPush })
export class RequirementsSpecHost {}

/** The route facts the stores read, as writable signals a spec can move. */
export function fakeRoute() {
  return {
    scope: signal<RequirementScope | undefined>({ orgId: 'o1', projectId: 'p1' }),
    requirementId: signal<string | null>('r1'),
    mode: signal<RequirementsMode>('selected'),
    panel: signal<RequirementPanel>('editor'),
    parentId: signal<string | null>(null),
    canRead: signal(true),
    canWrite: signal(true),
    commands: () => ['/orgs', 'o1', 'projects', 'p1', 'authoring'],
  };
}

export const NARROW_ALLOWED = { canMutate: () => true, allowsMutation: () => true };

export function listRow(id: string, extra: Partial<RequirementListItemDto> = {}) {
  const row: RequirementListItemDto = {
    requirement_id: id,
    kind: 'user_story',
    title: 'Requirement ' + id,
    external_ref: null,
    feature_node_id: null,
    parent_requirement_id: null,
    head_version_no: 1,
    version: 1,
    created_at: '2026-11-01T12:00:00Z',
    updated_at: '2026-11-01T12:00:00Z',
    ...extra,
  };
  return row;
}

export function detail(extra: Partial<RequirementDetailDto> = {}): RequirementDetailDto {
  return {
    ...listRow('r1', { version: 5, head_version_no: 2 }),
    body: 'Body',
    content_hash: 'sha256:' + '1'.repeat(64),
    head_version_id: 'v2',
    deleted_at: null,
    ...extra,
  };
}

export function headOf(extra: Partial<RequirementDetailDto> = {}, etag = '"5"'): RequirementHead {
  return { view: detail(extra), etag };
}

export function versionRow(no: number, extra: Partial<RequirementVersionDto> = {}) {
  const row: RequirementVersionDto = {
    version_id: 'v' + no,
    version_no: no,
    body: 'Body ' + no,
    content_hash: 'sha256:' + String(no).repeat(64),
    source: 'manual',
    author_membership_id: null,
    reason: null,
    created_at: '2026-11-01T12:00:00Z',
    ...extra,
  };
  return row;
}

const STATUS = {
  unavailable: 503,
  precondition_failed: 412,
  validation: 422,
  conflict: 409,
  not_found: 404,
} as const;

export function failure(kind: keyof typeof STATUS = 'unavailable', code: string = kind) {
  return new ApiRequestError({
    kind,
    status: STATUS[kind],
    code,
    message: 'Refused',
    details: [],
    retryable: kind === 'unavailable',
    requestId: null,
    retryAfterSeconds: null,
  });
}
