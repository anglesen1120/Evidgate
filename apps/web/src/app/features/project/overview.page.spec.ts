import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { By } from '@angular/platform-browser';
import type { RunSummary } from '@evidgate/sdk';
import { HlmIcon } from '@evidgate/ui/icon';
import {
  CREDIT,
  InspectLinkHarness,
  manualCase,
  mount,
  OverviewHarness,
  RUN,
} from './overview.page.test-support';

describe('ProjectOverviewPage dashboard', () => {
  afterEach(() => vi.restoreAllMocks());

  it('renders all seven independent widgets without treating collecting as PASS', async () => {
    const { fixture } = mount();
    const harness = await TestbedHarnessEnvironment.harnessForFixture(fixture, OverviewHarness);
    expect(await harness.widgets()).toHaveLength(7);
    expect(await harness.text()).toContain('Still collecting');
    expect(await harness.text()).toContain('0%');
    expect(await harness.text()).toContain('Not evaluated');
    expect(await harness.runViews()).toHaveLength(1);
  });

  it('identifies runs by safe reference names and keeps identifiers out of the register', async () => {
    const { fixture } = mount([{ ...RUN, ref: { ...RUN.ref, name: 'main\u202E' } }]);
    const harness = await TestbedHarnessEnvironment.harnessForFixture(fixture, OverviewHarness);
    expect(await (await harness.subjects())[0]!.text()).toBe('main⟨U+202E⟩');
    expect(await harness.registerCopy()).toHaveLength(0);
  });

  it('uses the absolute creation time as the subject when the run has no reference', async () => {
    const { fixture } = mount([{ ...RUN, ref: { ...RUN.ref, name: null } }]);
    const harness = await TestbedHarnessEnvironment.harnessForFixture(fixture, OverviewHarness);
    expect(await (await harness.subjectTime()).getAttribute('datetime')).toBe(RUN.created_at);
    expect(await harness.registerCopy()).toHaveLength(0);
  });

  it('scopes capped counts to the latest 100 even when all source pages loaded', async () => {
    vi.spyOn(Date, 'now').mockReturnValue(Date.parse('2026-11-24T12:00:00Z'));
    const rows = Array.from({ length: 101 }, (_, i): RunSummary => ({
      ...RUN,
      run_id: `run-${i}`,
      decision: i === 0 ? 'FAIL' : 'PASS',
    }));
    const { fixture } = mount(rows);
    const harness = await TestbedHarnessEnvironment.harnessForFixture(fixture, OverviewHarness);
    expect(await (await harness.readings())[0]!.text()).toMatch(/latest 100/i);
    expect(await (await harness.failureValue()).text()).toBe('0');
  });

  it('distinguishes dated counts, the entire sample and the last seven days', async () => {
    vi.spyOn(Date, 'now').mockReturnValue(Date.parse('2026-11-24T12:00:00Z'));
    const decisions = (pass: number, fail: number, inconclusive: number) => [
      ...Array<NonNullable<RunSummary['decision']>>(pass).fill('PASS'),
      ...Array<NonNullable<RunSummary['decision']>>(fail).fill('FAIL'),
      ...Array<NonNullable<RunSummary['decision']>>(inconclusive).fill('INCONCLUSIVE'),
    ];
    const rows = [decisions(1, 1, 1), decisions(18, 7, 5)].flatMap((day, index) =>
      day.map((decision, i) => ({
        ...RUN,
        run_id: `${index}-${i}`,
        created_at: `2026-11-${index ? '23' : '15'}T00:00:00Z`,
        decision,
      })),
    );
    const { fixture } = mount(rows);
    const harness = await TestbedHarnessEnvironment.harnessForFixture(fixture, OverviewHarness);
    expect(await harness.strips()).toHaveLength(1);
    const readings = await Promise.all((await harness.readings()).map((item) => item.text()));
    expect(readings.slice(1, 4)).toEqual([
      expect.stringMatching(/57\.6%.*19\s*\/\s*33/s),
      expect.stringMatching(/24\.2%.*8\s*\/\s*33/s),
      expect.stringMatching(/18\.2%.*6\s*\/\s*33/s),
    ]);
    expect(await Promise.all((await harness.totals()).map((total) => total.text()))).toEqual([
      '3',
      '30',
    ]);
    expect(await (await harness.failureValue()).text()).toBe('7');
    expect(await (await harness.failureDescription()).text()).toMatch(/7 days.*8/s);
    expect(await harness.runViews()).toHaveLength(5);
  });

  it('shows incidents as neutral unavailable text without an error or retry control', async () => {
    const { fixture } = mount();
    const harness = await TestbedHarnessEnvironment.harnessForFixture(fixture, OverviewHarness);
    expect(await (await harness.incidents()).text()).toBe('Incidents Not available yet');
    expect(await harness.incidentControls()).toHaveLength(0);
    expect(await harness.incidentErrors()).toHaveLength(0);
  });

  it('keeps the overview title and both project and organization context', async () => {
    const { fixture } = mount();
    const harness = await TestbedHarnessEnvironment.harnessForFixture(fixture, OverviewHarness);
    expect(await (await harness.title()).text()).toBe('Project overview');
    expect(await (await harness.subtitle()).text()).toBe('Project A · Organization A');
  });

  it('distinguishes successful empty runs from unavailable usage and hides denied widgets', async () => {
    const { fixture } = mount([]);
    const harness = await TestbedHarnessEnvironment.harnessForFixture(fixture, OverviewHarness);
    expect(await harness.text()).toContain('No runs yet.');
    expect(await harness.text()).toContain('No usage metrics returned.');
    expect(await harness.text()).toContain('No data');
    expect(await harness.runViews()).toHaveLength(0);
    expect(
      await Promise.all((await harness.emptyIcons()).map((path) => path.getAttribute('d'))),
    ).toEqual([
      'M4 20V4M4 20h16M8 16v-4M12 16V8M16 16v-6',
      'M5 3h14v18H5z M10 8l5 4-5 4z',
      'M4 20V4M4 20h16M8 16v-4M12 16V8M16 16v-6',
      // The inbox of the credential widget, which has no token to list.
      'M22 12h-6l-2 3h-4l-2-3H2',
      'm5.45 5.11-3.45 6.89v6a2 2 0 0 0 2 2h16a2 2 0 0 0 2-2v-6l-3.45-6.89A2 2 0 0 0 16.76 4H7.24a2 2 0 0 0-1.79 1.11z',
      'M7 4h10v16H7zM10 8h4M10 12h4M10 16h4',
    ]);
  });

  it('labels truncated ascending run pages as not latest instead of recent', async () => {
    const { fixture } = mount([RUN], false);
    const harness = await TestbedHarnessEnvironment.harnessForFixture(fixture, OverviewHarness);
    expect(await (await harness.readings())[0]?.text()).toMatch(/oldest pages/i);
    expect(await harness.text()).not.toContain('Recent runs');
  });

  it.each<{ decision: Exclude<RunSummary['decision'], undefined>; count: string }>([
    { decision: null, count: '0' },
    { decision: 'FAIL', count: '1' },
  ])(
    'withholds New FAILs for incomplete $decision samples and restores $count when complete',
    async ({ decision, count }) => {
      vi.spyOn(Date, 'now').mockReturnValue(Date.parse('2026-11-23T12:00:00Z'));
      const rows = [{ ...RUN, decision }];
      const { fixture, store } = mount(rows, false);
      const harness = await TestbedHarnessEnvironment.harnessForFixture(fixture, OverviewHarness);
      const otherMetricText = await Promise.all(
        (await harness.attentionMetrics()).slice(1).map((metric) => metric.text()),
      );

      expect(await (await harness.failureLabel()).text()).toBe('New FAILs');
      expect(await (await harness.failureValue()).text()).toBe('Number unavailable');
      expect(await (await harness.failureDescription()).text()).toBe(
        'Not available (latest runs not loaded)',
      );

      store.runs.value.set({ items: rows, complete: true });

      expect(await (await harness.failureLabel()).text()).toBe('New FAILs');
      expect(await (await harness.failureValue()).text()).toBe(count);
      expect(
        await Promise.all(
          (await harness.attentionMetrics()).slice(1).map((metric) => metric.text()),
        ),
      ).toEqual(otherMetricText);
    },
  );

  it('withholds New FAILs when run sample completeness is unknown', async () => {
    const { fixture, store } = mount();
    store.runs.value.set(undefined);
    const harness = await TestbedHarnessEnvironment.harnessForFixture(fixture, OverviewHarness);

    expect(await (await harness.failureLabel()).text()).toBe('New FAILs');
    expect(await (await harness.failureValue()).text()).toBe('Number unavailable');
    expect(await (await harness.failureDescription()).text()).toBe(
      'Not available (latest runs not loaded)',
    );
  });

  it('uses a dashboard icon when no project is selected and exposes no widgets', async () => {
    const { fixture, currentProject } = mount();
    currentProject.set(null);
    const harness = await TestbedHarnessEnvironment.harnessForFixture(fixture, OverviewHarness);

    expect(await harness.widgets()).toHaveLength(0);
    const icons = await harness.emptyIcons();
    expect(icons).toHaveLength(1);
    expect(await icons[0]?.getAttribute('d')).toBe(
      'M3 3h7v7H3z M14 3h7v7h-7z M3 14h7v7H3z M14 14h7v7h-7z',
    );
  });

  it('never shows missing evidence as PASS and labels completeness and decision apart', async () => {
    // The client type names neither literal; the wire may still send one.
    const { fixture } = mount([
      RUN,
      { ...RUN, run_id: 'run-2', completeness: 'incomplete' },
      Object.assign({ ...RUN, run_id: 'run-3' }, { completeness: 'unparsed' }),
      Object.assign({ ...RUN, run_id: 'run-4' }, { completeness: 'expired' }),
    ]);
    const harness = await TestbedHarnessEnvironment.harnessForFixture(fixture, OverviewHarness);
    const headers = await Promise.all((await harness.headers()).map((cell) => cell.text()));
    expect(headers).toEqual(expect.arrayContaining(['Decision', 'State', 'Completeness']));
    const completeness = await Promise.all(
      (await harness.completeness()).map((badge) => badge.text()),
    );
    const states = fixture.debugElement.queryAll(By.css('app-dashboard-runs app-run-state-pill'));
    expect(states).toHaveLength(4);
    for (const state of states)
      expect(state.queryAll(By.css('app-evidence-badge, app-decision-chip'))).toEqual([]);
    expect(completeness).toHaveLength(4);
    expect(completeness.filter((text) => text.includes('Unavailable'))).toHaveLength(3);
    expect(completeness.filter((text) => text.includes('Incomplete'))).toHaveLength(1);
    for (const text of [
      ...completeness,
      ...(await Promise.all((await harness.decisions()).map((chip) => chip.text()))),
      await (await harness.register()).text(),
    ])
      expect(text).not.toMatch(/\bPASS\b/);
    // Neither the tone nor the icon of a status may say success while evidence is missing.
    const statuses = fixture.debugElement.queryAll(
      By.css('app-dashboard-runs :is(app-evidence-badge, app-decision-chip)'),
    );
    expect(statuses.length).toBeGreaterThan(0);
    for (const status of statuses) {
      const element = status.nativeElement as HTMLElement;
      expect(element.querySelector('[data-tone]')).not.toBeNull();
      expect(element.querySelector('[data-tone="success"], [class*="success"]')).toBeNull();
      const icons = status
        .queryAll(By.directive(HlmIcon))
        .map((icon) => (icon.componentInstance as HlmIcon).name());
      expect(icons.length).toBeGreaterThan(0);
      expect(icons.filter((name) => /check|success|pass/i.test(name))).toEqual([]);
    }
  });

  it.each([
    { runsOpen: true, href: '/orgs/o1/projects/p1/runs/run-1' },
    { runsOpen: false, href: null },
  ])('links a run to its detail only while run screens are open: $runsOpen', async (given) => {
    const { fixture } = mount([{ ...RUN, run_id: 'run-1' }], true, true, {
      runsOpen: given.runsOpen,
    });
    const harness = await TestbedHarnessEnvironment.harnessForFixture(fixture, OverviewHarness);
    const [view] = await harness.runViews();
    await view?.click();
    const inspect =
      await TestbedHarnessEnvironment.documentRootLoader(fixture).getAllHarnesses(
        InspectLinkHarness,
      );
    expect(
      await Promise.all(inspect.map(async (link) => (await link.host()).getAttribute('href'))),
    ).toEqual(given.href === null ? [] : [given.href]);
  });

  it('offers the case list beside the primary action only when authoring is not it', async () => {
    const { fixture } = mount([RUN], true, true, { navIds: ['onboarding', 'authoring'] });
    const harness = await TestbedHarnessEnvironment.harnessForFixture(fixture, OverviewHarness);
    expect(await (await harness.browse())?.text()).toBe('Browse cases');
    expect(await (await harness.browse())?.getAttribute('href')).toBe(
      '/orgs/o1/projects/p1/authoring',
    );
  });

  it('does not repeat the authoring link when it is already the primary action', async () => {
    const { fixture } = mount([RUN], true, true, { navIds: ['authoring'] });
    const harness = await TestbedHarnessEnvironment.harnessForFixture(fixture, OverviewHarness);
    expect(await harness.browse()).toBeNull();
  });

  it('links only the authoring screens the caller can open', async () => {
    const { fixture } = mount([RUN], true, true, {
      navIds: ['integrations', 'pending-changes', 'authoring'],
    });
    const harness = await TestbedHarnessEnvironment.harnessForFixture(fixture, OverviewHarness);
    expect(
      await Promise.all((await harness.shortcuts()).map((link) => link.getAttribute('href'))),
    ).toEqual(['/orgs/o1/projects/p1/authoring', '/orgs/o1/projects/p1/pending-changes']);
  });

  it('links usage details, AI settings and this project setup only where the caller can open them', async () => {
    const open = mount([RUN], true, true, { navIds: ['onboarding', 'quota', 'ai-settings'] });
    const harness = await TestbedHarnessEnvironment.harnessForFixture(
      open.fixture,
      OverviewHarness,
    );
    expect(
      await Promise.all((await harness.usageLinks()).map((link) => link.getAttribute('href'))),
    ).toEqual(['/orgs/o1/projects/p1/quota', '/orgs/o1/projects/p1/ai-settings']);
    expect(await (await harness.setupLink())?.getAttribute('href')).toBe(
      '/orgs/o1/projects/p1/onboarding/p1?step=2',
    );
    expect(await harness.text()).toContain('under “Send results from your CI”');
    expect(await harness.text()).toContain('Manual authoring stays available at zero credits.');
  });

  it('offers no setup panel or usage link to a caller without those screens', async () => {
    const { fixture, store } = mount([RUN], true, true, { navIds: ['authoring'] });
    store.credit.value.set({
      ...CREDIT,
      balance_micro: null,
      unavailable_reason: 'no_ai_credit_account',
    });
    store.policy.visible.set(false);
    const harness = await TestbedHarnessEnvironment.harnessForFixture(fixture, OverviewHarness);
    expect(await harness.usageLinks()).toHaveLength(0);
    expect(await harness.setupPanel()).toBeNull();
    expect(await harness.text()).not.toContain('Manual authoring stays available');
  });

  it('lists token metadata and reads a token past its expiry as expired', async () => {
    const { fixture, store } = mount();
    const token = {
      project_id: 'p1',
      scopes: ['event:write'],
      status: 'active' as const,
      created_at: '2026-01-01T00:00:00Z',
    };
    store.tokens.value.set({
      items: [
        { ...token, id: 't1', name: 'Nightly', prefix: 'egt_a1', expires_at: null },
        {
          ...token,
          id: 't2',
          name: 'Release',
          prefix: 'egt_a2',
          expires_at: '2000-01-01T00:00:00Z',
        },
      ],
      next_cursor: null,
    });
    const harness = await TestbedHarnessEnvironment.harnessForFixture(fixture, OverviewHarness);
    const [first, second] = await Promise.all((await harness.tokens()).map((item) => item.text()));
    expect(first).toContain('egt_a1');
    expect(first).toContain('Active');
    expect(first).toContain('No expiry');
    expect(second).toContain('Expired');
    expect(second).not.toContain('Active');
    expect(await harness.tokensOmitted()).toBeNull();
  });

  const tokenPage = (count: number) =>
    Array.from({ length: count }, (_, i) => ({
      id: `t${i + 1}`,
      project_id: 'p1',
      name: `Token ${i + 1}`,
      prefix: `egt_${i + 1}`,
      scopes: ['event:write'],
      status: 'active' as const,
      created_at: `2026-01-${String(i + 1).padStart(2, '0')}T00:00:00Z`,
      expires_at: null,
    }));

  it('lists the five newest of an oldest-first token page, newest first', async () => {
    const { fixture, store } = mount([RUN], true, true, {
      permissions: ['ingest_token:read'],
      secretsOpen: true,
    });
    store.tokens.value.set({ items: tokenPage(7), next_cursor: null });
    const harness = await TestbedHarnessEnvironment.harnessForFixture(fixture, OverviewHarness);
    expect(await Promise.all((await harness.tokenNames()).map((name) => name.text()))).toEqual([
      'Token 7',
      'Token 6',
      'Token 5',
      'Token 4',
      'Token 3',
    ]);
    expect(await (await harness.tokensOmitted())?.text()).toBe('Showing the 5 newest of 7 tokens.');
    expect(await (await harness.tokenListLink())?.getAttribute('href')).toBe(
      '/orgs/o1/settings/secrets',
    );
  });

  it.each([
    { secretsOpen: true, permissions: ['ingest_token:read'], href: '/orgs/o1/settings/secrets' },
    { secretsOpen: false, permissions: ['ingest_token:read'], href: null },
    { secretsOpen: true, permissions: [], href: null },
  ])(
    'says a truncated token page was only partly considered; secrets open $secretsOpen, $permissions',
    async ({ secretsOpen, permissions, href }) => {
      const { fixture, store } = mount([RUN], true, true, { permissions, secretsOpen });
      store.tokens.value.set({ items: tokenPage(6), next_cursor: 'more' });
      const harness = await TestbedHarnessEnvironment.harnessForFixture(fixture, OverviewHarness);
      expect(await (await harness.tokensOmitted())?.text()).toBe(
        'Only the first 6 tokens (oldest first) were considered, so newer tokens may be missing.',
      );
      const link = await harness.tokenListLink();
      expect(link ? await link.getAttribute('href') : null).toBe(href);
    },
  );

  it('keeps the current policy for a caller without project setup, under its own title', async () => {
    const { fixture } = mount([RUN], true, true, { navIds: ['authoring'] });
    const harness = await TestbedHarnessEnvironment.harnessForFixture(fixture, OverviewHarness);
    expect(await (await harness.policy())?.text()).toBe('No policy activated');
    const panel = await (await harness.setupPanel())!.text();
    expect(panel).toContain('Release policy');
    expect(panel).not.toContain('Project setup');
    expect(panel).not.toContain('Step 2');
    expect(await harness.setupLink()).toBeNull();
  });

  it('promises no CI connection health to a caller who cannot read ingest tokens', async () => {
    const { fixture, store } = mount([RUN], true, true, { navIds: ['onboarding'] });
    store.tokens.visible.set(false);
    const harness = await TestbedHarnessEnvironment.harnessForFixture(fixture, OverviewHarness);
    expect(await harness.setupLink()).not.toBeNull();
    expect(await harness.text()).not.toContain('Send results from your CI');
  });

  it('names the activated policy mode, and says when none was activated', async () => {
    const { fixture, store } = mount([RUN], true, true, { navIds: ['onboarding'] });
    const harness = await TestbedHarnessEnvironment.harnessForFixture(fixture, OverviewHarness);
    expect(await (await harness.policy())?.text()).toBe('No policy activated');
    store.policy.value.set({
      project_id: 'p1',
      policy_revision_id: 'r1',
      hash: 'h',
      mode: 'advisory',
      activated_by: 'u1',
      activated_at: '2026-01-01T00:00:00Z',
    });
    expect(await (await harness.policy())?.text()).toBe('Advisory');
  });

  it('calls the runs "not the latest" only for a sample that is known to be partial', async () => {
    const { fixture, store } = mount();
    const harness = await TestbedHarnessEnvironment.harnessForFixture(fixture, OverviewHarness);
    store.runs.value.set(undefined);
    expect(await harness.text()).not.toContain('not the latest');
    store.runs.value.set({ items: [RUN], complete: false });
    expect(await harness.text()).toContain('Loaded runs (not the latest)');
  });

  it('counts draft cases and lists the loaded root functions with their item counts', async () => {
    const { fixture, store } = mount();
    store.cases.value.set({
      items: [manualCase('draft'), manualCase('approved'), manualCase('draft')],
      next_cursor: null,
    });
    store.tree.value.set({
      items: [
        {
          node_id: 'n1',
          parent_id: null,
          kind: 'module',
          title: 'Checkout\u202E',
          position: 0,
          version: 1,
          child_count: 0,
          item_count: 4,
        },
      ],
      next_cursor: null,
    });
    const harness = await TestbedHarnessEnvironment.harnessForFixture(fixture, OverviewHarness);
    expect(await (await harness.drafts()).text()).toContain('2');
    expect(await (await harness.tree()).text()).toContain('Checkout⟨U+202E⟩4');
  });

  it('shows no restricted facts when every widget is denied', async () => {
    const { fixture } = mount([], true, false);
    const harness = await TestbedHarnessEnvironment.harnessForFixture(fixture, OverviewHarness);
    expect(await harness.widgets()).toHaveLength(0);
    expect(await harness.text()).toContain('No dashboard data is available');
    const icons = await harness.emptyIcons();
    expect(icons).toHaveLength(1);
    expect(await icons[0]?.getAttribute('d')).toBe(
      'M12 2l8 3v6c0 5-4 9-8 11-4-2-8-6-8-11V5z M8 12l3 3 5-6',
    );
  });

  it.each([
    ['shows the latest manual runs', true, 1, 1],
    ['stays away while there is no manual run', true, 0, 0],
    ['stays away without the permission to read them', false, 1, 0],
  ])('%s', async (_case, allowed, count, shown) => {
    const { fixture, store } = mount([RUN], true, allowed);
    const run = {
      run_id: 'mr1',
      name: 'Checkout smoke',
      build_label: '1.4.0',
      state: 'open' as const,
      environment_revision_id: null,
      release_id: null,
      case_count: 2,
      counts: { total: 2, passed: 1, failed: 0, blocked: 0, skipped: 0, not_executed: 1 },
      created_at: '2026-12-20T09:00:00Z',
      closed_at: null,
    };
    store.manualRuns.value.set({ items: count ? [run] : [], next_cursor: null });
    await fixture.whenStable();
    const root = fixture.nativeElement as HTMLElement;

    expect(root.querySelectorAll('[data-manual-run-row]')).toHaveLength(shown);
    expect(root.querySelector('[data-dashboard-manual-runs]') !== null).toBe(shown === 1);
  });
});
