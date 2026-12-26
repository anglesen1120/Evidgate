import { ComponentHarness } from '@angular/cdk/testing';
import { LOCALE_ID, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import type {
  AiCreditView,
  AuthoringTreeResponse,
  IngestTokenListResponse,
  ManualCaseListItemDto,
  ManualCaseListResponse,
  ManualRunListResponse,
  PolicyActivationStateDto,
  RunSummary,
} from '@evidgate/sdk';
import { vi } from 'vitest';
import type { ApiError } from '../../core/http/api-error';
import { SessionStore } from '../../core/session/session.store';
import { ENTRY_ACTIVE } from '../../shell/nav/entry-active';
import { NavViewService } from '../../shell/nav/nav-view';
import type { NavGroupView } from '../../shell/nav/nav.models';
import { ProjectDashboardStore } from './dashboard/project-dashboard.store';
import { ProjectOverviewPage } from './overview.page';

export class OverviewHarness extends ComponentHarness {
  static hostSelector = 'app-project-overview';
  readonly widgets = this.locatorForAll(
    '[data-dashboard-kpis], [data-dashboard-trend], [data-dashboard-recent], [data-dashboard-attention], [data-dashboard-authoring], [data-dashboard-usage], [data-dashboard-activity]',
  );
  readonly text = async () => (await this.host()).text();
  readonly runViews = this.locatorForAll('[data-dashboard-run-view]');
  readonly subjects = this.locatorForAll('app-dashboard-runs bdi');
  readonly registerCopy = this.locatorForAll('app-dashboard-runs app-copyable-identifier');
  readonly subjectTime = this.locatorFor('app-dashboard-runs time:not([title])');
  readonly strips = this.locatorForAll('[data-dashboard-kpis] dl');
  readonly readings = this.locatorForAll('[data-dashboard-kpis] dd');
  readonly totals = this.locatorForAll('[role="toolbar"] button .trend-total');
  readonly failureLabel = this.locatorFor('[data-dashboard-failures] dt');
  readonly failureValue = this.locatorFor('[data-dashboard-failures] app-number-value');
  readonly failureDescription = this.locatorFor('[data-dashboard-failures] p');
  readonly attentionMetrics = this.locatorForAll('[data-dashboard-attention] app-dashboard-metric');
  readonly emptyIcons = this.locatorForAll('app-empty-pattern hlm-icon path');
  readonly incidents = this.locatorFor('[data-dashboard-incidents]');
  readonly incidentControls = this.locatorForAll('[data-dashboard-incidents] button');
  readonly incidentErrors = this.locatorForAll(
    '[data-dashboard-incidents] app-error-pattern, [data-dashboard-incidents] [role="alert"]',
  );
  readonly title = this.locatorFor('h1');
  readonly subtitle = this.locatorFor('app-page-header .header-description');
  readonly browse = this.locatorForOptional('[data-dashboard-browse-cases]');
  readonly credit = this.locatorFor('[data-dashboard-credit]');
  readonly creditRetry = this.locatorFor('[data-dashboard-credit] app-error-pattern button');
  readonly usageSummary = this.locatorFor('[data-dashboard-usage-summary]');
  readonly drafts = this.locatorFor('[data-dashboard-drafts]');
  readonly shortcuts = this.locatorForAll('[data-dashboard-shortcuts] a');
  readonly usageLinks = this.locatorForAll('[data-dashboard-usage-links] a');
  readonly setupLink = this.locatorForOptional('[data-dashboard-setup] a');
  readonly tokens = this.locatorForAll('[data-dashboard-credentials] li');
  readonly tokenNames = this.locatorForAll('[data-dashboard-credentials] li h3');
  readonly tokensOmitted = this.locatorForOptional('[data-dashboard-tokens-omitted]');
  readonly tokenListLink = this.locatorForOptional('[data-dashboard-credentials] a');
  readonly setupPanel = this.locatorForOptional('[data-dashboard-setup]');
  readonly policy = this.locatorForOptional('[data-dashboard-policy] dd');
  readonly tree = this.locatorFor('[data-dashboard-tree]');
  readonly headers = this.locatorForAll('app-dashboard-runs th');
  readonly completeness = this.locatorForAll('app-dashboard-runs app-evidence-badge');
  readonly decisions = this.locatorForAll('app-dashboard-runs app-decision-chip');
  readonly register = this.locatorFor('app-dashboard-runs');
}

export class InspectLinkHarness extends ComponentHarness {
  static readonly hostSelector = '[data-dashboard-run-inspect]';
}

const ORG_PROJECT = ['/orgs', 'o1', 'projects', 'p1'];
function nav(...ids: string[]): NavGroupView[] {
  return [
    {
      id: 'authoring',
      label: 'Authoring',
      items: ids.map((id) => ({ id, label: id, icon: 'list', link: [...ORG_PROJECT, id] })),
    },
  ];
}
export function manualCase(state: ManualCaseListItemDto['state']): ManualCaseListItemDto {
  return {
    case_id: `case-${state}`,
    code: 'SHOP-1',
    checklist_item_id: 'item-1',
    node_id: 'n1',
    title: 'Pays',
    priority: 'medium',
    state,
    version: 1,
    linked_live_count: 0,
    linked_case_ids: [],
  };
}

function read<T>(value: T) {
  return {
    value: signal<T | undefined>(value),
    visible: signal(true),
    loading: signal(false),
    error: signal<ApiError | null>(null),
    reload: vi.fn(),
  };
}
export const RUN: RunSummary = {
  run_id: 'run-1',
  state: 'collecting',
  created_at: '2026-11-23T09:00:00Z',
  completeness: null,
  parent_run_id: null,
  rerun_scope: null,
  unverified_ref: false,
  decision: null,
  ref: {
    name: 'main',
    kind: 'branch',
    pr_number: null,
    head_sha: null,
    base_sha: null,
    trigger_event: 'push',
    is_fork: false,
  },
};

export const CREDIT: AiCreditView = {
  balance_micro: 1_240_000_000,
  reserved_micro: 0,
  period_cap_micro: 2_000_000_000,
  period_spent_micro: 637_500_000,
  period_start: '2026-11-01',
  unavailable_reason: null,
  usage: [],
  usage_by_action: [],
};

interface Options {
  readonly navIds?: readonly string[];
  readonly runsOpen?: boolean;
  readonly secretsOpen?: boolean;
  readonly permissions?: readonly string[];
  readonly locale?: string;
}

export function mount(
  rows: readonly RunSummary[] = [RUN],
  complete = true,
  allowed = true,
  options: Options = {},
) {
  const page = { items: [], next_cursor: null };
  const currentProject = signal<{ id: string; name: string; slug: string } | null>({
    id: 'p1',
    name: 'Project A',
    slug: 'a',
  });
  const store = {
    runs: read({ items: rows, complete }),
    waivers: read(page),
    quarantine: read(page),
    cases: read<ManualCaseListResponse>(page),
    tree: read<AuthoringTreeResponse>(page),
    changes: read(page),
    usage: read({ metrics: [], period: '2026-11', project: null, next_cursor: null }),
    audit: read(page),
    credit: read(CREDIT),
    tokens: read<IngestTokenListResponse>(page),
    manualRuns: read<ManualRunListResponse>({ items: [], next_cursor: null }),
    policy: read<PolicyActivationStateDto | null>(null),
    decisionsVisible: signal(true),
  };
  if (!allowed)
    for (const value of Object.values(store)) if ('visible' in value) value.visible.set(false);
  TestBed.configureTestingModule({
    providers: [
      provideRouter([]),
      {
        provide: SessionStore,
        useValue: {
          currentProject,
          currentOrg: signal({ id: 'o1', name: 'Organization A' }),
          has: (permission: string) =>
            allowed && (options.permissions ?? ['healing:triage']).includes(permission),
        },
      },
      { provide: NavViewService, useValue: { groups: signal(nav(...(options.navIds ?? []))) } },
      {
        provide: ENTRY_ACTIVE,
        useValue: (id: string) =>
          (id === 'secrets' ? options.secretsOpen : options.runsOpen) === true,
      },
      { provide: LOCALE_ID, useValue: options.locale ?? 'en-US' },
    ],
  });
  TestBed.overrideComponent(ProjectOverviewPage, {
    set: { providers: [{ provide: ProjectDashboardStore, useValue: store }] },
  });
  const fixture = TestBed.createComponent(ProjectOverviewPage);
  return { fixture, store, currentProject };
}
