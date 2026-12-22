// The org's AI credit position behind the usage page. It lives in `core/data` because lint owns
// the HTTP boundary there: a store never imports an `@evidgate/sdk` operation itself.

import { inject, Injectable } from '@angular/core';
import { getAiCredit, type AiCreditView } from '@evidgate/sdk';

import { ApiGateway } from '../http/api-gateway';

@Injectable({ providedIn: 'root' })
export class AiCreditDataService {
  private readonly gateway = inject(ApiGateway);

  /** This UTC month's position for `orgId`, as served; `signal` cancels a superseded read. */
  read(orgId: string, signal: AbortSignal): Promise<AiCreditView> {
    return this.gateway.call((client) => getAiCredit({ client, path: { o: orgId }, signal }));
  }
}
