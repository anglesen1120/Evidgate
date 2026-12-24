import { FieldHintComponent } from '../../../shared/ui/forms/field-hint.component';
import { FilterToolbarComponent } from '../../../shared/ui/forms/filter-toolbar.component';
import { toSignal } from '@angular/core/rxjs-interop';
import { formatNumber } from '@angular/common';
import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  LOCALE_ID,
  computed,
  effect,
  inject,
  signal,
  untracked,
  viewChild,
} from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink, type ParamMap } from '@angular/router';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCardImports } from '@evidgate/ui/card';
import { HlmIcon } from '@evidgate/ui/icon';
import { HlmInput } from '@evidgate/ui/input';
import { HlmLabel } from '@evidgate/ui/label';
import { HlmSelectImports } from '@evidgate/ui/select';
import { SessionStore } from '../../../core/session/session.store';
import { NO_PROJECTS } from '../../../core/session/session.types';
import { StatusPillComponent } from '../../../shared/ui/chips/status-pill.component';
import { DataTablePagerComponent } from '../../../shared/ui/data-table/data-table-pager.component';
import { SectionHeaderComponent } from '../../../shared/ui/page-header/section-header.component';
import { RequestStateComponent } from '../../../shared/ui/states/request-state.component';
import { SettingsPageCountsComponent } from '../settings-page-counts.component';
import { retryReadyFor } from '../settings-retry-ready';
import { settingsTabLink } from '../settings-tab-link';
import { AUDIT_ACTOR_TYPE_LABELS } from './actor-type-labels';
import { AuditExportComponent } from './audit-export.component';
import { AuditFailureComponent, retryAfterHidesMessage } from './audit-failure.component';
import { AuditRecentChangesComponent } from './audit-recent-changes.component';
import { AuditTableComponent } from './audit-table.component';
import {
  AUDIT_EXPORT_CAP,
  AuditStore,
  EMPTY_AUDIT_FILTERS,
  type AuditFilters,
} from './audit.store';
import { supportAccessOf } from './support-access';

@Component({
  selector: 'app-audit-page',
  imports: [
    FilterToolbarComponent,
    FieldHintComponent,
    FormsModule,
    RouterLink,
    HlmButton,
    HlmCardImports,
    HlmIcon,
    SettingsPageCountsComponent,
    AuditFailureComponent,
    AuditRecentChangesComponent,
    StatusPillComponent,
    DataTablePagerComponent,
    SectionHeaderComponent,
    HlmInput,
    HlmLabel,
    HlmSelectImports,
    RequestStateComponent,
    AuditTableComponent,
    AuditExportComponent,
  ],
  providers: [AuditStore],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './audit.page.html',
  host: {
    class:
      '@container grid min-w-0 grid-cols-[minmax(0,1fr)] gap-4 wrap-anywhere text-sm text-foreground [&_p]:m-0 [&_code]:font-mono',
    '[attr.data-audit-phase]': 'store.phase()',
  },
})
export class AuditPage {
  protected readonly store = inject(AuditStore);

  protected readonly session = inject(SessionStore);

  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly locale = inject(LOCALE_ID);
  private readonly query = toSignal(this.route.queryParamMap, { requireSync: true });
  private readonly toolbar = viewChild.required(FilterToolbarComponent);

  /**
   * The `audit` sidebar entry mounts this page directly under the app shell, so the page owns the
   * one `h1`; as a Settings tab the shell's `h1` ("Settings") is the page heading and this is an
   * `h2`. The route says which (`audit.routes.ts`), never the page guessing from its position.
   */
  protected readonly ownsPageHeading = this.route.snapshot.data['pageHeadingLevel'] === 1;

  protected readonly secondaryCount = computed(() => {
    const { actorType, objectType, projectId, from, to } = this.store.filters();
    return [actorType, objectType, projectId, from, to].filter(Boolean).length;
  });
  /** The current org's projects only: the store may briefly hold none while they load. */
  protected readonly orgProjects = computed(() => {
    const orgId = this.session.currentOrg()?.id;
    return this.session.projects().filter((project) => project.org_id === orgId);
  });
  protected readonly projectName = computed(() => {
    const id = this.store.filters().projectId;
    return this.orgProjects().find((project) => project.id === id)?.name ?? '';
  });
  protected readonly projectLabel = (value: unknown): string =>
    this.orgProjects().find((project) => project.id === value)?.name ?? this.copy.allProjects;
  protected readonly securityLink = computed(() => this.tabLink('security-events'));
  protected readonly supportLink = computed(() => this.tabLink('support-access'));

  protected readonly actorLabel = (value: unknown): string => {
    if (typeof value !== 'string' || !value) return this.copy.anyActor;
    return Object.hasOwn(AUDIT_ACTOR_TYPE_LABELS, value)
      ? AUDIT_ACTOR_TYPE_LABELS[value as keyof typeof AUDIT_ACTOR_TYPE_LABELS]
      : value;
  };
  protected readonly pageHeadingSize = 'page' as const;
  protected readonly subsectionHeadingSize = 'subsection' as const;
  protected readonly draft = signal<AuditFilters>({ ...EMPTY_AUDIT_FILTERS });
  protected readonly invalidRange = signal(false);
  protected readonly unappliedFilters = computed(() => {
    const draft = this.draft();
    const applied = this.store.filters();
    return (
      draft.actorType !== applied.actorType ||
      draft.action !== applied.action ||
      draft.objectType !== applied.objectType ||
      draft.projectId !== applied.projectId ||
      this.toIso(draft.from, applied.from) !== applied.from ||
      this.toIso(draft.to, applied.to) !== applied.to
    );
  });
  protected readonly filtered = computed(() =>
    Object.values(this.store.filters()).some((value) => value !== ''),
  );
  protected readonly status = computed<'loading' | 'ready' | 'error'>(() => {
    const phase = this.store.phase();
    return !this.session.currentOrg() || phase === 'idle' ? 'loading' : phase;
  });
  protected readonly retryReady = retryReadyFor(
    computed(() => this.store.pagingError() ?? this.store.loadError()),
  );
  protected readonly pagingAlert = this.store.pagingError;
  /** The load error's message, only where the shared Retry-After panel leaves it out. */
  protected readonly hiddenLoadMessage = computed(() => {
    const failure = this.store.loadError();
    return this.status() === 'error' && failure && retryAfterHidesMessage(failure)
      ? failure.message
      : null;
  });
  protected readonly viewing = signal(false);
  protected readonly heading = viewChild<ElementRef<HTMLHeadingElement>>('heading');
  protected fallbackHeading(): HTMLElement | null {
    return this.heading()?.nativeElement ?? null;
  }
  private readonly table = viewChild(AuditTableComponent);
  protected readonly copy = {
    title: $localize`:@@settings.audit.title:Audit log`,
    loading: $localize`:@@settings.audit.loading:Loading audit activity…`,
    description: $localize`:@@settings.audit.description:Trace administrative changes to an actor, request and immutable audit record.`,
    newestFirst: $localize`:@@settings.audit.newest-first:Newest first`,
    securityEvents: $localize`:@@settings.audit.security-link:Security events`,
    project: $localize`:@@settings.audit.project:Project`,
    allProjects: $localize`:@@settings.audit.all-projects:All projects`,
    projectHint: $localize`:@@settings.audit.project-hint:Only actions recorded with a project tag match; an empty result does not prove nothing happened.`,
    actorType: $localize`:@@settings.audit.actor-type:Actor type`,
    anyActor: $localize`:@@settings.audit.any-actor:Any actor`,
    user: AUDIT_ACTOR_TYPE_LABELS.user,
    ciProducer: AUDIT_ACTOR_TYPE_LABELS.ci_producer,
    agent: AUDIT_ACTOR_TYPE_LABELS.agent,
    operator: AUDIT_ACTOR_TYPE_LABELS.platform_operator,
    system: AUDIT_ACTOR_TYPE_LABELS.system,
    actorApi: AUDIT_ACTOR_TYPE_LABELS.api_token,
    action: $localize`:@@settings.audit.filter-action:Action`,
    objectType: $localize`:@@settings.audit.object-type:Object type`,
    actionHint: $localize`:@@settings.audit.action-hint:Use the exact action code, for example auth.login or run.create.`,
    objectHint: $localize`:@@settings.audit.object-hint:Use the exact object type, for example run or policy_revision.`,
    from: $localize`:@@settings.audit.from:From (inclusive)`,
    to: $localize`:@@settings.audit.to:To (exclusive)`,
    dateHint: $localize`:@@settings.audit.date-hint:Enter times in your local time zone; results and exports use UTC.`,
    filters: $localize`:@@settings.audit.filter-toggle:Filters`,
    apply: $localize`:@@settings.audit.apply:Apply filters`,
    clear: $localize`:@@settings.audit.clear:Clear filters`,
    rangeError: $localize`:@@settings.audit.range-error:Enter a valid time range with From no later than To.`,
    emptyTitle: $localize`:@@settings.audit.empty-title:No activity recorded`,
    emptyDescription: $localize`:@@settings.audit.empty-description:Audit events will appear here when activity is recorded.`,
    noMatchTitle: $localize`:@@settings.audit.no-match-title:No results match these filters`,
    noMatchDescription: $localize`:@@settings.audit.no-match-description:Clear or narrow the filters to review audit activity.`,
    loadingPage: $localize`:@@settings.audit.loading-page:Loading activity page…`,
  };
  protected readonly activity = $localize`:@@settings.audit-activity:Administrative activity`;
  protected readonly summary = computed(() => {
    const rows = this.store.rows();
    const supportCount = rows.reduce((n, row) => n + Number(supportAccessOf(row) !== null), 0);
    const project = this.projectName();
    return [
      {
        label: $localize`:@@settings.audit.recorded-activity:Recorded activity`,
        hint: $localize`:@@settings.audit-loaded-records:Loaded records`,
        value: formatNumber(rows.length, this.locale),
        icon: 'clock',
      },
      {
        label: $localize`:@@settings.audit.support:Support access`,
        hint: $localize`:@@settings.audit-loaded-support:Loaded support records`,
        value: formatNumber(supportCount, this.locale),
        icon: 'people',
      },
      {
        label: $localize`:@@settings.audit.export-bound:Export bound`,
        hint: $localize`:@@settings.audit-export-limit:Maximum rows per export`,
        value: formatNumber(AUDIT_EXPORT_CAP, this.locale),
        icon: 'folder',
      },
      {
        label: $localize`:@@settings.audit-record-scope:Record scope`,
        hint: project
          ? $localize`:@@settings.audit.scope-project-hint:Records tagged with this project`
          : (this.session.currentOrg()?.name ?? ''),
        value: project || $localize`:@@settings.audit.export-organization:Organization`,
        icon: 'shield',
      },
    ] as const;
  });

  constructor() {
    let lastOrg: string | undefined;
    let lastQuery: ParamMap | undefined;
    effect(() => {
      const org = this.session.currentOrg();
      const query = this.query();
      // Projects load after the org: track them only while the URL names one.
      const projects = query.has('project_id') ? this.orgProjects() : [];
      // Until the session publishes the read's answer it holds the placeholder, not an empty list.
      const waiting = query.has('project_id') && this.session.projects() === NO_PROJECTS;
      untracked(() => {
        if (!org) {
          lastOrg = undefined;
          this.draft.set({ ...EMPTY_AUDIT_FILTERS });
          this.store.clearScope();
          return;
        }
        // A session scope change without route navigation must not carry the former org's filters.
        const scopeChanged = lastOrg !== undefined && org.id !== lastOrg && query === lastQuery;
        const requested = scopeChanged ? { ...EMPTY_AUDIT_FILTERS } : auditFiltersFromQuery(query);
        // Loading the whole organization first would show rows the link did not ask for.
        if (requested.projectId !== '' && waiting) return;
        // Never send a project id that is not one of this organization's.
        const known = projects.some((project) => project.id === requested.projectId);
        const filters = known ? requested : { ...requested, projectId: '' };
        const rejected = !known && requested.projectId !== '';
        lastQuery = query;
        if ((scopeChanged && this.filtered()) || rejected) this.writeQuery(filters);
        if (org.id === lastOrg && sameFilters(filters, this.store.filters())) return;
        lastOrg = org.id;
        this.draft.set({
          ...filters,
          from: localDateTime(filters.from),
          to: localDateTime(filters.to),
        });
        this.invalidRange.set(false);
        this.table()?.resetScroll();
        this.store.resetExport();
        void this.store.load(org.id, filters);
      });
    });
  }

  private tabLink(id: 'security-events' | 'support-access'): readonly string[] | null {
    return settingsTabLink(this.session.currentOrg()?.id, id, (code) => this.session.has(code));
  }

  protected updateDraft(change: Partial<AuditFilters>): void {
    this.draft.update((draft) => ({ ...draft, ...change }));
    this.store.resetExport();
  }

  protected searchAction(): void {
    const filters = this.store.filters();
    this.draft.set({
      ...filters,
      action: this.draft().action,
      from: localDateTime(filters.from),
      to: localDateTime(filters.to),
    });
    this.apply();
  }

  protected apply(): void {
    const draft = this.draft();
    const applied = this.store.filters();
    const from = this.toIso(draft.from, applied.from);
    const to = this.toIso(draft.to, applied.to);
    if (from === null || to === null || (from && to && from > to)) {
      this.invalidRange.set(true);
      return;
    }
    this.invalidRange.set(false);
    const org = this.session.currentOrg();
    if (!org) return;
    this.toolbar().close();
    const filters = {
      ...draft,
      action: draft.action.slice(0, 128),
      objectType: draft.objectType.slice(0, 64),
      from,
      to,
    };
    if (sameFilters(filters, this.store.filters()) && this.store.page() > 1)
      void this.store.load(org.id, filters);
    this.writeQuery(filters);
  }

  private writeQuery(filters: AuditFilters): void {
    void this.router.navigate([], {
      relativeTo: this.route,
      queryParamsHandling: 'merge',
      queryParams: {
        actor_type: filters.actorType || null,
        action: filters.action || null,
        object_type: filters.objectType || null,
        project_id: filters.projectId || null,
        from: filters.from || null,
        to: filters.to || null,
      },
    });
  }

  protected clear(): void {
    this.draft.set({ ...EMPTY_AUDIT_FILTERS });
    this.apply();
  }

  protected reload(): void {
    const org = this.session.currentOrg();
    if (org) {
      this.table()?.resetScroll();
      void this.store.load(org.id);
    }
  }

  protected async previous(): Promise<void> {
    await this.navigate('previous');
  }

  protected async next(): Promise<void> {
    await this.navigate('next');
  }

  protected async retryPage(): Promise<void> {
    if (this.retryReady()) await this.navigate('retryPage');
  }

  protected async changePageSize(size: number): Promise<void> {
    const org = this.session.currentOrg();
    if (!org) return;
    await this.store.setPageSize(org.id, size);
    if (this.session.currentOrg()?.id !== org.id) return;
    this.table()?.resetScroll();
    // The shared pager hands focus to its range when it removes its controls; focusing the heading here would override that.
    const controlsRemain =
      this.store.hasNext() || this.store.page() > 1 || this.store.pageSize() > 20;
    if (controlsRemain) this.heading()?.nativeElement.focus();
  }

  private async navigate(direction: 'next' | 'previous' | 'retryPage'): Promise<void> {
    const org = this.session.currentOrg();
    if (!org) return;
    const filters = this.store.filters();
    await this.store[direction](org.id);
    if (
      this.session.currentOrg()?.id === org.id &&
      this.store.filters() === filters &&
      !this.store.pagingError()
    )
      this.focusRows();
  }
  private focusRows(): void {
    this.table()?.resetScroll();
    this.heading()?.nativeElement.focus();
  }
  private toIso(value: string, applied: string): string | null {
    if (!value) return '';
    // Preserve an unchanged instant even in the repeated hour when local daylight saving ends.
    if (value === localDateTime(applied)) return applied;
    const date = new Date(value);
    return Number.isNaN(date.getTime()) ? null : date.toISOString();
  }
}

function auditFiltersFromQuery(query: ParamMap): AuditFilters {
  const actor = query.get('actor_type') ?? '';
  return {
    actorType: Object.hasOwn(AUDIT_ACTOR_TYPE_LABELS, actor)
      ? (actor as AuditFilters['actorType'])
      : '',
    action: (query.get('action') ?? '').slice(0, 128),
    objectType: (query.get('object_type') ?? '').slice(0, 64),
    projectId: query.get('project_id') ?? '',
    ...canonicalRange(query.get('from'), query.get('to')),
  };
}

function sameFilters(a: AuditFilters, b: AuditFilters): boolean {
  return (
    a.actorType === b.actorType &&
    a.action === b.action &&
    a.objectType === b.objectType &&
    a.projectId === b.projectId &&
    a.from === b.from &&
    a.to === b.to
  );
}

function canonicalDate(value: string | null): string {
  if (!value) return '';
  const date = new Date(value);
  return Number.isNaN(date.getTime()) ? '' : date.toISOString();
}

// apply() refuses a reversed range; dropping it here keeps the URL from seeding a query apply() would reject.
function canonicalRange(from: string | null, to: string | null): { from: string; to: string } {
  const start = canonicalDate(from);
  const end = canonicalDate(to);
  return start && end && start > end ? { from: '', to: '' } : { from: start, to: end };
}

function localDateTime(value: string): string {
  if (!value) return '';
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) return '';
  return new Date(date.getTime() - date.getTimezoneOffset() * 60_000).toISOString().slice(0, -1);
}
