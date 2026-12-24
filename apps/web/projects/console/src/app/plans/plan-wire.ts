// The plan, assignment and support-grant answers. The operator routes are outside the public OpenAPI
// document, so a renamed member fails the read instead of showing a blank or a zero.

import {
  list,
  object,
  optional,
  type Read,
  text,
  whole,
  WireShapeError,
} from '../api/operator-wire';

/** A number the server may send with a fraction: the ledger sums are decimals. */
const amount: Read<number> = (value) => {
  if (typeof value !== 'number' || !Number.isFinite(value)) {
    throw new WireShapeError('expected a number');
  }
  return value;
};

export interface PlanLimit {
  readonly metric: string;
  readonly limit: number;
}

/** One published revision. `id` is what an assignment and `If-Match` name. */
export interface PlanRevision {
  readonly id: string;
  readonly code: string;
  readonly revision: number;
  readonly label: string;
  readonly limits: readonly PlanLimit[];
  readonly publishedBy: string;
  readonly publishedAt: string;
}

export interface PlanPage {
  readonly items: readonly PlanRevision[];
  readonly nextCursor: string | null;
}

export interface UsageLine {
  readonly metric: string;
  /** `null`: the plan does not limit this metric. */
  readonly planLimit: number | null;
  /** `null`: the organization has no cap of its own. */
  readonly ownCap: number | null;
  readonly used: number;
}

export interface Assignment {
  readonly assigned: boolean;
  readonly planRevisionId: string | null;
  readonly planCode: string | null;
  readonly planRevision: number | null;
  readonly effectiveAt: string | null;
  /** The calendar month the usage covers, `YYYY-MM`. */
  readonly period: string;
  readonly usage: readonly UsageLine[];
}

export interface SupportGrant {
  readonly id: string;
  readonly orgId: string;
  readonly scopes: readonly string[];
  readonly state: string;
  readonly expiresAt: string | null;
  readonly createdAt: string;
}

export interface SupportGrantPage {
  readonly items: readonly SupportGrant[];
  readonly nextCursor: string | null;
}

const readLimit: Read<PlanLimit> = (value) => {
  const limit = object(value);
  return { metric: text(limit['metric']), limit: whole(limit['limit']) };
};

export const readPlanRevisionWire: Read<PlanRevision> = (value) => {
  const plan = object(value);
  return {
    id: text(plan['id']),
    code: text(plan['code']),
    revision: whole(plan['revision']),
    label: text(plan['label']),
    limits: list(readLimit)(plan['limits']),
    publishedBy: text(plan['published_by']),
    publishedAt: text(plan['published_at']),
  };
};

export const readPlanPageWire: Read<PlanPage> = (value) => {
  const page = object(value);
  return {
    items: list(readPlanRevisionWire)(page['items']),
    nextCursor: optional(text)(page['next_cursor']),
  };
};

const readUsage: Read<UsageLine> = (value) => {
  const line = object(value);
  return {
    metric: text(line['metric']),
    planLimit: optional(whole)(line['plan_limit']),
    ownCap: optional(amount)(line['own_cap']),
    used: amount(line['used']),
  };
};

export const readAssignmentWire: Read<Assignment> = (value) => {
  const view = object(value);
  const status = text(view['status']);
  if (status !== 'assigned' && status !== 'unassigned') {
    throw new WireShapeError('expected an assignment status');
  }
  return {
    assigned: status === 'assigned',
    planRevisionId: optional(text)(view['plan_revision_id']),
    planCode: optional(text)(view['plan_code']),
    planRevision: optional(whole)(view['plan_revision']),
    effectiveAt: optional(text)(view['effective_at']),
    period: text(view['period']),
    usage: list(readUsage)(view['usage']),
  };
};

/** Only the change's effective time is used; the screen reads the assignment again afterwards. */
export const readReceiptWire: Read<{ readonly effectiveAt: string }> = (value) => ({
  effectiveAt: text(object(value)['effective_at']),
});

const readGrant: Read<SupportGrant> = (value) => {
  const grant = object(value);
  return {
    id: text(grant['id']),
    orgId: text(grant['org_id']),
    scopes: list(text)(grant['scopes']),
    state: text(grant['state']),
    expiresAt: optional(text)(grant['expires_at']),
    createdAt: text(grant['created_at']),
  };
};

export const readGrantPageWire: Read<SupportGrantPage> = (value) => {
  const page = object(value);
  return {
    items: list(readGrant)(page['items']),
    nextCursor: optional(text)(page['next_cursor']),
  };
};
