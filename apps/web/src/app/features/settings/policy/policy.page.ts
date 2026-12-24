import { LoadingPatternComponent } from '../../../shared/ui/states/loading-pattern.component';
import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  ElementRef,
  Injector,
  TemplateRef,
  afterNextRender,
  computed,
  effect,
  inject,
  signal,
  untracked,
  viewChild,
} from '@angular/core';
import { ActivatedRoute } from '@angular/router';
import { HlmAlertImports } from '@evidgate/ui/alert';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCardImports } from '@evidgate/ui/card';
import { ShellIconComponent } from '../../../shell/layout/shell-icon.component';
import { HlmDialogImports } from '@evidgate/ui/dialog';
import { HlmInput } from '@evidgate/ui/input';
import { HlmLabel } from '@evidgate/ui/label';
import { HlmTabsImports } from '@evidgate/ui/tabs';
import {
  DesktopMutationDirective,
  DesktopRequiredNoticeComponent,
  NarrowMutationPolicy,
} from '../../../shared/ui/narrow';
import type { PublishedRevision } from '../../../core/data/policy-data.service';
import { SessionStore } from '../../../core/session/session.store';
import { CopyableIdentifierComponent } from '../../../shared/ui/values/copyable-identifier.component';
import { NumberValueComponent } from '../../../shared/ui/values/number-value.component';
import { PolicyModeChipComponent } from './policy-mode-chip.component';
import { PolicyProjectReads } from './policy-reads';
import { PolicyStore } from './policy.store';
import { PolicySummaryComponent } from './policy-summary.component';
import { PublishDialogComponent } from './publish-dialog.component';
import { RevisionDiffComponent } from './revision-diff.component';
import { RevisionListComponent } from './revision-list.component';
import { RevisionDetailComponent } from './revision-detail.component';
import { RECORD_VIEW_COPY, recordView } from '../record-view/record-view';
import type { PolicyRevisionSummaryDto } from '@evidgate/sdk';
import { ErrorReferenceComponent } from '../error-reference.component';
import {
  SettingsPageCountsComponent,
  type SettingsPageCount,
} from '../settings-page-counts.component';
import type { NavIconName } from '../../../shell/nav/nav.models';

@Component({
  selector: 'app-policy-page',
  imports: [
    LoadingPatternComponent,
    HlmAlertImports,
    HlmButton,
    HlmCardImports,
    ShellIconComponent,
    CopyableIdentifierComponent,
    NumberValueComponent,
    PolicyModeChipComponent,
    HlmInput,
    HlmDialogImports,
    HlmLabel,
    HlmTabsImports,
    DesktopMutationDirective,
    DesktopRequiredNoticeComponent,
    RevisionDetailComponent,
    PolicySummaryComponent,
    RevisionListComponent,
    RevisionDiffComponent,
    PublishDialogComponent,
    ErrorReferenceComponent,
    SettingsPageCountsComponent,
  ],
  providers: [PolicyStore, PolicyProjectReads],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './policy.page.html',
  host: {
    class: 'block min-w-0 text-sm text-foreground [&_p]:m-0 [&_code]:font-mono',
    '[attr.data-policy-phase]': 'store.phase()',
  },
})
export class PolicyPage {
  protected readonly store = inject(PolicyStore);

  private readonly session = inject(SessionStore);

  private readonly route = inject(ActivatedRoute);

  private readonly injector = inject(Injector);

  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);

  protected readonly mutationPolicy = inject(NarrowMutationPolicy);

  protected readonly canWrite = computed(() => this.session.has('policy:write'));
  protected readonly recordCopy = RECORD_VIEW_COPY;
  private readonly policyScope = computed(() => {
    const org = this.session.currentOrg()?.id ?? null;
    const project = this.session.currentProject()?.id ?? null;
    return org === null ? null : `${org}:${project ?? ''}`;
  });
  protected readonly recordView = recordView<PolicyRevisionSummaryDto>({
    kind: 'policy',
    rows: this.store.revisions,
    idOf: (revision) => revision.id,
    settled: computed(() => this.store.phase() === 'ready' || this.store.phase() === 'not_found'),
    scope: this.policyScope,
    root: () => this.host.nativeElement,
    fallback: () => this.heading().nativeElement,
  });
  protected readonly valuesTab = 'values' as const;
  protected readonly compareTab = 'compare' as const;
  protected readonly activationTab = 'activation' as const;
  protected readonly revisionId = signal(this.route.snapshot.queryParamMap.get('revision') ?? '');
  protected readonly targetId = signal<string | null>(
    this.route.snapshot.queryParamMap.get('revision'),
  );
  protected readonly published = signal<PublishedRevision | null>(null);
  protected readonly selectedRevisionId = computed(() => {
    const rows = this.store.revisions();
    const requested = this.targetId();
    if (requested !== null) return requested;
    const head = rows.find((row) => row.id === this.store.headRevisionId());
    return head?.id ?? rows.at(-1)?.id ?? null;
  });
  protected readonly activeRevisionNo = computed(() => {
    const id = this.store.reads.activation().value?.policy_revision_id;
    return this.store.revisions().find((revision) => revision.id === id)?.revision_no;
  });
  /** Why the publish control cannot act now; `null` when it can. */
  protected readonly publishBlocked = computed(() => {
    if (this.store.publishing()) return this.copy.publishBusy;
    switch (this.store.phase()) {
      case 'loading':
        return this.copy.publishLoading;
      case 'ready':
        return this.selectedRevisionId() ? null : this.copy.publishNoRevision;
      case 'idle':
        return this.copy.publishNoRevision;
      default:
        return this.copy.publishUnavailable;
    }
  });
  protected readonly activationNote = computed(() =>
    this.store.reads.activation().value?.mode === 'advisory'
      ? this.copy.advisoryNote
      : this.copy.historyNote,
  );
  private readonly activeValue = viewChild<TemplateRef<unknown>>('activeValue');
  private readonly headValue = viewChild<TemplateRef<unknown>>('headValue');
  private readonly modeValue = viewChild<TemplateRef<unknown>>('modeValue');
  protected readonly overview = computed(() => {
    const activation = this.store.reads.activation();
    const head = this.store.reads.head();
    // A failed read keeps both activation cards, reading "Unavailable" rather than a guessed value;
    // a project without an activation, or a caller who may not read it, has none.
    const active =
      activation.phase === 'error' || (activation.phase === 'ready' && activation.value !== null);
    const cells: SettingsPageCount[] = [];
    const add = (label: string, icon: NavIconName, content: TemplateRef<unknown> | undefined) => {
      cells.push({ label, icon, hint: '', ...(content && { content }) });
    };
    if (active) add(this.copy.activeRevision, 'tree', this.activeValue());
    if (head.phase === 'ready' && head.value) add(this.copy.head, 'folder', this.headValue());
    if (active) add(this.copy.mode, 'shield-check', this.modeValue());
    return cells;
  });
  protected readonly paging = signal(false);
  private readonly dialog = viewChild(PublishDialogComponent);
  private readonly heading = viewChild.required<ElementRef<HTMLHeadingElement>>('heading');
  protected readonly copy = {
    title: $localize`:@@settings.policy.release-title:Release policy`,
    activeRevision: $localize`:@@settings.policy.active-revision:Active revision`,
    head: $localize`:@@settings.policy.head-revision:Head revision`,
    loaded: $localize`:@@settings.policy.loaded-revisions:Loaded revisions`,
    mode: $localize`:@@settings.policy.activation-mode:Activation mode`,
    unavailable: $localize`:@@settings.policy.mode-unavailable-short:Unavailable`,
    description: $localize`:@@settings.policy.description:Inspect policy revisions and compare their fields. Open a revision using its identifier.`,
    revisionId: $localize`:@@settings.policy.revision-id:Revision ID`,
    open: $localize`:@@settings.policy.open:Open revision`,
    publish: $localize`:@@settings.policy.publish-title:Publish revision`,
    idle: $localize`:@@settings.policy.no-selection:No revision selected. Enter a revision ID to inspect its policy.`,
    notFound: $localize`:@@settings.policy.not-found:Revision not found.`,
    loading: $localize`:@@settings.policy.loading:Loading revisions…`,
    loadFailed: $localize`:@@settings.policy.load-failed:The policy revisions could not be loaded.`,
    loadRetry: $localize`:@@settings.policy.load-retry:Retry`,
    reload: $localize`:@@settings.policy.reload:Reload revisions`,
    created: $localize`:@@settings.policy.published-new:New revision published.`,
    unchanged: $localize`:@@settings.policy.published-unchanged:Policy unchanged. Existing revision returned.`,
    revision: $localize`:@@settings.policy.revision:Revision`,
    headBadge: $localize`:@@settings.policy.head:Head`,
    compare: $localize`:@@settings.policy.diff-title:Compare revisions`,
    compareTab: $localize`:@@settings.policy.tab.compare:Compare`,
    activation: $localize`:@@settings.policy.activation:Activation`,
    detailTabs: $localize`:@@settings.policy.detail-tabs:Selected revision details`,
    valuesTab: $localize`:@@settings.policy.tab.values:Values`,
    publishLoading: $localize`:@@settings.policy.publish-blocked.loading:Publishing is available after the revisions load.`,
    publishNoRevision: $localize`:@@settings.policy.publish-blocked.no-revision:Open a revision to publish a new one.`,
    publishUnavailable: $localize`:@@settings.policy.publish-blocked.unavailable:Publishing needs the revisions, which could not be read.`,
    publishBusy: $localize`:@@settings.policy.publish-blocked.busy:A revision is being published.`,
    advisoryNote: $localize`:@@settings.policy.note.advisory:Advisory mode · evaluated but not enforcing. Publishing never rewrites prior decisions.`,
    historyNote: $localize`:@@settings.policy.note.history:Publishing never rewrites prior decisions.`,
    accessSummary: $localize`:@@settings.policy.access.summary:Policy access and immutability`,
    accessBody: $localize`:@@settings.policy.access.body:Publishing requires policy:write, not a tenant-admin role. Historical revisions are immutable; waivers use a separate workflow.`,
  };
  constructor() {
    if (this.revisionId()) void this.store.open(this.revisionId());
    inject(DestroyRef).onDestroy(() => this.store.reset());
    effect(() => {
      if (this.store.phase() === 'not_found') {
        untracked(() => {
          this.dialog()?.close();
          this.published.set(null);
        });
      }
    });
    let previousOrg = this.session.currentOrg()?.id ?? null;
    let previousProject = this.session.currentProject()?.id ?? null;
    effect(() => {
      const org = this.session.currentOrg()?.id ?? null;
      const project = this.session.currentProject()?.id ?? null;
      const projects = this.session.projects();
      const openedProject = this.store.projectId();
      const changed = org !== previousOrg || project !== previousProject;
      previousOrg = org;
      previousProject = project;
      if (
        changed ||
        (openedProject !== null && !projects.some((item) => item.id === openedProject))
      ) {
        untracked(() => {
          this.dialog()?.close();
          this.published.set(null);
          this.targetId.set(null);
          this.revisionId.set('');
          this.store.reset();
        });
      }
    });
  }
  protected editRevision(event: Event): void {
    if (event.target instanceof HTMLInputElement) this.revisionId.set(event.target.value);
  }
  protected openRevision(event: Event): void {
    event.preventDefault();
    if (this.store.publishing() || this.store.phase() === 'loading') return;
    this.dialog()?.close();
    this.published.set(null);
    this.targetId.set(this.revisionId().trim());
    void this.store.open(this.revisionId());
  }
  protected openPublish(event: Event): void {
    if (
      !(event.currentTarget instanceof HTMLElement) ||
      !this.canWrite() ||
      !this.mutationPolicy.allowsMutation()
    )
      return;
    const id = this.selectedRevisionId();
    if (id) void this.dialog()?.open(id, event.currentTarget);
  }
  protected onPublished(result: PublishedRevision): void {
    this.published.set(result);
    this.targetId.set(result.revision.id);
  }
  protected viewRevision(selection: { id: string; trigger: HTMLElement }): void {
    if (this.store.publishing() || this.store.phase() === 'loading') return;
    this.selectRevision(selection.id);
    this.recordView.open(selection.id);
  }
  protected closeView(): void {
    this.recordView.close();
  }
  protected selectRevision(id: string | null): void {
    if (this.store.publishing() || this.store.phase() === 'loading') return;
    if (id) this.targetId.set(id);
  }
  protected async loadMore(previous = false): Promise<void> {
    if (this.paging() || this.store.paging() || this.store.publishing()) return;
    this.paging.set(true);
    try {
      await (previous ? this.store.previousPage() : this.store.loadMore());
    } finally {
      this.paging.set(false);
    }
  }
  protected setPageSize(size: number): void {
    if (!this.store.publishing()) void this.store.setPageSize(size);
  }
  protected retryPage(): void {
    void this.store.retryPage();
  }
  protected reload(): void {
    void this.store.reload();
  }
  /**
   * The summary's own retry: the store's read gate decides whether it runs (a read in flight or a
   * server `Retry-After` wait makes it a no-op), so the list is not re-read by this control.
   */
  protected retryReads(): void {
    this.store.reads.retry();
  }
  protected focusHeading(): void {
    afterNextRender(() => this.heading().nativeElement.focus(), { injector: this.injector });
  }
}
