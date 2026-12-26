// The generated-scripts screen's one data path: the list, one script with its ETag, the stored
// source, its page files, the project's testability and the four writes. Every call goes through the generated SDK
// and `ApiGateway`, so a refusal reaches the stores as the same typed `ApiRequestError`.
//
// The ETag of a read is the script `version`; approve and activate quote it in `If-Match`, so a
// write never lands on a script that changed after it was read.
import { inject, Injectable } from '@angular/core';
import {
  activateGeneratedScript,
  approveGeneratedScript,
  checkGeneratedScriptStability,
  getGeneratedScript,
  getGeneratedScriptContent,
  getProjectTestability,
  listGeneratedScriptArtifacts,
  listGeneratedScripts,
  retireGeneratedScript,
  type ApproveGeneratedScriptResponse,
  type GeneratedScriptArtifactList,
  type GeneratedScriptContentDto,
  type GeneratedScriptDetailDto,
  type GeneratedScriptListResponse,
  type ListGeneratedScriptsData,
  type ProjectTestabilityDto,
  type ScriptRetireReason,
  type ScriptStabilityCheckResponse,
  type ScriptStateResponse,
} from '@evidgate/sdk';

import { ApiGateway } from '../http/api-gateway';
import { intentHeaders, type Intent } from '../http/intent';

export type GeneratedScriptsQuery = NonNullable<ListGeneratedScriptsData['query']>;

/** One script read together with the ETag its next write must quote. */
export interface GeneratedScriptHead {
  readonly script: GeneratedScriptDetailDto;
  readonly etag: string;
}

/** The stored source with the ETag of the script version it belongs to. */
export interface GeneratedScriptSource {
  readonly content: GeneratedScriptContentDto;
  readonly etag: string;
}

@Injectable({ providedIn: 'root' })
export class GeneratedScriptsDataService {
  private readonly gateway = inject(ApiGateway);

  list(
    projectId: string,
    query: GeneratedScriptsQuery,
    signal?: AbortSignal,
  ): Promise<GeneratedScriptListResponse> {
    return this.gateway.call((client) =>
      listGeneratedScripts({
        client,
        path: { p: projectId },
        query,
        ...(signal === undefined ? {} : { signal }),
      }),
    );
  }

  async read(
    projectId: string,
    scriptId: string,
    signal?: AbortSignal,
  ): Promise<GeneratedScriptHead> {
    const response = await this.gateway.callWithResponse((client) =>
      getGeneratedScript({
        client,
        path: { p: projectId, s: scriptId },
        ...(signal === undefined ? {} : { signal }),
      }),
    );
    return { script: response.data, etag: response.headers.get('ETag') ?? '' };
  }

  /** The stored source; it is untrusted text and the caller must only ever render it as text. */
  async content(
    projectId: string,
    scriptId: string,
    signal?: AbortSignal,
  ): Promise<GeneratedScriptSource> {
    const response = await this.gateway.callWithResponse((client) =>
      getGeneratedScriptContent({
        client,
        path: { p: projectId, s: scriptId },
        ...(signal === undefined ? {} : { signal }),
      }),
    );
    return { content: response.data, etag: response.headers.get('ETag') ?? '' };
  }

  /** The page files stored for one script; their content is read only through the download gate. */
  files(
    projectId: string,
    scriptId: string,
    signal?: AbortSignal,
  ): Promise<GeneratedScriptArtifactList> {
    return this.gateway.call((client) =>
      listGeneratedScriptArtifacts({
        client,
        path: { p: projectId, s: scriptId },
        ...(signal === undefined ? {} : { signal }),
      }),
    );
  }

  testability(projectId: string, signal?: AbortSignal): Promise<ProjectTestabilityDto> {
    return this.gateway.call((client) =>
      getProjectTestability({
        client,
        path: { p: projectId },
        ...(signal === undefined ? {} : { signal }),
      }),
    );
  }

  /** Approves the revision whose source hashed to `contentHash` while the script was at `etag`. */
  approve(
    projectId: string,
    scriptId: string,
    contentHash: string,
    etag: string,
    intent: Intent,
  ): Promise<ApproveGeneratedScriptResponse> {
    return this.gateway.call((client) =>
      approveGeneratedScript({
        client,
        path: { p: projectId, s: scriptId },
        body: { content_hash: contentHash },
        headers: { ...intentHeaders(intent), 'If-Match': etag },
      }),
    );
  }

  /** Asks the server to re-evaluate the stability; it takes no `If-Match`. */
  checkStability(
    projectId: string,
    scriptId: string,
    intent: Intent,
  ): Promise<ScriptStabilityCheckResponse> {
    return this.gateway.call((client) =>
      checkGeneratedScriptStability({
        client,
        path: { p: projectId, s: scriptId },
        body: {},
        headers: intentHeaders(intent),
      }),
    );
  }

  activate(
    projectId: string,
    scriptId: string,
    etag: string,
    intent: Intent,
  ): Promise<ScriptStateResponse> {
    return this.gateway.call((client) =>
      activateGeneratedScript({
        client,
        path: { p: projectId, s: scriptId },
        body: {},
        headers: { ...intentHeaders(intent), 'If-Match': etag },
      }),
    );
  }

  retire(
    projectId: string,
    scriptId: string,
    reason: ScriptRetireReason,
    intent: Intent,
  ): Promise<ScriptStateResponse> {
    return this.gateway.call((client) =>
      retireGeneratedScript({
        client,
        path: { p: projectId, s: scriptId },
        body: { reason },
        headers: intentHeaders(intent),
      }),
    );
  }
}
