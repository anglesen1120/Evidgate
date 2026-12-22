// Seed data and small builders for the requirement workspace's dev fixtures. The scenario classes
// (`fixture-requirements.ts`, `fixture-requirement-coverage.ts`) own the transitions; this module
// only holds the review data, so a state a reviewer can open is readable in one place.
//
// Dev-only, like the rest of `core/dev-fixtures`: see the module comment of `fixture-toggles.ts`.

import type {
  RequirementDetailDto,
  RequirementListItemDto,
  RequirementVersionDto,
} from '@evidgate/sdk';
import type { FixtureEntry } from './fixture-catalog-entries';

/** The ids a review walk opens: one id per seeded requirement, `1` being the epic. */
export function requirementId(n: number): string {
  return 'a7130000-0000-4000-8000-' + n.toString(16).padStart(12, '0');
}

/** The id of version `no` of seeded requirement `n`. */
export function requirementVersionId(n: number, no: number): string {
  return (
    'a7130000-0000-4000-9000-' + n.toString(16).padStart(6, '0') + no.toString(16).padStart(6, '0')
  );
}

/** A stable digest shape; equal bodies give equal digests, which is all a restore review needs. */
export function bodyDigest(body: string): string {
  let hex = '';
  for (let round = 0; round < 8; round += 1) {
    let h = (0x811c9dc5 ^ (round * 0x9e3779b1)) >>> 0;
    for (let i = 0; i < body.length; i += 1) {
      h = Math.imul(h ^ body.charCodeAt(i), 0x01000193) >>> 0;
    }
    hex += h.toString(16).padStart(8, '0');
  }
  return 'sha256:' + hex;
}

/** The ETag of a head: the identity `version`, quoted, exactly as the endpoint sets it. */
export function requirementEtag(version: number): string {
  return '"' + version + '"';
}

export interface RequirementState {
  head: RequirementDetailDto;
  /** Newest first, like the timeline the endpoint answers. */
  versions: RequirementVersionDto[];
}

/** A generated page small enough that the client has to ask for a second one. */
export const SMALL_PAGE = 2;

const BASE_TIME = Date.UTC(2026, 10, 20, 9, 0, 0);

/** An instant `minutes` after the seed epoch; later rows sort later. */
export function seedInstant(minutes: number): string {
  return new Date(BASE_TIME + minutes * 60_000).toISOString();
}

export function versionRow(
  n: number,
  no: number,
  body: string,
  extra: Partial<RequirementVersionDto> = {},
): RequirementVersionDto {
  return {
    version_id: requirementVersionId(n, no),
    version_no: no,
    body,
    content_hash: bodyDigest(body),
    source: 'manual',
    author_membership_id: null,
    reason: null,
    created_at: seedInstant(n * 10 + no),
    ...extra,
  };
}

interface Seed {
  n: number;
  kind: RequirementDetailDto['kind'];
  title: string;
  parent: number | null;
  ref: string | null;
  bodies: readonly string[];
  /** The identity counter, which also moves for edits that append no version. */
  version: number;
}

const SEEDS: readonly Seed[] = [
  {
    n: 1,
    kind: 'epic',
    title: 'Checkout reliability',
    parent: null,
    ref: 'EPIC-12',
    bodies: ['Shoppers finish a purchase without retrying or contacting support.'],
    version: 1,
  },
  {
    n: 2,
    kind: 'user_story',
    title: 'As a shopper I can pay by card',
    parent: 1,
    ref: 'JIRA-142',
    bodies: [
      'A shopper enters card details and sees a confirmation.',
      'A shopper enters card details and sees a confirmation within three seconds.',
    ],
    version: 4,
  },
  {
    n: 3,
    kind: 'acceptance_criterion',
    title: 'A declined card shows retry guidance',
    parent: 2,
    ref: null,
    bodies: ['Given a declined card, the page names the reason and keeps the cart.'],
    version: 1,
  },
  {
    n: 4,
    kind: 'acceptance_criterion',
    title: 'The receipt email arrives within a minute',
    parent: 2,
    ref: null,
    bodies: ['Given a paid order, the receipt email is queued within sixty seconds.'],
    version: 1,
  },
  {
    n: 5,
    kind: 'user_story',
    title: 'As an admin I can refund an order',
    parent: null,
    ref: 'JIRA-190',
    bodies: ['An admin refunds a paid order from the order page.'],
    version: 1,
  },
  {
    n: 6,
    kind: 'acceptance_criterion',
    title: 'The refund appears in the order history',
    parent: 5,
    ref: null,
    bodies: ['Given a refund, the order history lists it with the amount.'],
    version: 1,
  },
  {
    n: 7,
    kind: 'spec_section',
    title: 'Payment provider contract, section 4',
    parent: null,
    ref: null,
    bodies: ['The provider answers authorisation within two seconds or the call is retried once.'],
    version: 1,
  },
  {
    n: 8,
    kind: 'other',
    title: 'Open question: partial refunds',
    parent: null,
    ref: null,
    bodies: ['Whether a partial refund keeps the order open is undecided.'],
    version: 1,
  },
];

function seedState(seed: Seed): RequirementState {
  const versions = seed.bodies.map((body, index) => versionRow(seed.n, index + 1, body));
  const last = versions.at(-1);
  if (last === undefined) throw new Error('a seeded requirement needs a body');
  return {
    head: {
      requirement_id: requirementId(seed.n),
      kind: seed.kind,
      title: seed.title,
      external_ref: seed.ref,
      feature_node_id: null,
      parent_requirement_id: seed.parent === null ? null : requirementId(seed.parent),
      head_version_no: last.version_no,
      version: seed.version,
      created_at: seedInstant(seed.n * 10),
      updated_at: seedInstant(seed.n * 10 + versions.length),
      body: last.body,
      content_hash: last.content_hash,
      head_version_id: last.version_id,
      deleted_at: null,
    },
    versions: versions.reverse(),
  };
}

/** The eight review requirements, in the order a hierarchy list shows them. */
export function seedRequirements(): RequirementState[] {
  return SEEDS.map(seedState);
}

export function listItem(head: RequirementDetailDto): RequirementListItemDto {
  return {
    requirement_id: head.requirement_id,
    kind: head.kind,
    title: head.title,
    external_ref: head.external_ref,
    feature_node_id: head.feature_node_id,
    parent_requirement_id: head.parent_requirement_id,
    head_version_no: head.head_version_no,
    version: head.version,
    created_at: head.created_at,
    updated_at: head.updated_at,
  };
}

/** One keyset page of `rows`; the cursor is the last key served, so a repeat never occurs. */
export function pageOf<T>(
  rows: readonly T[],
  keyOf: (row: T) => string,
  limit: number,
  cursor: string | null,
): { items: T[]; next_cursor: string | null } {
  const start =
    cursor !== null && cursor.startsWith('after:')
      ? rows.findIndex((row) => keyOf(row) === cursor.slice('after:'.length)) + 1
      : 0;
  const items = rows.slice(start, start + limit);
  const last = items.at(-1);
  return {
    items,
    next_cursor: start + items.length < rows.length && last ? 'after:' + keyOf(last) : null,
  };
}

/** A document answering `operation` with `variant` in the corpus file format. */
export function answer(
  operation: string,
  body: unknown,
  options: {
    status?: number;
    etag?: string;
    latency?: number;
    variant?: string;
    headers?: Record<string, string>;
  } = {},
): FixtureEntry {
  return {
    name: 'requirement-review-state',
    document: {
      operation_id: operation,
      variant: options.variant ?? 'ok',
      status: options.status ?? 200,
      headers: {
        ...(options.etag === undefined ? {} : { ETag: options.etag }),
        ...(options.headers ?? {}),
      },
      latency_ms: options.latency ?? 0,
      ...(body === undefined ? {} : { body }),
    },
  };
}

/** `count` generated top-level rows from `offset`, for walks longer than any seed. */
export function generatedRows(offset: number, count: number): RequirementListItemDto[] {
  return Array.from({ length: count }, (_, index) => {
    const n = offset + index;
    return {
      requirement_id: 'a7130000-0000-4000-a000-' + n.toString(16).padStart(12, '0'),
      kind: 'user_story',
      title: 'Generated requirement ' + n,
      external_ref: null,
      feature_node_id: null,
      parent_requirement_id: null,
      head_version_no: 1,
      version: 1,
      created_at: seedInstant(1000 + n),
      updated_at: seedInstant(1000 + n),
    };
  });
}

/** Text that must render as text: markup, an event handler and a script tag. */
export const HTML_LOOKING_TITLE = '<img src=x onerror=alert(1)> Checkout';
export const HTML_LOOKING_BODY =
  '<script>alert(1)</script>\n<b>bold?</b> &amp; [link](javascript:alert(1))';

/** Twenty thousand code points of mixed scripts, astral characters included. */
export function unicodeBody(): string {
  const unit = 'Thanh toán bằng thẻ — 支払い 🙂 ';
  return Array.from(unit.repeat(Math.ceil(20_000 / Array.from(unit).length)))
    .slice(0, 20_000)
    .join('');
}

/** Vietnamese titles long enough to wrap at narrow widths. */
export const LONG_VI_TITLE =
  'Là một khách hàng, tôi muốn thanh toán bằng thẻ tín dụng quốc tế và nhận được xác nhận đơn hàng ngay lập tức trước khi rời khỏi trang';
