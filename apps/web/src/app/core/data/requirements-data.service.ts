import { inject, Injectable } from '@angular/core';
import {
  createRequirement,
  createRequirementLink,
  deleteRequirement,
  deleteRequirementLink,
  dismissRequirementLink,
  getRequirement,
  getRequirementCoverage,
  listRequirements,
  listRequirementVersions,
  relinkRequirementLink,
  restoreRequirement,
  updateRequirement,
  type CreateRequirementLinkRequest,
  type CreateRequirementRequest,
  type DismissRequirementLinkRequest,
  type RelinkRequirementLinkRequest,
  type GetRequirementCoverageData,
  type ListRequirementsData,
  type ListRequirementVersionsData,
  type RequirementDetailDto,
  type RestoreRequirementRequest,
  type UpdateRequirementRequest,
} from '@evidgate/sdk';
import { ApiGateway } from '../http/api-gateway';
import { ApiRequestError, isApiRequestError, type ApiError } from '../http/api-error';

/** One read of a requirement together with the ETag its next write must quote. */
export interface RequirementHead {
  readonly view: RequirementDetailDto;
  readonly etag: string;
}

export function localRequirementError(code: string): ApiError {
  return {
    kind: 'unexpected',
    status: 0,
    code,
    message: $localize`:@@authoring.requirements.state.invalid-response:The requirement response could not be used. Reload this view.`,
    requestId: null,
    retryable: false,
    details: [],
    retryAfterSeconds: null,
  };
}

export type RequirementsQuery = NonNullable<ListRequirementsData['query']>;
export type RequirementHistoryQuery = NonNullable<ListRequirementVersionsData['query']>;
export type RequirementCoverageQuery = NonNullable<GetRequirementCoverageData['query']>;

/** A write refused with 412; `current` is the head read after the refusal, `null` if that read failed. */
export class RequirementConflict extends ApiRequestError {
  constructor(
    error: ApiError,
    readonly current: RequirementHead | null,
  ) {
    super(error);
    this.name = 'RequirementConflict';
  }
}

type Signalled = { readonly signal?: AbortSignal };
const withSignal = (signal?: AbortSignal): Signalled => (signal ? { signal } : {});

@Injectable({ providedIn: 'root' })
export class RequirementsDataService {
  private readonly gateway = inject(ApiGateway);

  listRequirements(projectId: string, query: RequirementsQuery = {}, signal?: AbortSignal) {
    return this.gateway.call((client) =>
      listRequirements({ client, path: { p: projectId }, query, ...withSignal(signal) }),
    );
  }

  async getRequirement(
    projectId: string,
    requirementId: string,
    signal?: AbortSignal,
  ): Promise<RequirementHead> {
    const response = await this.gateway.callWithResponse((client) =>
      getRequirement({
        client,
        path: { p: projectId, r: requirementId },
        ...withSignal(signal),
      }),
    );
    // The version, not the head version number, is the write precondition; a response without it
    // cannot be saved against, so it is refused rather than guessed.
    const etag = response.headers.get('ETag');
    if (!etag) throw new ApiRequestError(localRequirementError('requirement_etag_missing'));
    return { view: response.data, etag };
  }

  createRequirement(
    projectId: string,
    body: CreateRequirementRequest,
    key: string,
    signal?: AbortSignal,
  ) {
    return this.gateway.call((client) =>
      createRequirement({
        client,
        path: { p: projectId },
        body,
        headers: { 'Idempotency-Key': key },
        ...withSignal(signal),
      }),
    );
  }

  updateRequirement(
    projectId: string,
    requirementId: string,
    body: UpdateRequirementRequest,
    etag: string,
    key: string,
    signal?: AbortSignal,
  ) {
    return this.refusingStale(projectId, requirementId, () =>
      this.gateway.call((client) =>
        updateRequirement({
          client,
          path: { p: projectId, r: requirementId },
          body,
          headers: { 'If-Match': etag, 'Idempotency-Key': key },
          ...withSignal(signal),
        }),
      ),
    );
  }

  deleteRequirement(
    projectId: string,
    requirementId: string,
    etag: string,
    key: string,
    signal?: AbortSignal,
  ) {
    return this.refusingStale(projectId, requirementId, () =>
      this.gateway.call((client) =>
        deleteRequirement({
          client,
          path: { p: projectId, r: requirementId },
          headers: { 'If-Match': etag, 'Idempotency-Key': key },
          ...withSignal(signal),
        }),
      ),
    );
  }

  listRequirementVersions(
    projectId: string,
    requirementId: string,
    query: RequirementHistoryQuery = {},
    signal?: AbortSignal,
  ) {
    return this.gateway.call((client) =>
      listRequirementVersions({
        client,
        path: { p: projectId, r: requirementId },
        query,
        ...withSignal(signal),
      }),
    );
  }

  restoreRequirement(
    projectId: string,
    requirementId: string,
    body: RestoreRequirementRequest,
    etag: string,
    key: string,
    signal?: AbortSignal,
  ) {
    return this.refusingStale(projectId, requirementId, () =>
      this.gateway.call((client) =>
        restoreRequirement({
          client,
          path: { p: projectId, r: requirementId },
          body,
          headers: { 'If-Match': etag, 'Idempotency-Key': key },
          ...withSignal(signal),
        }),
      ),
    );
  }

  getRequirementCoverage(
    projectId: string,
    requirementId: string,
    query: RequirementCoverageQuery = {},
    signal?: AbortSignal,
  ) {
    return this.gateway.call((client) =>
      getRequirementCoverage({
        client,
        path: { p: projectId, r: requirementId },
        query,
        ...withSignal(signal),
      }),
    );
  }

  createRequirementLink(
    projectId: string,
    requirementId: string,
    body: CreateRequirementLinkRequest,
    key: string,
    signal?: AbortSignal,
  ) {
    return this.gateway.call((client) =>
      createRequirementLink({
        client,
        path: { p: projectId, r: requirementId },
        body,
        headers: { 'Idempotency-Key': key },
        ...withSignal(signal),
      }),
    );
  }

  deleteRequirementLink(
    projectId: string,
    requirementId: string,
    linkId: string,
    key: string,
    signal?: AbortSignal,
  ) {
    return this.gateway.call((client) =>
      deleteRequirementLink({
        client,
        path: { p: projectId, r: requirementId, l: linkId },
        headers: { 'Idempotency-Key': key },
        ...withSignal(signal),
      }),
    );
  }

  relinkRequirementLink(
    projectId: string,
    requirementId: string,
    linkId: string,
    body: RelinkRequirementLinkRequest,
    key: string,
    signal?: AbortSignal,
  ) {
    return this.gateway.call((client) =>
      relinkRequirementLink({
        client,
        path: { p: projectId, r: requirementId, l: linkId },
        body,
        headers: { 'Idempotency-Key': key },
        ...withSignal(signal),
      }),
    );
  }

  dismissRequirementLink(
    projectId: string,
    requirementId: string,
    linkId: string,
    body: DismissRequirementLinkRequest,
    key: string,
    signal?: AbortSignal,
  ) {
    return this.gateway.call((client) =>
      dismissRequirementLink({
        client,
        path: { p: projectId, r: requirementId, l: linkId },
        body,
        headers: { 'Idempotency-Key': key },
        ...withSignal(signal),
      }),
    );
  }

  private async refusingStale<T>(
    projectId: string,
    requirementId: string,
    write: () => Promise<T>,
  ): Promise<T> {
    try {
      return await write();
    } catch (cause) {
      if (!isApiRequestError(cause) || cause.error.kind !== 'precondition_failed') throw cause;
      const current = await this.getRequirement(projectId, requirementId).catch(() => null);
      throw new RequirementConflict(cause.error, current);
    }
  }
}
