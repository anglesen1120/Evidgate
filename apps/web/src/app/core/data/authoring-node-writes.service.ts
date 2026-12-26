import { inject, Injectable } from '@angular/core';
import {
  createAuthoringNode,
  deleteAuthoringNode,
  reorderAuthoringNodes,
  updateAuthoringNode,
  type CreateNodeRequest,
  type CreateNodeResponse,
  type UpdateNodeRequest,
} from '@evidgate/sdk';

import { ApiGateway } from '../http/api-gateway';

/** The four writes of the feature tree. Each sends the caller's key and the row's precondition. */
@Injectable({ providedIn: 'root' })
export class AuthoringNodeWritesService {
  private readonly gateway = inject(ApiGateway);

  create(projectId: string, body: CreateNodeRequest, key: string): Promise<CreateNodeResponse> {
    return this.gateway.call((client) =>
      createAuthoringNode({
        client,
        path: { p: projectId },
        body,
        headers: { 'Idempotency-Key': key },
      }),
    );
  }

  update(projectId: string, nodeId: string, body: UpdateNodeRequest, version: number, key: string) {
    return this.gateway.call((client) =>
      updateAuthoringNode({
        client,
        path: { p: projectId, n: nodeId },
        body,
        headers: { 'If-Match': `"${version}"`, 'Idempotency-Key': key },
      }),
    );
  }

  remove(projectId: string, nodeId: string, version: number, key: string) {
    return this.gateway.call((client) =>
      deleteAuthoringNode({
        client,
        path: { p: projectId, n: nodeId },
        headers: { 'If-Match': `"${version}"`, 'Idempotency-Key': key },
      }),
    );
  }

  /** `tag` covers the whole sibling set the caller saw, so a concurrent change is refused. */
  reorder(projectId: string, nodeId: string, orderedIds: string[], tag: string, key: string) {
    return this.gateway.call((client) =>
      reorderAuthoringNodes({
        client,
        path: { p: projectId, n: nodeId },
        body: { ordered_ids: orderedIds },
        headers: { 'If-Match': `"${tag}"`, 'Idempotency-Key': key },
      }),
    );
  }
}
