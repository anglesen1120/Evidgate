// The attachment of the input stage: one file, chosen under the limits the server supplies, with
// its transfer, checks and refusals. A narrow screen shows the facts and offers no control. A file
// name and every server code are untrusted text and are only ever rendered as text.
import { DOCUMENT } from '@angular/common';
import {
  afterRenderEffect,
  ChangeDetectionStrategy,
  Component,
  computed,
  ElementRef,
  inject,
  input,
  LOCALE_ID,
  resource,
  signal,
  viewChild,
} from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCardImports } from '@evidgate/ui/card';

import { AuthoringAttachmentDataService } from '../../../core/data/authoring-attachment-data.service';
import { isApiRequestError } from '../../../core/http/api-error';
import { FieldFeedbackComponent } from '../../../shared/forms/field-feedback.component';
import type { FieldFeedback } from '../../../shared/forms/form-feedback';
import { RetryAfterComponent } from '../../../shared/ui/conflict/retry-after.component';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow/narrow-mutation-policy';
import { RequestStateComponent } from '../../../shared/ui/states/request-state.component';
import {
  ATTACHMENT_NOTE_TEXT,
  ATTACHMENT_PHASE_TEXT,
  ATTACHMENT_REASON_TEXT,
  extractionFailureText,
  uploadFailureText,
} from './generation-attachment-messages';
import { formatBytes } from '../../../shared/ui/values/format-bytes';
import { canRetry, typeLabel } from './generation-attachment-models';
import { GenerationAttachmentStore } from './generation-attachment.store';
import { GenerationFlowStore } from './generation-flow.store';
import { GenerationRemoveDialogComponent } from './generation-remove-dialog.component';

@Component({
  selector: 'app-generation-attachment',
  imports: [
    HlmButton,
    HlmCardImports,
    FieldFeedbackComponent,
    GenerationRemoveDialogComponent,
    RequestStateComponent,
    RetryAfterComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './generation-attachment.component.html',
  host: { class: 'block min-w-0' },
})
export class GenerationAttachmentComponent {
  private readonly data = inject(AuthoringAttachmentDataService);
  private readonly narrowPolicy = inject(NarrowMutationPolicy);
  private readonly document = inject(DOCUMENT);
  private readonly locale = inject(LOCALE_ID);
  protected readonly store = inject(GenerationAttachmentStore);
  protected readonly flow = inject(GenerationFlowStore);

  /** The form field of the input stage, so a blocked analyse links here. */
  readonly field = input.required<FieldFeedback>();

  private readonly region = viewChild.required<ElementRef<HTMLElement>>('region');
  private focusWithin = false;
  protected readonly confirmingRemove = signal(false);
  /** The hint, and the field error once it is shown. */
  protected readonly describedBy = computed(() =>
    ['generation-attachment-hint', this.field().describedBy()].filter(Boolean).join(' '),
  );

  protected readonly editable = computed(
    () => this.flow.canGenerate() && !this.flow.narrow() && !this.flow.submitting(),
  );
  protected readonly limits = resource({
    params: () => (this.editable() ? (this.flow.projectId() ?? undefined) : undefined),
    loader: ({ params, abortSignal }) => this.data.uploadPolicy(params, abortSignal),
  });
  protected readonly limitsStatus = computed<'loading' | 'ready' | 'error'>(() => {
    if (this.limits.error() !== undefined) return 'error';
    return this.limits.hasValue() ? 'ready' : 'loading';
  });
  protected readonly limitsError = computed(() => {
    const failure = this.limits.error();
    return isApiRequestError(failure) ? failure.error : null;
  });
  private readonly enabled = computed(() =>
    this.limits.hasValue() ? this.limits.value().kinds.filter((kind) => kind.enabled) : [],
  );
  protected readonly allowed = computed(() =>
    this.enabled().map((kind) => ({
      kind: kind.kind,
      types: kind.media_types.map(typeLabel).join(', '),
      size: formatBytes(kind.max_bytes, this.locale),
    })),
  );
  protected readonly accept = computed(() =>
    this.enabled()
      .flatMap((kind) => kind.media_types)
      .join(','),
  );

  protected readonly facts = computed(() => {
    const file = this.store.file();
    if (file === null) return null;
    return {
      name: file.name,
      type: typeLabel(file.mediaType),
      size: formatBytes(file.bytes, this.locale),
    };
  });
  protected readonly sent = computed(() => formatBytes(this.store.sentBytes(), this.locale));

  /** The sentence of the running step or of the settled attachment. */
  protected readonly status = computed(() => {
    const phase = this.store.phase();
    const locale = this.flow.locale();
    if (phase === 'empty' || phase === 'failed') return null;
    if (phase !== 'ready') return ATTACHMENT_PHASE_TEXT[phase][locale];
    if (this.store.file()?.kind !== 'requirement_image') {
      return this.store.extractionFailed() ? null : ATTACHMENT_NOTE_TEXT.documentReady[locale];
    }
    return ATTACHMENT_NOTE_TEXT.imageReady[locale];
  });
  protected readonly referenceNote = computed(() => {
    const reference = this.store.reference();
    const locale = this.flow.locale();
    if (reference === 'recording') return ATTACHMENT_NOTE_TEXT.recording[locale];
    return reference === 'failed' ? ATTACHMENT_NOTE_TEXT.recordFailed[locale] : null;
  });

  protected readonly problem = computed(() => {
    const problem = this.store.problem();
    if (this.store.phase() !== 'failed' || problem === null) return null;
    const locale = this.flow.locale();
    const limit = problem.capBytes === null ? null : formatBytes(problem.capBytes, this.locale);
    const retryable = canRetry(problem);
    // A wait the server asked for is shown and counted, never a button that does nothing.
    const wait =
      retryable && (problem.reason === 'rate_limited' || problem.retryAfterSeconds !== null);
    return {
      reason: problem.reason,
      sentence: ATTACHMENT_REASON_TEXT[problem.reason][locale],
      detail:
        problem.reason === 'rejected' && problem.code !== null
          ? uploadFailureText(problem.code, locale)
          : null,
      code: problem.code,
      limit,
      wait,
      retry: retryable && !wait,
      retryAfterSeconds: problem.retryAfterSeconds,
    };
  });
  /** Named beside an unsupported file: what it claimed to be. */
  protected readonly suppliedType = computed(() =>
    this.problem()?.reason === 'unsupported_type'
      ? typeLabel(this.store.file()?.mediaType ?? '')
      : null,
  );

  protected readonly extraction = computed(() => {
    if (!this.store.extractionFailed()) return null;
    const code = this.flow.extraction()?.code ?? null;
    const locale = this.flow.locale();
    return {
      sentence: ATTACHMENT_NOTE_TEXT.extractionFailed[locale],
      code,
      detail: code === null ? null : extractionFailureText(code, locale),
    };
  });
  protected readonly otherNode = computed(() => {
    const intake = this.flow.documentIntake();
    const bound =
      intake !== null &&
      intake.artifactId === this.store.artifactId() &&
      intake.nodeId !== this.flow.featureNodeId() &&
      !this.store.extractionFailed();
    return bound ? ATTACHMENT_NOTE_TEXT.otherNode[this.flow.locale()] : null;
  });

  constructor() {
    // A control that disappears with its step must not leave the keyboard on the page body.
    afterRenderEffect(() => {
      this.store.phase();
      const active = this.document.activeElement;
      if (this.focusWithin && (active === null || active === this.document.body)) {
        this.region().nativeElement.focus();
      }
    });
  }

  protected focusIn(): void {
    this.focusWithin = true;
  }

  protected focusOut(event: FocusEvent): void {
    const next = event.relatedTarget;
    if (next instanceof Node && !this.region().nativeElement.contains(next)) {
      this.focusWithin = false;
    }
  }

  protected pick(event: Event): void {
    const picker = event.target;
    if (!(picker instanceof HTMLInputElement)) return;
    const file = picker.files?.[0];
    // Cleared so that choosing the same file again is a change.
    picker.value = '';
    if (file === undefined || !this.mayChange() || !this.limits.hasValue()) return;
    // An attachment is requirement input, whatever a test-case request selected before.
    if (this.flow.outputKind() !== 'checklist') this.flow.setOutputKind('checklist');
    this.store.choose(file, this.limits.value());
  }

  protected cancel(): void {
    if (!this.mayChange()) return;
    this.region().nativeElement.focus();
    this.store.cancel();
  }

  protected remove(): void {
    this.confirmingRemove.set(false);
    if (!this.mayChange()) return;
    this.region().nativeElement.focus();
    this.store.remove();
  }

  protected retry(): void {
    if (this.mayChange()) this.store.retry();
  }

  protected uploadAgain(): void {
    if (this.mayChange()) this.store.uploadAgain();
  }

  protected recordAgain(): void {
    if (this.mayChange()) this.store.retryReference();
  }

  private mayChange(): boolean {
    return this.editable() && this.narrowPolicy.allowsMutation();
  }
}
