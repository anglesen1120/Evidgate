// The organization's AI-provider consent rows and their request, approve and revoke writes. It lives
// in `core/data` because the shell's HTTP client is the only place an SDK call may be issued.
import { Injectable, inject } from '@angular/core';
import {
  approveHealingOptIn,
  listHealingOptIns,
  requestHealingOptIn,
  revokeHealingOptIn,
  type HealingOptinApproveV1,
  type HealingOptinCloseV1,
  type HealingOptInPage,
  type HealingOptinRequestV1,
  type HealingOptInView,
} from '@evidgate/sdk';

import { ApiGateway } from '../http/api-gateway';
import { intentHeaders, type Intent } from '../http/intent';

@Injectable({ providedIn: 'root' })
export class HealingOptInDataService {
  private readonly gateway = inject(ApiGateway);

  /** One page of consent rows, newest first, with what the caller may do about them. */
  list(org: string, cursor?: string, signal?: AbortSignal): Promise<HealingOptInPage> {
    return this.gateway.call((client) =>
      listHealingOptIns({
        client,
        path: { o: org },
        query: cursor === undefined ? {} : { cursor },
        ...(signal === undefined ? {} : { signal }),
      }),
    );
  }

  request(org: string, body: HealingOptinRequestV1, intent: Intent): Promise<HealingOptInView> {
    return this.gateway.call((client) =>
      requestHealingOptIn({ client, path: { o: org }, body, headers: intentHeaders(intent) }),
    );
  }

  approve(
    org: string,
    id: string,
    body: HealingOptinApproveV1,
    intent: Intent,
  ): Promise<HealingOptInView> {
    return this.gateway.call((client) =>
      approveHealingOptIn({ client, path: { o: org, id }, body, headers: intentHeaders(intent) }),
    );
  }

  revoke(
    org: string,
    id: string,
    body: HealingOptinCloseV1,
    intent: Intent,
  ): Promise<HealingOptInView> {
    return this.gateway.call((client) =>
      revokeHealingOptIn({ client, path: { o: org, id }, body, headers: intentHeaders(intent) }),
    );
  }
}
