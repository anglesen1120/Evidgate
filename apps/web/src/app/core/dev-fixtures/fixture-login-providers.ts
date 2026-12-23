// Sign-in provider lists for the dev fixture backend, computed here rather than in the
// `fixtures/web-api` corpus, like the usage summary. A review picks a state with
// `?fixture.variant.listLoginProviders=both`; `ok` is a server with Google alone.

import type { ListLoginProvidersResponse } from '@evidgate/sdk';

import type { FixtureEntry } from './fixture-catalog-entries';

const LISTS: Readonly<Record<string, ListLoginProvidersResponse['providers']>> = {
  ok: ['google'],
  both: ['google', 'entra'],
  'entra-only': ['entra'],
  none: [],
};

/** The entry answering `variant`; `undefined` leaves the backend's `fixture_not_found`. */
export function findLoginProvidersFixture(variant: string): FixtureEntry | undefined {
  const providers = LISTS[variant];
  if (providers === undefined) {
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
      body: { providers },
    },
  };
}
