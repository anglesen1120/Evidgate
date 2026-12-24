// The screen around both mailed-link pages, with the states they share: checking the session, an
// unreadable session and an already signed-in visitor. Page content shows in every other state.

import {
  ChangeDetectionStrategy,
  Component,
  computed,
  ElementRef,
  input,
  viewChild,
} from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCard, HlmCardContent, HlmCardHeader, HlmCardTitle } from '@evidgate/ui/card';

import { RetryAfterComponent } from '../../shared/ui/conflict/retry-after.component';
import { InlineFeedbackComponent } from '../../shared/ui/states/inline-feedback.component';
import { LiveStatusComponent } from '../../shared/ui/states/live-status.component';
import { LoadingPatternComponent } from '../../shared/ui/states/loading-pattern.component';
import { ShellIconComponent } from '../../shell/layout/shell-icon.component';
import { AuthTopbarComponent } from './auth-topbar.component';
import type { LinkPageFlow } from './link-page-flow';

@Component({
  selector: 'app-link-page-frame',
  imports: [
    AuthTopbarComponent,
    HlmButton,
    HlmCard,
    HlmCardContent,
    HlmCardHeader,
    HlmCardTitle,
    InlineFeedbackComponent,
    LiveStatusComponent,
    LoadingPatternComponent,
    RetryAfterComponent,
    ShellIconComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: {
    class: 'box-border flex min-h-dvh min-w-0 flex-col bg-background font-sans text-foreground',
  },
  template: `
    <app-auth-topbar [localeDisabled]="link().busy()" (localeSwitch)="link().switchLocale()" />
    <main
      class="box-border mx-auto mt-0 mb-auto w-full min-w-0 max-w-[34em] px-(--eg-space-4) py-(--eg-space-8) text-sm min-[421px]:px-(--eg-space-7)"
      aria-labelledby="link-page-heading"
    >
      <article
        hlmCard
        class="mx-auto box-border w-full max-w-md gap-0 py-0 wrap-anywhere"
        aria-labelledby="link-page-heading"
      >
        <header
          hlmCardHeader
          class="grid-cols-[auto_minmax(0,1fr)] items-center gap-(--eg-space-4) border-0 border-b-(length:--eg-border-width) border-solid border-border p-(--eg-space-5) min-[421px]:p-(--eg-space-7)"
        >
          <span
            aria-hidden="true"
            class="grid size-(--eg-space-10) place-items-center rounded-(--eg-radius-md) bg-(--eg-accent-soft) text-primary"
          >
            <app-shell-icon class="size-(--eg-space-7)" [name]="icon()" />
          </span>
          <div class="min-w-0">
            <h1 #pageHeading hlmCardTitle [size]="'page'" id="link-page-heading" tabindex="-1">
              {{ heading() }}
            </h1>
          </div>
        </header>
        <div
          hlmCardContent
          class="grid min-w-0 gap-(--eg-space-4) p-(--eg-space-5) min-[421px]:p-(--eg-space-7)"
        >
          <app-live-status class="sr-only" [text]="spoken()" />
          @let stage = link().stage();
          @if (stage === 'checking') {
            <app-loading-pattern [bare]="true" [label]="checkingLabel" />
          } @else if (stage === 'unchecked') {
            <app-retry-after
              [kind]="'unavailable'"
              [retryEligible]="true"
              (retry)="focusHeading(); link().recheck()"
            />
          } @else if (stage === 'signed-in' || stage === 'signing-out') {
            @let leaving = stage === 'signing-out';
            <p class="signed-in m-0">{{ signedInSentence() }}</p>
            <p class="m-0 text-muted-foreground">{{ signedInNote() }}</p>
            @if (link().signOutFailed()) {
              <app-inline-feedback
                [tone]="'destructive'"
                [title]="signOutFailedText"
                [announcement]="'off'"
              />
            }
            <button
              hlmBtn
              type="button"
              class="continue h-auto w-full whitespace-normal max-md:min-h-(--eg-control-touch)"
              [disabled]="leaving"
              (click)="link().continueToWorkspace()"
              i18n="@@auth.link.continue"
            >
              Continue to your workspace
            </button>
            <button
              hlmBtn
              [variant]="'outline'"
              type="button"
              class="sign-out h-auto w-full whitespace-normal max-md:min-h-(--eg-control-touch)"
              [disabled]="leaving"
              [attr.aria-busy]="leaving"
              (click)="focusHeading(); link().signOut()"
            >
              {{ leaving ? signingOutText : signOutLabel }}
            </button>
          } @else {
            <ng-content />
          }
        </div>
      </article>
    </main>
  `,
})
export class LinkPageFrameComponent {
  readonly link = input.required<LinkPageFlow<string>>();
  readonly icon = input.required<'shield' | 'users'>();
  readonly heading = input.required<string>();
  /** Says what signing out would let this link do. */
  readonly signedInNote = input.required<string>();
  /** What the page's own state says to a screen reader; empty when it says nothing. */
  readonly announcement = input('');

  private readonly pageHeading = viewChild.required<ElementRef<HTMLElement>>('pageHeading');

  protected readonly checkingLabel = $localize`:@@auth.callback.loading:Checking your session…`;
  protected readonly signOutLabel = $localize`:@@auth.link.sign-out:Sign out`;
  protected readonly signingOutText = $localize`:@@auth.link.signing-out:Signing out…`;
  protected readonly signOutFailedText = $localize`:@@auth.link.sign-out-failed:Sign-out did not work. You are still signed in. Try again.`;
  private readonly rateLimitedText = $localize`:@@auth.link.rate-limited:Too many attempts. Wait, then try again.`;
  private readonly uncheckedText = $localize`:@@auth.link.unchecked:Your session could not be checked. Retry to continue.`;

  protected readonly signedInSentence = computed(() => {
    const email = this.link().email();
    return email === null
      ? $localize`:@@auth.link.signed-in-unknown:You are already signed in on this browser.`
      : $localize`:@@auth.link.signed-in:You are signed in as ${email}:email:.`;
  });

  protected readonly spoken = computed(() => {
    switch (this.link().stage()) {
      case 'unchecked':
        return this.uncheckedText;
      case 'signed-in':
        return this.link().signOutFailed() ? this.signOutFailedText : this.signedInSentence();
      case 'signing-out':
        return this.signingOutText;
      case 'rate-limited':
        return this.rateLimitedText;
      default:
        return this.announcement();
    }
  });

  /** A pressed button disables itself and would drop focus to the body. */
  focusHeading(): void {
    this.pageHeading().nativeElement.focus();
  }
}
