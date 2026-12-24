import { ChangeDetectionStrategy, Component, input, output } from '@angular/core';
import { HlmCheckbox } from '@evidgate/ui/checkbox';
import { MANUAL_RUN_STATUS_LABELS } from './manual-runs.copy';
import { RUN_CASE_COPY, RUN_KEYS_COPY } from './manual-run.copy';
import { KEY_LABELS } from './manual-run-shortcuts';

interface KeyRow {
  readonly key: string;
  readonly action: string;
}

const KEY_ROWS: readonly KeyRow[] = [
  { key: KEY_LABELS.passed, action: MANUAL_RUN_STATUS_LABELS.passed },
  { key: KEY_LABELS.failed, action: MANUAL_RUN_STATUS_LABELS.failed },
  { key: KEY_LABELS.blocked, action: MANUAL_RUN_STATUS_LABELS.blocked },
  { key: KEY_LABELS.skipped, action: MANUAL_RUN_STATUS_LABELS.skipped },
  { key: KEY_LABELS.next, action: RUN_CASE_COPY.next },
  { key: KEY_LABELS.previous, action: RUN_CASE_COPY.previous },
  { key: KEY_LABELS.nextOpen, action: RUN_CASE_COPY.nextOpen },
  { key: KEY_LABELS.note, action: RUN_KEYS_COPY.note },
  { key: KEY_LABELS.attach, action: RUN_KEYS_COPY.attach },
];

/** The list of single keys and the switch that turns them all off (WCAG 2.1.4). */
@Component({
  selector: 'app-manual-run-shortcut-help',
  imports: [HlmCheckbox],
  template: `
    <details class="min-w-0 text-sm">
      <summary class="flex min-h-(--eg-control-touch) cursor-pointer items-center font-medium">
        {{ copy.label }}
      </summary>
      <div class="grid gap-(--eg-space-3) pt-(--eg-space-2)">
        <label
          class="flex min-h-(--eg-control-touch) items-center gap-(--eg-space-2)"
          for="manual-run-keys"
        >
          <hlm-checkbox
            [inputId]="'manual-run-keys'"
            aria-labelledby="manual-run-keys-label"
            [checked]="enabled()"
            (checkedChange)="enabledChange.emit($event === true)"
          />
          <span id="manual-run-keys-label">{{ copy.toggle }}</span>
        </label>
        @if (enabled()) {
          <dl
            class="m-0 grid grid-cols-[auto_minmax(0,1fr)] gap-x-(--eg-space-3) gap-y-(--eg-space-1)"
          >
            @for (row of rows; track row.key) {
              <dt>
                <kbd
                  class="rounded-(--eg-radius-sm) border border-border px-(--eg-space-1) font-mono text-xs"
                  >{{ row.key }}</kbd
                >
              </dt>
              <dd class="m-0">{{ row.action }}</dd>
            }
          </dl>
          <p class="m-0 text-muted-foreground">{{ copy.heading }}</p>
        }
      </div>
    </details>
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
})
export class ManualRunShortcutHelpComponent {
  readonly enabled = input.required<boolean>();
  readonly enabledChange = output<boolean>();

  protected readonly copy = RUN_KEYS_COPY;
  protected readonly rows = KEY_ROWS;
}
