import { ChangeDetectionStrategy, Component, computed, input, output } from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import { HlmIcon } from '@evidgate/ui/icon';
import { HlmLabel } from '@evidgate/ui/label';
import { HlmSelectImports } from '@evidgate/ui/select';

import { escapeFormatChars } from '../../../shared/ui/values/ref-name-display';
import type {
  ScriptListFilters,
  ScriptRevisionFilter,
  ScriptStateFilter,
} from '../data/script-model';
import { SCRIPT_FILTER_COPY } from '../view/script-copy';
import { REVISION_BADGES, STATE_BADGES } from '../view/script-labels';

const ANY = 'any';
const STATE_VALUES: readonly ScriptStateFilter[] = ['draft', 'active', 'flaky', 'retired'];
const REVISION_VALUES: readonly ScriptRevisionFilter[] = ['none', 'approved'];

/** The list's served filters. Choosing one is applied at once; the URL is the owner of the values. */
@Component({
  selector: 'app-script-filters',
  imports: [HlmButton, HlmIcon, HlmLabel, HlmSelectImports],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: {
    class: 'flex min-w-0 flex-wrap items-end gap-(--eg-space-4)',
    role: 'group',
    '[attr.aria-label]': 'copy.label',
  },
  template: `
    <div class="grid min-w-0 flex-[1_1_12rem] gap-(--eg-space-1) md:max-w-60">
      <label hlmLabel for="script-filter-state">{{ copy.state }}</label>
      <hlm-select
        [value]="filters().state ?? any"
        [itemToString]="stateLabel"
        (valueChange)="chooseState($event)"
      >
        <hlm-select-trigger
          class="w-full min-w-0 max-md:min-h-(--eg-control-touch)"
          [buttonId]="'script-filter-state'"
        >
          <hlm-select-value />
        </hlm-select-trigger>
        <hlm-select-content *hlmSelectPortal [aria-label]="copy.state">
          <hlm-select-item [value]="any">{{ copy.allStates }}</hlm-select-item>
          @for (value of states; track value) {
            <hlm-select-item [value]="value">{{ stateLabel(value) }}</hlm-select-item>
          }
        </hlm-select-content>
      </hlm-select>
    </div>
    <div class="grid min-w-0 flex-[1_1_12rem] gap-(--eg-space-1) md:max-w-60">
      <label hlmLabel for="script-filter-revision">{{ copy.revision }}</label>
      <hlm-select
        [value]="filters().revisionState ?? any"
        [itemToString]="revisionLabel"
        (valueChange)="chooseRevision($event)"
      >
        <hlm-select-trigger
          class="w-full min-w-0 max-md:min-h-(--eg-control-touch)"
          [buttonId]="'script-filter-revision'"
        >
          <hlm-select-value />
        </hlm-select-trigger>
        <hlm-select-content *hlmSelectPortal [aria-label]="copy.revision">
          <hlm-select-item [value]="any">{{ copy.allRevisions }}</hlm-select-item>
          @for (value of revisions; track value) {
            <hlm-select-item [value]="value">{{ revisionLabel(value) }}</hlm-select-item>
          }
        </hlm-select-content>
      </hlm-select>
    </div>
    @if (filters().caseId) {
      <button
        hlmBtn
        type="button"
        data-case-chip
        [variant]="'outline'"
        class="h-auto min-h-(--eg-control-md) max-w-full gap-(--eg-space-2) whitespace-normal max-md:min-h-(--eg-control-touch)"
        [attr.aria-label]="removeCaseLabel()"
        (click)="patch.emit({ caseId: null })"
      >
        <span class="min-w-0">
          {{ copy.oneCase }}
          @if (caseCode()) {
            : <bdi>{{ safeCaseCode() }}</bdi>
          }
        </span>
        <hlm-icon name="lucideOctagonX" />
      </button>
    }
    @if (filtered()) {
      <button
        hlmBtn
        type="button"
        data-filter-reset
        [variant]="'ghost'"
        class="max-md:min-h-(--eg-control-touch)"
        (click)="patch.emit(cleared)"
      >
        {{ copy.reset }}
      </button>
    }
  `,
})
export class ScriptFiltersComponent {
  readonly filters = input.required<ScriptListFilters>();
  /** The code of the filtered case, when a row on screen names it. */
  readonly caseCode = input<string | null>(null);
  readonly patch = output<Partial<ScriptListFilters>>();

  protected readonly copy = SCRIPT_FILTER_COPY;
  protected readonly any = ANY;
  protected readonly states = STATE_VALUES;
  protected readonly revisions = REVISION_VALUES;
  protected readonly cleared: ScriptListFilters = {
    state: null,
    caseId: null,
    revisionState: null,
  };
  protected readonly filtered = computed(() => {
    const filters = this.filters();
    return filters.state !== null || filters.caseId !== null || filters.revisionState !== null;
  });
  protected readonly safeCaseCode = computed(() => escapeFormatChars(this.caseCode() ?? ''));
  protected readonly removeCaseLabel = computed(() =>
    [this.copy.removeCase, this.safeCaseCode()].filter(Boolean).join(' '),
  );

  protected readonly stateLabel = (value: unknown): string => {
    const state = STATE_VALUES.find((candidate) => candidate === value);
    return state ? STATE_BADGES[state].label : this.copy.allStates;
  };
  protected readonly revisionLabel = (value: unknown): string => {
    const revision = REVISION_VALUES.find((candidate) => candidate === value);
    return revision ? REVISION_BADGES[revision].label : this.copy.allRevisions;
  };

  protected chooseState(value: unknown): void {
    const state = STATE_VALUES.find((candidate) => candidate === value) ?? null;
    if (state !== this.filters().state) this.patch.emit({ state });
  }
  protected chooseRevision(value: unknown): void {
    const revisionState = REVISION_VALUES.find((candidate) => candidate === value) ?? null;
    if (revisionState !== this.filters().revisionState) this.patch.emit({ revisionState });
  }
}
