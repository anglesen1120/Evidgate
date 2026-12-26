// The workbook answers of import and export, which `format=xlsx` selects over the CSV corpus.
//
// Dev-only, like the rest of `core/dev-fixtures`.

import type { HttpRequest } from '@angular/common/http';
import { findFixtureEntry, type FixtureEntry } from './fixture-catalog';
import { queryParameter } from './fixture-routes';

export function findXlsxFixture(
  request: HttpRequest<unknown>,
  relativePath: string,
  variantFor: (operation: string) => string,
): FixtureEntry | undefined {
  if (queryParameter(request.urlWithParams, 'format') !== 'xlsx') return undefined;
  const importing =
    request.method === 'POST' && /^\/projects\/[^/]+\/authoring\/import$/.test(relativePath);
  const exporting =
    request.method === 'GET' && /^\/projects\/[^/]+\/authoring\/export$/.test(relativePath);
  const operation = importing ? 'importAuthoring' : exporting ? 'exportAuthoring' : null;
  if (!operation) return undefined;
  const variant = variantFor(operation);
  if (variant !== 'ok' && variant !== 'xlsx') return undefined;
  const confirmed = importing && queryParameter(request.urlWithParams, 'dry_run') === 'false';
  return findFixtureEntry(operation, confirmed ? 'xlsx-confirmed' : 'xlsx');
}
