import { LiveAnnouncer } from '@angular/cdk/a11y';
import { DOCUMENT, NgTemplateOutlet } from '@angular/common';
import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  computed,
  ElementRef,
  inject,
  Injector,
  linkedSignal,
  LOCALE_ID,
  resource,
  viewChild,
} from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import type { NodeDto } from '@evidgate/sdk';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCardImports } from '@evidgate/ui/card';
import { combineLatest, distinctUntilChanged, map } from 'rxjs';
import { SessionStore } from '../../core/session/session.store';
import { RETAINED_ROWS_CAP } from '../../shared/keyset-retention';
import { RetryAfterComponent } from '../../shared/ui/conflict/retry-after.component';
import { FieldHintComponent } from '../../shared/ui/forms/field-hint.component';
import { DesktopRequiredNoticeComponent } from '../../shared/ui/narrow/desktop-required-notice.component';
import { NarrowMutationPolicy } from '../../shared/ui/narrow/narrow-mutation-policy';
import {
  HeaderActionsDirective,
  PageHeaderComponent,
  SectionHeaderComponent,
} from '../../shared/ui/page-header';
import { RequestStateComponent } from '../../shared/ui/states/request-state.component';
import { InlineFeedbackComponent } from '../../shared/ui/states/inline-feedback.component';
import { EmptyPatternComponent } from '../../shared/ui/states/empty-pattern.component';
import { NumberValueComponent } from '../../shared/ui/values/number-value.component';
import { ShellIconComponent } from '../../shell/layout/shell-icon.component';
import type { NavIconName } from '../../shell/nav/nav.models';
import type { ChosenNodeAction } from './authoring-node-actions.component';
import { AuthoringNodeDetailsComponent } from './authoring-node-details.component';
import { AuthoringTreePaneComponent } from './authoring-tree-pane.component';
import { AuthoringCaseTableComponent } from './authoring-case-table.component';
import { AuthoringTreeWriteDialogComponent } from './authoring-tree-write-dialog.component';
import { TREE_WRITE_COPY, treeWriteMessage } from './authoring-tree-write.copy';
import { AuthoringTreeWriteStore, type TreeChange } from './authoring-tree-write.store';
import { AUTHORING_TREE_COPY, treeBrowseCappedHelp } from './authoring-tree.copy';
import { AuthoringStore } from './authoring.store';
import { MANUAL_RUN_COPY } from './manual-runs/manual-runs.copy';
import { REPORT_HISTORY_COPY } from './reports/report-history.copy';
import { REQUIREMENTS_COPY } from './requirements/requirements.copy';

@Component({
  selector: 'app-authoring-page',
  imports: [
    NgTemplateOutlet,
    RouterLink,
    EmptyPatternComponent,
    FieldHintComponent,
    NumberValueComponent,
    HlmButton,
    HlmCardImports,
    HeaderActionsDirective,
    ShellIconComponent,
    PageHeaderComponent,
    SectionHeaderComponent,
    RequestStateComponent,
    InlineFeedbackComponent,
    AuthoringNodeDetailsComponent,
    AuthoringTreePaneComponent,
    AuthoringCaseTableComponent,
    AuthoringTreeWriteDialogComponent,
    DesktopRequiredNoticeComponent,
    RetryAfterComponent,
  ],
  providers: [AuthoringStore, AuthoringTreeWriteStore],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './authoring.page.html',
  styleUrl: './authoring.page.css',
  host: { class: 'block min-w-0 text-foreground' },
})
export class AuthoringPage {
  protected readonly store = inject(AuthoringStore);
  protected readonly writes = inject(AuthoringTreeWriteStore);
  private readonly policy = inject(NarrowMutationPolicy);
  private readonly announcer = inject(LiveAnnouncer);
  private readonly document = inject(DOCUMENT);
  private readonly injector = inject(Injector);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly session = inject(SessionStore);
  private readonly locale = inject(LOCALE_ID);
  private readonly cap = inject(RETAINED_ROWS_CAP);
  protected readonly writeCopy = TREE_WRITE_COPY;
  protected readonly writeMessage = treeWriteMessage;
  private readonly treePane = viewChild(AuthoringTreePaneComponent);
  private readonly addModuleButton = viewChild<ElementRef<HTMLButtonElement>>('addModuleButton');
  /** Where focus returns when a dialog closes without a change. */
  private opener: HTMLElement | null = null;

  protected readonly ownsPageHeading = this.route.snapshot.data['pageHeadingLevel'] === 1;
  protected readonly copy = {
    ...AUTHORING_TREE_COPY,
    browseCappedHelp: treeBrowseCappedHelp(this.cap, this.locale),
    reports: REPORT_HISTORY_COPY.title,
    requirements: REQUIREMENTS_COPY.title,
    manualRuns: MANUAL_RUN_COPY.manualRuns,
    startManualRun: MANUAL_RUN_COPY.startManualRun,
  };
  private readonly scope = toSignal(
    combineLatest([
      combineLatest(this.route.pathFromRoot.map((route) => route.paramMap)),
      this.route.queryParamMap,
    ]).pipe(
      map(([params, query]) => ({
        orgId: params.map((param) => param.get('orgId')).find(Boolean) ?? null,
        projectId:
          [...params]
            .reverse()
            .map((param) => param.get('projectId'))
            .find(Boolean) ?? null,
        nodeId: query.get('node_id'),
      })),
      distinctUntilChanged(
        (before, after) =>
          before.orgId === after.orgId &&
          before.projectId === after.projectId &&
          before.nodeId === after.nodeId,
      ),
    ),
  );
  private readonly request = resource({
    params: () => this.scope(),
    loader: async ({ params }) => {
      if (params.projectId) await this.store.init(params.projectId, params.nodeId);
    },
  });
  protected readonly busy = computed(
    () => this.store.treeStatus() === 'loading' || this.request.isLoading(),
  );
  protected readonly denied = computed(() =>
    ['forbidden', 'not_found'].includes(this.store.treeError()?.kind ?? ''),
  );
  protected readonly hasContent = computed(
    () =>
      !this.denied() &&
      (this.store.roots().items.length > 0 || this.store.roots().nextCursor !== null),
  );
  protected readonly viewStatus = computed<'loading' | 'ready' | 'error'>(() => {
    if (this.denied()) return 'error';
    if (this.hasContent()) return 'ready';
    const status = this.store.treeStatus();
    return status === 'idle' ? 'loading' : status;
  });
  protected readonly selectedPath = computed(() => {
    if (this.denied()) return [];
    const node = this.store.selectedNode();
    const path = this.store.path();
    return node && !path.some((ancestor) => ancestor.node_id === node.node_id)
      ? [...path, node]
      : path;
  });
  private readonly cases = viewChild(AuthoringCaseTableComponent);
  private readonly authoringBase = computed(() => {
    const scope = this.scope();
    return scope?.orgId && scope.projectId && !this.denied()
      ? ['/orgs', scope.orgId, 'projects', scope.projectId, 'authoring']
      : null;
  });
  protected readonly importRoute = computed(() => {
    const base = this.authoringBase();
    return base && [...base, 'import-export'];
  });
  protected readonly requirementsRoute = computed(() => {
    const base = this.authoringBase();
    return base && this.session.has('authoring:read') ? [...base, 'requirements'] : null;
  });
  protected readonly reportsRoute = computed(() => {
    const base = this.authoringBase();
    return base && [...base, 'reports'];
  });
  protected readonly manualRunsRoute = computed(() => {
    const base = this.authoringBase();
    return base && this.session.has('authoring:read') ? [...base, 'manual-runs'] : null;
  });
  /** A run starts from the node the page shows, so there is none without a loaded selection. */
  protected readonly startRun = computed(() => {
    const base = this.authoringBase();
    const nodeId = this.store.selectedNode()?.node_id;
    return base && nodeId && this.session.has('manual_run:write')
      ? { route: [...base, 'manual-runs', 'new'], query: { node_id: nodeId } }
      : null;
  });
  protected readonly generationRoute = computed(() => {
    const base = this.authoringBase();
    return base && this.session.has('authoring:generate')
      ? [...base.slice(0, -1), 'generation']
      : null;
  });
  protected readonly projectEmpty = computed(
    () =>
      this.viewStatus() === 'ready' &&
      !this.hasContent() &&
      !this.store.treeError() &&
      !this.store.selectedNodeId() &&
      this.cases()?.emptyProject() === true,
  );
  protected readonly writer = computed(() => this.session.has('authoring:write') && !this.denied());
  /** Tree writes are desktop actions, like every other authoring write. */
  protected readonly canWrite = computed(() => this.writer() && this.policy.canMutate());
  protected readonly moveFailure = computed(() =>
    this.writes.activeEdit() ? null : this.writes.activeFailure(),
  );
  protected readonly metrics = computed(() => {
    const metrics: { label: string; count: number; scope: string; icon: NavIconName }[] = [];
    if (this.denied() || this.projectEmpty()) return metrics;
    const node = this.store.selectedNode();
    if (node && this.store.selectionStatus() === 'ready' && !this.store.stale()) {
      metrics.push({
        label: this.copy.directItems,
        count: node.item_count,
        scope: node.title,
        icon: 'list',
      });
    }
    const loaded = this.cases()?.loadedInventory();
    if (loaded && loaded.nodeId === (this.scope()?.nodeId ?? null)) {
      const category =
        loaded.nodeId && (node?.kind === 'category' || node?.kind === 'sub_category');
      metrics.push({
        label: loaded.partial
          ? this.copy.loadedCases
          : category
            ? this.copy.categoryCases
            : this.copy.table,
        count: loaded.count,
        scope: this.copy.loadedScope,
        icon: category && !loaded.partial ? 'grid' : 'file',
      });
    }
    return metrics;
  });

  protected addModule(event: Event): void {
    this.opener = event.currentTarget instanceof HTMLElement ? event.currentTarget : null;
    this.writes.open({ type: 'create', parent: null });
  }

  protected createFirst(): void {
    const active = this.document.activeElement;
    this.opener = active instanceof HTMLElement ? active : null;
    this.writes.open({ type: 'first' });
  }

  protected rowAction({ action, node, opener }: ChosenNodeAction): void {
    this.opener = opener;
    if (action === 'add') this.writes.open({ type: 'create', parent: node });
    else if (action === 'rename' || action === 'delete') {
      this.writes.open({ type: action, nodeId: node.node_id });
    } else void this.moved(node.node_id, this.writes.move(node.node_id, action === 'up' ? -1 : 1));
  }

  protected retryMove(): void {
    const nodeId = this.writes.lastMove()?.nodeId;
    if (nodeId) void this.moved(nodeId, this.writes.retryMove());
  }

  private async moved(nodeId: string, move: Promise<TreeChange | null>): Promise<void> {
    const change = await move;
    if (change) this.finished(change);
    else this.afterRender(() => this.treePane()?.focusActions(nodeId));
  }

  /** Opens the changed branch, gives focus to the row the change left, and says what happened. */
  protected finished(change: TreeChange | null): void {
    if (change === null) {
      const opener = this.opener;
      this.afterRender(() => opener?.isConnected && opener.focus());
      return;
    }
    // A deleted selection was dropped by the write; the address has to follow it.
    if (this.scope()?.nodeId && this.store.selectedNodeId() === null) this.select(null);
    if (change.type === 'created' && change.parentId !== null) {
      this.expanded.update((open) => new Set(open).add(change.parentId as string));
    }
    void this.announcer.announce(this.changeText(change));
    this.afterRender(() => this.focusAfter(change));
  }

  private changeText(change: TreeChange): string {
    switch (change.type) {
      case 'created':
        return this.writeCopy.created(change.title);
      case 'renamed':
        return this.writeCopy.renamed(change.title);
      case 'deleted':
        return this.writeCopy.deleted(change.title);
      case 'moved':
        return this.writeCopy.moved(change.title, change.position, change.count);
    }
  }

  private focusAfter(change: TreeChange): void {
    if (change.type === 'moved') this.treePane()?.focusActions(change.nodeId);
    else if (change.type !== 'deleted') this.treePane()?.focusNode(change.nodeId);
    else if (change.parentId) this.treePane()?.focusNode(change.parentId);
    else this.addModuleButton()?.nativeElement.focus();
  }

  private afterRender(work: () => void): void {
    afterNextRender(work, { injector: this.injector });
  }
  /**
   * One polite line per settled read: the scope now shown, then every cap notice on screen. A
   * cap is inserted with its message, so it is spoken here rather than by the notice itself.
   */
  protected readonly announcement = computed(() => {
    if (this.denied() || this.busy()) return '';
    return [this.scopeLine(), this.capLine()].filter((line) => line !== '').join(' ');
  });
  /** Which branches the pane has open, so only a cap whose notice renders is announced. */
  protected readonly expanded = linkedSignal<string | null, ReadonlySet<string>>({
    source: () => this.store.projectId(),
    computation: () => new Set<string>(),
  });
  private readonly scopeLine = computed(() => {
    if (this.store.selectionStatus() === 'error' && this.store.selectedNodeId() !== null) {
      return $localize`:@@authoring.tree.announce-selection-failed:Could not load the selected scope`;
    }
    const selected = this.store.selectedNode();
    if (selected !== null) {
      return $localize`:@@authoring.tree.announce-selected:Selected scope ${selected.title}:title:`;
    }
    return ['ready', 'capped'].includes(this.store.roots().status) &&
      this.store.roots().items.length > 0
      ? $localize`:@@authoring.tree.announce-roots:Scope set to all project roots`
      : '';
  });
  private readonly capLine = computed(() =>
    this.store.roots().status === 'capped' || this.cappedBranchOnScreen()
      ? `${this.copy.browseCapped}. ${this.copy.browseCappedHelp}`
      : '',
  );
  /** Mirrors the tree's render walk: only a branch under an unbroken chain of expanded rows shows. */
  private readonly cappedBranchOnScreen = computed(() => {
    const children = this.store.children();
    const expanded = this.expanded();
    const visit = (items: readonly NodeDto[], ancestors: ReadonlySet<string>): boolean => {
      for (const node of items) {
        // A childless node renders no children at all, whatever a stale page holds, so its cap
        // notice is off screen and must not be announced.
        if (ancestors.has(node.node_id) || node.child_count === 0) continue;
        if (!expanded.has(node.node_id)) continue;
        const page = children[node.node_id];
        if (page?.error?.kind === 'forbidden' || page?.error?.kind === 'not_found') continue;
        if (page?.status === 'capped') return true;
        const chain = new Set(ancestors).add(node.node_id);
        if (visit(page?.items ?? [], chain)) return true;
      }
      return false;
    };
    return visit(this.store.roots().items, new Set<string>());
  });

  protected select(id: string | null): void {
    const nodeId = this.store.selectNode(id);
    void this.router.navigate([], {
      relativeTo: this.route,
      queryParamsHandling: 'merge',
      queryParams: { node_id: nodeId, cursor: null },
    });
  }

  protected retry(): void {
    if (!this.busy()) void this.store.retryTree();
  }

  protected expand(id: string): void {
    void this.store.expand(id);
  }

  protected loadMore(id: string | null): void {
    void this.store.loadMoreChildren(id);
  }
}
