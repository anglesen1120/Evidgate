import type { HttpRequest } from '@angular/common/http';
import type {
  CaseDto,
  CaseImportMappingDto,
  CaseImportMappingListResponse,
  ResolveCaseImportMappingRequest,
} from '@evidgate/sdk';

import cases from '../../../../../../fixtures/web-api/catalog-cases-list/input.json';
import casePage2 from '../../../../../../fixtures/web-api/catalog-cases-page-2/input.json';
import archivedCases from '../../../../../../fixtures/web-api/catalog-cases-archived/input.json';
import caseDetail from '../../../../../../fixtures/web-api/catalog-case-detail/input.json';
import seed from '../../../../../../fixtures/web-api/case-import-mappings-list/input.json';
import { findFixtureEntry } from './fixture-catalog';
import type { FixtureEntry } from './fixture-catalog-entries';
import { queryParameter } from './fixture-routes';

const DECIDED_AT = '2026-10-27T09:00:00Z';

/** A small stateful mapping queue, so a decision made in the dev app leaves its filter. */
export class CaseMappingsFixtureScenario {
  private rows: readonly CaseImportMappingDto[] = (seed.body as CaseImportMappingListResponse)
    .items;

  entry(
    request: HttpRequest<unknown>,
    path: string,
    variantFor: (operation: string) => string,
  ): FixtureEntry | undefined {
    if (request.method === 'GET' && /^\/projects\/[^/]+\/case-import-mappings$/.test(path))
      return this.list(request.urlWithParams, variantFor('listCaseImportMappings'));
    const caseId = /^\/cases\/([^/]+)$/.exec(path)?.[1];
    if (request.method === 'GET' && caseId) return this.readCase(caseId, variantFor('getCase'));
    const mappingId = /^\/case-import-mappings\/([^/]+)\/resolve$/.exec(path)?.[1];
    if (request.method === 'POST' && mappingId)
      return this.resolve(mappingId, request.body, variantFor('resolveCaseImportMapping'));
    return undefined;
  }

  /** `paged` cuts the queue into pages of two, to walk the cursor without a long seed. */
  private list(url: string, variant: string): FixtureEntry | undefined {
    if (variant !== 'ok' && variant !== 'paged')
      return findFixtureEntry('listCaseImportMappings', variant);
    const state = queryParameter(url, 'state') ?? 'unmapped';
    const matching = this.rows.filter((row) => row.state === state);
    const size = variant === 'paged' ? 2 : Number(queryParameter(url, 'limit') ?? matching.length);
    const from = Number(queryParameter(url, 'cursor')?.replace('page-from-', '') ?? 0);
    const to = from + size;
    return answer('listCaseImportMappings', {
      items: matching.slice(from, to),
      next_cursor: to < matching.length ? `page-from-${to}` : null,
    });
  }

  private readCase(caseId: string, variant: string): FixtureEntry | undefined {
    if (variant !== 'ok') return findFixtureEntry('getCase', variant);
    const known = [
      ...cases.body.items,
      ...casePage2.body.items,
      ...archivedCases.body.items,
    ] as readonly CaseDto[];
    const found = known.find((row) => row.id === caseId);
    // Only the seeded case has a recorded move.
    const renames = found?.id === caseDetail.body.case.id ? caseDetail.body.renames : [];
    return found
      ? answer('getCase', { case: found, identity_sources: [], renames }, { ETag: '"1"' })
      : undefined;
  }

  private resolve(mappingId: string, raw: unknown, variant: string): FixtureEntry | undefined {
    const row = this.rows.find((candidate) => candidate.id === mappingId);
    if (variant !== 'ok') {
      // Someone else decided first: the next list read must show it.
      if (variant === 'conflict' && row) this.decide(row, cases.body.items[1]?.id ?? null);
      return findFixtureEntry('resolveCaseImportMapping', variant);
    }
    if (!row) return findFixtureEntry('resolveCaseImportMapping', 'not-found');
    const body = (
      typeof raw === 'string' ? JSON.parse(raw) : raw
    ) as ResolveCaseImportMappingRequest;
    const caseId = body.case_id ?? null;
    if (row.state === 'mapped' && !row.dismissed) {
      return row.case_id === caseId
        ? answer('resolveCaseImportMapping', row)
        : findFixtureEntry('resolveCaseImportMapping', 'conflict');
    }
    return answer('resolveCaseImportMapping', this.decide(row, caseId));
  }

  private decide(row: CaseImportMappingDto, caseId: string | null): CaseImportMappingDto {
    const decided: CaseImportMappingDto = {
      ...row,
      state: 'mapped',
      case_id: caseId,
      dismissed: caseId === null,
      resolved_at: DECIDED_AT,
    };
    this.rows = this.rows.map((candidate) => (candidate.id === row.id ? decided : candidate));
    return decided;
  }
}

function answer(
  operation: string,
  body: unknown,
  headers: Record<string, string> = {},
): FixtureEntry {
  return {
    name: 'case-mapping-queue-state',
    document: {
      operation_id: operation,
      variant: 'ok',
      status: 200,
      headers,
      latency_ms: 0,
      body,
    },
  };
}
