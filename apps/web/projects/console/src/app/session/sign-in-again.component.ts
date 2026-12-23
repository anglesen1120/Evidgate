// For a refusal only a new sign-in gets past: a full-page sign-in that comes back to this route.

import { DOCUMENT } from '@angular/common';
import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { Router } from '@angular/router';
import { HlmButton } from '@evidgate/ui/button';

import { consolePath, signInHref } from './sign-in-link';

@Component({
  selector: 'ops-sign-in-again',
  imports: [HlmButton],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <a
      hlmBtn
      [variant]="'outline'"
      class="min-h-(--eg-control-touch)"
      [href]="href"
      i18n="@@console.session.sign-in-again"
      >Sign in again</a
    >
  `,
})
export class SignInAgainComponent {
  protected readonly href = signInHref(consolePath(inject(DOCUMENT).baseURI, inject(Router).url));
}
