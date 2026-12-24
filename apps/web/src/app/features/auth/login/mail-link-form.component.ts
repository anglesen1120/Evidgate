// "Or get a sign-in link by email". Every accepted request shows the same confirmation, so the page
// never says whether an address has an account; the address is not echoed back.

import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  type ElementRef,
  inject,
  Injector,
  input,
  signal,
  viewChild,
} from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCardTitle } from '@evidgate/ui/card';
import { HlmInput } from '@evidgate/ui/input';
import { HlmLabel } from '@evidgate/ui/label';
import { HlmSeparator } from '@evidgate/ui/separator';

import { MailSignInDataService } from '../../../core/data/mail-sign-in-data.service';
import { createIntentRunner } from '../../../core/http/retry';
import { FieldFeedbackComponent } from '../../../shared/forms/field-feedback.component';
import { createFormFeedback } from '../../../shared/forms/form-feedback';
import { RetryAfterComponent } from '../../../shared/ui/conflict/retry-after.component';
import { InlineFeedbackComponent } from '../../../shared/ui/states/inline-feedback.component';
import { LiveStatusComponent } from '../../../shared/ui/states/live-status.component';

type MailStage = 'idle' | 'sending' | 'sent' | 'rate-limited' | 'unavailable' | 'failed';

/** A shape check only: the server owns what it accepts and answers 422 for the rest. */
const ADDRESS = /^[^\s@]+@[^\s@]+$/;

@Component({
  selector: 'app-mail-link-form',
  imports: [
    FieldFeedbackComponent,
    HlmButton,
    HlmCardTitle,
    HlmInput,
    HlmLabel,
    HlmSeparator,
    InlineFeedbackComponent,
    LiveStatusComponent,
    RetryAfterComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'grid min-w-0 gap-(--eg-space-5)' },
  template: `
    <div hlmSeparator></div>
    <app-live-status class="sr-only" [text]="announcement()" />
    @if (stage() === 'sent') {
      <div class="mail-sent grid min-w-0 gap-(--eg-space-3)">
        <h2 #sentHeading hlmCardTitle [size]="'subsection'" tabindex="-1">{{ sentTitle }}</h2>
        <app-inline-feedback
          [tone]="'success'"
          [title]="sentBody"
          [description]="sentHint"
          [announcement]="'off'"
        />
        <button
          hlmBtn
          [variant]="'outline'"
          type="button"
          class="mail-back h-auto w-full whitespace-normal max-md:min-h-(--eg-control-touch)"
          [disabled]="disabled()"
          (click)="back()"
          i18n="@@auth.mail.back"
        >
          Back to the form
        </button>
      </div>
    } @else {
      <form
        class="grid min-w-0 gap-(--eg-space-3)"
        aria-labelledby="mail-link-heading"
        novalidate
        (submit)="submit($event)"
      >
        <h2 hlmCardTitle [size]="'subsection'" id="mail-link-heading" i18n="@@auth.mail.heading">
          Or get a sign-in link by email
        </h2>
        <p id="mail-link-help" class="m-0 text-sm text-muted-foreground" i18n="@@auth.mail.help">
          The link works once, in this browser only.
        </p>
        <div class="grid min-w-0 gap-(--eg-space-2)">
          <label hlmLabel for="mail-link-email">{{ addressLabel }}</label>
          <input
            #address
            hlmInput
            id="mail-link-email"
            class="w-full min-w-0 read-only:bg-muted max-md:min-h-(--eg-control-touch)"
            type="email"
            name="email"
            autocomplete="email"
            [attr.autocapitalize]="'none'"
            spellcheck="false"
            maxlength="320"
            [value]="email()"
            [readOnly]="stage() === 'sending'"
            [disabled]="disabled()"
            [attr.aria-invalid]="field.ariaInvalid()"
            [aria-describedby]="field.describedBy()"
            (input)="edit(address.value)"
          />
          <app-field-feedback [field]="field" />
        </div>
        @if (stage() === 'failed') {
          <app-inline-feedback [tone]="'destructive'" [title]="failedText" [announcement]="'off'" />
        }
        @if (stage() === 'rate-limited' || stage() === 'unavailable') {
          <div
            #refusal
            tabindex="-1"
            class="mail-refusal rounded-(--eg-radius-md) focus-visible:outline-solid focus-visible:outline-(length:--eg-focus-width) focus-visible:outline-ring focus-visible:outline-offset-(--eg-focus-offset)"
          >
            <app-retry-after
              [kind]="stage() === 'unavailable' ? 'unavailable' : 'rate_limited'"
              [retryAfterSeconds]="runner.retryAfterSeconds()"
              [retryEligible]="runner.retryEligible() && !disabled()"
              (retry)="send()"
            />
          </div>
        } @else {
          <button
            #submitButton
            hlmBtn
            [variant]="'outline'"
            type="submit"
            class="mail-submit h-auto w-full whitespace-normal max-md:min-h-(--eg-control-touch)"
            [disabled]="disabled() || stage() === 'sending'"
            [attr.aria-busy]="stage() === 'sending'"
          >
            {{ stage() === 'sending' ? sendingText : submitLabel }}
          </button>
        }
      </form>
    }
  `,
})
export class MailLinkFormComponent {
  private readonly mail = inject(MailSignInDataService);
  private readonly injector = inject(Injector);
  private readonly destroyRef = inject(DestroyRef);

  /** The browser is already leaving for a provider. */
  readonly disabled = input(false);

  private readonly addressInput = viewChild<ElementRef<HTMLInputElement>>('address');
  private readonly sentHeading = viewChild<ElementRef<HTMLElement>>('sentHeading');
  private readonly refusalPanel = viewChild<ElementRef<HTMLElement>>('refusal');
  private readonly submitButton = viewChild<ElementRef<HTMLButtonElement>>('submitButton');

  protected readonly addressLabel = $localize`:@@auth.mail.label:Email address`;
  protected readonly submitLabel = $localize`:@@auth.mail.submit:Send sign-in link`;
  protected readonly sendingText = $localize`:@@auth.mail.sending:Sending…`;
  protected readonly sentTitle = $localize`:@@auth.mail.sent-title:Check your inbox`;
  protected readonly sentBody = $localize`:@@auth.mail.sent-body:If this address can sign in by email, a link is on its way. It is valid for 15 minutes, works once, and must be opened in this browser.`;
  protected readonly sentHint = $localize`:@@auth.mail.sent-hint:No mail? Check spam, or wait a few minutes and ask again.`;
  protected readonly failedText = $localize`:@@auth.mail.failed:The request did not go through. Try again.`;
  private readonly invalidText = $localize`:@@auth.mail.invalid:Enter a valid email address.`;
  private readonly rateLimitedText = $localize`:@@auth.mail.rate-limited:Too many requests. Wait, then try again.`;
  private readonly unavailableText = $localize`:@@auth.mail.unavailable:Email links are not available right now.`;

  protected readonly email = signal('');
  /** The server answered 422 for the address as it stands. */
  private readonly rejected = signal(false);
  protected readonly stage = signal<MailStage>('idle');
  private readonly feedback = createFormFeedback([
    {
      id: 'mail-link-email',
      label: this.addressLabel,
      describedBy: 'mail-link-help',
      error: () =>
        this.rejected() || !ADDRESS.test(this.email().trim()) ? this.invalidText : null,
    },
  ]);
  protected readonly field = this.feedback.fields[0]!;
  protected readonly runner = createIntentRunner(() => this.mail.requestLink(this.email().trim()));

  protected readonly announcement = computed(() => {
    switch (this.stage()) {
      case 'sending':
        return this.sendingText;
      case 'sent':
        return this.sentTitle;
      case 'rate-limited':
        return this.rateLimitedText;
      case 'unavailable':
        return this.unavailableText;
      case 'failed':
        return this.failedText;
      case 'idle':
        return '';
    }
  });

  constructor() {
    this.destroyRef.onDestroy(() => this.runner.reset());
  }

  protected edit(value: string): void {
    this.email.set(value);
    this.rejected.set(false);
  }

  protected submit(event: Event): void {
    event.preventDefault();
    void this.send();
  }

  protected async send(): Promise<void> {
    if (this.disabled() || this.stage() === 'sending') return;
    // Touched, not submitted: the correction then keeps its own polite announcement.
    this.field.blur();
    // The button disables itself, which would drop focus to the body.
    this.addressInput()?.nativeElement.focus();
    if (this.field.invalid()) return;
    this.stage.set('sending');
    try {
      await this.runner.run();
    } finally {
      if (!this.destroyRef.destroyed) this.settle();
    }
  }

  protected back(): void {
    // The send touched the field; the reopened empty form must not start with a correction.
    this.feedback.reset();
    this.stage.set('idle');
    this.focusAfterRender(() => this.addressInput());
  }

  private settle(): void {
    if (this.runner.status() === 'succeeded') {
      this.email.set('');
      this.stage.set('sent');
      this.focusAfterRender(() => this.sentHeading());
      return;
    }
    const kind = this.runner.error()?.kind;
    if (kind === 'validation') {
      this.rejected.set(true);
      this.stage.set('idle');
    } else if (kind === 'rate_limited' || kind === 'unavailable') {
      this.stage.set(kind === 'unavailable' ? 'unavailable' : 'rate-limited');
      this.focusAfterRender(() => this.refusalPanel());
    } else {
      this.stage.set('failed');
      this.focusAfterRender(() => this.submitButton());
    }
  }

  private focusAfterRender(target: () => ElementRef<HTMLElement> | undefined): void {
    // A visitor who has since chosen a provider keeps the focus the page gave them.
    if (this.disabled()) return;
    afterNextRender(() => target()?.nativeElement.focus(), { injector: this.injector });
  }
}
