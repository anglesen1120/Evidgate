import { DecimalPipe } from '@angular/common';
import { ChangeDetectionStrategy, Component, computed, input, output } from '@angular/core';
import type { MembershipView } from '@evidgate/sdk';
import { HlmInput } from '@evidgate/ui/input';
import { HlmLabel } from '@evidgate/ui/label';
import {
  SettingsFilterChipsComponent,
  type SettingsFilterChip,
} from '../settings-filter-chips.component';
import { MEMBERS_COPY } from './members.copy';

export type MemberFilter = 'all' | 'active' | 'pending';

/** Loaded rows whose invited email contains the query, ignoring case. */
export function searchMembers(
  members: readonly MembershipView[],
  query: string,
): readonly MembershipView[] {
  const needle = query.trim().toLowerCase();
  if (!needle) return members;
  return members.filter((member) => member.invited_email.toLowerCase().includes(needle));
}

export function filterMembers(
  members: readonly MembershipView[],
  filter: MemberFilter,
): readonly MembershipView[] {
  return filter === 'all' ? members : members.filter((member) => member.status === filter);
}

/** Status chips and search over the members loaded on this page; the note says so. */
@Component({
  selector: 'app-member-filters',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [DecimalPipe, HlmInput, HlmLabel, SettingsFilterChipsComponent],
  host: { class: 'block min-w-0 border-b border-border p-(--eg-space-5) md:px-(--eg-space-6)' },
  template: `
    <div class="flex min-w-0 flex-wrap items-end justify-between gap-(--eg-space-4)">
      <app-settings-filter-chips
        [label]="copy.status"
        [chips]="chips()"
        [selected]="selected()"
        (picked)="selectedChange.emit($event)"
      />
      <div class="grid w-full min-w-0 gap-(--eg-space-2) sm:w-64">
        <label hlmLabel for="member-search" i18n="@@settings.members.search">Find a member</label>
        <input
          hlmInput
          id="member-search"
          type="search"
          autocomplete="off"
          maxlength="320"
          class="box-border w-full min-w-0"
          [aria-describedby]="'member-filter-scope'"
          [value]="query()"
          (input)="search($event)"
        />
      </div>
    </div>
    <p
      id="member-filter-scope"
      class="m-0 mt-(--eg-space-3) text-xs text-muted-foreground"
      data-members-filter-scope
    >
      @if (morePages()) {
        <span i18n="@@settings.members.filter-scope-page"
          >Search and filters cover only the members loaded on this page. Other pages have more
          members.</span
        >
      } @else {
        <span i18n="@@settings.members.filter-scope-all"
          >Search and filters cover the {{ members().length | number }} loaded members.</span
        >
      }
    </p>
  `,
})
export class MemberFiltersComponent {
  readonly members = input.required<readonly MembershipView[]>();
  readonly query = input.required<string>();
  readonly selected = input.required<MemberFilter>();
  readonly morePages = input(false);
  readonly queryChange = output<string>();
  readonly selectedChange = output<MemberFilter>();
  protected readonly copy = MEMBERS_COPY;
  protected readonly chips = computed<readonly SettingsFilterChip<MemberFilter>[]>(() => {
    const found = searchMembers(this.members(), this.query());
    return [
      { key: 'all', label: $localize`:@@settings.members.filter-all:All`, count: found.length },
      { key: 'active', label: MEMBERS_COPY.active, count: filterMembers(found, 'active').length },
      {
        key: 'pending',
        label: MEMBERS_COPY.pending,
        count: filterMembers(found, 'pending').length,
      },
    ];
  });
  protected search(event: Event): void {
    if (event.target instanceof HTMLInputElement) this.queryChange.emit(event.target.value);
  }
}
