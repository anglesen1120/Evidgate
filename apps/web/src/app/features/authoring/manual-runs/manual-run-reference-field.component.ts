import { ChangeDetectionStrategy, Component, computed, input, output } from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import { HlmInput } from '@evidgate/ui/input';
import { HlmLabel } from '@evidgate/ui/label';

import type { RefCheck } from './manual-run.model';
import { MANUAL_RUN_COPY, MANUAL_RUN_REFERENCE_COPY, referenceSentence } from './manual-runs.copy';

/**
 * A pasted release or environment revision id with its check. The result element is
 * `<inputId>-result` (focusable); the page announces it, so it is not a live region here.
 */
@Component({
  selector: 'app-manual-run-reference-field',
  imports: [HlmButton, HlmInput, HlmLabel],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'grid min-w-0 gap-(--eg-space-2)' },
  template: `
    <label hlmLabel [for]="inputId()">{{ label() }}</label>
    <div class="flex min-w-0 flex-wrap items-center gap-(--eg-space-2)">
      <input
        hlmInput
        type="text"
        autocomplete="off"
        spellcheck="false"
        class="min-h-(--eg-control-touch) min-w-0 flex-1 font-mono max-sm:basis-full"
        [id]="inputId()"
        [value]="value()"
        [readOnly]="readOnly()"
        [forceInvalid]="!!error()"
        [attr.aria-invalid]="error() ? 'true' : null"
        [aria-describedby]="describedBy()"
        (input)="edit($event)"
        (blur)="request()"
        (keydown.enter)="enter($event)"
      />
      <button
        hlmBtn
        type="button"
        data-check
        [variant]="'outline'"
        class="min-h-(--eg-control-touch) max-sm:w-full"
        [attr.aria-disabled]="!value().trim() || check().kind === 'checking'"
        [attr.aria-label]="copy.check + ': ' + label()"
        (click)="request()"
      >
        {{ check().kind === 'failed' ? retry : copy.check }}
      </button>
    </div>
    <p
      class="m-0 text-sm wrap-anywhere outline-ring empty:hidden"
      tabindex="-1"
      data-check-result
      [id]="inputId() + '-result'"
      [class.text-muted-foreground]="!refused()"
      [class.text-destructive]="refused()"
      [attr.aria-busy]="check().kind === 'checking'"
    >
      @if (!replaced()) {
        <bdi>{{ sentence() || copy.hint }}</bdi>
      }
    </p>
    @if (error(); as message) {
      <p class="m-0 text-sm text-destructive wrap-anywhere" [id]="inputId() + '-error'">
        {{ message }}
      </p>
    }
  `,
})
export class ManualRunReferenceFieldComponent {
  readonly inputId = input.required<string>();
  readonly label = input.required<string>();
  readonly value = input.required<string>();
  readonly check = input.required<RefCheck>();
  readonly error = input<string | null>(null);
  readonly readOnly = input(false);
  /** Why a draft release is refused here; the default names binding. */
  readonly draftWords = input(MANUAL_RUN_REFERENCE_COPY.draft);
  /** The owner's error says why: a check that refused the id then gives way to it. */
  readonly errorReplacesRefusal = input(false);
  readonly valueChange = output<string>();
  readonly checkRequested = output<void>();

  protected readonly copy = MANUAL_RUN_REFERENCE_COPY;
  protected readonly retry = MANUAL_RUN_COPY.retry;
  protected readonly sentence = computed(() => referenceSentence(this.check(), this.draftWords()));
  protected readonly refused = computed(() => {
    const kind = this.check().kind;
    return kind === 'draft' || kind === 'not-found' || kind === 'failed';
  });
  protected readonly replaced = computed(
    () => this.errorReplacesRefusal() && this.refused() && !!this.error(),
  );
  protected readonly describedBy = computed(() => {
    const result = `${this.inputId()}-result`;
    const error = `${this.inputId()}-error`;
    if (this.replaced()) return error;
    return this.error() ? `${result} ${error}` : result;
  });

  protected edit(event: Event): void {
    if (event.target instanceof HTMLInputElement) this.valueChange.emit(event.target.value);
  }

  /** Enter checks the id; it never submits the form around the field. */
  protected enter(event: Event): void {
    event.preventDefault();
    this.request();
  }

  /** A settled answer is not asked again; a failed read is. */
  protected request(): void {
    const kind = this.check().kind;
    if (this.value().trim() && (kind === 'idle' || kind === 'failed')) this.checkRequested.emit();
  }
}
