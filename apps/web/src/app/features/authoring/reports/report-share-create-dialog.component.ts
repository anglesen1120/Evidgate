import { DOCUMENT } from '@angular/common';
import {
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  inject,
  input,
  output,
  signal,
} from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import { HlmDialogImports } from '@evidgate/ui/dialog';
import { HlmInput } from '@evidgate/ui/input';
import { HlmLabel } from '@evidgate/ui/label';
import { SessionStore } from '../../../core/session/session.store';
import { FieldFeedbackComponent } from '../../../shared/forms/field-feedback.component';
import { FormErrorSummaryComponent } from '../../../shared/forms/form-error-summary.component';
import { createFormFeedback, type FieldFeedback } from '../../../shared/forms/form-feedback';
import { RetryAfterComponent } from '../../../shared/ui/conflict/retry-after.component';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow/narrow-mutation-policy';
import { ConnectStepRevealComponent } from '../../../shared/ui/reveal/connect-step-reveal.component';
import { InlineFeedbackComponent } from '../../../shared/ui/states/inline-feedback.component';
import type { ReportLanguage } from '../../../shared/ui/report-document/report-document';
import {
  DEFAULT_SHARE_DAYS,
  MAX_SHARE_DAYS,
  REPORT_SHARE_CREATE_COPY,
  REPORT_SHARE_REFUSALS,
} from './report-share.copy';
import { reportShareUrl } from './report-share-link';
import { createOutcomeUnknown, ReportShareStore } from './report-share.store';

const DAYS_ID = 'report-share-days';
const WHOLE_DAYS = /^\d{1,2}$/;

/** Says what becomes public, takes the lifetime, then shows the new link exactly once. */
@Component({
  selector: 'app-report-share-create-dialog',
  imports: [
    HlmButton,
    HlmDialogImports,
    HlmInput,
    HlmLabel,
    ConnectStepRevealComponent,
    FieldFeedbackComponent,
    FormErrorSummaryComponent,
    InlineFeedbackComponent,
    RetryAfterComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './report-share-create-dialog.component.html',
})
export class ReportShareCreateDialogComponent {
  protected readonly store = inject(ReportShareStore);
  protected readonly viewport = inject(NarrowMutationPolicy);
  private readonly document = inject(DOCUMENT);
  private readonly destroyRef = inject(DestroyRef);
  /** The link opens the reader in this language. */
  readonly language = input.required<ReportLanguage>();
  readonly closed = output<void>();

  protected readonly copy = REPORT_SHARE_CREATE_COPY;
  protected readonly daysId = DAYS_ID;
  protected readonly maxDays = MAX_SHARE_DAYS;
  protected readonly daysSelector = '#' + DAYS_ID;

  protected readonly opened = signal(true);
  protected readonly link = signal<string | null>(null);
  protected readonly days = signal(String(DEFAULT_SHARE_DAYS));
  protected readonly lifetime = computed(() => {
    const value = WHOLE_DAYS.test(this.days()) ? Number(this.days()) : 0;
    return value >= 1 && value <= MAX_SHARE_DAYS ? value : null;
  });
  protected readonly uncertain = computed(() => {
    const failure = this.store.createError();
    return failure !== null && createOutcomeUnknown(failure);
  });
  protected readonly retryAfter = computed(() => {
    const failure = this.store.createError();
    return failure?.kind === 'rate_limited' ||
      (failure?.kind === 'unavailable' && failure.retryAfterSeconds !== null)
      ? failure
      : null;
  });
  protected readonly refusal = computed(() => {
    const failure = this.store.createError();
    if (!failure || this.retryAfter()) return null;
    if (this.uncertain()) return this.copy.uncertain;
    return REPORT_SHARE_REFUSALS[failure.kind] ?? failure.message;
  });
  protected readonly blocked = computed(
    () =>
      this.store.creating() ||
      !this.store.createReady() ||
      !this.viewport.canMutate() ||
      this.uncertain(),
  );
  protected readonly feedback = createFormFeedback([
    {
      id: DAYS_ID,
      label: this.copy.days,
      hint: this.copy.daysHint,
      error: () => (this.lifetime() === null ? this.copy.daysInvalid : null),
    },
  ]);
  protected readonly daysField: FieldFeedback = this.firstField();

  constructor() {
    this.store.resetCreate();
    const off = inject(SessionStore).onSessionEnd(() => this.close());
    this.destroyRef.onDestroy(() => {
      off();
      this.link.set(null);
      this.store.resetCreate();
    });
  }

  protected typed(event: Event): void {
    // After an unknown outcome the error stays: clearing it would allow a second live link.
    if (!(event.target instanceof HTMLInputElement) || this.uncertain()) return;
    this.days.set(event.target.value);
    this.store.resetCreate();
  }

  protected async submit(event?: Event): Promise<void> {
    event?.preventDefault();
    if (!this.opened() || this.link() !== null || this.blocked()) return;
    if (!this.viewport.allowsMutation() || !this.feedback.submit()) return;
    const lifetime = this.lifetime();
    if (lifetime === null) return;
    const created = await this.store.create(lifetime);
    if (created && !this.destroyRef.destroyed && this.opened()) {
      this.link.set(reportShareUrl(this.document.baseURI, this.language(), created.token));
    }
  }

  /** A shown link leaves only by its own button, so a stray key cannot lose it. */
  protected escape(event: Event): void {
    event.preventDefault();
    event.stopPropagation();
    if (this.link() === null && !this.store.creating()) this.close();
  }

  close(): void {
    this.link.set(null);
    this.opened.set(false);
  }

  private firstField(): FieldFeedback {
    const [days] = this.feedback.fields;
    if (!days) throw new Error('The share form lost its field');
    return days;
  }
}
