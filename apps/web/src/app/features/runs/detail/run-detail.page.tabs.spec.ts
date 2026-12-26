import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { clearTranslations, loadTranslations } from '@angular/localize';
import { provideRouter, Router } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { ReleasesDataService } from '../../../core/data/releases-data.service';
import { RunsDataService } from '../../../core/data/runs-data.service';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { RunDataService } from '../data/run-data.service';
import { DENY_CANCEL_SESSION } from '../actions/cancel/cancel-run.test-support';
import { routes } from '../runs.routes';
import { RunDetailPage } from './run-detail.page';
import { liveBody, revision, revisionPage, run } from './run-detail-store.fixtures';
import { provideNoRunFiles } from '../../../shared/testing/run-files.testing';

describe('RunDetailPage evidence and decision tabs', () => {
  provideLayoutTestStubs();
  const get = vi.fn();
  const listAttempts = vi.fn();
  const listEvidenceRevisions = vi.fn();
  const getDecision = vi.fn();
  beforeEach(() => {
    get.mockReset().mockResolvedValue({ ...run, state: 'incomplete' });
    listAttempts.mockReset().mockResolvedValue({ items: [], next_cursor: null });
    listEvidenceRevisions
      .mockReset()
      .mockResolvedValue(
        revisionPage([revision({ revision_no: 4 }), revision({ revision_no: 3 })]),
      );
    getDecision.mockReset().mockResolvedValue(liveBody());
    TestBed.configureTestingModule({
      providers: [
        provideNoRunFiles(),
        DENY_CANCEL_SESSION,
        provideZonelessChangeDetection(),
        provideRouter([{ path: 'projects/:projectId/runs', children: routes }]),
        { provide: RunsDataService, useValue: { get, listAttempts, listEvidenceRevisions } },
        { provide: RunDataService, useValue: { getDecision } },
        { provide: ReleasesDataService, useValue: { get: vi.fn() } },
      ],
    });
  });
  afterEach(() => {
    clearTranslations();
    TestBed.resetTestingModule();
  });

  async function open(tab = 'evidence') {
    const harness = await RouterTestingHarness.create();
    await harness.navigateByUrl(
      `/projects/project-1/runs/${run.run_id}?evidence_revision=3&tab=${tab}`,
      RunDetailPage,
    );
    await harness.fixture.whenStable();
    const root = harness.routeNativeElement;
    if (!root) throw new Error('Run detail was not rendered');
    const tabs = [...root.querySelectorAll<HTMLButtonElement>('[role="tab"]')];
    const evidence = tabs.find((tab) => tab.textContent?.trim() === 'Evidence');
    const decision = tabs.find((tab) => tab.hasAttribute('aria-label'));
    if (!evidence || !decision) throw new Error('Detail tab triggers were not rendered');
    return { harness, root, evidence, decision, attempts: tabs[0]!, context: tabs[3]! };
  }

  it('replaces an invalid tab and preserves unrelated parameters', async () => {
    const { attempts, root } = await open('bad');
    expect(attempts.getAttribute('aria-selected')).toBe('true');
    const router = TestBed.inject(Router);
    expect(router.url).toContain('tab=attempts');
    expect(router.url).toContain('evidence_revision=3');
    expect(router.lastSuccessfulNavigation()?.extras.replaceUrl).toBe(true);
    expect(root.querySelector('app-attempts-table')).not.toBeNull();
    expect(root.querySelector('app-evidence-panel')).toBeNull();
  });

  it('labels all four panels and starts with only evidence visible without rereading on selection', async () => {
    const { root, harness, evidence, decision, attempts, context } = await open();
    const tablist = root.querySelector('[role="tablist"]');
    expect(tablist?.getAttribute('aria-label')).toBe('Run sections');
    expect(tablist?.getAttribute('aria-label')).not.toBe(root.querySelector('h1')?.textContent);
    expect(decision.textContent?.trim()).toBe('Live decision');
    expect(decision.getAttribute('aria-label')).toBe('Latest live decision');
    expect(tablist?.classList.contains('flex-wrap')).toBe(false);
    expect(tablist?.classList.contains('flex-nowrap')).toBe(true);
    expect(tablist?.classList.contains('overflow-x-auto')).toBe(true);
    for (const tab of [attempts, evidence, decision, context]) {
      expect(tab.classList.contains('whitespace-nowrap')).toBe(true);
      expect(tab.classList.contains('flex-none')).toBe(true);
    }
    const panels = [...root.querySelectorAll<HTMLElement>('[role="tabpanel"]')];
    expect(panels).toHaveLength(4);
    expect(evidence.getAttribute('aria-selected')).toBe('true');
    expect(decision.tabIndex).toBe(-1);
    for (const tab of [attempts, evidence, decision, context]) {
      const panel = panels.find((entry) => entry.id === tab.getAttribute('aria-controls'));
      expect(panel?.getAttribute('aria-labelledby')).toBe(tab.id);
    }
    expect(
      root.querySelector('app-evidence-panel')?.closest<HTMLElement>('[role="tabpanel"]')?.hidden,
    ).toBe(false);
    expect(root.querySelector('app-decision-view')).toBeNull();
    decision.click();
    await harness.fixture.whenStable();
    expect(decision.getAttribute('aria-selected')).toBe('true');
    expect(
      root.querySelector('app-decision-view')?.closest<HTMLElement>('[role="tabpanel"]')?.hidden,
    ).toBe(false);
    expect(get).toHaveBeenCalledTimes(1);
    expect(listAttempts).toHaveBeenCalledTimes(1);
    expect(listEvidenceRevisions).toHaveBeenCalledTimes(1);
    expect(getDecision).toHaveBeenCalledTimes(1);
  });

  it('uses the authored Vietnamese compact tab while retaining the complete live-decision name', async () => {
    loadTranslations({
      'runs.detail.decision-tab-compact': 'Quyết định',
      'runs.decision.title': 'Quyết định trực tiếp mới nhất',
      'shared.run.decision.title': 'Quyết định trực tiếp mới nhất',
    });
    const { decision, root } = await open('decision');
    expect(decision.textContent?.trim()).toBe('Quyết định');
    expect(decision.getAttribute('aria-label')).toBe('Quyết định trực tiếp mới nhất');
    expect(root.querySelector('app-decision-view #decision-title')?.textContent).toContain(
      'Quyết định trực tiếp mới nhất',
    );
  });

  it('announces an evidence change once, outside the hidden panel, while the decision tab is active', async () => {
    const { root, harness, evidence, decision } = await open();
    decision.click();
    await harness.fixture.whenStable();
    const regions = [...root.querySelectorAll<HTMLElement>('[data-evidence-announcement]')];
    expect(regions).toHaveLength(1);
    const region = regions[0];
    if (!region) throw new Error('Evidence announcement region was not rendered');
    expect(region.getAttribute('role')).toBe('status');
    expect(region.getAttribute('aria-live')).toBe('polite');
    // Outside the panels: a live region inside the hidden evidence panel is never spoken.
    expect(region.closest('[role="tabpanel"]')).toBeNull();
    expect(region.closest('[hidden]')).toBeNull();
    expect(region.textContent?.trim()).toBe('');

    await harness.navigateByUrl(
      `/projects/project-1/runs/${run.run_id}?evidence_revision=4&tab=decision`,
      RunDetailPage,
    );
    await harness.fixture.whenStable();
    expect(root.querySelector('app-evidence-panel')).toBeNull();
    expect(decision.getAttribute('aria-selected')).toBe('true');
    expect(region.textContent).toContain('Viewing evidence revision 4');
    const spoken = [...root.querySelectorAll<HTMLElement>('[role="status"]')].filter((entry) =>
      entry.textContent?.includes('Viewing evidence revision'),
    );
    expect(spoken).toEqual([region]);

    // Showing the panel neither adds a second region nor repeats the message in the panel.
    evidence.click();
    await harness.fixture.whenStable();
    expect(root.querySelectorAll('[data-evidence-announcement]')).toHaveLength(1);
    expect(root.querySelector('app-evidence-panel')?.textContent).not.toContain(
      'Viewing evidence revision',
    );
    expect(region.textContent).toContain('Viewing evidence revision 4');
  });

  it('speaks a newer revision once while the evidence panel is visible', async () => {
    const { root, harness } = await open();
    // The fixture's newest revision is 4, so pinning back to 3 brings the newer-revision banner in
    // while the evidence panel is the visible one: the banner must not speak over the page region.
    await harness.navigateByUrl(
      `/projects/project-1/runs/${run.run_id}?evidence_revision=4&tab=evidence`,
      RunDetailPage,
    );
    await harness.fixture.whenStable();
    const region = root.querySelector<HTMLElement>('[data-evidence-announcement]');
    if (!region) throw new Error('Evidence announcement region was not rendered');
    expect(region.textContent).toContain('Viewing evidence revision 4');
    expect(root.querySelector('[data-evidence-newer]')).toBeNull();

    await harness.navigateByUrl(
      `/projects/project-1/runs/${run.run_id}?evidence_revision=3&tab=evidence`,
      RunDetailPage,
    );
    await harness.fixture.whenStable();
    const banner = root.querySelector<HTMLElement>('[data-evidence-newer]');
    expect(banner?.closest<HTMLElement>('[role="tabpanel"]')?.hidden).toBe(false);
    expect(banner?.getAttribute('role')).toBe('note');
    expect(region.textContent).toContain('Viewing evidence revision 3');
    expect(region.textContent).toContain('Newer revision 4 is available');
    const speaking = [
      ...root.querySelectorAll<HTMLElement>('[role="status"], [role="alert"]'),
    ].filter((entry) => /newest revision is|A newer revision exists/.test(entry.textContent ?? ''));
    expect(speaking).toEqual([]);
  });

  it('keeps the selected panel a Tab stop and the hidden panels out of the order', async () => {
    const { root, harness, decision } = await open();
    const panels = [...root.querySelectorAll<HTMLElement>('[role="tabpanel"]')];
    expect(panels).toHaveLength(4);
    const evidencePanel = panels.find(
      (panel) => panel.querySelector('app-evidence-panel') !== null,
    );
    const decisionPanel = panels.find(
      (panel) => panel.id === decision.getAttribute('aria-controls'),
    );
    if (!evidencePanel || !decisionPanel) throw new Error('Detail panels were not rendered');
    // Brain hardcodes tabindex="0" on every panel and only hides the inactive one; the page binds
    // the stop to the selected panel so the panel stays reachable when it has no control.
    expect(evidencePanel.getAttribute('tabindex')).toBe('0');
    expect(evidencePanel.tabIndex).toBe(0);
    expect(decisionPanel.getAttribute('tabindex')).toBe('-1');
    expect(decisionPanel.tabIndex).toBe(-1);
    expect(evidencePanel.hidden).toBe(false);
    expect(decisionPanel.hidden).toBe(true);
    expect(evidencePanel.querySelector('[role="combobox"]')).not.toBeNull();
    for (const panel of [evidencePanel, decisionPanel]) {
      expect(panel.className).toContain('focus-visible:outline-solid');
      expect(panel.className).toContain('focus-visible:outline-(length:--eg-focus-width)');
      expect(panel.className).toContain('focus-visible:outline-offset-(--eg-focus-offset)');
    }

    decision.click();
    await harness.fixture.whenStable();
    expect(evidencePanel.hidden).toBe(true);
    expect(evidencePanel.getAttribute('tabindex')).toBe('-1');
    expect(evidencePanel.tabIndex).toBe(-1);
    expect(decisionPanel.hidden).toBe(false);
    expect(decisionPanel.getAttribute('tabindex')).toBe('0');
    expect(decisionPanel.tabIndex).toBe(0);
    expect(root.querySelectorAll('[role="tabpanel"][hidden]')).toHaveLength(3);
    expect(evidencePanel.hidden).toBe(true);
  });

  it.each([
    ['not evaluated', null, 0],
    ['evaluated', liveBody({ evidence_revision: 3 }), 3],
  ] as const)(
    'keeps the decision panel a Tab stop for a %s decision',
    async (_state, body, copies) => {
      getDecision.mockResolvedValue(body);
      const { root, harness, decision } = await open();
      decision.click();
      await harness.fixture.whenStable();
      const decisionPanel = root
        .querySelector('app-decision-view')
        ?.closest<HTMLElement>('[role="tabpanel"]');
      if (!decisionPanel) throw new Error('Decision panel was not rendered');
      expect(root.querySelector('[data-decision-mismatch]')).toBeNull();
      expect(decisionPanel.querySelectorAll('app-copy-value-button button')).toHaveLength(copies);
      if (copies === 0) {
        expect(decisionPanel.querySelector('a[href], button, select, textarea')).toBeNull();
      }
      expect(decisionPanel.hidden).toBe(false);
      expect(decisionPanel.getAttribute('tabindex')).toBe('0');
      expect(decisionPanel.tabIndex).toBe(0);
      expect(root.querySelector<HTMLElement>('[role="tabpanel"][hidden]')).not.toBe(decisionPanel);
    },
  );

  it('supports arrow, Home and End keyboard selection with roving focus', async () => {
    const { harness, evidence, decision, attempts, context } = await open();
    evidence.focus();
    evidence.dispatchEvent(
      new KeyboardEvent('keydown', { key: 'ArrowRight', keyCode: 39, bubbles: true }),
    );
    await harness.fixture.whenStable();
    expect(document.activeElement).toBe(decision);
    expect(decision.getAttribute('aria-selected')).toBe('true');
    decision.dispatchEvent(
      new KeyboardEvent('keydown', { key: 'Home', keyCode: 36, bubbles: true }),
    );
    await harness.fixture.whenStable();
    expect(document.activeElement).toBe(attempts);
    attempts.dispatchEvent(
      new KeyboardEvent('keydown', { key: 'End', keyCode: 35, bubbles: true }),
    );
    await harness.fixture.whenStable();
    expect(document.activeElement).toBe(context);
  });

  it('focuses the evidence heading on the next render when it is not mounted yet', async () => {
    const { root, harness } = await open();
    const heading = root.querySelector<HTMLElement>('#evidence-title');
    const panel = heading?.parentElement;
    const action = root.querySelector<HTMLButtonElement>('[data-run-missing-summary] button');
    if (!heading || !panel || !action) throw new Error('Evidence heading or action missing');
    heading.remove();
    action.click();
    // Mounted only after the click and its promise chain: just a later render can find it.
    await Promise.resolve();
    await Promise.resolve();
    panel.prepend(heading);
    await harness.fixture.whenStable();
    expect(document.activeElement).toBe(heading);
  });

  it('reveals evidence before focusing it from the summary or decision mismatch action', async () => {
    const { root, harness, evidence, decision } = await open();
    decision.click();
    await harness.fixture.whenStable();
    root.querySelector<HTMLButtonElement>('[data-run-missing-summary] button')?.click();
    await harness.fixture.whenStable();
    expect(evidence.getAttribute('aria-selected')).toBe('true');
    expect(document.activeElement?.id).toBe('evidence-title');
    decision.click();
    await harness.fixture.whenStable();
    const action = root.querySelector<HTMLButtonElement>('[data-decision-mismatch] button');
    expect(action).not.toBeNull();
    action?.focus();
    action?.click();
    await harness.fixture.whenStable();
    expect(evidence.getAttribute('aria-selected')).toBe('true');
    expect(root.querySelector('[data-decision-mismatch]')).toBeNull();
    expect(document.activeElement?.id).toBe('evidence-title');
  });
});
