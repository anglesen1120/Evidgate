// Which sign-in providers the server has configured (`GET /v1/auth/providers`). Anonymous: the
// sign-in page reads it before any session exists. It lives in `core/data` because lint owns the
// HTTP boundary there.

import { inject, Injectable } from '@angular/core';
import { listLoginProviders, type ListLoginProvidersResponse } from '@evidgate/sdk';

import { ApiGateway } from '../http/api-gateway';

@Injectable({ providedIn: 'root' })
export class LoginProvidersDataService {
  private readonly gateway = inject(ApiGateway);

  /** Rejects on any answer that is not a provider list, so the caller has one failure path. */
  async list(signal: AbortSignal): Promise<ListLoginProvidersResponse> {
    const view = await this.gateway.call((client) => listLoginProviders({ client, signal }));
    // A proxy or static host can answer an unknown `/v1` path with its HTML page and a 200.
    if (!Array.isArray(view.providers) || typeof view.magic_link !== 'boolean') {
      throw new TypeError('The answer is not a list of sign-in providers.');
    }
    return { providers: view.providers, magic_link: view.magic_link };
  }
}
