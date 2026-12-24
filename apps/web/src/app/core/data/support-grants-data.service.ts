import { inject, Injectable } from '@angular/core';
import {
  approveSupportGrant,
  listSupportGrants,
  revokeSupportGrant,
  type SupportGrantList,
} from '@evidgate/sdk';
import { ApiGateway } from '../http/api-gateway';
import { intentHeaders, type Intent } from '../http/intent';

export interface SupportGrantsQuery {
  readonly limit: number;
  readonly cursor?: string | undefined;
}

@Injectable({ providedIn: 'root' })
export class SupportGrantsDataService {
  private readonly gateway = inject(ApiGateway);

  list(orgId: string, query: SupportGrantsQuery, signal?: AbortSignal): Promise<SupportGrantList> {
    return this.gateway.call((client) =>
      listSupportGrants({
        client,
        path: { o: orgId },
        query: { limit: query.limit, ...(query.cursor ? { cursor: query.cursor } : {}) },
        ...(signal ? { signal } : {}),
      }),
    );
  }

  async approve(grantId: string, intent: Intent): Promise<void> {
    await this.gateway.call((client) =>
      approveSupportGrant({ client, path: { g: grantId }, headers: intentHeaders(intent) }),
    );
  }

  async revoke(grantId: string, intent: Intent): Promise<void> {
    await this.gateway.call((client) =>
      revokeSupportGrant({ client, path: { g: grantId }, headers: intentHeaders(intent) }),
    );
  }
}
