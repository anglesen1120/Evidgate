import {
  ChangeDetectionStrategy,
  Component,
  computed,
  input,
  type TemplateRef,
  viewChild,
} from '@angular/core';

import { StatusPillComponent } from '../../../shared/ui/chips';
import {
  DataTableComponent,
  type DataTableCellContext,
  type DataTableColumn,
} from '../../../shared/ui/data-table';
import { escapeInvisibleChars } from '../../../shared/ui/values/ref-name-display';
import type { ScriptDetail } from '../data/script-model';
import { SCRIPT_DIALOG_COPY } from '../view/script-copy';
import {
  BINDING_BADGES,
  LINT_BADGES,
  LOCATOR_STRATEGIES,
  STEP_REASONS,
  STEP_SOURCES,
} from '../view/script-labels';

type Step = ScriptDetail['steps'][number];
type Cell = TemplateRef<DataTableCellContext<Step>>;

/** How each step was bound to the page, the script's lint result and what both add up to. */
@Component({
  selector: 'app-script-steps',
  imports: [StatusPillComponent, DataTableComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'grid min-w-0 gap-(--eg-space-3)', 'data-steps': '' },
  template: `
    <h3 class="m-0 text-base font-semibold">{{ copy.stepsHeading }}</h3>
    <p class="m-0 text-sm" data-script-testability>
      {{ copy.testability }}:
      <ng-container i18n="@@scripts.dialog.testability-counts"
        >{{ counts().bound }} bound, {{ counts().unbound }} unbound,
        {{ counts().notApplicable }} not applicable.</ng-container
      >
    </p>
    <p class="m-0 max-w-prose text-sm text-muted-foreground">{{ copy.stepsHelp }}</p>
    <div
      class="min-w-0 max-h-[50dvh] overflow-auto"
      role="region"
      tabindex="0"
      data-steps-scroll
      [attr.aria-label]="copy.stepsHeading"
    >
      <app-data-table
        class="[&_.caption]:sr-only"
        [rows]="steps()"
        [columns]="columns()"
        [rowId]="rowId"
        [caption]="copy.stepsHeading"
        [fitToContainer]="true"
      />
    </div>

    <h3 class="m-0 mt-(--eg-space-3) text-base font-semibold">{{ copy.lintHeading }}</h3>
    <p class="m-0 max-w-prose text-sm text-muted-foreground">{{ copy.lintPolicy }}</p>
    <div class="grid justify-items-start gap-(--eg-space-1)" data-lint>
      <app-status-pill [tone]="lintBadge().tone" [label]="lintBadge().label" />
      @if (lintState() === 'unavailable') {
        <p class="m-0 text-sm">{{ copy.lintMissing }}</p>
      }
    </div>

    <ng-template #bindingCell let-row>
      @let binding = wordsOf(row).binding;
      <app-status-pill [tone]="binding.tone" [label]="binding.label" />
    </ng-template>
    <ng-template #locatorCell let-row>
      <span class="grid min-w-0 gap-(--eg-space-1)">
        @if (row.locator; as locator) {
          <span>
            {{ wordsOf(row).strategy }}
            <code class="text-xs wrap-anywhere"
              ><bdi>{{ escape(locator.value, false) }}</bdi></code
            >
            @if (locator.name) {
              <code class="block text-xs wrap-anywhere"
                >{{ nameLabel }} <bdi>{{ escape(locator.name, false) }}</bdi></code
              >
            }
          </span>
        } @else {
          <span class="text-muted-foreground">{{ copy.notReported }}</span>
        }
        <span class="text-xs text-muted-foreground">{{ wordsOf(row).source }}</span>
      </span>
    </ng-template>
    <ng-template #checkCell let-row>
      @if (row.pre_action_check; as check) {
        <span class="grid text-xs">
          <span>{{ copy.exists }}: {{ check.exists ? copy.passedCheck : copy.failedCheck }}</span>
          <span>{{ copy.unique }}: {{ check.unique ? copy.passedCheck : copy.failedCheck }}</span>
          <span>{{ copy.visible }}: {{ check.visible ? copy.passedCheck : copy.failedCheck }}</span>
          <span>{{ copy.enabled }}: {{ check.enabled ? copy.passedCheck : copy.failedCheck }}</span>
        </span>
      } @else {
        <span class="text-muted-foreground">{{ copy.notReported }}</span>
      }
    </ng-template>
  `,
})
export class ScriptStepsComponent {
  readonly steps = input.required<readonly Step[]>();
  readonly lintState = input.required<'passed' | 'failed' | 'unavailable'>();

  protected readonly copy = SCRIPT_DIALOG_COPY;
  protected readonly nameLabel = SCRIPT_DIALOG_COPY.locatorName;
  protected readonly escape = escapeInvisibleChars;
  protected readonly lintBadge = computed(() => LINT_BADGES[this.lintState()]);
  protected readonly counts = computed(() => {
    const steps = this.steps();
    const count = (state: Step['binding_state']) =>
      steps.filter((step) => step.binding_state === state).length;
    return {
      bound: count('bound'),
      unbound: count('unbound'),
      notApplicable: count('not_applicable'),
    };
  });
  protected readonly rowId = (row: Step) => String(row.no);

  /** Cell templates receive an untyped row; this is where it meets the served codes. */
  protected wordsOf(row: Step) {
    return {
      binding: BINDING_BADGES[row.binding_state],
      strategy: row.locator ? LOCATOR_STRATEGIES[row.locator.strategy] : '',
      source: STEP_SOURCES[row.source],
    };
  }

  private readonly bindingCell = viewChild.required<Cell>('bindingCell');
  private readonly locatorCell = viewChild.required<Cell>('locatorCell');
  private readonly checkCell = viewChild.required<Cell>('checkCell');
  protected readonly columns = computed<readonly DataTableColumn<Step>[]>(() => [
    {
      id: 'step',
      header: this.copy.step,
      role: 'identity',
      priority: 'primary',
      width: { min: '6ch' },
      cell: (row) => String(row.no).padStart(2, '0'),
    },
    {
      id: 'binding',
      header: this.copy.binding,
      role: 'status',
      priority: 'primary',
      width: { min: 'calc(14ch + var(--eg-space-4) * 2)', preferred: 'max-content' },
      cell: (row) => BINDING_BADGES[row.binding_state].label,
      cellTemplate: this.bindingCell(),
    },
    {
      id: 'reason',
      header: this.copy.reason,
      role: 'text',
      priority: 'primary',
      width: { min: '16ch' },
      cell: (row) => (row.reason ? STEP_REASONS[row.reason] : this.copy.notReported),
    },
    {
      id: 'locator',
      header: this.copy.locator,
      role: 'text',
      priority: 'secondary',
      width: { min: '18ch' },
      cell: (row) => row.locator?.value ?? this.copy.notReported,
      cellTemplate: this.locatorCell(),
    },
    {
      id: 'check',
      header: this.copy.preCheck,
      role: 'text',
      priority: 'secondary',
      width: { min: '14ch' },
      cell: (row) => (row.pre_action_check ? this.copy.preCheck : this.copy.notReported),
      cellTemplate: this.checkCell(),
    },
  ]);
}
