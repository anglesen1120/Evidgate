import {
  ChangeDetectionStrategy,
  Component,
  computed,
  inject,
  type TemplateRef,
  viewChild,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { HlmButton } from '@evidgate/ui/button';
import { combineLatest, distinctUntilChanged, filter, map } from 'rxjs';

import { AbsoluteTimeComponent } from '../../../shared/time/absolute-time.component';
import { StatusPillComponent } from '../../../shared/ui/chips';
import {
  DataTableComponent,
  DataTablePagerComponent,
  type DataTableCellContext,
  type DataTableColumn,
} from '../../../shared/ui/data-table';
import { PageHeaderImports } from '../../../shared/ui/page-header';
import { EmptyPatternComponent, InlineFeedbackComponent } from '../../../shared/ui/states';
import { RequestStateComponent } from '../../../shared/ui/states/request-state.component';
import { escapeFormatChars } from '../../../shared/ui/values/ref-name-display';
import { ShellIconComponent } from '../../../shell/layout/shell-icon.component';
import { listPlaceOf } from '../data/release-list-place';
import { RELEASE_LIST_PAGE_SIZES, ReleaseListStore } from '../data/release-list.store';
import type { ReleaseRow } from '../data/release-model';
import {
  clearReleaseReturnFocus,
  ReleaseReturnFocusDirective,
} from '../data/release-return-focus.directive';
import {
  ReleaseAggregateComponent,
  ReleaseCompletenessComponent,
} from '../release-view/release-aggregate.component';
import { RELEASE_COPY } from '../release-view/release-view-copy';
import { retryReady } from '../../../shared/time/retry-ready';
import { RELEASE_LIST_COPY } from './release-list-copy';

type Cell = TemplateRef<DataTableCellContext<ReleaseRow>>;

@Component({
  selector: 'app-release-list-page',
  imports: [
    RouterLink,
    HlmButton,
    PageHeaderImports,
    ShellIconComponent,
    AbsoluteTimeComponent,
    StatusPillComponent,
    DataTableComponent,
    DataTablePagerComponent,
    EmptyPatternComponent,
    InlineFeedbackComponent,
    RequestStateComponent,
    ReleaseAggregateComponent,
    ReleaseCompletenessComponent,
    ReleaseReturnFocusDirective,
  ],
  providers: [ReleaseListStore],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: {
    class: 'grid min-w-0 grid-cols-[minmax(0,1fr)] gap-(--eg-space-6) wrap-anywhere',
    '[attr.data-list-status]': 'store.status()',
  },
  templateUrl: './release-list.page.html',
})
export class ReleaseListPage {
  protected readonly store = inject(ReleaseListStore);
  private readonly route = inject(ActivatedRoute);

  protected readonly copy = RELEASE_LIST_COPY;
  protected readonly shared = RELEASE_COPY;
  protected readonly escape = escapeFormatChars;
  protected readonly rowId = (row: ReleaseRow) => row.releaseId;
  protected readonly status = computed(() => {
    const status = this.store.status();
    return status === 'idle' ? 'loading' : status;
  });
  protected readonly forbidden = computed(() => this.store.loadError()?.kind === 'forbidden');
  protected readonly hidden = computed(() =>
    this.store.rows().some((row) => row.aggregate.kind === 'withheld'),
  );
  private readonly failure = computed(() => this.store.pagingError() ?? this.store.loadError());
  protected readonly retryReady = retryReady(this.failure);

  private readonly nameCell = viewChild.required<Cell>('nameCell');
  private readonly stateCell = viewChild.required<Cell>('stateCell');
  private readonly createdCell = viewChild.required<Cell>('createdCell');
  private readonly decisionCell = viewChild.required<Cell>('decisionCell');
  private readonly completenessCell = viewChild.required<Cell>('completenessCell');
  protected readonly columns = computed<readonly DataTableColumn<ReleaseRow>[]>(() => [
    {
      id: 'name',
      header: this.copy.name,
      role: 'identity',
      priority: 'primary',
      width: { min: '18ch' },
      cell: (row) => row.name,
      cellTemplate: this.nameCell(),
    },
    {
      id: 'state',
      header: this.shared.state,
      role: 'status',
      width: { min: 'calc(10ch + var(--eg-space-4) * 2)', preferred: 'max-content' },
      priority: 'primary',
      cell: (row) => (row.state === 'active' ? this.shared.active : this.shared.draft),
      cellTemplate: this.stateCell(),
    },
    {
      id: 'components',
      header: this.copy.components,
      role: 'number',
      width: { min: 'calc(12ch + var(--eg-space-4) * 2)', preferred: 'max-content' },
      priority: 'secondary',
      cell: (row) => String(row.componentCount),
    },
    {
      id: 'created',
      header: this.shared.created,
      role: 'text',
      width: { min: 'calc(18ch + var(--eg-space-4) * 2)', preferred: 'max-content' },
      priority: 'secondary',
      cell: (row) => row.createdAt,
      cellTemplate: this.createdCell(),
    },
    {
      id: 'decision',
      header: this.copy.decision,
      role: 'status',
      priority: 'primary',
      width: { min: 'calc(16ch + var(--eg-space-4) * 2)', preferred: 'max-content' },
      cell: (row) => row.aggregate.kind,
      cellTemplate: this.decisionCell(),
    },
    {
      id: 'completeness',
      header: this.shared.completeness,
      role: 'text',
      width: { min: 'calc(14ch + var(--eg-space-4) * 2)', preferred: 'max-content' },
      priority: 'secondary',
      cell: (row) => (row.aggregate.kind === 'stored' ? row.aggregate.completeness : ''),
      cellTemplate: this.completenessCell(),
    },
  ]);

  constructor() {
    // projectId belongs to the shell's project route, not to this lazy leaf.
    combineLatest(this.route.pathFromRoot.map((route) => route.paramMap))
      .pipe(
        map(
          (params) =>
            [...params]
              .reverse()
              .map((param) => param.get('projectId'))
              .find(Boolean) ?? '',
        ),
        filter((projectId) => projectId !== ''),
        distinctUntilChanged(),
        takeUntilDestroyed(),
      )
      .subscribe(
        (projectId) =>
          void this.store.init(
            projectId,
            listPlaceOf(history.state, projectId, RELEASE_LIST_PAGE_SIZES),
          ),
      );
  }

  /** Written on the entry a row link leaves, so Back from the release reads the same page. */
  protected keepPlace(): void {
    const { projectId, page, pageSize, cursors } = this.store;
    const releaseList = {
      projectId: projectId(),
      page: page(),
      pageSize: pageSize(),
      cursors: cursors(),
    };
    history.replaceState({ ...history.state, releaseList }, '');
  }

  /** Another page replaces these rows: neither the kept place nor a row's focus still applies. */
  protected leavePlace(): void {
    clearReleaseReturnFocus();
    history.replaceState({ ...history.state, releaseList: null }, '');
  }
}
