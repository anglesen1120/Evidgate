// The AI generation routes of the authoring area: intake, estimate, create, read, cancel, accept
// and the draft reads a review needs. Only `core` may name an SDK operation, so the generation
// stores call this service; every call runs through `ApiGateway`, which owns the typed refusal.
import { inject, Injectable } from '@angular/core';
import {
  acceptAuthoringGeneration,
  cancelAuthoringGeneration,
  createAuthoringGeneration,
  createAuthoringIntake,
  estimateAuthoringGeneration,
  getAuthoringGeneration,
  getAuthoringIntake,
  getManualCase,
  listRolePromptTemplates,
  type AcceptGenerationRequest,
  type AcceptGenerationResponse,
  type CancelGenerationResponse,
  type ChecklistItemDto,
  type CreateGenerationRequest,
  type CreateIntakeResponse,
  type CreateIntakeTextRequest,
  type GenerationCreateResponse,
  type GenerationDetailDto,
  type GenerationEstimateResponse,
  type GenerationRoleProfileRef,
  type IntakeStatusResponse,
  type ManualCaseDetailDto,
} from '@evidgate/sdk';

import { ApiGateway } from '../http/api-gateway';
import { AuthoringReadsService } from './authoring-reads.service';

/** One generation read: the row, the `ETag` the accept quotes, and the server's wait hint. */
export interface GenerationRead {
  readonly detail: GenerationDetailDto;
  /** The `ETag` exactly as served; `null` when the answer carried none. */
  readonly etag: string | null;
  /** `Retry-After` of the answer in whole seconds, or `null` when absent or unusable. */
  readonly retryAfterSeconds: number | null;
}

/** The checklist items one bounded walk found. */
export interface ChecklistItemsRead {
  readonly items: readonly ChecklistItemDto[];
  /** False when the walk stopped at its bound before the list (or every wanted id) was seen. */
  readonly complete: boolean;
}

/** The platform seed template a generation names as its role profile. */
export interface SeedRoleProfile {
  readonly ref: GenerationRoleProfileRef;
  readonly name: string;
  readonly code: string;
  readonly version: number;
}

export type GenerationOutputKind = 'checklist' | 'test_case';
export type GenerationLocale = 'vi' | 'en';
export type ChecklistReadState = 'draft' | 'active';

/** Items per page and pages per walk: at most 2 000 items are read for one review or picker. */
export const CHECKLIST_PAGE_LIMIT = 200;
export const CHECKLIST_MAX_PAGES = 10;
const TEMPLATE_PAGE_LIMIT = 100;
const TEMPLATE_MAX_PAGES = 5;
const SEED_CODE = 'qa';

function retryAfterOf(headers: Pick<Headers, 'get'>): number | null {
  const raw = headers.get('Retry-After');
  if (raw === null || !/^\d+$/.test(raw.trim())) return null;
  return Number(raw);
}

@Injectable({ providedIn: 'root' })
export class AuthoringGenerationDataService {
  private readonly gateway = inject(ApiGateway);
  private readonly reads = inject(AuthoringReadsService);

  createIntake(
    projectId: string,
    body: CreateIntakeTextRequest,
    idempotencyKey: string,
    signal: AbortSignal,
  ): Promise<CreateIntakeResponse> {
    return this.gateway.call((client) =>
      createAuthoringIntake({
        client,
        path: { p: projectId },
        body,
        headers: { 'Idempotency-Key': idempotencyKey },
        signal,
      }),
    );
  }

  getIntake(
    projectId: string,
    intakeId: string,
    signal: AbortSignal,
  ): Promise<IntakeStatusResponse> {
    return this.gateway.call((client) =>
      getAuthoringIntake({ client, path: { p: projectId, i: intakeId }, signal }),
    );
  }

  /** Costs a request without queueing it; nothing is written and no credit is held. */
  estimate(
    projectId: string,
    body: CreateGenerationRequest,
    signal: AbortSignal,
  ): Promise<GenerationEstimateResponse> {
    return this.gateway.call((client) =>
      estimateAuthoringGeneration({ client, path: { p: projectId }, body, signal }),
    );
  }

  create(
    projectId: string,
    body: CreateGenerationRequest,
    idempotencyKey: string,
    signal: AbortSignal,
  ): Promise<GenerationCreateResponse> {
    return this.gateway.call((client) =>
      createAuthoringGeneration({
        client,
        path: { p: projectId },
        body,
        headers: { 'Idempotency-Key': idempotencyKey },
        signal,
      }),
    );
  }

  async read(
    projectId: string,
    generationId: string,
    signal: AbortSignal,
  ): Promise<GenerationRead> {
    const { data, headers } = await this.gateway.callWithResponse((client) =>
      getAuthoringGeneration({ client, path: { p: projectId, g: generationId }, signal }),
    );
    return { detail: data, etag: headers.get('ETag'), retryAfterSeconds: retryAfterOf(headers) };
  }

  cancel(
    projectId: string,
    generationId: string,
    idempotencyKey: string,
    signal: AbortSignal,
  ): Promise<CancelGenerationResponse> {
    return this.gateway.call((client) =>
      cancelAuthoringGeneration({
        client,
        path: { p: projectId, g: generationId },
        headers: { 'Idempotency-Key': idempotencyKey },
        signal,
      }),
    );
  }

  /** `etag` is the generation `ETag` exactly as the read served it. */
  accept(
    projectId: string,
    generationId: string,
    body: AcceptGenerationRequest,
    etag: string,
    idempotencyKey: string,
    signal: AbortSignal,
  ): Promise<AcceptGenerationResponse> {
    return this.gateway.call((client) =>
      acceptAuthoringGeneration({
        client,
        path: { p: projectId, g: generationId },
        body,
        headers: { 'If-Match': etag, 'Idempotency-Key': idempotencyKey },
        signal,
      }),
    );
  }

  /**
   * Checklist items of one state, walked page by page and bounded. With `wanted` the walk stops as
   * soon as every wanted id was seen; `complete` is false when the bound ended it first.
   */
  async listChecklistItems(
    projectId: string,
    options: {
      readonly state: ChecklistReadState;
      readonly nodeId?: string;
      readonly wanted?: ReadonlySet<string>;
    },
    signal: AbortSignal,
  ): Promise<ChecklistItemsRead> {
    const items: ChecklistItemDto[] = [];
    const seenCursors = new Set<string>();
    const missing = options.wanted ? new Set(options.wanted) : null;
    let cursor: string | undefined;
    for (let page = 0; page < CHECKLIST_MAX_PAGES; page += 1) {
      const answer = await this.reads.listChecklistItems(
        projectId,
        {
          state: options.state,
          limit: CHECKLIST_PAGE_LIMIT,
          ...(options.nodeId === undefined ? {} : { node_id: options.nodeId }),
          ...(cursor === undefined ? {} : { cursor }),
        },
        signal,
      );
      items.push(...answer.items);
      for (const item of answer.items) missing?.delete(item.item_id);
      if (missing?.size === 0 || answer.next_cursor === null) return { items, complete: true };
      if (seenCursors.has(answer.next_cursor)) return { items, complete: false };
      seenCursors.add(answer.next_cursor);
      cursor = answer.next_cursor;
    }
    return { items, complete: false };
  }

  readManualCase(
    projectId: string,
    caseId: string,
    signal: AbortSignal,
  ): Promise<ManualCaseDetailDto> {
    return this.gateway.call((client) =>
      getManualCase({ client, path: { p: projectId, m: caseId }, signal }),
    );
  }

  /**
   * The platform seed role profile the contract requires on every request, or `null` when the
   * catalogue has none for this kind and locale. Removable once the server makes the field
   * optional: no other code depends on it.
   */
  async seedRoleProfile(
    outputKind: GenerationOutputKind,
    locale: GenerationLocale,
    signal: AbortSignal,
  ): Promise<SeedRoleProfile | null> {
    let cursor: string | undefined;
    let best: SeedRoleProfile | null = null;
    for (let page = 0; page < TEMPLATE_MAX_PAGES; page += 1) {
      const answer = await this.gateway.call((client) =>
        listRolePromptTemplates({
          client,
          query: {
            locale,
            output_kind: outputKind,
            limit: TEMPLATE_PAGE_LIMIT,
            ...(cursor === undefined ? {} : { cursor }),
          },
          signal,
        }),
      );
      for (const template of answer.items) {
        if (template.seed_code !== SEED_CODE) continue;
        if (best === null || template.seed_version > best.version) {
          best = {
            ref: { profile_id: template.id, version_no: template.seed_version, source: 'seed' },
            name: template.profile_defaults.name,
            code: template.seed_code,
            version: template.seed_version,
          };
        }
      }
      if (answer.next_cursor === null || answer.next_cursor === cursor) return best;
      cursor = answer.next_cursor;
    }
    return best;
  }
}
