// `/invite`: the page a mailed invitation opens. A press stages the invite for the provider sign-in
// that follows; the server never says whether the invite exists.

import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { HlmButton } from '@evidgate/ui/button';

import { MailSignInDataService } from '../../../core/data/mail-sign-in-data.service';
import { RetryAfterComponent } from '../../../shared/ui/conflict/retry-after.component';
import { InlineFeedbackComponent } from '../../../shared/ui/states/inline-feedback.component';
import { LinkPageFlow } from '../link-page-flow';
import { LinkPageFrameComponent } from '../link-page-frame.component';

type Refusal = 'invalid';

@Component({
  selector: 'app-invite-page',
  imports: [
    HlmButton,
    InlineFeedbackComponent,
    LinkPageFrameComponent,
    RetryAfterComponent,
    RouterLink,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
  templateUrl: './invite.page.html',
})
export class InvitePage {
  private readonly router = inject(Router);
  private readonly mail = inject(MailSignInDataService);

  protected readonly link = new LinkPageFlow<Refusal>({
    kind: 'invite',
    send: (token) => this.mail.stageInvite(token),
    refusal: (error) => (error.kind === 'validation' ? 'invalid' : null),
    accepted: () =>
      void this.router.navigate(['/login'], {
        queryParams: { reason: 'invite' },
        replaceUrl: true,
      }),
  });

  protected readonly toSignInLabel = $localize`:@@auth.link.to-sign-in:Go to sign-in`;
  protected readonly signedInNote = $localize`:@@auth.invite.signed-in-note:The invitation has not been accepted. To use it, sign out, then sign in with the invited address.`;
  protected readonly addressRule = $localize`:@@auth.invite.rule-address:You accept by signing in with the email address that was invited.`;
  protected readonly limitRule = $localize`:@@auth.invite.rule-limit:After you press Continue you have 10 minutes and one sign-in attempt.`;
  protected readonly submitLabel = $localize`:@@auth.invite.submit:Continue`;
  protected readonly sendingText = $localize`:@@auth.invite.sending:Preparing sign-in…`;
  protected readonly invalidBody = $localize`:@@auth.invite.invalid-body:Open the invite link in your email again, or ask the person who invited you for a new one.`;
  protected readonly failedText = $localize`:@@auth.invite.failed:Could not continue. Try again.`;
  protected readonly noneBody = $localize`:@@auth.invite.none-body:Open the invite link in your email again. This page does not keep the link after a reload.`;
  private readonly unavailableText = $localize`:@@auth.invite.unavailable:Invitations cannot be processed right now.`;

  protected readonly heading = computed(() => {
    switch (this.link.stage()) {
      case 'invalid':
        return $localize`:@@auth.invite.invalid-title:This link is not valid`;
      case 'none':
        return $localize`:@@auth.invite.none-title:No invitation here`;
      case 'malformed':
        return $localize`:@@auth.invite.malformed-title:This invite link is incomplete`;
      default:
        return $localize`:@@auth.invite.heading:Your invitation`;
    }
  });

  protected readonly announcement = computed(() => {
    switch (this.link.stage()) {
      case 'ready':
        return `${this.addressRule} ${this.limitRule}`;
      case 'sending':
        return this.sendingText;
      case 'invalid':
        return `${this.heading()}. ${this.invalidBody}`;
      case 'unavailable':
        return this.unavailableText;
      case 'failed':
        return this.failedText;
      case 'malformed':
        return this.invalidBody;
      default:
        return '';
    }
  });
}
