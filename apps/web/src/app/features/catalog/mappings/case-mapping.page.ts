import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  computed,
  ElementRef,
  inject,
  Injector,
  linkedSignal,
  viewChild,
} from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCard } from '@evidgate/ui/card';
import { HlmLabel } from '@evidgate/ui/label';
import { HlmSelectImports } from '@evidgate/ui/select';
import { combineLatest, map } from 'rxjs';

import { ShellIconComponent } from '../../../shell/layout/shell-icon.component';
import { DataTablePagerComponent } from '../../../shared/ui/data-table/data-table-pager.component';
import { isDecidable } from '../../../core/data/case-import-mappings-data.service';
import { SessionStore } from '../../../core/session/session.store';
import { DesktopRequiredNoticeComponent } from '../../../shared/ui/narrow/desktop-required-notice.component';
import {
  PageHeaderComponent,
  PageHeaderImports,
  SectionHeaderImports,
} from '../../../shared/ui/page-header';
import { InlineFeedbackComponent } from '../../../shared/ui/states/inline-feedback.component';
import { RequestStateComponent } from '../../../shared/ui/states/request-state.component';
import { CaseMappingDialogComponent, type MappingDecision } from './case-mapping-dialog.component';
import { CaseMappingTableComponent, type OpenMapping } from './case-mapping-table.component';
import { EMPTY_PAGE, EMPTY_STATES, MAPPING_COPY, STATE_LABELS } from './case-mapping.copy';
import { CaseMappingStore, MAPPING_STATES, mappingStateOf } from './case-mapping.store';

@Component({
  selector: 'app-case-mapping-page',
  imports: [
    FormsModule,
    RouterLink,
    HlmButton,
    HlmCard,
    HlmLabel,
    HlmSelectImports,
    PageHeaderImports,
    SectionHeaderImports,
    ShellIconComponent,
    DataTablePagerComponent,
    DesktopRequiredNoticeComponent,
    InlineFeedbackComponent,
    RequestStateComponent,
    CaseMappingTableComponent,
    CaseMappingDialogComponent,
  ],
  providers: [CaseMappingStore],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: {
    class: 'block min-w-0',
    'data-testid': 'mapping-page',
    '[attr.data-mapping-status]': 'store.status()',
  },
  templateUrl: './case-mapping.page.html',
})
export class CaseMappingPage {
  protected readonly store = inject(CaseMappingStore);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly injector = inject(Injector);
  private readonly session = inject(SessionStore);
  private readonly projectId = toSignal(
    combineLatest(this.route.pathFromRoot.map((route) => route.paramMap)).pipe(
      map((all) =>
        all.reduce<string | null>((found, params) => params.get('projectId') ?? found, null),
      ),
    ),
    { initialValue: null },
  );
  private readonly query = toSignal(this.route.queryParamMap);

  protected readonly copy = MAPPING_COPY;
  protected readonly states = MAPPING_STATES;
  protected readonly stateLabels = STATE_LABELS;
  protected readonly stateLabel = (value: unknown) => STATE_LABELS[mappingStateOf(String(value))];
  protected readonly state = computed(() => mappingStateOf(this.query()?.get('state')));
  // An empty `?id=` links to nothing.
  protected readonly highlightId = computed(() => this.query()?.get('id') || null);
  protected readonly emptyState = computed(() =>
    this.store.page() > 1 ? EMPTY_PAGE : EMPTY_STATES[this.store.state()],
  );
  protected readonly clearLabel = computed(() =>
    this.store.state() === 'unmapped' || this.store.page() > 1
      ? undefined
      : MAPPING_COPY.clearFilters,
  );
  protected readonly readOnly = computed(() => !this.session.has('case:write'));
  protected readonly empty = computed(
    () => this.store.status() === 'ready' && this.store.rows().length === 0,
  );
  /** A failed or empty result is a panel of its own and needs the card's inset. */
  protected readonly insetState = computed(() => this.store.status() === 'error' || this.empty());
  /** The narrow notice explains a missing control, so it shows only where a row would have one. */
  protected readonly offersDecision = computed(
    () => this.store.status() === 'ready' && this.store.rows().some(isDecidable),
  );
  protected readonly highlightMissing = computed(() => {
    const id = this.highlightId();
    return (
      id !== null &&
      this.store.status() === 'ready' &&
      !this.store.loading() &&
      !this.store.rows().some((row) => row.id === id)
    );
  });
  protected readonly project = computed(() => this.projectId() ?? '');
  // A dialog or a success note belongs to one project and state.
  private readonly scope = computed(() => `${this.projectId()}|${this.state()}`);
  protected readonly opened = linkedSignal<string, OpenMapping | null>({
    source: this.scope,
    computation: () => null,
  });
  protected readonly notice = linkedSignal<string, MappingDecision | null>({
    source: this.scope,
    computation: () => null,
  });
  protected readonly dialogRow = computed(() => {
    const opened = this.opened();
    if (!opened) return null;
    return this.store.rows().find((row) => row.id === opened.row.id) ?? opened.row;
  });
  protected readonly dialogStale = computed(() => {
    const id = this.opened()?.row.id;
    return (
      id !== undefined &&
      this.store.status() === 'ready' &&
      !this.store.loading() &&
      !this.store.rows().some((row) => row.id === id)
    );
  });

  private readonly header = viewChild.required(PageHeaderComponent);
  private readonly noticeRegion = viewChild<ElementRef<HTMLElement>>('noticeRegion');

  constructor() {
    this.store.connect(computed(() => ({ projectId: this.projectId(), state: this.state() })));
  }

  protected chooseState(value: unknown): void {
    const state = mappingStateOf(String(value));
    if (state === this.state()) return;
    this.navigate({ state: state === 'unmapped' ? null : state, id: null });
  }

  protected clearFilters(): void {
    this.chooseState('unmapped');
    this.header().focusTitle();
  }

  protected clearHighlight(): void {
    this.navigate({ id: null });
    this.header().focusTitle();
  }

  protected open(selection: OpenMapping): void {
    this.notice.set(null);
    this.opened.set(selection);
  }

  protected close(): void {
    const opener = this.opened()?.opener;
    this.opened.set(null);
    // The row may have left the list, taking its button with it.
    afterNextRender(() => (opener?.isConnected ? opener.focus() : this.header().focusTitle()), {
      injector: this.injector,
    });
  }

  protected decided(decision: MappingDecision): void {
    this.opened.set(null);
    this.notice.set(decision);
    afterNextRender(() => this.noticeRegion()?.nativeElement.focus(), { injector: this.injector });
  }

  private navigate(queryParams: Record<string, string | null>): void {
    void this.router.navigate([], {
      relativeTo: this.route,
      queryParams,
      queryParamsHandling: 'merge',
    });
  }
}
