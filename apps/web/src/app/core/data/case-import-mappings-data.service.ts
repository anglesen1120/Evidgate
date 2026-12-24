import { inject, Injectable } from '@angular/core';
import {
  listCaseImportMappings,
  resolveCaseImportMapping,
  type CaseImportMappingDto,
  type CaseImportMappingListResponse,
  type ListCaseImportMappingsData,
  type ResolveCaseImportMappingRequest,
} from '@evidgate/sdk';

import { ApiGateway } from '../http/api-gateway';
import type { ApiError } from '../http/api-error';
import { intentHeaders, type Intent } from '../http/intent';

export type CaseImportMappingQuery = NonNullable<ListCaseImportMappingsData['query']>;

/** Why a decision was not taken; each one has its own sentence on screen. */
export type MappingRefusal =
  'conflict' | 'case_not_found' | 'mapping_gone' | 'forbidden' | 'busy' | 'unconfirmed' | 'other';

/** A bound identity is history; an unmapped, conflicted or dismissed one can still be decided. */
export function isDecidable(row: CaseImportMappingDto): boolean {
  return row.state !== 'mapped' || row.dismissed;
}

export function classifyMappingRefusal(error: ApiError): MappingRefusal {
  switch (error.kind) {
    case 'conflict':
      return 'conflict';
    case 'validation':
      return error.details.some((detail) => detail.reason === 'case_not_found')
        ? 'case_not_found'
        : 'other';
    case 'not_found':
      return 'mapping_gone';
    case 'forbidden':
    case 'csrf_failed':
      return 'forbidden';
    case 'rate_limited':
    case 'unavailable':
      return 'busy';
    case 'network':
    case 'timeout':
    // A server error can follow the write, so it cannot claim that nothing was recorded.
    case 'unexpected':
      return 'unconfirmed';
    default:
      return 'other';
  }
}

@Injectable({ providedIn: 'root' })
export class CaseImportMappingsDataService {
  private readonly gateway = inject(ApiGateway);

  list(
    projectId: string,
    query: CaseImportMappingQuery,
    signal: AbortSignal,
  ): Promise<CaseImportMappingListResponse> {
    return this.gateway.call((client) =>
      listCaseImportMappings({ client, path: { p: projectId }, query, signal }),
    );
  }

  /** Binds or dismisses one identity; `intent` is replayed when the same decision is retried. */
  resolve(
    mappingId: string,
    body: ResolveCaseImportMappingRequest,
    intent: Intent,
  ): Promise<CaseImportMappingDto> {
    return this.gateway.call((client) =>
      resolveCaseImportMapping({
        client,
        path: { m: mappingId },
        body,
        headers: intentHeaders(intent),
      }),
    );
  }
}
