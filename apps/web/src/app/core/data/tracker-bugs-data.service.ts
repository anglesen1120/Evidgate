import { inject, Injectable } from '@angular/core';
import {
  createTrackerItemLink,
  deleteTrackerItemLink,
  listTrackerBugs,
  listTrackerItemLinks,
  type CreateTrackerItemLinkRequest,
  type ListTrackerBugsData,
} from '@evidgate/sdk';
import { ApiGateway } from '../http/api-gateway';
import { isApiRequestError, type ApiError } from '../http/api-error';

/** The test case a bug is linked to: a manual case or an automated (catalog) case. */
export interface BugTarget {
  readonly projectId: string;
  readonly kind: 'manual' | 'automated';
  readonly caseId: string;
}

export type TrackerBugsQuery = NonNullable<ListTrackerBugsData['query']>;

/** Why a link or unlink was not made; each one has its own sentence on screen. */
export type BugLinkRefusal =
  | 'already_linked'
  | 'not_a_bug'
  | 'bug_not_found'
  | 'case_not_found'
  | 'link_not_found'
  | 'forbidden'
  | 'busy'
  | 'network'
  | 'other';

const VALIDATION_REASONS: readonly BugLinkRefusal[] = [
  'not_a_bug',
  'bug_not_found',
  'case_not_found',
];

export function classifyBugLinkRefusal(error: ApiError): BugLinkRefusal {
  const reasons = error.details.map((detail) => detail.reason);
  switch (error.kind) {
    case 'conflict':
      return reasons.includes('already_linked') ? 'already_linked' : 'other';
    case 'validation':
      return VALIDATION_REASONS.find((reason) => reasons.includes(reason)) ?? 'other';
    case 'not_found':
      return 'link_not_found';
    case 'forbidden':
    case 'csrf_failed':
      return 'forbidden';
    case 'rate_limited':
    case 'unavailable':
      return 'busy';
    case 'network':
    case 'timeout':
      return 'network';
    default:
      return 'other';
  }
}

/** The classification of a caught value, or null when it is not an API refusal (an abort, a bug). */
export function bugLinkRefusalOf(cause: unknown): BugLinkRefusal | null {
  return isApiRequestError(cause) ? classifyBugLinkRefusal(cause.error) : null;
}

/** The request body naming the bug and exactly one target. */
export function linkRequest(
  target: BugTarget,
  trackerItemId: string,
): CreateTrackerItemLinkRequest {
  return target.kind === 'manual'
    ? { tracker_item_id: trackerItemId, manual_test_case_id: target.caseId }
    : { tracker_item_id: trackerItemId, test_case_id: target.caseId };
}

@Injectable({ providedIn: 'root' })
export class TrackerBugsDataService {
  private readonly gateway = inject(ApiGateway);

  listBugs(projectId: string, query: TrackerBugsQuery, signal?: AbortSignal) {
    return this.gateway.call((client) =>
      listTrackerBugs({ client, path: { p: projectId }, query, ...(signal ? { signal } : {}) }),
    );
  }

  listLinks(target: BugTarget, signal?: AbortSignal) {
    const query =
      target.kind === 'manual'
        ? { manual_test_case_id: target.caseId }
        : { test_case_id: target.caseId };
    return this.gateway.call((client) =>
      listTrackerItemLinks({
        client,
        path: { p: target.projectId },
        query,
        ...(signal ? { signal } : {}),
      }),
    );
  }

  createLink(projectId: string, body: CreateTrackerItemLinkRequest, key: string) {
    return this.gateway.call((client) =>
      createTrackerItemLink({
        client,
        path: { p: projectId },
        body,
        headers: { 'Idempotency-Key': key },
      }),
    );
  }

  deleteLink(projectId: string, linkId: string, key: string) {
    return this.gateway.call((client) =>
      deleteTrackerItemLink({
        client,
        path: { p: projectId, l: linkId },
        headers: { 'Idempotency-Key': key },
      }),
    );
  }
}
