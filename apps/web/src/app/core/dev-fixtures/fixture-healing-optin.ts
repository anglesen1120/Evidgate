// The organization's AI consent for a fixtures session: one in-memory row set that the request,
// approve and revoke writes change, so a confirmed action reads back. The starting state is selected
// with `?fixture.variant.listHealingOptIns=`, one of `SEEDS`, `error`, or `loading` (a read that
// stays open); the default is the sole member who has not consented yet. It also answers
// `GET /me`, which names "you" on a consent.

import type { HttpRequest } from '@angular/common/http';
import type { HealingOptInPage, HealingOptInView } from '@evidgate/sdk';

import type { FixtureEntry } from './fixture-catalog-entries';

const ME = '018f0000-0000-7000-8000-00000000c001';
const OTHER = '018f0000-0000-7000-8000-00000000c002';
const PROVIDER = 'api.llm.fixture.test';

function row(
  state: HealingOptInView['state'],
  changes: Partial<HealingOptInView> = {},
): HealingOptInView {
  return {
    id: '018f0000-0000-7000-8000-00000000d001',
    provider: PROVIDER,
    state,
    scope: { all: true },
    requested_by: ME,
    requested_at: '2026-11-02T08:00:00Z',
    requested_expires_at: '2026-12-02T08:00:00Z',
    approved_by: null,
    approved_at: null,
    test_data_only_acknowledged: false,
    closed_by: null,
    closed_at: null,
    close_reason: null,
    revoked_by: null,
    revoked_at: null,
    revoke_reason: null,
    mode: 'two_person',
    ...changes,
  };
}

const APPROVED = { approved_at: '2026-11-03T09:30:00Z', test_data_only_acknowledged: true };

const SEEDS: Record<string, Omit<HealingOptInPage, 'next_cursor'>> = {
  ok: { items: [], sole_consent_available: true, provider: PROVIDER },
  several: { items: [], sole_consent_available: false, provider: PROVIDER },
  pending: {
    items: [row('requested', { requested_by: OTHER })],
    sole_consent_available: false,
    provider: PROVIDER,
  },
  active: {
    items: [row('active', { ...APPROVED, approved_by: ME, mode: 'sole_member' })],
    sole_consent_available: true,
    provider: PROVIDER,
  },
  'active-two': {
    items: [row('active', { ...APPROVED, approved_by: ME, requested_by: OTHER })],
    sole_consent_available: false,
    provider: PROVIDER,
  },
  revoked: { items: [row('revoked')], sole_consent_available: true, provider: PROVIDER },
  unconfigured: { items: [], sole_consent_available: true, provider: null },
};

function answer(operation: string, body: unknown, status = 200, latencyMs = 0): FixtureEntry {
  return {
    name: 'healing-optin-review-state',
    document: {
      operation_id: operation,
      variant: 'ok',
      status,
      headers: {},
      latency_ms: latencyMs,
      body,
    },
  };
}

export class HealingOptInFixtureScenario {
  private rows: HealingOptInView[] | null = null;

  entry(
    request: HttpRequest<unknown>,
    path: string,
    variantFor: (operation: string) => string,
  ): FixtureEntry | undefined {
    if (request.method === 'GET' && path === '/me') {
      return answer('getMyProfile', {
        id: ME,
        email: 'owner@fixture.test',
        display_name: 'Fixture Owner',
        preferred_locale: null,
      });
    }
    const match = /^\/orgs\/[^/]+\/healing\/optin-requests(?:\/[^/]+\/(approve|revoke))?$/.exec(
      path,
    );
    if (match === null) return undefined;
    const variant = variantFor('listHealingOptIns');
    if (variant === 'error') {
      return answer(
        'listHealingOptIns',
        {
          error: {
            code: 'unavailable',
            message: 'The fixture consent read failed.',
            request_id: 'req-fixture-consent',
            retryable: true,
            details: [],
          },
        },
        503,
      );
    }
    if (variant === 'loading') return answer('listHealingOptIns', null, 200, 600_000);
    const seed = SEEDS[variant];
    if (seed === undefined) return undefined;
    this.rows ??= [...seed.items];
    const action = match[1];
    if (request.method === 'GET' && action === undefined) {
      return answer('listHealingOptIns', { ...seed, items: this.rows, next_cursor: null });
    }
    if (request.method !== 'POST') return undefined;
    if (action === undefined) {
      this.rows = [row('requested'), ...this.rows];
      return answer('requestHealingOptIn', this.rows[0], 201);
    }
    const [latest, ...older] = this.rows;
    if (latest === undefined) return undefined;
    const now = new Date().toISOString();
    const next: HealingOptInView =
      action === 'approve'
        ? {
            ...latest,
            ...APPROVED,
            state: 'active',
            approved_at: now,
            approved_by: ME,
            mode: latest.requested_by === ME ? 'sole_member' : 'two_person',
          }
        : { ...latest, state: 'revoked', revoked_by: ME, revoked_at: now };
    this.rows = [next, ...older];
    return answer(action === 'approve' ? 'approveHealingOptIn' : 'revokeHealingOptIn', next);
  }
}
