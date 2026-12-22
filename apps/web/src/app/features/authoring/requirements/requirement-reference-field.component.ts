import {
  ChangeDetectionStrategy,
  Component,
  computed,
  input,
  linkedSignal,
  output,
} from '@angular/core';
import { HlmInput } from '@evidgate/ui/input';
import { HlmLabel } from '@evidgate/ui/label';
import { HlmSelectImports } from '@evidgate/ui/select';
import { FieldFeedbackComponent } from '../../../shared/forms/field-feedback.component';
import type { FieldFeedback } from '../../../shared/forms/form-feedback';
import { FieldHintComponent } from '../../../shared/ui/forms/field-hint.component';
import type { ReferenceChoice } from './requirement-editor-choices';
import { REQUIREMENTS_EDITOR_COPY as copy } from './requirements-editor.copy';

const NONE = 'none';
const OTHER = 'other';

/** Picks a related record from the known ones, or takes the ID of one that is not listed. */
@Component({
  selector: 'app-requirement-reference-field',
  imports: [HlmInput, HlmLabel, HlmSelectImports, FieldFeedbackComponent, FieldHintComponent],
  template: `
    @if (choices().length > 0) {
      <label hlmLabel [for]="selectId()">{{ label() }}</label>
      <hlm-select
        [value]="selected()"
        [itemToString]="itemLabel"
        [disabled]="readonly()"
        (valueChange)="choose($event)"
      >
        <hlm-select-trigger
          class="w-full max-lg:min-h-(--eg-control-touch) pointer-coarse:min-h-(--eg-control-touch)"
          [buttonId]="selectId()"
          [aria-describedby]="showInput() ? null : field().describedBy()"
          [aria-invalid]="!showInput() && field().invalid()"
        >
          <hlm-select-value />
        </hlm-select-trigger>
        <!-- The listbox scrolls, not the popup: focus stays on the trigger, which controls it. -->
        <hlm-select-content
          *hlmSelectPortal
          class="overflow-y-hidden [&>[role=listbox]]:min-h-0 [&>[role=listbox]]:overflow-y-auto"
          [aria-label]="label()"
        >
          <hlm-select-item [value]="none">{{ copy.choiceNone }}</hlm-select-item>
          @for (choice of choices(); track choice.id) {
            <hlm-select-item [value]="choice.id">{{ choice.label }}</hlm-select-item>
          }
          <hlm-select-item [value]="other">{{ copy.choiceOther }}</hlm-select-item>
        </hlm-select-content>
      </hlm-select>
    }
    @if (showInput()) {
      <app-field-hint
        class="max-lg:[&_button]:size-(--eg-control-touch)"
        [label]="idLabel()"
        [text]="hint()"
        [descriptionId]="field().hintId"
      >
        <label hlmLabel [for]="field().id">{{ idLabel() }}</label>
      </app-field-hint>
      <input
        hlmInput
        type="text"
        class="max-lg:min-h-(--eg-control-touch) pointer-coarse:min-h-(--eg-control-touch)"
        [id]="field().id"
        [value]="value()"
        [readOnly]="readonly()"
        [attr.aria-invalid]="field().ariaInvalid()"
        [forceInvalid]="field().invalid()"
        [aria-describedby]="inputDescribedBy()"
        (input)="type($event)"
        (blur)="field().blur()"
      />
    }
    <app-field-feedback [field]="field()" />
  `,
  host: { class: 'grid min-w-0 gap-(--eg-space-2)' },
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class RequirementReferenceFieldComponent {
  readonly field = input.required<FieldFeedback>();
  readonly label = input.required<string>();
  readonly idLabel = input.required<string>();
  readonly hint = input.required<string>();
  readonly choices = input.required<readonly ReferenceChoice[]>();
  readonly value = input.required<string>();
  readonly readonly = input(false);
  /** Changes when another record is opened, which drops the request to type an ID. */
  readonly resetKey = input<string | null>(null);
  readonly valueChange = output<string>();

  protected readonly copy = copy;
  protected readonly none = NONE;
  protected readonly other = OTHER;
  private readonly typing = linkedSignal({ source: this.resetKey, computation: () => false });
  // A value outside the loaded choices can only be read, and corrected, as an ID.
  protected readonly showInput = computed(
    () =>
      this.choices().length === 0 ||
      this.typing() ||
      (this.value() !== '' && !this.choices().some((choice) => choice.id === this.value())),
  );
  protected readonly selected = computed(() => (this.showInput() ? OTHER : this.value() || NONE));
  // The hint is only on the page together with the ID box.
  protected readonly inputDescribedBy = computed(() =>
    [this.field().hintId, this.field().describedBy()].filter(Boolean).join(' '),
  );
  protected readonly selectId = computed(() =>
    this.showInput() ? `${this.field().id}-choice` : this.field().id,
  );
  protected readonly itemLabel = (value: string): string => {
    if (value === NONE) return copy.choiceNone;
    if (value === OTHER) return copy.choiceOther;
    return this.choices().find((choice) => choice.id === value)?.label ?? value;
  };

  protected choose(value: unknown): void {
    if (typeof value !== 'string' || value === this.selected()) return;
    this.typing.set(value === OTHER);
    if (value !== OTHER) this.valueChange.emit(value === NONE ? '' : value);
  }

  protected type(event: Event): void {
    // Keeps the box open when a pasted ID turns out to be one of the choices.
    this.typing.set(true);
    this.valueChange.emit((event.target as HTMLInputElement).value.trim());
  }
}
