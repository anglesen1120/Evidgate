import type { SupportGrant } from '@evidgate/sdk';
import type { ApiError } from '../../../core/http/api-error';
import type { StatusTone } from '../../../shared/ui/chips/status-pill.component';

export type SupportAction = 'approve' | 'revoke';

/** Mirrors the server: only a request can be approved; a request or an approval can be revoked. */
export function allowsAction(grant: SupportGrant, action: SupportAction): boolean {
  if (action === 'approve') return grant.state === 'requested';
  return grant.state === 'requested' || grant.state === 'approved';
}

export const RELOAD_REQUESTS = $localize`:@@settings.support.reload:Reload requests`;

export const GRANT_STATES: Record<SupportGrant['state'], { label: string; tone: StatusTone }> = {
  requested: {
    label: $localize`:@@settings.support.state.requested:Waiting for approval`,
    tone: 'warning',
  },
  approved: { label: $localize`:@@settings.support.state.approved:Approved`, tone: 'info' },
  revoked: { label: $localize`:@@settings.support.state.revoked:Revoked`, tone: 'neutral' },
  expired: { label: $localize`:@@settings.support.state.expired:Expired`, tone: 'neutral' },
};

export interface ScopeText {
  readonly scope: string;
  readonly text: string;
  readonly unknown: boolean;
}

/** An unrecognized scope is never translated into a guess: the raw code is shown with a warning. */
export function scopeText(scope: string, namesProjects: boolean): ScopeText {
  if (scope === 'project:read') {
    return {
      scope,
      unknown: false,
      text: namesProjects
        ? $localize`:@@settings.support.scope.project-read:Evidgate support can read the named projects`
        : $localize`:@@settings.support.scope.organization-read:Evidgate support can read organization-level information. No project is named, so project data stays closed.`,
    };
  }
  if (scope === 'billing:write') {
    return {
      scope,
      unknown: false,
      text: $localize`:@@settings.support.scope.billing-write:Evidgate support can change the organization's plan`,
    };
  }
  if (scope === 'usage:read') {
    return {
      scope,
      unknown: false,
      text: $localize`:@@settings.support.scope.usage-read:Evidgate support can read your organization's usage totals`,
    };
  }
  return {
    scope,
    unknown: true,
    text: $localize`:@@settings.support.scope.unknown:Unrecognized permission. Do not approve unless you know what it allows.`,
  };
}

/** The refusals the approve and revoke operations document; the server text covers the rest. */
export function decisionErrorText(error: ApiError): string {
  switch (error.code) {
    case 'approver_not_tenant_admin':
      return $localize`:@@settings.support.error.not-admin:Only an administrator of this organization can approve support access.`;
    case 'grant_not_requested':
      return $localize`:@@settings.support.error.not-requested:This request is no longer waiting for approval. Reload to see its current state.`;
    case 'grant_already_revoked':
      return $localize`:@@settings.support.error.already-revoked:This access has already been revoked. Reload to see its current state.`;
    case 'idempotency_conflict':
      return $localize`:@@settings.support.error.idempotency:This action collided with an earlier attempt. Reload, check the state, then try again.`;
    case 'approver_must_differ':
      return $localize`:@@settings.support.error.approver-differs:The person who asked for access cannot approve it. Another administrator must approve.`;
  }
  switch (error.kind) {
    case 'precondition_failed':
      return $localize`:@@settings.support.error.precondition:This request changed while you were reviewing it. Reload and review it again.`;
    case 'unavailable':
      return $localize`:@@settings.support.error.unavailable:The service is temporarily unavailable. Nothing is confirmed; try again.`;
    default:
      return error.message;
  }
}
