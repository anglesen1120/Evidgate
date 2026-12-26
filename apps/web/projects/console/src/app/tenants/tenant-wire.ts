// The operator's directory, usage, project and support-grant answers, checked at the boundary. Only
// the members a screen shows are kept, so nothing else the server sends can reach the page.

import {
  flag,
  list,
  object,
  optional,
  type Read,
  text,
  WireShapeError,
} from '../api/operator-wire';
import type { Page } from '../plans/read-pages';

export interface DirectoryRow {
  readonly id: string;
  readonly status: string;
  /** The workspace was made by its own owner signing up, not set up by anyone else. */
  readonly selfSignedUp: boolean;
}

export interface UsageMetric {
  readonly metric: string;
  /** `null` when the server could not measure it, which is not the same as zero. */
  readonly used: number | null;
  readonly limit: number | null;
  /** The plan's ceiling is the lower limit, so it is the one that applies. */
  readonly planLimits: boolean;
  readonly warnedAt: string | null;
  readonly blockedAt: string | null;
}

export interface OrgUsage {
  readonly period: string;
  readonly metrics: readonly UsageMetric[];
}

export interface ProjectRow {
  readonly id: string;
  readonly name: string;
  readonly status: string;
}

export interface FiledGrant {
  readonly id: string;
  readonly expiresAt: string;
}

export type GivenBackState = 'revoked' | 'expired';

const amount: Read<number> = (value) => {
  if (typeof value !== 'number' || !Number.isFinite(value)) {
    throw new WireShapeError('expected a number');
  }
  return value;
};

function page<Row>(row: Read<Row>): Read<Page<Row>> {
  return (value) => {
    const answer = object(value);
    return {
      items: list(row)(answer['items']),
      nextCursor: optional(text)(answer['next_cursor']),
    };
  };
}

export const readDirectoryWire: Read<Page<DirectoryRow>> = page((value) => {
  const row = object(value);
  return {
    id: text(row['id']),
    status: text(row['status']),
    selfSignedUp: flag(row['self_signed_up']),
  };
});

export const readProjectPageWire: Read<Page<ProjectRow>> = page((value) => {
  const row = object(value);
  return { id: text(row['id']), name: text(row['name']), status: text(row['status']) };
});

const readMetric: Read<UsageMetric> = (value) => {
  const line = object(value);
  const unavailable = optional(text)(line['unavailable_reason']) !== null;
  return {
    metric: text(line['metric']),
    used: unavailable ? null : optional(amount)(line['used']),
    limit: optional(amount)(line['limit']),
    planLimits: optional(text)(line['limit_source']) === 'plan',
    warnedAt: optional(text)(line['warned_at']),
    blockedAt: optional(text)(line['blocked_at']),
  };
};

export const readUsageWire: Read<OrgUsage> = (value) => {
  const usage = object(value);
  return { period: text(usage['period']), metrics: list(readMetric)(usage['metrics']) };
};

export const readFiledGrantWire: Read<FiledGrant> = (value) => {
  const filed = object(value);
  return { id: text(filed['id']), expiresAt: text(filed['expires_at']) };
};

export const readGivenBackWire: Read<GivenBackState> = (value) => {
  const state = text(object(value)['state']);
  if (state !== 'revoked' && state !== 'expired') throw new WireShapeError('expected an end state');
  return state;
};
