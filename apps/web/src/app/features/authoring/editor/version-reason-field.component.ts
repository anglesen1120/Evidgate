import { ChangeDetectionStrategy, Component, computed, input, output } from '@angular/core';
import { HlmInput } from '@evidgate/ui/input';
import { HlmLabel } from '@evidgate/ui/label';
import { FieldFeedbackComponent } from '../../../shared/forms/field-feedback.component';
import type { FieldFeedback } from '../../../shared/forms/form-feedback';
import { FieldRequirementComponent } from '../../../shared/forms/form-requirement.component';
import { REASON_LIMIT, reasonLength } from '../authoring-reason';

/** The reason stored on the version a save or a restore appends. */
@Component({
  selector: 'app-version-reason-field',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [HlmInput, HlmLabel, FieldFeedbackComponent, FieldRequirementComponent],
  host: { class: 'grid min-w-0 content-start gap-(--eg-space-1)' },
  template: `
    <div class="flex min-w-0 flex-wrap items-baseline justify-between gap-x-(--eg-space-2)">
      <label hlmLabel [for]="field().id"
        >{{ field().label }}
        <app-field-requirement [required]="required()" />
      </label>
      <p
        class="eg-type-caption m-0 text-muted-foreground tabular-nums"
        [id]="field().id + '-count'"
        i18n="@@authoring.editor.character-count"
      >
        {{ length() }} / {{ limit }} characters
      </p>
    </div>
    <textarea
      hlmInput
      rows="2"
      class="h-auto resize-y"
      [id]="field().id"
      #control
      [value]="value()"
      (input)="valueChange.emit(control.value)"
      [readOnly]="readOnly()"
      [attr.aria-required]="required() || null"
      [forceInvalid]="field().invalid()"
      [attr.aria-invalid]="field().ariaInvalid()"
      [aria-describedby]="field().describedBy()"
      (blur)="field().blur()"
    ></textarea>
    <app-field-feedback [field]="field()" />
  `,
})
export class VersionReasonFieldComponent {
  readonly field = input.required<FieldFeedback>();
  readonly value = input.required<string>();
  readonly required = input(false);
  readonly readOnly = input(false);
  readonly valueChange = output<string>();
  protected readonly limit = REASON_LIMIT;
  protected readonly length = computed(() => reasonLength(this.value()));
}
