// A run's stored files and the one gate that issues an address for a file's content.

import { inject, Injectable } from '@angular/core';
import {
  getArtifactDownloadUrl,
  listRunArtifacts,
  type DownloadUrlResponse,
  type ListRunArtifactsData,
  type RunArtifactPage,
} from '@evidgate/sdk';

import { ApiGateway } from '../http/api-gateway';

export type RunArtifactQuery = NonNullable<ListRunArtifactsData['query']>;

@Injectable({ providedIn: 'root' })
export class ArtifactDataService {
  private readonly gateway = inject(ApiGateway);

  /** One page of a run's files, newest first (`GET /v1/runs/{r}/artifacts`). */
  listRunArtifacts(
    runId: string,
    query: RunArtifactQuery = {},
    signal?: AbortSignal,
  ): Promise<RunArtifactPage> {
    return this.gateway.call((client) =>
      listRunArtifacts({ client, path: { r: runId }, query, ...(signal ? { signal } : {}) }),
    );
  }

  /** Short-lived signed URLs; the server applies the permission and the sensitivity gate. */
  getDownloadUrl(artifactId: string): Promise<DownloadUrlResponse> {
    return this.gateway.call((client) =>
      getArtifactDownloadUrl({ client, path: { a: artifactId } }),
    );
  }
}
