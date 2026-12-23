// A write-only secret. The value lives in the input element and nowhere else: it is never bound,
// prefilled or stored, and it is emptied when it is taken for sending, when a dialog opens, when the
// theme changes and when the page is left; all but the first say so. A language change loads a new
// page, and leaving the screen or losing the session destroys the field.

import { Dialog } from '@angular/cdk/dialog';
import {
  ChangeDetectionStrategy,
  Component,
  computed,
  effect,
  type ElementRef,
  inject,
  input,
  output,
  untracked,
  viewChild,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { HlmInput } from '@evidgate/ui/input';
import { HlmLabel } from '@evidgate/ui/label';
import { type FieldFeedback, FieldFeedbackComponent } from '@web/shared/forms';
import { AbsoluteTimeComponent } from '@web/shared/time/absolute-time.component';
import { ThemeService } from '@web/shared/theme/theme.service';

import type { SettingsSecretStatus } from '../api/operator-wire';

/** Said wherever a typed secret was thrown away without being stored. */
export const SECRET_DROPPED = $localize`:@@console.secret.dropped:The secret you typed was discarded. Type it again if you still want to change it.`;

@Component({
  selector: 'ops-secret-field',
  imports: [AbsoluteTimeComponent, FieldFeedbackComponent, HlmInput, HlmLabel],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: {
    class: 'grid min-w-0 gap-(--eg-space-3)',
    '(window:pagehide)': 'discard()',
  },
  template: `
    <label hlmLabel [for]="field().id">{{ field().label }}</label>
    <p class="m-0 text-xs" [id]="statusId()">
      @if (!status().configured) {
        <span i18n="@@console.secret.not-configured">Not configured</span>
      } @else if (status().rotatedAt; as rotatedAt) {
        <span i18n="@@console.secret.rotated">Configured · last rotated</span>
        {{ ' ' }}<app-absolute-time [value]="rotatedAt" />
      } @else {
        <span i18n="@@console.secret.deployment">Configured · supplied by the deployment</span>
      }
    </p>
    <input
      hlmInput
      #input
      type="password"
      autocomplete="new-password"
      [attr.autocapitalize]="'off'"
      spellcheck="false"
      class="w-full"
      [id]="field().id"
      [readOnly]="readOnly()"
      [forceInvalid]="field().invalid()"
      [attr.aria-invalid]="field().ariaInvalid()"
      [aria-describedby]="describedBy()"
      (input)="typed.emit(input.value !== '')"
    />
    <app-field-feedback [field]="field()" />
    @if (dropped()) {
      <p class="m-0 text-xs text-(--eg-warning-fg)" [id]="droppedId()">{{ droppedNote }}</p>
    }
    <p class="m-0 text-xs text-muted-foreground" [id]="field().hintId">{{ hint() }}</p>
  `,
})
export class SecretFieldComponent {
  readonly field = input.required<FieldFeedback>();
  readonly status = input.required<SettingsSecretStatus>();
  /** Nothing is stored for this slot yet, so blank cannot mean "keep". */
  readonly firstSave = input(false);
  readonly readOnly = input(false);
  /** A value was taken for an attempt that did not succeed; says it has to be typed again. */
  readonly dropped = input(false);
  /** Whether the field has content, never the content. */
  readonly typed = output<boolean>();
  /** Typed content was emptied without anyone taking it. */
  readonly discarded = output();

  private readonly input = viewChild<ElementRef<HTMLInputElement>>('input');
  protected readonly statusId = computed(() => `${this.field().id}-status`);
  protected readonly droppedId = computed(() => `${this.field().id}-dropped`);
  protected readonly describedBy = computed(() =>
    [
      this.statusId(),
      this.dropped() ? this.droppedId() : null,
      this.field().hintId,
      this.field().describedBy(),
    ]
      .filter(Boolean)
      .join(' '),
  );
  protected readonly droppedNote = SECRET_DROPPED;
  protected readonly hint = computed(() => {
    if (this.firstSave()) {
      return $localize`:@@console.secret.hint-first:Required for the first save. It is not shown again after saving.`;
    }
    return this.status().configured
      ? $localize`:@@console.secret.hint-keep:Leave blank to keep the current one. The stored value is never shown.`
      : $localize`:@@console.secret.hint-optional:Optional. It is not shown again after saving.`;
  });

  constructor() {
    const theme = inject(ThemeService);
    effect(() => {
      theme.choice();
      theme.isDark();
      untracked(() => this.discard());
    });
    inject(Dialog)
      .afterOpened.pipe(takeUntilDestroyed())
      .subscribe((opened) => {
        // A select's option list opens as a CDK dialog with no role; it takes over nothing.
        if (opened.config.role !== null) this.discard();
      });
  }

  /** The typed value, emptied in the same step. */
  take(): string {
    const element = this.input()?.nativeElement;
    if (!element || element.value === '') return '';
    const { value } = element;
    element.value = '';
    this.typed.emit(false);
    return value;
  }

  protected discard(): void {
    if (this.take() !== '') this.discarded.emit();
  }
}
