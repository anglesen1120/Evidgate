import { computed, signal, type Provider, type WritableSignal } from '@angular/core';
import type { SupportGrant, SupportGrantList } from '@evidgate/sdk';
import { vi } from 'vitest';
import type { SupportGrantsDataService } from '../../../core/data/support-grants-data.service';
import { ApiRequestError, type ApiError } from '../../../core/http/api-error';
import { SessionStore } from '../../../core/session/session.store';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow/narrow-mutation-policy';

const HOUR = 60 * 60 * 1000;

/** A grant filed an hour ago that ends in a day, waiting for approval unless overridden. */
export function supportGrant(overrides: Partial<SupportGrant> = {}): SupportGrant {
  return {
    id: 'grant-1',
    org_id: 'org-1',
    operator_user_id: 'operator-1',
    scopes: ['project:read'],
    project_ids: ['project-1'],
    reason: 'Investigate a failing upload.',
    state: 'requested',
    approved_by: null,
    approved_at: null,
    expires_at: new Date(Date.now() + 24 * HOUR).toISOString(),
    revoked_at: null,
    created_at: new Date(Date.now() - HOUR).toISOString(),
    ...overrides,
  };
}

export function grantPage(
  items: SupportGrant[],
  next_cursor: string | null = null,
): SupportGrantList {
  return { items, next_cursor };
}

export function apiFailure(error: Partial<ApiError>): ApiRequestError {
  return new ApiRequestError({
    kind: 'unexpected',
    status: 500,
    code: 'internal_error',
    message: 'The server refused.',
    requestId: null,
    retryable: false,
    details: [],
    retryAfterSeconds: null,
    ...error,
  });
}

export function fakeSupportData() {
  return {
    list: vi.fn<SupportGrantsDataService['list']>(),
    approve: vi.fn<SupportGrantsDataService['approve']>().mockResolvedValue(undefined),
    revoke: vi.fn<SupportGrantsDataService['revoke']>().mockResolvedValue(undefined),
  };
}

/** The session members the support screens read, with switchable organization and grants. */
export interface FakeSupportSession {
  readonly currentOrg: WritableSignal<{ id: string; name: string }>;
  readonly granted: WritableSignal<ReadonlySet<string>>;
  readonly projects: WritableSignal<{ id: string; name: string }[]>;
  has(code: string): boolean;
}

export function fakeSupportSession(
  codes: readonly string[] = ['support:read', 'support:approve'],
): FakeSupportSession {
  const currentOrg = signal({ id: 'org-1', name: 'Acme QA' });
  const granted = signal<ReadonlySet<string>>(new Set(codes));
  const projects = signal([{ id: 'project-1', name: 'Storefront web' }]);
  const has = (code: string): boolean => granted().has(code);
  return { currentOrg, granted, projects, has };
}

export function supportProviders(session: FakeSupportSession, wide = signal(true)): Provider[] {
  return [
    { provide: SessionStore, useValue: session },
    {
      provide: NarrowMutationPolicy,
      useValue: {
        canMutate: wide,
        narrow: computed(() => !wide()),
        allowsMutation: () => wide(),
      },
    },
  ];
}
