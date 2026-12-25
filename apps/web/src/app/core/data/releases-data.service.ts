import { inject, Injectable } from '@angular/core';
import {
  getRelease,
  getReleaseDecision,
  listReleases,
  type ReleaseDecision,
  type ReleaseDetail,
  type ReleasePage,
} from '@evidgate/sdk';

import { ApiGateway } from '../http/api-gateway';

/** Query of one release-list page: an opaque forward cursor and the page size. */
export interface ReleaseListQuery {
  readonly cursor?: string;
  readonly limit?: number;
}

/** The release reads the run-detail panel and the releases area need; every signature is an SDK type. */
@Injectable({ providedIn: 'root' })
export class ReleasesDataService {
  private readonly gateway = inject(ApiGateway);

  /** One keyset page of a project's releases (`GET /v1/projects/{p}/releases`), newest first. */
  list(projectId: string, query: ReleaseListQuery = {}): Promise<ReleasePage> {
    const wire: { cursor?: string; limit?: number } = {
      ...(query.cursor === undefined ? {} : { cursor: query.cursor }),
      ...(query.limit === undefined ? {} : { limit: query.limit }),
    };
    return this.gateway.call((client) =>
      listReleases({ client, path: { p: projectId }, query: wire }),
    );
  }

  /**
   * One release with its components and bindings (`GET /v1/releases/{id}`).
   *
   * The served document is current, so it is returned exactly as served: the panel narrows the
   * bindings to its run and never fills a missing member. An unknown or foreign id rejects with
   * the gateway's typed refusal, so the panel renders not-found instead of an empty release.
   */
  get(releaseId: string): Promise<ReleaseDetail> {
    return this.gateway.call((client) => getRelease({ client, path: { id: releaseId } }));
  }

  /** The release's stored aggregate or pending marker (`GET /v1/releases/{id}/decision`). */
  decision(releaseId: string): Promise<ReleaseDecision> {
    return this.gateway.call((client) => getReleaseDecision({ client, path: { id: releaseId } }));
  }
}
