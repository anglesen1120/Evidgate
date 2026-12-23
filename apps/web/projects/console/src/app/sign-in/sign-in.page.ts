// Signed-out entry: the refusal or session ending that led here, and the one full-page way back in.

import { DOCUMENT } from '@angular/common';
import { ChangeDetectionStrategy, Component, computed, inject, input, signal } from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCardImports } from '@evidgate/ui/card';
import { PageHeaderComponent } from '@web/shared/ui/page-header/page-header.component';
import { LoadingPatternComponent } from '@web/shared/ui/states/loading-pattern.component';

import { SessionStore } from '../session/session.store';
import { consolePath, isConsolePath, signInHref } from '../session/sign-in-link';
import { BannerComponent, type BannerTone } from '../ui/banner.component';
import { readRefusal, type Refusal } from './refusal';

interface SignInBanner {
  readonly tone: BannerTone;
  readonly announce: 'status' | 'alert';
  readonly heading: string;
  readonly body: readonly string[];
}

@Component({
  selector: 'ops-sign-in-page',
  imports: [
    BannerComponent,
    HlmButton,
    HlmCardImports,
    LoadingPatternComponent,
    PageHeaderComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { '(window:pageshow)': 'restored($event)' },
  templateUrl: './sign-in.page.html',
})
export class SignInPage {
  private readonly session = inject(SessionStore);
  private readonly document = inject(DOCUMENT);

  /** Query parameters the server sets on a refused sign-in; all untrusted. */
  readonly reason = input<unknown>();
  readonly wait = input<unknown>();
  readonly returnUrl = input<unknown>();

  protected readonly redirecting = signal(false);
  protected readonly title = $localize`:@@console.sign-in.title:Operator sign-in`;
  protected readonly redirectingLabel = $localize`:@@console.sign-in.redirecting:Redirecting to Google Workspace…`;

  protected readonly banner = computed<SignInBanner | null>(() => {
    const refusal = readRefusal(this.reason(), this.wait());
    if (refusal !== null) return refusalBanner(refusal);
    const state = this.session.state();
    if (state.status !== 'signed-out' || state.cause === 'none') return null;
    return state.cause === 'expired' ? expiredBanner() : signedOutBanner();
  });

  protected readonly href = computed(() => signInHref(this.returnPath()));

  protected redirect(event: MouseEvent): void {
    // A modified click opens another tab and leaves this page as it is.
    const modified = event.ctrlKey || event.metaKey || event.shiftKey || event.altKey;
    if (event.button === 0 && !modified) this.redirecting.set(true);
  }

  protected restored(event: PageTransitionEvent): void {
    if (event.persisted) this.redirecting.set(false);
  }

  private returnPath(): string | null {
    const asked = this.returnUrl();
    if (typeof asked === 'string' && isConsolePath(asked)) return asked;
    return consolePath(this.document.baseURI, this.session.asked() ?? '/settings');
  }
}

function signedOutBanner(): SignInBanner {
  return {
    tone: 'info',
    announce: 'status',
    heading: $localize`:@@console.sign-in.signed-out-title:You are signed out`,
    body: [
      $localize`:@@console.sign-in.signed-out-body:This operator session has ended on the server. It does not sign you out of Google Workspace.`,
    ],
  };
}

function expiredBanner(): SignInBanner {
  return {
    tone: 'warning',
    announce: 'alert',
    heading: $localize`:@@console.sign-in.expired-title:Your session ended`,
    body: [
      $localize`:@@console.sign-in.expired-body:Anything you typed was discarded, including secrets, and nothing more was saved. Sign in again to continue.`,
    ],
  };
}

function refusalBanner({ reason, wait }: Refusal): SignInBanner {
  const banner = (tone: BannerTone, heading: string, ...body: string[]): SignInBanner => ({
    tone,
    announce: 'alert',
    heading,
    body,
  });
  switch (reason) {
    case 'refused':
      return banner(
        'destructive',
        $localize`:@@console.sign-in.refused-title:Sign-in refused`,
        $localize`:@@console.sign-in.refused-body:This account may not sign in to the operator console.`,
        $localize`:@@console.sign-in.refused-help:Use the work account that was provisioned for you, or ask the platform owner. This screen does not say which check failed.`,
      );
    case 'attempt':
      return banner(
        'warning',
        $localize`:@@console.sign-in.attempt-title:The sign-in could not be verified`,
        $localize`:@@console.sign-in.attempt-body:The attempt expired, was already used or is not valid. Start it again.`,
      );
    case 'unavailable':
      return banner(
        'destructive',
        $localize`:@@console.sign-in.unavailable-title:The identity provider is not available`,
        $localize`:@@console.sign-in.unavailable-body:Nobody is signed in without verification. Try again shortly.`,
      );
    case 'throttled':
      return banner(
        'warning',
        $localize`:@@console.sign-in.throttled-title:Too many sign-in attempts`,
        waitText(wait),
      );
    case 'closed':
      return banner(
        'destructive',
        $localize`:@@console.sign-in.closed-title:Operator sign-in is closed`,
        $localize`:@@console.sign-in.closed-body:The two-step verification attestation is not current. The platform owner must renew it before anyone can sign in.`,
      );
  }
}

function waitText(seconds: number | null): string {
  if (seconds === null) return $localize`:@@console.sign-in.wait-unknown:Try again shortly.`;
  return seconds === 1
    ? $localize`:@@console.sign-in.wait-one:Wait 1 second, then try again.`
    : $localize`:@@console.sign-in.wait:Wait ${seconds}:seconds: seconds, then try again.`;
}
