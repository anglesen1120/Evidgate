// Sign-in provider lists for the dev fixture backend, computed here rather than in the
// `fixtures/web-api` corpus, like the usage summary. A review picks a state with
// `?fixture.variant.listLoginProviders=both`; `ok` is a server with Google alone and the
// mail link available. `magic-link-off` is the same server with the mail link form hidden.

import type { ListLoginProvidersResponse } from '@evidgate/sdk';

import type { FixtureEntry } from './fixture-catalog-entries';

const LISTS: Readonly<Record<string, ListLoginProvidersResponse>> = {
  ok: { providers: ['google'], magic_link: true },
  both: { providers: ['google', 'entra'], magic_link: true },
  'entra-only': { providers: ['entra'], magic_link: true },
  none: { providers: [], magic_link: true },
  'magic-link-off': { providers: ['google'], magic_link: false },
};

/** The entry answering `variant`; `undefined` leaves the backend's `fixture_not_found`. */
export function findLoginProvidersFixture(variant: string): FixtureEntry | undefined {
  const body = LISTS[variant];
  if (body === undefined) {
    return undefined;
  }
  return {
    name: `login-providers-${variant}`,
    document: {
      operation_id: 'listLoginProviders',
      variant,
      status: 200,
      headers: {},
      latency_ms: 0,
      body,
    },
  };
}
