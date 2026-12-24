// Variant grammar and mutable operation records of the tracker-filing fixture: the closed set of
// refusal reasons, one create mode per variant token, the error token tables, and the filings a
// scenario remembers (by id, by Idempotency-Key and by connection + source).
//
// Dev-only, like the rest of `core/dev-fixtures`: see the module comment of `fixture-toggles.ts`.

import type { TrackerIssueOperationDto, TrackerIssuePreviewDto } from '@evidgate/sdk';

export type FilingState = TrackerIssueOperationDto['state'];
export type FilingProvider = TrackerIssuePreviewDto['provider'];

export interface ErrorShape {
  readonly status: number;
  readonly code: string;
  readonly retryAfter?: string;
  readonly retryable?: boolean;
}

export const REFUSAL_REASONS: Readonly<Record<string, string>> = {
  'provider-refused': 'provider_refused',
  'write-disabled': 'write_disabled',
  'token-unavailable': 'token_unavailable',
  'preview-changed': 'preview_changed',
  'source-not-failed': 'source_not_failed',
};

export const COMMON_ERRORS: Readonly<Record<string, ErrorShape>> = {
  'source-not-failed': { status: 422, code: 'tracker_source_not_failed' },
  'not-failed': { status: 422, code: 'tracker_source_not_failed' },
  'source-superseded': { status: 422, code: 'tracker_source_superseded' },
  superseded: { status: 422, code: 'tracker_source_superseded' },
  'content-refused': { status: 422, code: 'tracker_content_refused' },
  'write-disabled': { status: 409, code: 'tracker_write_disabled' },
  'reauth-required': { status: 409, code: 'tracker_reauth_required' },
  'target-missing': { status: 409, code: 'tracker_target_missing' },
  'provider-unavailable': { status: 409, code: 'tracker_provider_unavailable' },
  'preview-changed': { status: 409, code: 'tracker_preview_changed' },
  'bad-key': { status: 400, code: 'request_invalid' },
  'idempotency-conflict': { status: 409, code: 'idempotency_conflict' },
  'throttled-30': { status: 429, code: 'rate_limited', retryAfter: '30', retryable: true },
  'throttled-1': { status: 429, code: 'rate_limited', retryAfter: '1', retryable: true },
  'quota-exceeded': { status: 429, code: 'quota_exceeded', retryAfter: '30', retryable: true },
  internal: { status: 500, code: 'internal_error' },
  'unknown-code': { status: 409, code: 'tracker_unexpected_failure' },
};

export const CREATE_MODES: Readonly<Record<string, string>> = {
  ok: 'created',
  created: 'created',
  'already-filed': 'already_filed',
  reserved: 'reserved',
  'reserved-stuck': 'reserved_stuck',
  'reserved-expired': 'reserved_expired',
  linked: 'linked',
  'link-failed': 'link_failed',
  unknown: 'unknown',
  'unknown-stuck': 'unknown_stuck',
  lost: 'lost',
  'lost-always': 'lost_always',
};

export interface FilingRecord {
  readonly id: string;
  readonly project: string;
  readonly connectionId: string;
  readonly provider: FilingProvider;
  readonly sourceKey: string;
  readonly title: string;
  readonly bodyHash: string;
  readonly idempotencyKey: string;
  state: FilingState;
  refusalReason: string | null;
  issueKey: string | null;
  trackerItemId: string | null;
  readonly reservedAt: string;
  /** Whether a create replay or a read moves `state` on; null for a terminal answer. */
  settleTo: FilingState | null;
  /** Reads still needed before a reserved state becomes `created`. */
  settleReadsLeft: number;
  /** A reserved answer that reads as `unknown` forever (`reserved-expired`). */
  readonly readExpired: boolean;
  /** The create answer claims the filing existed before this request (first response). */
  alreadyFiledOnCreate: boolean;
}

const TIME_BASE = Date.UTC(2026, 11, 24, 9, 0, 0);

function recordId(sequence: number): string {
  return '018f0000-0000-7000-8b00-' + sequence.toString(16).padStart(12, '0');
}

function itemId(sequence: number): string {
  return '018f0000-0000-7000-8a00-' + sequence.toString(16).padStart(12, '0');
}

/** The filings one scenario remembers, with its idempotency keys and issue counters. */
export class FilingStore {
  readonly records: FilingRecord[] = [];
  private readonly byId = new Map<string, FilingRecord>();
  private readonly byKey = new Map<string, FilingRecord>();
  private readonly revisions = new Map<string, number>();
  private readonly changedOnceSeen = new Map<string, number>();
  private sequence = 0;
  private jiraIssues = 600;
  private linearIssues = 300;

  add(record: Omit<FilingRecord, 'id' | 'reservedAt'>): FilingRecord {
    this.sequence += 1;
    const full: FilingRecord = {
      ...record,
      id: recordId(this.sequence),
      reservedAt: new Date(TIME_BASE + this.sequence * 60_000).toISOString(),
    };
    this.records.push(full);
    this.byId.set(full.id, full);
    this.byKey.set(full.idempotencyKey, full);
    return full;
  }

  byOperationId(id: string): FilingRecord | undefined {
    return this.byId.get(id);
  }

  byIdempotencyKey(key: string): FilingRecord | undefined {
    return this.byKey.get(key);
  }

  /** The active filing of one source on one connection, if any; a refused filing frees the source. */
  activeFor(connectionId: string, sourceKey: string): FilingRecord | undefined {
    return this.records.find(
      (row) =>
        row.connectionId === connectionId && row.sourceKey === sourceKey && row.state !== 'refused',
    );
  }

  nextIssueKey(provider: FilingProvider): { key: string; itemId: string } {
    if (provider === 'jira_cloud') {
      this.jiraIssues += 1;
      return { key: `PAY-${this.jiraIssues}`, itemId: itemId(this.sequence + this.jiraIssues) };
    }
    this.linearIssues += 1;
    return { key: `WEB-${this.linearIssues}`, itemId: itemId(this.sequence + this.linearIssues) };
  }

  /**
   * Advances a reserved/unknown/link-failed record the way a repeated create call (reconcile)
   * does. Returns true when the record moved to a new state.
   */
  reconcile(record: FilingRecord): boolean {
    if (record.state === 'reserved' && record.settleTo !== null) {
      this.settle(record, record.settleTo);
      return true;
    }
    if (record.state === 'unknown' && record.settleTo !== null) {
      this.settle(record, record.settleTo);
      return true;
    }
    if (record.state === 'link_failed' && record.settleTo === 'linked') {
      const item = this.nextIssueKey(record.provider);
      record.trackerItemId = item.itemId;
      record.state = 'linked';
      return true;
    }
    return false;
  }

  /** Gives a settled record the issue key (and tracker item) it did not have yet. */
  settle(record: FilingRecord, to: FilingState): void {
    if (record.issueKey === null || record.trackerItemId === null) {
      const issued = this.nextIssueKey(record.provider);
      if (record.issueKey === null) record.issueKey = issued.key;
      if (record.trackerItemId === null && to !== 'link_failed')
        record.trackerItemId = issued.itemId;
    }
    record.state = to;
  }

  /** One read of a record: a reserved one settles to `created` after its reads run out. */
  read(record: FilingRecord): FilingState {
    if (record.state !== 'reserved') return record.state;
    if (record.readExpired) return 'unknown';
    if (record.settleTo === null) return 'reserved';
    record.settleReadsLeft -= 1;
    if (record.settleReadsLeft > 0) return 'reserved';
    this.settle(record, record.settleTo);
    return record.state;
  }

  revisionOf(sourceKey: string): number {
    return this.revisions.get(sourceKey) ?? 0;
  }

  bumpRevision(sourceKey: string): number {
    const next = this.revisionOf(sourceKey) + 1;
    this.revisions.set(sourceKey, next);
    return next;
  }

  /** How many times the one-shot `preview-changed-once` refusal was spent on this source. */
  changedOnceCount(sourceKey: string): number {
    return this.changedOnceSeen.get(sourceKey) ?? 0;
  }

  markChangedOnce(sourceKey: string): void {
    this.changedOnceSeen.set(sourceKey, this.changedOnceCount(sourceKey) + 1);
  }
}
