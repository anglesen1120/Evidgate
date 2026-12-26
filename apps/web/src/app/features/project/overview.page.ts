import { NgTemplateOutlet, formatDate, formatNumber } from '@angular/common';
import {
  ChangeDetectionStrategy,
  Component,
  computed,
  inject,
  linkedSignal,
  LOCALE_ID,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import { HlmButton } from '@evidgate/ui/button';
import { SessionStore } from '../../core/session/session.store';
import { PageHeaderImports } from '../../shared/ui/page-header';
import { EmptyPatternComponent } from '../../shared/ui/states/empty-pattern.component';
import { DashboardWidgetComponent } from '../../shared/ui/dashboard/dashboard-widget.component';
import {
  DashboardKpiComponent,
  type DashboardMetric,
} from '../../shared/ui/dashboard/dashboard-kpi.component';
import { retryWithDashboardFocus } from '../../shared/ui/dashboard/dashboard-retry-focus';
import { ErrorPatternComponent } from '../../shared/ui/states/error-pattern.component';
import { LoadingPatternComponent } from '../../shared/ui/states/loading-pattern.component';
import { DashboardMeterComponent } from '../../shared/ui/dashboard/dashboard-meter.component';
import { DashboardActivityComponent } from '../../shared/ui/dashboard/dashboard-activity.component';
import {
  DecisionTrendComponent,
  type DashboardTrendPoint,
} from '../../shared/ui/dashboard/decision-trend.component';
import { AbsoluteTimeComponent } from '../../shared/time/absolute-time.component';
import { shortDateFormat } from '../../shared/time/short-date-format';
import { StatusPillComponent, type StatusTone } from '../../shared/ui/chips/status-pill.component';
import { creditDecimal } from '../../shared/ui/authoring/credit-amount';
import { escapeFormatChars } from '../../shared/ui/values/ref-name-display';
import { ENTRY_ACTIVE } from '../../shell/nav/entry-active';
import { NavViewService } from '../../shell/nav/nav-view';
import { ProjectDashboardStore } from './dashboard/project-dashboard.store';
import { DASHBOARD_COPY } from './dashboard/dashboard.copy';
import { DashboardRunsComponent } from './dashboard/dashboard-runs.component';
import { DashboardManualRunsComponent } from './dashboard/dashboard-manual-runs.component';
import { DashboardMetricComponent } from './dashboard/dashboard-metric.component';
import {
  decisionsByDay,
  expiringWaivers,
  recentFailures,
  runCounts,
  sampleRuns,
} from './dashboard/dashboard-summary';

/** How many ingest tokens the overview lists; the rest are in the secrets settings. */
const TOKENS_SHOWN = 5;

/** `creditDecimal` with the locale's separators; every fraction digit is kept, so nothing rounds. */
function localizedCredit(micro: number, locale: string): string {
  const [whole = '0', fraction] = creditDecimal(Math.abs(micro)).split('.');
  const grouped = `${micro < 0 ? '-' : ''}${formatNumber(Number(whole), locale)}`;
  // The second character of a formatted 0.1 is the locale's decimal separator.
  return fraction ? `${grouped}${formatNumber(0.1, locale).charAt(1)}${fraction}` : grouped;
}

@Component({
  selector: 'app-project-overview',
  imports: [
    HlmButton,
    RouterLink,
    NgTemplateOutlet,
    PageHeaderImports,
    EmptyPatternComponent,
    DashboardWidgetComponent,
    DashboardKpiComponent,
    ErrorPatternComponent,
    LoadingPatternComponent,
    DashboardMeterComponent,
    DecisionTrendComponent,
    DashboardRunsComponent,
    DashboardManualRunsComponent,
    DashboardMetricComponent,
    DashboardActivityComponent,
    AbsoluteTimeComponent,
    StatusPillComponent,
  ],
  providers: [ProjectDashboardStore],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0 font-sans text-foreground' },
  templateUrl: './overview.page.html',
  styleUrl: './overview.page.css',
})
export class ProjectOverviewPage {
  protected readonly store = inject(ProjectDashboardStore);
  private readonly session = inject(SessionStore);
  private readonly locale = inject(LOCALE_ID);
  private readonly nav = inject(NavViewService);
  private readonly entryActive = inject(ENTRY_ACTIVE);
  protected readonly copy = DASHBOARD_COPY;
  protected readonly escape = escapeFormatChars;
  private readonly navItems = computed(() => this.nav.groups().flatMap((group) => group.items));
  /** The route prefix of a run, or `null` while the run screens are not open in this build. */
  protected readonly runLink = computed(() => {
    const org = this.session.currentOrg();
    const project = this.project();
    if (!org || !project || !this.entryActive('runs')) return null;
    return ['/orgs', org.id, 'projects', project.id, 'runs'];
  });
  readonly project = this.session.currentProject;
  protected readonly manualRunsLink = computed(() => {
    const org = this.session.currentOrg();
    const project = this.project();
    if (!org || !project) return null;
    return ['/orgs', org.id, 'projects', project.id, 'authoring', 'manual-runs'];
  });
  /** Only with a run to show or a read that failed; the last answer holds while it reloads. */
  protected readonly manualRunsShown = linkedSignal<{ loading: boolean; wanted: boolean }, boolean>(
    {
      source: () => {
        const read = this.store.manualRuns;
        const found = (read.value()?.items.length ?? 0) > 0;
        return { loading: read.loading(), wanted: read.error() !== null || found };
      },
      computation: ({ loading, wanted }, previous) =>
        loading ? (previous?.value ?? false) : wanted,
    },
  );
  protected readonly context = computed(() =>
    [this.project()?.name, this.session.currentOrg()?.name].filter(Boolean).join(' · '),
  );
  protected readonly rows = computed(() => sampleRuns(this.store.runs.value()));
  protected readonly counts = computed(() => runCounts(this.rows(), this.store.decisionsVisible()));
  protected readonly latest = computed(() => this.rows().slice(-5).reverse());
  /** Without CI runs the manual runs lead, so a finished one is seen without scrolling. */
  protected readonly manualRunsPlace = computed(() => {
    if (!this.store.manualRuns.visible() || !this.manualRunsShown()) return null;
    const runs = this.store.runs;
    const empty = runs.visible() && !runs.loading() && !runs.error() && this.rows().length === 0;
    return empty ? 'first' : 'after-runs';
  });
  protected readonly retryBlock = retryWithDashboardFocus;
  protected readonly primaryAction = computed(
    () => this.navEntries(['runs', 'onboarding', 'authoring'])[0],
  );
  protected readonly browseCases = computed(() => {
    if (this.primaryAction()?.id === 'authoring') return undefined;
    return this.navEntries(['authoring'])[0];
  });
  protected readonly shortcuts = computed(() =>
    this.navEntries(['authoring', 'pending-changes', 'generation']),
  );
  protected readonly usageLinks = computed(() => this.navEntries(['quota', 'ai-settings']));
  /** The newest ingest tokens, newest first; past its expiry a token reads expired. */
  protected readonly tokens = computed(() => {
    const now = Date.now();
    const newest = [...(this.store.tokens.value()?.items ?? [])]
      .sort((a, b) => Date.parse(b.created_at) - Date.parse(a.created_at))
      .slice(0, TOKENS_SHOWN);
    return newest.map((token) => {
      const past = !!token.expires_at && Date.parse(token.expires_at) <= now;
      const status = past && token.status === 'active' ? 'expired' : token.status;
      const tone: StatusTone =
        status === 'active' ? 'success' : status === 'expired' ? 'danger' : 'neutral';
      return { ...token, tone, label: this.copy.tokenStatus[status] };
    });
  });
  /** What the token list leaves out; `null` when it shows every token of the project. */
  protected readonly tokensOmitted = computed(() => {
    const page = this.store.tokens.value();
    if (!page) return null;
    const total = formatNumber(page.items.length, this.locale);
    if (page.next_cursor)
      return $localize`:@@project.dashboard.tokens-truncated:Only the first ${total}:total: tokens (oldest first) were considered, so newer tokens may be missing.`;
    if (page.items.length <= TOKENS_SHOWN) return null;
    const shown = formatNumber(TOKENS_SHOWN, this.locale);
    return $localize`:@@project.dashboard.tokens-newest:Showing the ${shown}:shown: newest of ${total}:total: tokens.`;
  });
  /** The secrets settings, or `null` while the caller cannot open them in this build. */
  protected readonly tokenListLink = computed(() => {
    const org = this.session.currentOrg();
    if (!org || !this.session.has('ingest_token:read') || !this.entryActive('secrets')) return null;
    return ['/orgs', org.id, 'settings', 'secrets'];
  });
  /** The activated release policy's mode; unset until the read answers. */
  protected readonly policy = computed(() => {
    const activation = this.store.policy.value();
    if (activation === undefined) return null;
    if (activation === null) return { tone: 'neutral' as const, label: this.copy.noPolicy };
    const tone: StatusTone = activation.mode === 'advisory' ? 'warning' : 'info';
    return { tone, label: this.copy.policyMode[activation.mode] };
  });
  /** This project's setup; step 2 holds its CI token and connection health. */
  protected readonly setupLink = computed(() => {
    const entry = this.navEntries(['onboarding'])[0];
    const project = this.project();
    return entry && project ? [...entry.link, project.id] : null;
  });
  protected readonly roots = computed(() => this.store.tree.value()?.items ?? []);
  protected readonly drafts = computed(
    () => this.store.cases.value()?.items.filter((row) => row.state === 'draft').length ?? null,
  );
  protected readonly credit = computed(() => {
    const view = this.store.credit.value();
    if (!view) return null;
    if (view.unavailable_reason === 'no_ai_credit_account')
      return { used: null, cap: null, text: this.copy.noCreditAccount };
    const { balance_micro: balance, period_spent_micro: spent, period_cap_micro: cap } = view;
    if (balance === null || spent === null)
      return { used: null, cap: null, text: this.copy.unavailable };
    const available = localizedCredit(balance, this.locale);
    const used = localizedCredit(spent, this.locale);
    const text =
      cap === null
        ? $localize`:@@project.dashboard.credit-no-cap:${available}:available: credits available · ${used}:used: used this month · No monthly ceiling`
        : $localize`:@@project.dashboard.credit-used:${available}:available: credits available · ${used}:used: of ${localizedCredit(cap, this.locale)}:cap: used this month`;
    return { used: spent, cap, text };
  });
  protected readonly registerScope = computed(() => {
    if (!this.store.runs.value() || !this.latest().length) return '';
    const count = formatNumber(this.latest().length, this.locale);
    return this.store.runs.value()?.complete
      ? $localize`:@@project.dashboard.register-recent:Showing the ${count}:count: most recent runs in the sample.`
      : $localize`:@@project.dashboard.register-loaded:Showing ${count}:count: runs from the oldest loaded pages.`;
  });
  protected readonly recentTitle = computed(() =>
    this.store.runs.value()?.complete === false
      ? $localize`:@@project.dashboard.loaded-runs:Loaded runs (not the latest)`
      : this.copy.runs,
  );
  protected readonly metrics = computed<readonly DashboardMetric[]>(() => {
    const sample = this.store.runs.value();
    const counts = this.counts();
    const total = formatNumber(counts.total, this.locale);
    const detail = !sample
      ? ''
      : !sample.complete
        ? $localize`:@@project.dashboard.sample-partial:Oldest pages only; newer runs are not loaded.`
        : sample.items.length > counts.total
          ? $localize`:@@project.dashboard.sample-latest:Latest ${total}:total: runs`
          : $localize`:@@project.dashboard.sample-loaded:Loaded sample`;
    return [
      { id: 'runs', label: this.recentTitle(), value: sample ? counts.total : null, detail },
      ...(this.store.decisionsVisible()
        ? (['pass', 'fail', 'inconclusive'] as const).map((id) => {
            const count = formatNumber(counts[id], this.locale);
            return {
              id,
              label: id.toUpperCase(),
              value: !sample
                ? null
                : !counts.total
                  ? this.copy.noData
                  : `${formatNumber((counts[id] / counts.total) * 100, this.locale, '1.0-1')}%`,
              detail: sample
                ? $localize`:@@project.dashboard.sample-fraction:${count}:count: / ${total}:total: runs`
                : '',
            };
          })
        : []),
      {
        id: 'collecting',
        label: this.copy.collecting,
        value: sample ? counts.collecting : null,
        detail: sample ? $localize`:@@project.dashboard.sample-of:Of ${total}:total: runs` : '',
      },
    ];
  });
  protected readonly trend = computed<readonly DashboardTrendPoint[]>(() =>
    decisionsByDay(this.rows(), this.store.decisionsVisible()).map((day) => ({
      id: day.day,
      label: formatDate(`${day.day}T00:00:00Z`, shortDateFormat(this.locale), this.locale, 'UTC'),
      segments: [
        ...(this.store.decisionsVisible()
          ? [
              { id: 'pass', label: 'PASS', value: day.pass, tone: 'success' as const },
              { id: 'fail', label: 'FAIL', value: day.fail, tone: 'danger' as const },
              {
                id: 'inconclusive',
                label: 'INCONCLUSIVE',
                value: day.inconclusive,
                tone: 'neutral' as const,
              },
            ]
          : []),
        { id: 'pending', label: this.copy.pending, value: day.pending, tone: 'neutral' as const },
      ],
    })),
  );
  protected readonly failures = computed(() =>
    this.store.runs.value()?.complete === true ? recentFailures(this.rows(), Date.now()) : null,
  );
  protected readonly failureContext = computed(() => {
    if (this.failures() === null) return this.copy.failuresUnavailable;
    const total = formatNumber(this.counts().fail, this.locale);
    return $localize`:@@project.dashboard.failure-scope:Sampled FAILs in the last 7 days; ${total}:total: FAIL across the sample.`;
  });
  protected readonly waivers = computed(() =>
    expiringWaivers(this.store.waivers.value()?.items ?? [], Date.now()),
  );
  protected readonly quarantines = computed(
    () =>
      this.store.quarantine.value()?.items.filter((row) => row.state === 'active').length ?? null,
  );
  protected readonly noUsage = computed(() => this.store.usage.value()?.metrics.length === 0);
  protected readonly checklist = computed(
    () =>
      this.store.tree.value()?.items.reduce((total, node) => total + node.item_count, 0) ?? null,
  );

  /** The named navigation entries the caller can open, in the order named. */
  private navEntries(ids: readonly string[]) {
    const items = this.navItems();
    return ids.flatMap((id) => items.find((item) => item.id === id) ?? []);
  }
  protected readonly incidentsVisible = computed(() => this.session.has('healing:triage'));
  protected readonly attentionVisible = computed(
    () =>
      (this.store.runs.visible() && this.store.decisionsVisible()) ||
      this.store.waivers.visible() ||
      this.store.quarantine.visible() ||
      this.incidentsVisible(),
  );
  protected readonly authoringVisible = computed(
    () => this.store.cases.visible() || this.store.tree.visible() || this.store.changes.visible(),
  );
  protected readonly anyVisible = computed(
    () =>
      this.store.runs.visible() ||
      this.attentionVisible() ||
      this.authoringVisible() ||
      this.store.usage.visible() ||
      this.store.credit.visible() ||
      this.store.audit.visible(),
  );
  protected readonly ai = computed(() =>
    this.store.usage.value()?.metrics.find((metric) => metric.metric === 'ai_tokens'),
  );
  protected readonly results = computed(() =>
    this.store.usage.value()?.metrics.find((metric) => metric.metric === 'results'),
  );
  protected readonly quotaDescription = computed(() => {
    const metric = this.results();
    if (metric?.used === null || metric?.used === undefined) return this.copy.unavailable;
    const used = formatNumber(metric.used, this.locale);
    if (metric.limit === null)
      return $localize`:@@project.dashboard.quota-no-limit:${used}:used: results used · Limit unavailable`;
    const limit = formatNumber(metric.limit, this.locale);
    return $localize`:@@project.dashboard.quota-used:${used}:used: of ${limit}:limit: results used`;
  });
  protected readonly aiDescription = computed(() => {
    const metric = this.ai();
    if (metric?.used === null || metric?.used === undefined) return this.copy.notMetered;
    const used = formatNumber(metric.used, this.locale);
    if (metric.limit === null)
      return $localize`:@@project.dashboard.ai-no-limit:${used}:used: tokens used · Limit unavailable`;
    const limit = formatNumber(metric.limit, this.locale);
    return $localize`:@@project.dashboard.ai-used:${used}:used: of ${limit}:limit: tokens used`;
  });
}
