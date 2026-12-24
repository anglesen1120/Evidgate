import { ChangeDetectionStrategy, Component, input, output } from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import { NumberValueComponent } from '../../shared/ui/values/number-value.component';

export interface SettingsFilterChip<K extends string = string> {
  readonly key: K;
  readonly label: string;
  readonly count: number;
}

/** Single-choice status chips of a settings list; they wrap instead of scrolling sideways. */
@Component({
  selector: 'app-settings-filter-chips',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [HlmButton, NumberValueComponent],
  host: { class: 'block min-w-0 max-w-full' },
  template: `
    <div
      role="group"
      [attr.aria-label]="label()"
      class="flex min-w-0 max-w-full flex-wrap gap-(--eg-space-1) rounded-md bg-muted p-(--eg-space-2)"
    >
      @for (chip of chips(); track chip.key) {
        <button
          hlmBtn
          [variant]="'ghost'"
          [size]="'sm'"
          type="button"
          class="gap-(--eg-space-2) aria-pressed:bg-card aria-pressed:text-(--eg-accent) pointer-coarse:min-h-(--eg-control-touch) focus-visible:-outline-offset-2"
          [attr.aria-pressed]="selected() === chip.key"
          [attr.data-filter-chip]="chip.key"
          (click)="picked.emit(chip.key)"
        >
          {{ chip.label }}
          <span class="tabular-nums text-muted-foreground"
            ><app-number-value [value]="chip.count"
          /></span>
        </button>
      }
    </div>
  `,
})
export class SettingsFilterChipsComponent<K extends string = string> {
  readonly label = input.required<string>();
  readonly chips = input.required<readonly SettingsFilterChip<K>[]>();
  readonly selected = input.required<K>();
  readonly picked = output<K>();
}
