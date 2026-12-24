// The write-consent routes: allowing issue creation (authorizeTrackerWrite -> consent URL) and
// withdrawing it (withdrawTrackerWrite -> 204, the connection needs re-authorising before it can
// read again). Both change the per-project connection state the list route answers from.
//
// Dev-only, like the rest of `core/dev-fixtures`: see the module comment of `fixture-toggles.ts`.

import type { HttpRequest } from '@angular/common/http';
import { newUuid } from '../http/random-id';
import type { FixtureEntry } from './fixture-catalog';
import {
  failureEntry,
  PROVIDERS,
  PROVIDER_IDS,
  successEntry,
  tokenRefusal,
  type ProjectTrackers,
  type TrackerProviderKey,
} from './fixture-tracker-state';

export type VariantFor = (operation: string) => string;
export type StoreOf = (project: string, variantFor: VariantFor) => ProjectTrackers;

const JIRA_WRITE_SCOPE = 'read%3Ajira-work%20write%3Ajira-work%20read%3Ajira-user%20offline_access';

/** The provider consent address the allowlist accepts, carrying the read and write scopes. */
export function consentUrlFor(
  provider: TrackerProviderKey,
  scopes: { jira: string; linear: string },
): string {
  const state = newUuid();
  if (provider === 'jira_cloud') {
    const redirect = `${location.origin}/v1/tracker-connections/${provider}/callback`;
    return (
      `https://auth.atlassian.com/authorize?audience=api.atlassian.com&client_id=evidgate-fixture` +
      `&scope=${scopes.jira}&redirect_uri=${encodeURIComponent(redirect)}` +
      `&state=${state}&response_type=code&prompt=consent`
    );
  }
  const redirect = `${location.origin}/v1/tracker-connections/${provider}/callback`;
  return (
    `https://linear.app/oauth/authorize?client_id=evidgate-fixture&redirect_uri=${encodeURIComponent(redirect)}` +
    `&response_type=code&scope=${scopes.linear}&state=${state}`
  );
}

export const WRITE_SCOPES = { jira: JIRA_WRITE_SCOPE, linear: 'read%20write' };

function providerOfId(connectionId: string): TrackerProviderKey | null {
  return PROVIDERS.find((provider) => PROVIDER_IDS[provider] === connectionId) ?? null;
}

/** POST .../tracker-connections/{c}/write-consent: a consent URL, or the refusal the state earns. */
export function handleAuthorizeWrite(
  request: HttpRequest<unknown>,
  project: string,
  connectionId: string,
  variantFor: VariantFor,
  storeOf: StoreOf,
): FixtureEntry {
  const operation = 'authorizeTrackerWrite';
  const variant = variantFor(operation);
  const refusal = tokenRefusal(operation, variant, request, true);
  if (refusal !== undefined) return refusal;
  const provider = providerOfId(connectionId);
  if (provider === null) return failureEntry(operation, request, 404, 'not_found');
  const store = storeOf(project, variantFor);
  if (store.reader) return failureEntry(operation, request, 403, 'forbidden');
  const connection = store.slots[provider].connection;
  if (connection === null || connection.state === 'disconnected') {
    return failureEntry(operation, request, 404, 'not_found');
  }
  if (connection.state === 'needs_reauth') {
    return failureEntry(operation, request, 409, 'tracker_reauth_required');
  }
  const token = variant.trim().replace(/_/g, '-');
  if (token !== 'cancelled' && token !== 'denied') store.slots[provider].pendingWrite = true;
  return successEntry(
    operation,
    {
      authorization_url: consentUrlFor(provider, WRITE_SCOPES),
      expires_at: new Date(Date.now() + 600_000).toISOString(),
    },
    request,
  );
}

/**
 * DELETE .../tracker-connections/{c}/write-consent: 204 with no body. The connection becomes
 * needs_reauth, its stored access erased, so a later read is refused until it is authorised again.
 */
export function handleWithdrawWrite(
  request: HttpRequest<unknown>,
  project: string,
  connectionId: string,
  variantFor: VariantFor,
  storeOf: StoreOf,
): FixtureEntry {
  const operation = 'withdrawTrackerWrite';
  const variant = variantFor(operation);
  const refusal = tokenRefusal(operation, variant, request, true);
  if (refusal !== undefined) return refusal;
  const header = request.headers.get('Idempotency-Key');
  if (header === null || header.length === 0 || header.length > 128) {
    return failureEntry(operation, request, 400, 'request_invalid');
  }
  const provider = providerOfId(connectionId);
  if (provider === null) return failureEntry(operation, request, 404, 'not_found');
  const store = storeOf(project, variantFor);
  if (store.reader) return failureEntry(operation, request, 403, 'forbidden');
  const slot = store.slots[provider];
  const connection = slot.connection;
  if (connection === null || connection.state === 'disconnected') {
    return failureEntry(operation, request, 404, 'not_found');
  }
  if (connection.state !== 'needs_reauth') {
    slot.connection = {
      ...connection,
      state: 'needs_reauth',
      capabilities: { create_issue: false },
      granted_scopes: [],
    };
  }
  slot.pendingWrite = false;
  return successEntry(operation, undefined, request, { status: 204 });
}
