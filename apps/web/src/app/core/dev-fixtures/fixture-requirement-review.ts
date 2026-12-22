// Relink and dismiss of a stale requirement link, kept in memory like the links themselves. A
// dismissal is remembered for one (link, pinned version, head version), so a newer head asks again.
//
// Dev-only, like the rest of `core/dev-fixtures`: see the module comment of `fixture-toggles.ts`.

import type { HttpRequest } from '@angular/common/http';
import type {
  RequirementCoverageReviewDto,
  RequirementCoverageTargetDto,
  RequirementDetailDto,
  RequirementLinkResponse,
  RequirementLinkReviewResponse,
} from '@evidgate/sdk';
import type { FixtureEntry } from './fixture-catalog-entries';
import { objectBody } from './fixture-requirements';
import { answer, seedInstant } from './fixture-requirement-seed';

export type StoredLink = Pick<
  RequirementCoverageTargetDto,
  'link_id' | 'version_id' | 'version_no' | 'checklist_item_id' | 'manual_test_case_id'
>;

export type ReviewAction = 'relink' | 'dismiss';

/** What a review needs from the scenario that owns the links. */
export interface ReviewContext {
  readonly head: RequirementDetailDto;
  readonly links: readonly StoredLink[];
  readonly save: (links: StoredLink[]) => void;
}

const REASON_LIMIT = 500;
// The server's scanner knows many more shapes; one is enough to show the refusal.
const SECRET_SHAPED = /\b(?:ghp_|sk-live-|AKIA)[A-Za-z0-9_-]{8,}/;
const REQUEST_ID = 'a7130000-0000-4000-8000-000000000923';
const REVIEWER = 'a7130000-0000-4000-8000-000000000924';

function refusal(
  operation: string,
  status: number,
  code: string,
  details: readonly { path: string; reason: string }[] = [],
): FixtureEntry {
  const error = {
    code,
    message: 'The review fixture request was refused.',
    request_id: REQUEST_ID,
    retryable: false,
    details,
  };
  return answer(operation, { error }, { status, headers: { 'X-Request-Id': REQUEST_ID } });
}

/** States a visitor can force with `?fixture.variant.relinkRequirementLink=...`. */
function forced(operation: string, variant: string): FixtureEntry | undefined {
  switch (variant) {
    case 'head-moved-412':
      return refusal(operation, 412, 'precondition_failed', [
        { path: '/expected_version_id', reason: 'head_moved' },
      ]);
    case 'pin-moved-412':
      return refusal(operation, 412, 'precondition_failed', [
        { path: '/pinned_version_id', reason: 'pin_moved' },
      ]);
    case 'already-reviewed-409':
      return refusal(operation, 409, 'conflict');
    case 'target-gone-422':
      return refusal(operation, 422, 'request_invalid');
    case 'forbidden-403':
      return refusal(operation, 403, 'project_scope_mismatch');
    case 'busy-503':
      return refusal(operation, 503, 'unavailable');
    default:
      return undefined;
  }
}

function reasonProblem(reason: string): string | null {
  if (reason === '') return 'required';
  if ([...reason].length > REASON_LIMIT) return 'too_long';
  return SECRET_SHAPED.test(reason) ? 'secret_value_detected' : null;
}

export class RequirementReviewFixtures {
  private readonly reviews = new Map<string, RequirementCoverageReviewDto>();

  reviewOf(link: StoredLink, headVersionId: string): RequirementCoverageReviewDto | null {
    return this.reviews.get(this.key(link, headVersionId)) ?? null;
  }

  record(link: StoredLink, headVersionId: string, reason: string): void {
    this.reviews.set(this.key(link, headVersionId), {
      reason,
      reviewed_by_membership_id: REVIEWER,
      reviewed_at: seedInstant(240),
    });
  }

  act(
    request: HttpRequest<unknown>,
    action: ReviewAction,
    linkId: string,
    context: ReviewContext,
    variant: string,
  ): FixtureEntry {
    const operation = action === 'relink' ? 'relinkRequirementLink' : 'dismissRequirementLink';
    if (variant !== 'ok') return forced(operation, variant) ?? refusal(operation, 500, 'internal');
    const body = objectBody(request);
    const raw = typeof body['reason'] === 'string' ? body['reason'] : '';
    const reason = raw.normalize('NFC').trim();
    if (action === 'dismiss') {
      const problem = reasonProblem(reason);
      if (problem !== null) {
        return refusal(operation, 422, 'request_invalid', [{ path: '/reason', reason: problem }]);
      }
    }
    const link = context.links.find((entry) => entry.link_id === linkId);
    const moved = this.moved(operation, body, context.head, link);
    if (moved !== undefined) return moved;
    if (link === undefined) return refusal(operation, 404, 'not_found');
    return action === 'relink'
      ? this.relink(link, context)
      : this.dismiss(link, context.head, reason);
  }

  private moved(
    operation: string,
    body: Record<string, unknown>,
    head: RequirementDetailDto,
    link: StoredLink | undefined,
  ): FixtureEntry | undefined {
    if (body['expected_version_id'] !== head.head_version_id) {
      return forced(operation, 'head-moved-412');
    }
    if (link === undefined) return undefined;
    if (body['pinned_version_id'] !== link.version_id) return forced(operation, 'pin-moved-412');
    return link.version_id === head.head_version_id
      ? refusal(operation, 409, 'conflict')
      : undefined;
  }

  private relink(link: StoredLink, { head, links, save }: ReviewContext): FixtureEntry {
    const next = { ...link, version_id: head.head_version_id, version_no: head.head_version_no };
    save(links.map((entry) => (entry.link_id === link.link_id ? next : entry)));
    const body: RequirementLinkResponse = {
      ...next,
      requirement_id: head.requirement_id,
      changed: true,
    };
    return answer('relinkRequirementLink', body);
  }

  private dismiss(link: StoredLink, head: RequirementDetailDto, reason: string): FixtureEntry {
    const known = this.reviewOf(link, head.head_version_id);
    if (known !== null && known.reason !== reason) {
      return refusal('dismissRequirementLink', 409, 'conflict');
    }
    if (known === null) this.record(link, head.head_version_id, reason);
    const body: RequirementLinkReviewResponse = {
      link_id: link.link_id,
      requirement_id: head.requirement_id,
      pinned_version_id: link.version_id,
      reviewed_version_id: head.head_version_id,
      reviewed_version_no: head.head_version_no,
      changed: known === null,
    };
    return answer('dismissRequirementLink', body, { status: known === null ? 201 : 200 });
  }

  private key(link: StoredLink, headVersionId: string): string {
    return `${link.link_id}|${link.version_id}|${headVersionId}`;
  }
}
