// What the operator has typed into the access request, what is wrong with it, and the body it sends.

import { BILLING_WRITE, type MsUntil, PROJECT_READ, type Scope, USAGE_READ } from './grant-state';

export const MAX_PROJECTS = 100;
export const MAX_REASON = 1000;
export const MAX_HOURS = 72;
/** A request waits for another person to approve it, so the offered expiry leaves them a day. */
export const DEFAULT_HOURS = 24;

const HOUR_MS = 3_600_000;
const ID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

export const isId = (value: string): boolean => ID.test(value);

export interface Draft {
  readonly orgId: string;
  readonly scopes: readonly Scope[];
  /** One project id per line, as typed. */
  readonly projectIds: string;
  readonly reason: string;
  /** A `datetime-local` value, read as UTC. */
  readonly expires: string;
}

export function newDraft(orgId: string, now: number, scope: Scope = PROJECT_READ): Draft {
  const expires = new Date(now + DEFAULT_HOURS * HOUR_MS).toISOString().slice(0, 16);
  return { orgId, scopes: [scope], projectIds: '', reason: '', expires };
}

/** A usage grant alone names no project; the other two scopes need them. */
export const needsProjects = (scopes: readonly Scope[]): boolean =>
  scopes.includes(PROJECT_READ) || scopes.includes(BILLING_WRITE);

const lines = (value: string): string[] =>
  value
    .split('\n')
    .map((line) => line.trim())
    .filter((line) => line !== '');

const expiresAt = (value: string): string | null => {
  const at = Date.parse(`${value}Z`);
  return Number.isNaN(at) ? null : new Date(at).toISOString();
};

export function orgError(orgId: string): string | null {
  const id = orgId.trim();
  if (id === '') {
    return $localize`:@@console.tenants.org-required:Enter the organization id.`;
  }
  return isId(id)
    ? null
    : $localize`:@@console.tenants.org-invalid:This is not an organization id. An id has 36 characters, such as 00000000-0000-4000-8000-000000000000.`;
}

export function scopeError(scopes: readonly Scope[]): string | null {
  return scopes.length > 0
    ? null
    : $localize`:@@console.tenants.scope-required:Choose at least one scope.`;
}

export function projectsError(draft: Draft): string | null {
  if (!needsProjects(draft.scopes)) return null;
  const ids = lines(draft.projectIds);
  if (ids.length === 0) {
    return $localize`:@@console.tenants.projects-required:Enter at least one project id.`;
  }
  const bad = ids.findIndex((id) => !isId(id));
  if (bad >= 0) {
    return $localize`:@@console.tenants.projects-invalid:Entry ${bad + 1}:line: is not a project id.`;
  }
  return new Set(ids.map((id) => id.toLowerCase())).size > MAX_PROJECTS
    ? $localize`:@@console.tenants.projects-too-many:Enter at most ${MAX_PROJECTS}:count: project ids.`
    : null;
}

export function reasonError(reason: string): string | null {
  const trimmed = reason.trim();
  if (trimmed === '') {
    return $localize`:@@console.tenants.reason-required:Write why you need access.`;
  }
  // Counted in code points, as the server counts them.
  return [...trimmed].length > MAX_REASON
    ? $localize`:@@console.tenants.reason-too-long:The reason is longer than ${MAX_REASON}:count: characters.`
    : null;
}

export const TOO_LONG = $localize`:@@console.tenants.expires-too-long:Access can last at most ${MAX_HOURS}:hours: hours. Choose an earlier time.`;

export function expiresError(value: string, msUntil: MsUntil): string | null {
  const at = expiresAt(value);
  if (at === null) {
    return $localize`:@@console.tenants.expires-required:Choose when the access ends.`;
  }
  const left = msUntil(at);
  if (left <= 0) {
    return $localize`:@@console.tenants.expires-past:The end time must be in the future.`;
  }
  return left > MAX_HOURS * HOUR_MS ? TOO_LONG : null;
}

/** Only for a draft that has no error. */
export function requestBody(draft: Draft) {
  return {
    org_id: draft.orgId.trim().toLowerCase(),
    scopes: [...draft.scopes].sort(),
    project_ids: needsProjects(draft.scopes)
      ? [...new Set(lines(draft.projectIds).map((id) => id.toLowerCase()))]
      : [],
    reason: draft.reason.trim(),
    expires_at: expiresAt(draft.expires),
  };
}

export const SCOPES: readonly Scope[] = [PROJECT_READ, USAGE_READ, BILLING_WRITE];
