import { ComponentHarness } from '@angular/cdk/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import type { ReleaseDecision, ReleaseDetail } from '@evidgate/sdk';

import { ReleasesDataService } from '../../../core/data/releases-data.service';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { ReleaseViewPage } from './release-view.page';
import { evaluated, missing, releaseDecision, releaseDetail } from './release-view.testing';

class FreshnessHarness extends ComponentHarness {
  static hostSelector = 'app-release-view-page';

  /** The text of the first match, or null when the page does not draw it. */
  async textOf(selector: string): Promise<string | null> {
    const match = await this.locatorForOptional(selector)();
    return match === null ? null : match.text();
  }

  /** How many elements the page draws for `selector`. */
  async count(selector: string): Promise<number> {
    return (await this.locatorForAll(selector)()).length;
  }

  async attribute(selector: string, name: string): Promise<string | null> {
    return (await this.locatorFor(selector)()).getAttribute(name);
  }

  async click(selector: string): Promise<void> {
    await (await this.locatorFor(selector)()).click();
  }

  async isFocused(selector: string): Promise<boolean> {
    return (await this.locatorFor(selector)()).isFocused();
  }
}

const api = (cell: string) => `[data-row-id="api"] ${cell}`;

describe('ReleaseViewPage evidence freshness', () => {
  provideLayoutTestStubs();
  const get = vi.fn<(id: string) => Promise<ReleaseDetail>>();
  const decision = vi.fn<(id: string) => Promise<ReleaseDecision>>();

  beforeEach(() => {
    vi.useFakeTimers({ toFake: ['Date'] });
    vi.setSystemTime(new Date('2026-12-04T12:00:00Z'));
    get.mockReset().mockResolvedValue(releaseDetail());
    decision.mockReset().mockResolvedValue(releaseDecision());
    TestBed.configureTestingModule({
      providers: [
        provideZonelessChangeDetection(),
        provideRouter([{ path: 'releases/:releaseId', component: ReleaseViewPage }]),
        { provide: ReleasesDataService, useValue: { get, decision } },
      ],
    });
  });

  afterEach(() => vi.useRealTimers());

  async function open(): Promise<FreshnessHarness> {
    const router = await RouterTestingHarness.create();
    await router.navigateByUrl('/releases/rel-1');
    await router.fixture.whenStable();
    return TestbedHarnessEnvironment.loader(router.fixture).getHarness(FreshnessHarness);
  }

  it('shows a plain PASS chip and no warning while the evidence is current', async () => {
    const page = await open();
    expect(await page.count(api('app-decision-chip'))).toBe(1);
    expect(await page.count('[data-decision-qualified]')).toBe(0);
    expect(await page.count('[data-notice="not-current"]')).toBe(0);
    expect(await page.textOf(api('[data-evidence-state="current"]'))).toContain('Current');
  });

  it.each([
    ['newer_evidence', 'Newer evidence', 'still uses the earlier one'],
    ['not_evaluated', 'Awaiting result', 'still uses the earlier evaluation'],
    ['run_canceled', 'Run canceled', 'The run was canceled.'],
    ['predates_build', 'Predates build', 'ended before this build digest was recorded'],
  ] as const)(
    'flags %s evidence and never draws its PASS unqualified',
    async (state, word, sentence) => {
      decision.mockResolvedValue(
        releaseDecision({
          components: [evaluated('web'), evaluated('api', { evidence_state: state })],
        }),
      );
      const page = await open();

      expect(await page.count(api('app-decision-chip'))).toBe(0);
      expect(await page.textOf(api('[data-decision-qualified]'))).toBe('Stored PASS');
      expect(await page.textOf(api('[data-decision-note]'))).toBe('Evidence not current');
      expect(await page.textOf(api(`[data-evidence-state="${state}"]`))).toContain(word);
      expect(await page.textOf('[data-notice="not-current"]')).toContain(': 1.');
      expect(await page.textOf('[data-component="api"]')).toContain(sentence);
      expect(await page.textOf('[data-component="api"]')).toContain('Evidence revision 2');
      expect(await page.count('[data-row-id="web"] app-decision-chip')).toBe(1);
    },
  );

  it('keeps a FAIL on evidence that is not current, with the same caveat', async () => {
    decision.mockResolvedValue(
      releaseDecision({
        decision: 'FAIL',
        components: [
          evaluated('web'),
          evaluated('api', { decision: 'FAIL', evidence_state: 'newer_evidence' }),
        ],
      }),
    );
    const page = await open();
    expect(await page.textOf(api('app-decision-chip'))).toContain('FAIL');
    expect(await page.textOf(api('[data-decision-note]'))).toBe('Evidence not current');
  });

  it('reads a component with no run as no eligible run and the aggregate as not passing', async () => {
    decision.mockResolvedValue(releaseDecision({ components: [evaluated('web'), missing('api')] }));
    const page = await open();
    expect(await page.textOf(api('[data-evidence-state="no_run"]'))).toContain('No eligible run');
    expect(
      await page.attribute('[data-summary="assessment"] app-release-aggregate', 'data-aggregate'),
    ).toBe('not-passing');
    expect(await page.count('[data-notice="not-current"]')).toBe(0);
  });

  it('states the age of the oldest evidence used beside its exact UTC time', async () => {
    decision.mockResolvedValue(
      releaseDecision({
        components: [
          evaluated('web', { evidence_at: '2026-12-03T09:00:00Z' }),
          evaluated('api', { evidence_at: '2026-12-01T11:00:00Z' }),
        ],
      }),
    );
    const page = await open();
    const tile = await page.textOf('[data-summary="freshness"]');
    expect(tile).toContain('3 days ago');
    expect(tile).toContain('UTC');
    expect(await page.attribute('[data-summary="freshness"] time', 'datetime')).toBe(
      '2026-12-01T11:00:00Z',
    );
  });

  it('calls the late window open until the last served end, whatever the clock says', async () => {
    decision.mockResolvedValue(
      releaseDecision({
        components: [
          // Already past for this browser: only the server says whether a window is open.
          evaluated('web', { late_until: '2026-12-02T00:00:00Z' }),
          evaluated('api', { late_until: '2026-12-03T00:00:00Z' }),
        ],
      }),
    );
    const page = await open();
    expect(await page.textOf('[data-summary="late-window"]')).toContain('Open');
    expect(await page.attribute('[data-summary="late-window"] time', 'datetime')).toBe(
      '2026-12-03T00:00:00Z',
    );
    expect(await page.textOf(api('[data-late-until]'))).toContain('Late results accepted until');
  });

  it.each([
    ['an absent', undefined],
    ['an unrecognised', 'superseded'],
  ])('reads %s evidence state as unknown, never as current', async (_name, word) => {
    const served = word as ReturnType<typeof evaluated>['evidence_state'];
    decision.mockResolvedValue(
      releaseDecision({
        components: [evaluated('web'), evaluated('api', { evidence_state: served })],
      }),
    );
    const page = await open();

    expect(await page.textOf(api('[data-evidence-state="unknown"]'))).toContain(
      'Freshness unknown',
    );
    expect(await page.count(api('app-decision-chip'))).toBe(0);
    expect(await page.textOf(api('[data-decision-qualified]'))).toBe('Stored PASS');
    expect(await page.textOf('[data-notice="not-current"]')).toContain(': 1.');
    expect(await page.textOf('[data-component="api"]')).toContain('Freshness unknown');
  });

  it('does not claim an earlier evaluation is used when the component was stored without one', async () => {
    decision.mockResolvedValue(
      releaseDecision({
        components: [
          evaluated('web'),
          missing('api', {
            run_id: 'run-api-1',
            evidence_state: 'newer_evidence',
            reasons: ['component_not_evaluated'],
          }),
        ],
      }),
    );
    const page = await open();
    const context = await page.textOf('[data-component="api"]');
    expect(context).toContain('newer evidence revision of the bound run has its own evaluation');
    expect(context).not.toContain('still uses');
  });

  it('offers the evidence context from the header and moves focus to it', async () => {
    decision.mockResolvedValue(
      releaseDecision({
        components: [evaluated('web'), evaluated('api', { evidence_state: 'newer_evidence' })],
      }),
    );
    const page = await open();
    expect(await page.textOf('app-page-header button')).toBe('Open evidence context');
    await page.click('app-page-header button');
    expect(await page.isFocused('app-release-evidence-context section')).toBe(true);
  });

  it('offers no header action when the context has nothing to show', async () => {
    const page = await open();
    expect(await page.count('app-page-header button')).toBe(0);
  });

  it('says no late window is open when none is served', async () => {
    const page = await open();
    expect(await page.textOf('[data-summary="late-window"]')).toContain('None open');
    expect(await page.count('[data-late-until]')).toBe(0);
  });

  it('says neither age nor window for a release that is not evaluated', async () => {
    decision.mockResolvedValue(
      releaseDecision({
        status: 'pending',
        decision: null,
        id: null,
        completeness: null,
        components: null,
        created_at: null,
      }),
    );
    const page = await open();
    expect(await page.textOf('[data-summary="freshness"]')).toContain('Not evaluated');
    expect(await page.textOf('[data-summary="late-window"]')).toContain('Not evaluated');
  });

  it.each([
    ['the same hash once', 'sha256:one', 'sha256:one', 1],
    ['each component its own hash when they differ', 'sha256:one', 'sha256:two', 2],
  ])('shows %s in the pinned policy', async (_name, web, apiHash, identifiers) => {
    decision.mockResolvedValue(
      releaseDecision({
        components: [
          evaluated('web', { policy_hash: web }),
          evaluated('api', { policy_hash: apiHash }),
        ],
      }),
    );
    const page = await open();
    expect(await page.count('[data-policy-hash] app-copyable-identifier')).toBe(identifiers);
  });
});
