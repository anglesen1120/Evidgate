import { Location } from '@angular/common';
import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  effect,
  ElementRef,
  inject,
  Injector,
  signal,
  type TemplateRef,
  untracked,
  viewChild,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink, type ParamMap } from '@angular/router';
import { HlmButton } from '@evidgate/ui/button';
import { combineLatest, map } from 'rxjs';

import { StatusPillComponent } from '../../../shared/ui/chips';
import {
  DataTableComponent,
  DataTablePagerComponent,
  type DataTableCellContext,
  type DataTableColumn,
} from '../../../shared/ui/data-table';
import { RowActionComponent } from '../../../shared/ui/data-table/row-action.component';
import { PageHeaderImports } from '../../../shared/ui/page-header';
import { EmptyPatternComponent, InlineFeedbackComponent } from '../../../shared/ui/states';
import { RequestStateComponent } from '../../../shared/ui/states/request-state.component';
import { retryReady } from '../../../shared/time/retry-ready';
import { escapeFormatChars } from '../../../shared/ui/values/ref-name-display';
import { ShellIconComponent } from '../../../shell/layout/shell-icon.component';
import { ScriptListStore } from '../data/script-list.store';
import {
  filtersFromParams,
  listPlaceOf,
  openScriptFromParams,
  sameFilters,
  SCRIPT_QUERY,
  scriptListHistoryState,
  type ScriptListFilters,
  type ScriptListItem,
} from '../data/script-model';
import { ScriptDialogComponent } from '../detail/script-dialog.component';
import { SCRIPT_LIST_COPY } from '../view/script-copy';
import { LINT_BADGES, REVISION_BADGES, SIGNAL_BADGES, STATE_BADGES } from '../view/script-labels';
import { ScriptFiltersComponent } from './script-filters.component';
import { ScriptGenerationPanelComponent } from './script-generation-panel.component';
import { ScriptTestabilityComponent } from './script-testability.component';

type Cell = TemplateRef<DataTableCellContext<ScriptListItem>>;

interface PageAddress {
  readonly orgId: string;
  readonly projectId: string;
  readonly filters: ScriptListFilters;
  readonly scriptId: string | null;
}

/** Route parameters belong to the shell's ancestors of this lazy leaf; the nearest value wins. */
function nearest(params: readonly ParamMap[], name: string): string {
  return (
    [...params]
      .reverse()
      .map((param) => param.get(name))
      .find(Boolean) ?? ''
  );
}

/**
 * The generated scripts of a project. The URL owns the filters and the open script, so reload, Back
 * and Forward restore them; the pager's place travels with the history entry.
 */
@Component({
  selector: 'app-script-list-page',
  imports: [
    RouterLink,
    HlmButton,
    PageHeaderImports,
    ShellIconComponent,
    StatusPillComponent,
    DataTableComponent,
    DataTablePagerComponent,
    RowActionComponent,
    EmptyPatternComponent,
    InlineFeedbackComponent,
    RequestStateComponent,
    ScriptFiltersComponent,
    ScriptTestabilityComponent,
    ScriptGenerationPanelComponent,
    ScriptDialogComponent,
  ],
  providers: [ScriptListStore],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: {
    class: 'grid min-w-0 grid-cols-[minmax(0,1fr)] gap-(--eg-space-6) wrap-anywhere',
    '[attr.data-list-status]': 'store.status()',
  },
  templateUrl: './script-list.page.html',
})
export class ScriptListPage {
  protected readonly store = inject(ScriptListStore);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly location = inject(Location);
  private readonly injector = inject(Injector);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);

  protected readonly copy = SCRIPT_LIST_COPY;
  protected readonly escape = escapeFormatChars;
  protected readonly openState = { scriptOpened: true };

  private readonly address = signal<PageAddress | null>(null);
  private returnKey: string | null = null;
  protected readonly orgId = computed(() => this.address()?.orgId ?? '');
  protected readonly projectId = computed(() => this.address()?.projectId ?? '');
  protected readonly scriptId = computed(() => this.address()?.scriptId ?? null);
  protected readonly status = computed(() => {
    const status = this.store.status();
    return status === 'idle' ? 'loading' : status;
  });
  protected readonly forbidden = computed(() => this.store.loadError()?.kind === 'forbidden');
  private readonly failure = computed(() => this.store.pagingError() ?? this.store.loadError());
  protected readonly retryReady = retryReady(this.failure);
  protected readonly caseCode = computed(() => {
    const caseId = this.store.filters().caseId;
    const row = this.store.rows().find((item) => item.manual_case.id === caseId);
    return row?.manual_case.code ?? null;
  });
  protected readonly rowId = (row: ScriptListItem) => row.script_id;

  private readonly scriptCell = viewChild.required<Cell>('scriptCell');
  private readonly caseCell = viewChild.required<Cell>('caseCell');
  private readonly stateCell = viewChild.required<Cell>('stateCell');
  private readonly revisionCell = viewChild.required<Cell>('revisionCell');
  private readonly stabilityCell = viewChild.required<Cell>('stabilityCell');
  private readonly actionCell = viewChild.required<Cell>('actionCell');
  protected readonly columns = computed<readonly DataTableColumn<ScriptListItem>[]>(() => [
    {
      id: 'script',
      header: this.copy.script,
      role: 'identity',
      priority: 'primary',
      width: { min: '20ch' },
      cell: (row) => row.script_id,
      cellTemplate: this.scriptCell(),
    },
    {
      id: 'case',
      header: this.copy.manualCase,
      role: 'text',
      priority: 'primary',
      width: { min: '16ch' },
      cell: (row) => `${row.manual_case.code} · v${row.manual_case.version_no}`,
      cellTemplate: this.caseCell(),
    },
    {
      id: 'state',
      header: this.copy.status,
      role: 'status',
      priority: 'primary',
      width: { min: 'calc(10ch + var(--eg-space-4) * 2)', preferred: 'max-content' },
      cell: (row) => STATE_BADGES[row.state].label,
      cellTemplate: this.stateCell(),
    },
    {
      id: 'revision',
      header: this.copy.revision,
      role: 'status',
      priority: 'primary',
      width: { min: 'calc(14ch + var(--eg-space-4) * 2)', preferred: 'max-content' },
      cell: (row) => REVISION_BADGES[row.revision_state].label,
      cellTemplate: this.revisionCell(),
    },
    {
      id: 'stability',
      header: this.copy.stability,
      role: 'status',
      priority: 'primary',
      width: { min: 'calc(14ch + var(--eg-space-4) * 2)', preferred: 'max-content' },
      cell: (row) => SIGNAL_BADGES[row.stability.signal].label,
      cellTemplate: this.stabilityCell(),
    },
    {
      id: 'actions',
      header: this.copy.actions,
      role: 'actions',
      priority: 'primary',
      cell: () => '',
      cellTemplate: this.actionCell(),
    },
  ]);

  constructor() {
    combineLatest([
      combineLatest(this.route.pathFromRoot.map((route) => route.paramMap)),
      this.route.queryParamMap,
    ])
      .pipe(
        map(([params, query]) => ({
          orgId: nearest(params, 'orgId'),
          projectId: nearest(params, 'projectId'),
          filters: filtersFromParams(query),
          scriptId: openScriptFromParams(query),
        })),
        takeUntilDestroyed(),
      )
      .subscribe((address) => this.follow(address));
    effect(() => {
      this.store.status();
      this.store.page();
      this.store.pageSize();
      this.store.cursors();
      untracked(() => this.keepPlace());
    });
    inject(DestroyRef).onDestroy(() => this.store.dispose());
  }

  protected applyFilters(patch: Partial<ScriptListFilters>): void {
    const next = { ...this.store.filters(), ...patch };
    void this.router.navigate([], {
      relativeTo: this.route,
      queryParams: {
        [SCRIPT_QUERY.state]: next.state,
        [SCRIPT_QUERY.caseId]: next.caseId,
        [SCRIPT_QUERY.revision]: next.revisionState,
        [SCRIPT_QUERY.script]: null,
      },
      queryParamsHandling: 'merge',
    });
    // A control that removes itself hands focus to the one that now states the filter.
    if ('caseId' in patch) {
      this.focusLater(patch.caseId ? '[data-case-chip]' : '#script-filter-state');
    }
  }

  protected remember(from: 'link' | 'view', scriptId: string): void {
    this.returnKey = `${from}:${scriptId}`;
  }

  protected view(scriptId: string): void {
    this.remember('view', scriptId);
    void this.router.navigate([], {
      relativeTo: this.route,
      queryParams: { [SCRIPT_QUERY.script]: scriptId },
      queryParamsHandling: 'merge',
      state: this.openState,
    });
  }

  /** Cell templates receive an untyped row; this is where it meets the served codes. */
  protected badges(row: ScriptListItem) {
    return {
      state: STATE_BADGES[row.state],
      revision: REVISION_BADGES[row.revision_state],
      signal: SIGNAL_BADGES[row.stability.signal],
      lint: LINT_BADGES[row.lint_state],
    };
  }

  protected caseLabel(row: ScriptListItem): string {
    return `${escapeFormatChars(row.manual_case.code)} · v${row.manual_case.version_no}`;
  }

  protected viewLabel(row: ScriptListItem): string {
    const code = `${escapeFormatChars(row.manual_case.code)} (${row.script_id.slice(-8)})`;
    return $localize`:@@scripts.list.view:View script for ${code}:code:`;
  }

  /** An entry this page pushed is popped; a deep link has no list entry behind it. */
  protected closeScript(): void {
    if (this.scriptId() === null) return;
    if ((history.state as { scriptOpened?: boolean } | null)?.scriptOpened) {
      this.location.back();
      return;
    }
    void this.router.navigate([], {
      relativeTo: this.route,
      queryParams: { [SCRIPT_QUERY.script]: null },
      queryParamsHandling: 'merge',
      replaceUrl: true,
    });
  }

  private follow(next: PageAddress): void {
    const previous = this.address();
    this.address.set(next);
    if (next.projectId === '') return;
    const sameList =
      previous !== null &&
      previous.projectId === next.projectId &&
      sameFilters(previous.filters, next.filters);
    if (!sameList) {
      const place = listPlaceOf(history.state, next.projectId, next.filters);
      void this.store.open(next.projectId, next.filters, place);
    }
    this.keepPlace();
    if (previous?.scriptId && next.scriptId === null) this.returnFocus(previous.scriptId);
  }

  private keepPlace(): void {
    const place = this.store.place();
    if (place === null || this.store.status() !== 'ready') return;
    const state = scriptListHistoryState(place.projectId, this.store.filters(), place);
    history.replaceState({ ...history.state, ...state }, '');
  }

  private returnFocus(scriptId: string): void {
    const key = this.returnKey ?? `link:${scriptId}`;
    this.returnKey = null;
    this.focusLater(`[data-script-return="${CSS.escape(key)}"]`, 'h1');
  }

  private focusLater(selector: string, fallback?: string): void {
    afterNextRender(
      () =>
        setTimeout(() => {
          const root = this.host.nativeElement;
          const target =
            root.querySelector<HTMLElement>(selector) ??
            (fallback ? root.querySelector<HTMLElement>(fallback) : null);
          if (target && !target.hasAttribute('tabindex') && target.tagName === 'H1') {
            target.setAttribute('tabindex', '-1');
          }
          target?.focus();
        }),
      { injector: this.injector },
    );
  }
}
