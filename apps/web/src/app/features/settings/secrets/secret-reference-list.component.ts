import { LoadingPatternComponent } from '../../../shared/ui/states/loading-pattern.component';
import { DecimalPipe } from '@angular/common';
import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  computed,
  inject,
  input,
  output,
  signal,
} from '@angular/core';
import type { IngestTokenView } from '@evidgate/sdk';
import { HlmButton } from '@evidgate/ui/button';
import { HlmDialogImports } from '@evidgate/ui/dialog';
import { HlmCardImports } from '@evidgate/ui/card';
import { HlmInput } from '@evidgate/ui/input';
import { HlmLabel } from '@evidgate/ui/label';
import { HlmTableImports } from '@evidgate/ui/table';
import { ShellIconComponent } from '../../../shell/layout/shell-icon.component';
import { StatusPillComponent } from '../../../shared/ui/chips/status-pill.component';
import { DataTableValueComponent } from '../../../shared/ui/data-table/data-table-value.component';
import { RowActionComponent } from '../../../shared/ui/data-table/row-action.component';
import { DesktopMutationDirective } from '../../../shared/ui/narrow/desktop-mutation.directive';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow/narrow-mutation-policy';
import { EmptyPatternComponent } from '../../../shared/ui/states/empty-pattern.component';
import { rotationReminder } from './rotation-reminder';
import { ROTATION_CLOCK, RotationReminderChipComponent } from './rotation-reminder-chip.component';
import { RouterLink } from '@angular/router';
import { CopyValueButtonComponent } from '../../../shared/ui/values/copy-value-button.component';
import { SecretReferenceFactsComponent } from './secret-reference-facts.component';
import { SECRETS_COPY, secretStatusLabel, secretStatusTone } from './secrets.copy';
import {
  SettingsFilterChipsComponent,
  type SettingsFilterChip,
} from '../settings-filter-chips.component';
import {
  SettingsPageCountsComponent,
  type SettingsPageCount,
} from '../settings-page-counts.component';
import { RECORD_VIEW_COPY, recordView } from '../record-view/record-view';

const SECRET_FILTERS = ['all', 'active', 'soon', 'rotated', 'revoked', 'expired'] as const;
type SecretFilter = (typeof SECRET_FILTERS)[number];

@Component({
  selector: 'app-secret-reference-list',
  imports: [
    LoadingPatternComponent,
    StatusPillComponent,
    RotationReminderChipComponent,
    HlmButton,
    RowActionComponent,
    HlmDialogImports,
    HlmCardImports,
    HlmTableImports,
    CopyValueButtonComponent,
    RouterLink,
    SettingsFilterChipsComponent,
    SettingsPageCountsComponent,
    HlmInput,
    HlmLabel,
    ShellIconComponent,
    DecimalPipe,
    DataTableValueComponent,
    DesktopMutationDirective,
    SecretReferenceFactsComponent,
    EmptyPatternComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0 [&_code]:font-mono' },
  templateUrl: './secret-reference-list.component.html',
})
export class SecretReferenceListComponent {
  private readonly element = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly viewport = inject(NarrowMutationPolicy);
  private readonly clock = inject(ROTATION_CLOCK);

  readonly fetching = input(false);
  readonly rows = input.required<readonly IngestTokenView[]>();
  readonly canWrite = input(false);
  readonly busy = input(false);
  readonly blocked = input(false);
  readonly busyId = input<string | null>(null);
  readonly scope = input<string | null>(null);
  readonly settled = input(true);
  readonly fallbackHeading = input<HTMLElement | null>(null);
  /** The organization whose audit log the view may link to; `null` without `audit:read`. */
  readonly auditOrgId = input<string | null>(null);
  readonly rotate = output<{ reference: IngestTokenView; opener: HTMLElement }>();
  readonly filterChange = output<void>();
  readonly viewingChange = output<boolean>();
  protected readonly recordView = recordView<IngestTokenView>({
    kind: 'secret',
    rows: this.rows,
    idOf: (row) => row.id,
    settled: this.settled,
    scope: this.scope,
    root: () => this.element.nativeElement,
    fallback: () => this.fallbackHeading(),
  });
  protected readonly recordCopy = RECORD_VIEW_COPY;
  protected readonly copy = SECRETS_COPY;
  protected readonly statusLabel = secretStatusLabel;
  protected readonly statusTone = secretStatusTone;
  protected readonly query = signal('');
  protected readonly state = signal<SecretFilter>('all');
  protected readonly searchMatches = computed(() => {
    const query = this.query().trim().toLocaleLowerCase();
    return query
      ? this.rows().filter((row) => `${row.name} ${row.prefix}`.toLocaleLowerCase().includes(query))
      : this.rows();
  });
  private matches(row: IngestTokenView, filter: SecretFilter, now: Date): boolean {
    if (filter === 'all') return true;
    if (filter === 'soon') return rotationReminder(row, now) === 'expires-soon';
    return row.status === filter;
  }
  protected readonly chips = computed<SettingsFilterChip<SecretFilter>[]>(() => {
    const rows = this.searchMatches();
    const now = this.clock();
    return SECRET_FILTERS.map((key) => ({
      key,
      label:
        key === 'all'
          ? this.copy.allStates
          : key === 'soon'
            ? this.copy.expiresSoon
            : secretStatusLabel(key),
      count: rows.filter((row) => this.matches(row, key, now)).length,
    }));
  });
  protected readonly pageCounts = computed<SettingsPageCount[]>(() => {
    const rows = this.rows();
    const now = this.clock();
    let active = 0;
    let soon = 0;
    let expired = 0;
    for (const row of rows) {
      const reminder = rotationReminder(row, now);
      if (row.status === 'active') active++;
      if (reminder === 'expires-soon') soon++;
      if (row.status === 'expired' || reminder === 'expired') expired++;
    }
    return [
      {
        icon: 'folder',
        label: this.copy.references,
        hint: this.copy.pageSummary,
        value: rows.length,
      },
      {
        icon: 'tree',
        label: secretStatusLabel('active'),
        hint: this.copy.activeHint,
        value: active,
      },
      { icon: 'audit', label: this.copy.expiresSoon, hint: this.copy.soonHint, value: soon },
      { icon: 'inbox', label: this.copy.expired, hint: this.copy.expiredHint, value: expired },
    ];
  });
  protected readonly filtered = computed(() => {
    const state = this.state();
    const now = this.clock();
    return this.searchMatches().filter((row) => this.matches(row, state, now));
  });
  protected readonly narrowed = computed(
    () => this.state() !== 'all' || this.query().trim() !== '',
  );
  protected readonly unavailable = computed(() => this.busy() || this.blocked());
  protected search(event: Event): void {
    if (event.target instanceof HTMLInputElement) {
      this.query.set(event.target.value);
      this.filterChange.emit();
    }
  }
  protected selectState(state: SecretFilter): void {
    this.state.set(state);
    this.filterChange.emit();
  }
  protected clearFilters(): void {
    this.query.set('');
    this.state.set('all');
    this.filterChange.emit();
  }
  protected openView(reference: IngestTokenView): void {
    this.recordView.open(reference.id);
    this.viewingChange.emit(true);
  }
  protected closeView(): void {
    this.recordView.close();
    this.viewingChange.emit(false);
  }
  protected inspectLabel(name: string): string {
    return $localize`:@@settings.secrets.inspect-named:Inspect reference ${name}:name:`;
  }
  protected rotateLabel(name: string): string {
    return $localize`:@@settings.secrets.rotate-named:Rotate credential ${name}:name:`;
  }
  protected requestRotate(reference: IngestTokenView, event: Event): void {
    if (this.mayRotate(reference) && event.currentTarget instanceof HTMLElement)
      this.rotate.emit({ reference, opener: event.currentTarget });
  }

  /** Closes the view; the confirmation returns focus to the row's Rotate button. */
  protected rotateFromView(reference: IngestTokenView): void {
    const opener = this.element.nativeElement.querySelector<HTMLElement>(
      `[data-rotate][data-reference-id="${CSS.escape(reference.id)}"]`,
    );
    if (!opener || !this.mayRotate(reference)) return;
    this.recordView.dismiss();
    this.viewingChange.emit(false);
    this.rotate.emit({ reference, opener });
  }

  private mayRotate(reference: IngestTokenView): boolean {
    return (
      this.viewport.allowsMutation() &&
      this.canWrite() &&
      !this.unavailable() &&
      reference.status === 'active'
    );
  }
}
