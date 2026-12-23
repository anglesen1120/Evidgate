// The role profile routes of a project and the read-only seed catalogue. Only `core` may name an
// SDK operation, so the profile screens and the generation selector call this service.
import { inject, Injectable } from '@angular/core';
import {
  createProjectRoleProfile,
  getProjectRoleProfile,
  listProjectRoleProfiles,
  listProjectRoleProfileVersions,
  listRolePromptTemplates,
  saveProjectRoleProfile,
  type CreateRoleProfileRequest,
  type RoleProfile,
  type RoleProfileListResponse,
  type RoleProfileReceipt,
  type RoleProfileSummary,
  type RoleProfileVersionListResponse,
  type RolePromptTemplate,
  type SaveRoleProfileRequest,
} from '@evidgate/sdk';

import { ApiGateway } from '../http/api-gateway';

export const ROLE_PROFILE_PAGE_LIMIT = 50;
const CATALOGUE_PAGE_LIMIT = 100;
// A project holds at most 20 custom profiles and the seed catalogue is small; the bound only
// stops a server that keeps answering a cursor.
const CATALOGUE_MAX_PAGES = 5;

/** A bounded walk; `complete` is false when the bound ended it before the last page. */
export interface BoundedRead<T> {
  readonly items: readonly T[];
  readonly complete: boolean;
}

export interface RoleProfileWrite {
  readonly receipt: RoleProfileReceipt;
  /** False when the save answered 200: the head already held this content. */
  readonly appended: boolean;
}

async function walk<T>(
  read: (cursor: string | undefined) => Promise<{ items: T[]; next_cursor: string | null }>,
): Promise<BoundedRead<T>> {
  const items: T[] = [];
  let cursor: string | undefined;
  for (let page = 0; page < CATALOGUE_MAX_PAGES; page += 1) {
    const answer = await read(cursor);
    items.push(...answer.items);
    if (answer.next_cursor === null) return { items, complete: true };
    if (answer.next_cursor === cursor) break;
    cursor = answer.next_cursor;
  }
  return { items, complete: false };
}

@Injectable({ providedIn: 'root' })
export class RoleProfilesDataService {
  private readonly gateway = inject(ApiGateway);

  list(
    projectId: string,
    cursor: string | undefined,
    signal: AbortSignal,
    limit = ROLE_PROFILE_PAGE_LIMIT,
  ): Promise<RoleProfileListResponse> {
    return this.gateway.call((client) =>
      listProjectRoleProfiles({
        client,
        path: { p: projectId },
        query: { limit, ...(cursor === undefined ? {} : { cursor }) },
        signal,
      }),
    );
  }

  /** Every custom profile of the project, for a selector that must not hide one. */
  listAll(projectId: string, signal: AbortSignal): Promise<BoundedRead<RoleProfileSummary>> {
    return walk((cursor) => this.list(projectId, cursor, signal));
  }

  /** The platform seed templates, optionally of one output kind. */
  seeds(
    outputKind: 'checklist' | 'test_case' | null,
    signal: AbortSignal,
  ): Promise<BoundedRead<RolePromptTemplate>> {
    return walk((cursor) =>
      this.gateway.call((client) =>
        listRolePromptTemplates({
          client,
          query: {
            limit: CATALOGUE_PAGE_LIMIT,
            ...(outputKind === null ? {} : { output_kind: outputKind }),
            ...(cursor === undefined ? {} : { cursor }),
          },
          signal,
        }),
      ),
    );
  }

  /** The head version, or the exact immutable version `versionNo` names. */
  read(
    projectId: string,
    profileId: string,
    versionNo: number | undefined,
    signal: AbortSignal,
  ): Promise<RoleProfile> {
    return this.gateway.call((client) =>
      getProjectRoleProfile({
        client,
        path: { p: projectId, id: profileId },
        ...(versionNo === undefined ? {} : { query: { version_no: versionNo } }),
        signal,
      }),
    );
  }

  versions(
    projectId: string,
    profileId: string,
    cursor: string | undefined,
    signal: AbortSignal,
    limit = ROLE_PROFILE_PAGE_LIMIT,
  ): Promise<RoleProfileVersionListResponse> {
    return this.gateway.call((client) =>
      listProjectRoleProfileVersions({
        client,
        path: { p: projectId, id: profileId },
        query: { limit, ...(cursor === undefined ? {} : { cursor }) },
        signal,
      }),
    );
  }

  create(
    projectId: string,
    body: CreateRoleProfileRequest,
    idempotencyKey: string,
  ): Promise<RoleProfileReceipt> {
    return this.gateway.call((client) =>
      createProjectRoleProfile({
        client,
        path: { p: projectId },
        body,
        headers: { 'Idempotency-Key': idempotencyKey },
      }),
    );
  }

  /** `versionNo` is the head version the draft was based on; a newer head answers 412. */
  async save(
    projectId: string,
    profileId: string,
    body: SaveRoleProfileRequest,
    versionNo: number,
    idempotencyKey: string,
  ): Promise<RoleProfileWrite> {
    const response = await this.gateway.callWithResponse((client) =>
      saveProjectRoleProfile({
        client,
        path: { p: projectId, id: profileId },
        body,
        headers: { 'If-Match': `"${versionNo}"`, 'Idempotency-Key': idempotencyKey },
      }),
    );
    return { receipt: response.data, appended: response.status === 201 };
  }
}
