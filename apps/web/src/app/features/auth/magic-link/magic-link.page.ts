// `/sign-in/magic`: the page a mailed sign-in link opens. A press consumes the link; on success the
// callback page reads the new session and moves on.

import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { HlmButton } from '@evidgate/ui/button';

import { MailSignInDataService } from '../../../core/data/mail-sign-in-data.service';
import type { ApiError } from '../../../core/http/api-error';
import { SessionStore } from '../../../core/session/session.store';
import { RetryAfterComponent } from '../../../shared/ui/conflict/retry-after.component';
import { InlineFeedbackComponent } from '../../../shared/ui/states/inline-feedback.component';
import { LoadingPatternComponent } from '../../../shared/ui/states/loading-pattern.component';
import { AUTH_CALLBACK_ROUTE } from '../auth-flow';
import { LinkPageFlow } from '../link-page-flow';
import { LinkPageFrameComponent } from '../link-page-frame.component';

type Refusal = 'invalid' | 'disabled' | 'no-membership';

function refusalOf(error: ApiError): Refusal | null {
  if (error.kind === 'unauthenticated') return 'invalid';
  if (error.code === 'account_disabled') return 'disabled';
  return error.code === 'no_membership' ? 'no-membership' : null;
}

@Component({
  selector: 'app-magic-link-page',
  imports: [
    HlmButton,
    InlineFeedbackComponent,
    LinkPageFrameComponent,
    LoadingPatternComponent,
    RetryAfterComponent,
    RouterLink,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
  templateUrl: './magic-link.page.html',
})
export class MagicLinkPage {
  private readonly router = inject(Router);
  private readonly session = inject(SessionStore);
  private readonly mail = inject(MailSignInDataService);

  protected readonly link = new LinkPageFlow<Refusal>({
    kind: 'magic',
    send: (token) => this.mail.verifyLink(token),
    refusal: refusalOf,
    accepted: () => {
      this.session.reauth();
      // The return target is fixed: nothing from the mailed link chooses it.
      void this.router.navigate([AUTH_CALLBACK_ROUTE], {
        queryParams: { returnUrl: '/' },
        replaceUrl: true,
      });
    },
  });

  protected readonly newLinkLabel = $localize`:@@auth.link.new-link:Send a new link`;
  protected readonly toSignInLabel = $localize`:@@auth.link.to-sign-in:Go to sign-in`;
  protected readonly signedInNote = $localize`:@@auth.magic.signed-in-note:This link has not been used. To use it, sign out first.`;
  protected readonly readyText = $localize`:@@auth.magic.ready:Press the button to sign in with this link. It works once, in the browser you asked from.`;
  protected readonly submitLabel = $localize`:@@auth.magic.submit:Sign in`;
  protected readonly sendingText = $localize`:@@auth.magic.sending:Signing in…`;
  protected readonly successText = $localize`:@@auth.magic.success:Signed in. Taking you to your workspace…`;
  protected readonly invalidBody = $localize`:@@auth.magic.invalid-body:It may have been opened in a different browser (including a mail app's built-in one), be older than 15 minutes, have been used already, or not be recognised. Ask for a new link and open it in the same browser.`;
  protected readonly disabledBody = $localize`:@@auth.magic.disabled-body:Ask your organization's administrator to restore access.`;
  protected readonly noMembershipBody = $localize`:@@auth.magic.no-membership-body:This account has no active membership in an organization that allows email link sign-in. Ask your organization's administrator, or use another sign-in option.`;
  protected readonly failedText = $localize`:@@auth.magic.failed:Sign-in did not finish. Try again, or ask for a new link.`;
  protected readonly noneBody = $localize`:@@auth.magic.none-body:Open the link in your email again, or ask for a new one. This page does not keep the link after a reload.`;
  protected readonly malformedBody = $localize`:@@auth.magic.malformed-body:Part of the link address is missing or was changed. Ask for a new link.`;
  private readonly unavailableText = $localize`:@@auth.magic.unavailable:Sign-in with this link is not available right now.`;

  protected readonly heading = computed(() => {
    switch (this.link.stage()) {
      case 'invalid':
        return $localize`:@@auth.magic.invalid-title:This link cannot be used`;
      case 'disabled':
        return $localize`:@@auth.magic.disabled-title:Your account is disabled`;
      case 'no-membership':
        return $localize`:@@auth.magic.no-membership-title:You cannot sign in this way`;
      case 'none':
        return $localize`:@@auth.magic.none-title:No sign-in link here`;
      case 'malformed':
        return $localize`:@@auth.magic.malformed-title:This link is incomplete`;
      default:
        return $localize`:@@auth.magic.heading:Confirm sign-in`;
    }
  });

  protected readonly announcement = computed(() => {
    switch (this.link.stage()) {
      case 'ready':
        return this.readyText;
      case 'sending':
        return this.sendingText;
      case 'accepted':
        return this.successText;
      case 'invalid':
        return `${this.heading()}. ${this.invalidBody}`;
      case 'disabled':
        return `${this.heading()}. ${this.disabledBody}`;
      case 'no-membership':
        return `${this.heading()}. ${this.noMembershipBody}`;
      case 'unavailable':
        return this.unavailableText;
      case 'failed':
        return this.failedText;
      case 'malformed':
        return this.malformedBody;
      default:
        return '';
    }
  });
}
