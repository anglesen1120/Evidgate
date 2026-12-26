// The requirement workspace's coverage and link review states. A requirement's links are kept per
// project, so linking a case in the review shows up in the next coverage read and unlinking takes
// it away again; the generated states (`two-old-pins`, `targets-truncated`, `case-page-2`, ...)
// are built from the same case catalogue, so counts and rows cannot disagree.
//
// Cases carry the closed-run results of `fixture-requirement-cases.ts`; `not-executed` empties
// them all. `unknown-result-shape` answers a status no client knows, to prove it is refused
// instead of rendered.
//
// Dev-only, like the rest of `core/dev-fixtures`: see the module comment of `fixture-toggles.ts`.

import type { HttpRequest } from '@angular/common/http';
import type {
  RequirementCoverageCaseDto,
  RequirementCoverageResponse,
  RequirementCoverageTargetDto,
  RequirementDetailDto,
  RequirementLinkResponse,
} from '@evidgate/sdk';
import { newUuid } from '../http/random-id';
import { itemId, CHECKLIST_ITEMS } from './fixture-authoring-items';
import type { FixtureEntry } from './fixture-catalog-entries';
import { findFixtureEntry } from './fixture-catalog';
import { queryParameter } from './fixture-routes';
import { objectBody } from './fixture-requirements';
import {
  RequirementReviewFixtures,
  type ReviewAction,
  type StoredLink as Link,
} from './fixture-requirement-review';
import {
  CATALOG,
  caseId,
  coverageCases,
  generatedCases,
  resultCounts,
} from './fixture-requirement-cases';
import { answer, requirementId, requirementVersionId } from './fixture-requirement-seed';

type VariantFor = (operation: string) => string;
type Head = (project: string, id: string) => RequirementDetailDto | undefined;

const ROUTE =
  /^\/projects\/([^/]+)\/authoring\/requirements\/([^/]+)\/(coverage|links)(?:\/([^/]+)(?:\/(relink|dismiss))?)?$/;
const DEFAULT_CASE_PAGE = 50;
const CASE_PAGE_2 = 3;
/** The server's target cap, small enough here to show the truncated state without a long list. */
const TARGET_CAP = 25;

/** Every checklist item the link dialog lists, so a link always names a selectable item. */
const ITEMS = CHECKLIST_ITEMS.map((row) => row.item_id);

function target(
  link: Link,
  headVersionId: string,
  reviews: RequirementReviewFixtures,
): RequirementCoverageTargetDto {
  const stale = link.version_id !== headVersionId;
  return {
    link_id: link.link_id,
    version_id: link.version_id,
    version_no: link.version_no,
    checklist_item_id: link.checklist_item_id,
    manual_test_case_id: link.manual_test_case_id,
    stale,
    state: stale ? 'requirement_changed' : 'current',
    review: stale ? reviews.reviewOf(link, headVersionId) : null,
  };
}

/** The id of stored version `version`: the head's own id, or the seeded id of an older one. */
function pinId(head: RequirementDetailDto, version: number): string {
  if (version === head.head_version_no) return head.head_version_id;
  return requirementVersionId(Number.parseInt(head.requirement_id.slice(-12), 16) || 9, version);
}

function linkAt(head: RequirementDetailDto, version: number, to: Partial<Link>): Link {
  return {
    link_id: newUuid(),
    version_id: pinId(head, version),
    version_no: version,
    checklist_item_id: null,
    manual_test_case_id: null,
    ...to,
  };
}

export class RequirementCoverageFixtureScenario {
  private readonly linked = new Map<string, Link[]>();
  /** Items a generation run made in this page session; a link may name them too. */
  private readonly generated = new Set<string>();
  private readonly reviews = new RequirementReviewFixtures();
  private refreshReads = 0;

  private readonly head: Head;

  constructor(head: Head) {
    this.head = head;
  }

  /** Links accepted checklist items to a requirement version their run was made from. */
  linkGenerated(project: string, id: string, version: number, items: readonly string[]): void {
    const head = this.head(project, id);
    if (head === undefined) return;
    const links = this.links(project, id, head);
    for (const item of items) this.generated.add(item);
    const added = items
      .filter((item) => !links.some((link) => link.checklist_item_id === item))
      .map((item) => linkAt(head, version, { checklist_item_id: item }));
    this.linked.set(this.key(project, id), [...links, ...added]);
  }

  entry(
    request: HttpRequest<unknown>,
    path: string,
    variantFor: VariantFor,
  ): FixtureEntry | undefined {
    const match = ROUTE.exec(path);
    const project = match?.[1];
    const id = match?.[2];
    if (project === undefined || id === undefined) return undefined;
    const head = this.head(project, id);
    if (match?.[3] === 'coverage') {
      return request.method === 'GET'
        ? this.coverage(request, project, id, head, variantFor)
        : undefined;
    }
    const link = match?.[4];
    if (link === undefined) {
      return request.method === 'POST'
        ? this.create(request, project, id, head, variantFor)
        : undefined;
    }
    const action = match?.[5] as ReviewAction | undefined;
    if (action !== undefined) {
      return request.method === 'POST' && head !== undefined
        ? this.review(request, action, project, id, head, link, variantFor)
        : undefined;
    }
    return request.method === 'DELETE' ? this.unlink(project, id, link, variantFor) : undefined;
  }

  private review(
    request: HttpRequest<unknown>,
    action: ReviewAction,
    project: string,
    id: string,
    head: RequirementDetailDto,
    linkId: string,
    variantFor: VariantFor,
  ): FixtureEntry {
    const context = {
      head,
      links: this.links(project, id, head),
      save: (links: Link[]) => this.linked.set(this.key(project, id), links),
    };
    const operation = action === 'relink' ? 'relinkRequirementLink' : 'dismissRequirementLink';
    return this.reviews.act(request, action, linkId, context, variantFor(operation));
  }

  private coverage(
    request: HttpRequest<unknown>,
    project: string,
    id: string,
    head: RequirementDetailDto | undefined,
    variantFor: VariantFor,
  ): FixtureEntry | undefined {
    const variant = variantFor('getRequirementCoverage');
    if (head === undefined) return findFixtureEntry('getRequirementCoverage', 'not-found');
    const after = queryParameter(request.urlWithParams, 'after_code');
    const limit = Number(queryParameter(request.urlWithParams, 'limit') ?? '') || DEFAULT_CASE_PAGE;
    const respond = (
      links: Link[],
      more: { cases?: RequirementCoverageCaseDto[]; size?: number } = {},
    ) => this.respond(head, links, after, more.size ?? limit, more.cases);
    const one = (to: Partial<Link>) => [linkAt(head, head.head_version_no, to)];
    switch (variant) {
      case 'ok':
      case 'mixed-current-stale':
        return respond(this.links(project, id, head));
      case 'not-executed': {
        const links = this.links(project, id, head);
        return respond(links, { cases: coverageCases(links, {}) });
      }
      case 'unlinked':
        return respond([]);
      case 'item-without-cases':
        return respond(one({ checklist_item_id: itemId(3) }));
      case 'item-only-draft-approved-auto':
        return respond(one({ checklist_item_id: itemId(1) }));
      case 'direct-only':
        return respond(one({ manual_test_case_id: caseId(1) }));
      case 'both-deduped':
        return respond([
          ...one({ checklist_item_id: itemId(1) }),
          ...one({ manual_test_case_id: caseId(1) }),
        ]);
      case 'two-old-pins':
        return respond([
          linkAt(head, 1, { checklist_item_id: itemId(1) }),
          linkAt(head, 1, { manual_test_case_id: caseId(3) }),
        ]);
      case 'reviewed-stale': {
        const links = this.links(project, id, head);
        const old = links.find((link) => link.version_id !== head.head_version_id);
        if (old) {
          this.reviews.record(old, head.head_version_id, 'Wording only, the steps are unchanged.');
        }
        return respond(links);
      }
      case 'unknown-state':
        return this.unknownState(head, this.links(project, id, head));
      case 'targets-truncated':
        return this.truncated(head, after, limit);
      case 'case-page-2':
        return respond(one({ checklist_item_id: itemId(1) }), {
          cases: generatedCases(7),
          size: CASE_PAGE_2,
        });
      case 'loading':
        return this.slow(respond(this.links(project, id, head)));
      case 'refresh-error-retained':
        return this.refreshReads++ === 0
          ? respond(this.links(project, id, head))
          : findFixtureEntry('getRequirementCoverage', 'error');
      case 'unknown-result-shape':
        return this.unknownShape(head);
      default:
        return findFixtureEntry('getRequirementCoverage', variant);
    }
  }

  private respond(
    head: RequirementDetailDto,
    links: Link[],
    after: string | null,
    limit: number,
    cases = coverageCases(links),
  ): FixtureEntry {
    return answer('getRequirementCoverage', this.build(head, links, after, limit, cases));
  }

  private build(
    head: RequirementDetailDto,
    links: Link[],
    after: string | null,
    limit: number,
    cases: RequirementCoverageCaseDto[],
  ): RequirementCoverageResponse {
    const targets = links.map((link) => target(link, head.head_version_id, this.reviews));
    const ordered = cases.filter((row) => after === null || row.code > after);
    const page = ordered.slice(0, limit);
    const last = page.at(-1);
    return {
      requirement_id: head.requirement_id,
      head_version_id: head.head_version_id,
      head_version_no: head.head_version_no,
      linked_case_count: cases.length,
      approved_case_count: cases.filter((row) => row.state === 'approved').length,
      link_count: links.length,
      stale_link_count: targets.filter((row) => row.stale).length,
      reviewed_stale_link_count: targets.filter((row) => row.review).length,
      result_source_available: true,
      result_counts: resultCounts(cases),
      targets,
      targets_truncated: false,
      cases: page,
      next_code: page.length < ordered.length && last ? last.code : null,
    };
  }

  private truncated(head: RequirementDetailDto, after: string | null, limit: number): FixtureEntry {
    const links = Array.from({ length: TARGET_CAP + 5 }, () =>
      linkAt(head, head.head_version_no, { checklist_item_id: itemId(3) }),
    );
    const body = this.build(head, links, after, limit, coverageCases(links));
    return answer('getRequirementCoverage', {
      ...body,
      targets: body.targets.slice(0, TARGET_CAP),
      targets_truncated: true,
    });
  }

  /** A target state this client has no name for; it must ask for review, never show current. */
  private unknownState(head: RequirementDetailDto, links: Link[]): FixtureEntry {
    const body = this.build(head, links, null, DEFAULT_CASE_PAGE, coverageCases(links));
    return answer('getRequirementCoverage', {
      ...body,
      targets: body.targets.map((row) => ({ ...row, state: 'superseded' })),
    });
  }

  /** The same document with a long delay, so the loading state stays on screen. */
  private slow(entry: FixtureEntry): FixtureEntry {
    return { ...entry, document: { ...entry.document, latency_ms: 60_000 } };
  }

  /** A result status this client has no name for; it must refuse the body rather than render it. */
  private unknownShape(head: RequirementDetailDto): FixtureEntry {
    const links = [linkAt(head, head.head_version_no, { manual_test_case_id: caseId(1) })];
    const body = this.build(head, links, null, DEFAULT_CASE_PAGE, coverageCases(links));
    return answer('getRequirementCoverage', {
      ...body,
      cases: body.cases.map((row) => ({
        ...row,
        latest_result: { ...row.latest_result, status: 'flaky' },
      })),
    });
  }

  private create(
    request: HttpRequest<unknown>,
    project: string,
    id: string,
    head: RequirementDetailDto | undefined,
    variantFor: VariantFor,
  ): FixtureEntry | undefined {
    const variant = variantFor('createRequirementLink');
    if (head === undefined) return findFixtureEntry('createRequirementLink', 'not-found');
    const asLink = (changed: boolean, link: Link, status: number) =>
      answer('createRequirementLink', this.linkBody(id, link, changed), { status });
    switch (variant) {
      case 'created':
        return asLink(
          true,
          linkAt(head, head.head_version_no, { manual_test_case_id: caseId(2) }),
          201,
        );
      case 'already-current-unchanged':
        return asLink(
          false,
          this.links(project, id, head)[0] ?? linkAt(head, head.head_version_no, {}),
          200,
        );
      case 'ok':
        return this.createLink(request, project, id, head);
      default:
        return findFixtureEntry('createRequirementLink', variant);
    }
  }

  private createLink(
    request: HttpRequest<unknown>,
    project: string,
    id: string,
    head: RequirementDetailDto,
  ): FixtureEntry | undefined {
    const body = objectBody(request);
    const item = typeof body['checklist_item_id'] === 'string' ? body['checklist_item_id'] : null;
    const direct =
      typeof body['manual_test_case_id'] === 'string' ? body['manual_test_case_id'] : null;
    const known =
      item !== null
        ? ITEMS.includes(item) || this.generated.has(item)
        : CATALOG.some((row) => row.case_id === direct);
    if ((item === null) === (direct === null) || !known) {
      return findFixtureEntry('createRequirementLink', 'target-invalid');
    }
    if (body['expected_version_id'] !== head.head_version_id) {
      return findFixtureEntry('createRequirementLink', 'head-moved-412');
    }
    const links = this.links(project, id, head);
    const existing = links.find(
      (link) => link.checklist_item_id === item && link.manual_test_case_id === direct,
    );
    if (existing !== undefined) {
      // A target pinned at an older version is refused, never silently re-pinned.
      return existing.version_id === head.head_version_id
        ? answer('createRequirementLink', this.linkBody(id, existing, false))
        : findFixtureEntry('createRequirementLink', 'old-pin-409');
    }
    const next = linkAt(head, head.head_version_no, {
      checklist_item_id: item,
      manual_test_case_id: direct,
    });
    this.linked.set(this.key(project, id), [...links, next]);
    return answer('createRequirementLink', this.linkBody(id, next, true), { status: 201 });
  }

  private unlink(
    project: string,
    id: string,
    linkId: string,
    variantFor: VariantFor,
  ): FixtureEntry | undefined {
    const variant = variantFor('deleteRequirementLink');
    if (variant === 'unlink-success')
      return answer('deleteRequirementLink', undefined, { status: 204 });
    if (variant !== 'ok') return findFixtureEntry('deleteRequirementLink', variant);
    const head = this.head(project, id);
    const links = head ? this.links(project, id, head) : [];
    if (!links.some((link) => link.link_id === linkId)) {
      return findFixtureEntry('deleteRequirementLink', 'unlink-not-found');
    }
    this.linked.set(
      this.key(project, id),
      links.filter((link) => link.link_id !== linkId),
    );
    return answer('deleteRequirementLink', undefined, { status: 204 });
  }

  private linkBody(id: string, link: Link, changed: boolean): RequirementLinkResponse {
    return {
      link_id: link.link_id,
      requirement_id: id,
      version_id: link.version_id,
      version_no: link.version_no,
      checklist_item_id: link.checklist_item_id,
      manual_test_case_id: link.manual_test_case_id,
      changed,
    };
  }

  /** The stored links; the seeded story starts with one current and one stale pin. */
  private links(project: string, id: string, head: RequirementDetailDto): Link[] {
    const key = this.key(project, id);
    const known = this.linked.get(key);
    if (known !== undefined) return known;
    const seeded =
      id === requirementId(2)
        ? [
            linkAt(head, head.head_version_no, { checklist_item_id: itemId(1) }),
            linkAt(head, 1, { manual_test_case_id: caseId(3) }),
          ]
        : [];
    this.linked.set(key, seeded);
    return seeded;
  }

  private key(project: string, id: string): string {
    return project + '/' + id;
  }
}
