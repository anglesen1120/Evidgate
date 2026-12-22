import ok from '../../../../../../fixtures/web-api/ai-credit/input.json';
import noAccount from '../../../../../../fixtures/web-api/ai-credit-no-account/input.json';
import zero from '../../../../../../fixtures/web-api/ai-credit-zero/input.json';
import unmetered from '../../../../../../fixtures/web-api/ai-credit-unmetered/input.json';
import empty from '../../../../../../fixtures/web-api/ai-credit-empty/input.json';
import rateLimited from '../../../../../../fixtures/web-api/ai-credit-rate-limited/input.json';
import forbidden from '../../../../../../fixtures/web-api/ai-credit-forbidden/input.json';
import notFound from '../../../../../../fixtures/web-api/ai-credit-not-found/input.json';
import unavailable from '../../../../../../fixtures/web-api/ai-credit-unavailable/input.json';
import type { FixtureCatalogRow } from './fixture-document';

export const FIXTURE_CATALOG_USAGE_ROWS: readonly FixtureCatalogRow[] = [
  { name: 'ai-credit', document: ok },
  { name: 'ai-credit-no-account', document: noAccount },
  { name: 'ai-credit-zero', document: zero },
  { name: 'ai-credit-unmetered', document: unmetered },
  { name: 'ai-credit-empty', document: empty },
  { name: 'ai-credit-rate-limited', document: rateLimited },
  { name: 'ai-credit-forbidden', document: forbidden },
  { name: 'ai-credit-not-found', document: notFound },
  { name: 'ai-credit-unavailable', document: unavailable },
];
