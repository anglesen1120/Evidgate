// The e-mailed one-time sign-in link and the invite link landing's server calls. Every call goes
// through `ApiGateway`; tokens travel only in the POST body (never a URL, query or storage) and are
// never echoed or logged here.

import { inject, Injectable } from '@angular/core';
import { logout, requestMagicLink, stageInviteToken, verifyMagicLink } from '@evidgate/sdk';

import { isApiRequestError } from '../http/api-error';
import { ApiGateway } from '../http/api-gateway';

@Injectable({ providedIn: 'root' })
export class MailSignInDataService {
  private readonly gateway = inject(ApiGateway);

  /** Asks the server to mail a sign-in link. A 202 always resolves; only refusals reject. */
  async requestLink(email: string): Promise<void> {
    await this.gateway.call((client) => requestMagicLink({ client, body: { email } }));
  }

  /** Verifies the fragment token from a mail link; 401/403/429/503 reject as `ApiRequestError`. */
  async verifyLink(token: string): Promise<void> {
    await this.gateway.call((client) => verifyMagicLink({ client, body: { token } }));
  }

  /** Stages an invite token for the provider sign-in that follows. */
  async stageInvite(token: string): Promise<void> {
    await this.gateway.call((client) =>
      stageInviteToken({ client, body: { invite_token: token } }),
    );
  }

  /**
   * Revokes the server session (the link pages' own sign-out). A 401 means the session is already
   * gone, so it resolves; the relay is switched off for this call so that the link page keeps its
   * token and is not redirected as an expired session.
   */
  async endServerSession(): Promise<void> {
    try {
      await this.gateway.call((client) => logout({ client }), {
        reportUnauthenticated: false,
      });
    } catch (error) {
      if (isApiRequestError(error) && error.error.kind === 'unauthenticated') {
        return;
      }
      throw error;
    }
  }
}
