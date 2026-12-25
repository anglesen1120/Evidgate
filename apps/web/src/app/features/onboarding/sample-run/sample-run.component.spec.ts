import { ComponentHarness } from '@angular/cdk/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { provideZonelessChangeDetection } from '@angular/core';
import { type ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import type { RunStateDto } from '@evidgate/sdk';

import { RunsDataService } from '../../../core/data/runs-data.service';
import { POLL_FAST_MS } from '../../../shared/time/poll-cadence';
import { ENTRY_ACTIVE } from '../../../shell/nav/entry-active';
import { runSummary } from '../onboarding.store.test-support';
import { OnboardingSampleRunComponent } from './sample-run.component';
import {
  attemptPage,
  deferred,
  failure,
  FAILED_DECISION,
  PENDING_DECISION,
  revisionRow,
  runIn,
} from './sample-run.testing';

class SampleRunHarness extends ComponentHarness {
  static hostSelector = 'app-onboarding-sample-run';
  readonly card = this.locatorForOptional('[data-testid="onboarding-sample-status"]');
  readonly commands = this.locatorForOptional('[data-testid="onboarding-sample-snippet"]');
  readonly announcement = this.locatorFor('[data-testid="onboarding-sample-announcement"]');
  readonly runsLink = this.locatorForOptional('[data-testid="onboarding-sample-open-runs"]');
  readonly runLink = this.locatorForOptional('[data-testid="onboarding-sample-open-run"]');
  readonly canceledNote = this.locatorForOptional('[data-testid="onboarding-sample-canceled"]');
  readonly check = this.locatorForOptional('[data-testid="onboarding-sample-check"]');
  readonly checking = this.locatorForOptional('[data-testid="onboarding-sample-checking"]');
  readonly wait = this.locatorForOptional('#onboarding-sample-wait');
  readonly pollError = this.locatorForOptional('[data-testid="onboarding-sample-poll-error"]');
  readonly moreAttempts = this.locatorForOptional(
    '[data-testid="onboarding-sample-more-attempts"]',
  );
  readonly revision = this.locatorForOptional('[data-testid="onboarding-sample-revision"]');
  readonly forbidden = this.locatorForOptional('app-forbidden-pattern');
  readonly notFound = this.locatorForOptional('app-not-found-pattern');
  readonly loadError = this.locatorForOptional('app-error-pattern');
  readonly all = this.locatorFor('[data-testid="onboarding-sample-run"]');

  async stage(): Promise<string | null> {
    return (await this.card())?.getAttribute('data-stage') ?? null;
  }
}

describe('OnboardingSampleRunComponent', () => {
  const list = vi.fn<RunsDataService['list']>();
  const get = vi.fn<RunsDataService['get']>();
  const listAttempts = vi.fn<RunsDataService['listAttempts']>();
  const getDecision = vi.fn<RunsDataService['getDecision']>();
  const listEvidenceRevisions = vi.fn<RunsDataService['listEvidenceRevisions']>();
  let fixture: ComponentFixture<OnboardingSampleRunComponent>;
  let observed: (RunStateDto | null)[];
  let openEntries: readonly string[];

  beforeEach(async () => {
    openEntries = ['runs', 'suites'];
    vi.useFakeTimers({ shouldAdvanceTime: false });
    for (const mock of [list, get, listAttempts, getDecision, listEvidenceRevisions])
      mock.mockReset();
    listEvidenceRevisions.mockResolvedValue({ items: [], next_cursor: null });
    list.mockResolvedValue({ items: [runSummary('r-1', 'running')], next_cursor: null });
    get.mockResolvedValue(runIn('running'));
    listAttempts.mockResolvedValue(attemptPage());
    getDecision.mockResolvedValue(PENDING_DECISION);
    await TestBed.configureTestingModule({
      imports: [OnboardingSampleRunComponent],
      providers: [
        provideZonelessChangeDetection(),
        provideRouter([]),
        { provide: ENTRY_ACTIVE, useValue: (id: string) => openEntries.includes(id) },
        {
          provide: RunsDataService,
          useValue: { list, get, listAttempts, getDecision, listEvidenceRevisions },
        },
      ],
    }).compileComponents();
  });

  afterEach(() => {
    vi.useRealTimers();
  });

  const tick = async (milliseconds = 0): Promise<void> => {
    await vi.advanceTimersByTimeAsync(milliseconds);
    fixture.detectChanges();
  };

  async function render(): Promise<SampleRunHarness> {
    fixture = TestBed.createComponent(OnboardingSampleRunComponent);
    fixture.componentRef.setInput('orgId', 'o-1');
    fixture.componentRef.setInput('projectId', 'p-1');
    observed = [];
    fixture.componentInstance.runObserved.subscribe((run) => observed.push(run));
    fixture.detectChanges();
    await tick();
    return TestbedHarnessEnvironment.harnessForFixture(fixture, SampleRunHarness);
  }

  const text = async (harness: SampleRunHarness) => (await harness.all()).text();

  it('shows the frozen revision of a finished run, and nothing when there is none', async () => {
    get.mockResolvedValue({ ...runIn('complete'), current_evidence_revision_id: 'ev-2' });
    listEvidenceRevisions.mockResolvedValue({ items: [revisionRow(2)], next_cursor: null });
    // The locale's time format puts a narrow no-break space before AM.
    expect(await (await (await render()).revision())?.text()).toMatch(
      /^Revision 2 · frozen at 10\/20\/2026, 8:04\sAM UTC$/,
    );

    listEvidenceRevisions.mockResolvedValue({ items: [], next_cursor: null });
    expect(await (await render()).revision()).toBeNull();
  });

  it('shows the commands and waits while the project has no run', async () => {
    list.mockResolvedValue({ items: [], next_cursor: null });
    const harness = await render();
    expect(await harness.stage()).toBe('waiting');
    expect(await (await harness.commands())?.text()).toContain('p-1');
    expect(await harness.checking()).not.toBeNull();
    expect(observed).toEqual([]);
  });

  it('follows the run and reports each change once', async () => {
    get.mockResolvedValue(runIn('created'));
    const harness = await render();
    expect(await harness.stage()).toBe('created');
    const first = await (await harness.announcement()).text();
    await tick(POLL_FAST_MS);
    expect(await (await harness.announcement()).text()).toBe(first);
    expect(observed).toHaveLength(1);

    for (const state of ['queued', 'running', 'collecting'] as const) {
      get.mockResolvedValue(runIn(state));
      await tick(POLL_FAST_MS);
      expect(await harness.stage()).toBe(state);
    }
    expect(await (await harness.announcement()).text()).not.toBe(first);
    expect(await harness.commands()).toBeNull();
    expect(observed.map((run) => run?.state)).toEqual([
      'created',
      'queued',
      'running',
      'collecting',
    ]);
  });

  it('computes no verdict for a finished run with failures and a pending decision', async () => {
    get.mockResolvedValue(runIn('complete'));
    const harness = await render();
    const shown = await text(harness);
    expect(shown).not.toMatch(/\bPASS\b|\bFAIL\b|\bpassed the\b/);
    expect(await harness.check()).not.toBeNull();
    expect(await harness.checking()).toBeNull();
  });

  it.each(['complete', 'incomplete'] as const)(
    'sends the visitor to no decision while a %s run has none',
    async (state) => {
      get.mockResolvedValue(runIn(state));
      const harness = await render();
      const shown = await (await harness.card())?.text();
      expect(shown).not.toMatch(/decision below/i);
      expect(shown).toContain('choose Next without a decision');
      expect(shown).toContain('no decision yet');
    },
  );

  it('says a requested check is under way, then that there is still no decision', async () => {
    get.mockResolvedValue(runIn('complete'));
    const harness = await render();
    const slow = deferred<unknown>();
    getDecision.mockReturnValueOnce(slow.promise);
    const button = await harness.check();

    await button?.click();
    expect(await button?.text()).toBe('Checking…');
    expect(await button?.getAttribute('aria-busy')).toBe('true');
    expect(await button?.getAttribute('aria-disabled')).toBe('true');
    expect(await (await harness.announcement()).text()).toBe('Checking…');

    slow.resolve(PENDING_DECISION);
    await tick();
    expect(await button?.text()).toBe('Check now');
    expect(await button?.getAttribute('aria-busy')).toBe('false');
    const outcome = 'Checked. There is still no decision.';
    expect(await (await harness.announcement()).text()).toBe(outcome);
    expect(await (await harness.card())?.text()).toContain(outcome);
  });

  it('shows the server verdict for missing evidence', async () => {
    get.mockResolvedValue(runIn('incomplete'));
    getDecision.mockResolvedValue(FAILED_DECISION);
    const harness = await render();
    expect(await harness.stage()).toBe('incomplete');
    expect(await text(harness)).toContain('FAIL');
    expect(await harness.check()).toBeNull();
  });

  it('waits again with the commands after the followed run is canceled', async () => {
    const harness = await render();
    get.mockResolvedValue(runIn('canceled'));
    await tick(POLL_FAST_MS);

    expect(await harness.stage()).toBe('waiting');
    expect(await (await harness.canceledNote())?.text()).toContain(
      'first run that was not canceled',
    );
    expect(await harness.commands()).not.toBeNull();
    expect(await harness.runsLink()).not.toBeNull();
    expect(await harness.checking()).not.toBeNull();
    expect(await (await harness.announcement()).text()).toContain('Run canceled');
    expect(observed.at(-1)).toBeNull();
  });

  it('keeps the last answer and says so when a later read fails', async () => {
    const harness = await render();
    get.mockRejectedValue(failure('unavailable', 503));
    await tick(POLL_FAST_MS);
    expect(await harness.stage()).toBe('running');
    expect(await (await harness.pollError())?.text()).toContain('req-1');
  });

  it.each([
    [30, 'wait before checking again: 30 s.'],
    [null, 'The server did not say how long to wait'],
  ])('says a check was rate limited and names the served wait (%s)', async (seconds, wait) => {
    const harness = await render();
    get.mockRejectedValue(failure('rate_limited', 429, seconds));
    await tick(POLL_FAST_MS);
    const alert = await (await harness.pollError())?.text();
    expect(alert).toContain('429 · Rate limited');
    expect(alert).toContain(wait);
    expect(await (await harness.announcement()).text()).toContain(wait);
  });

  it('does not call another refused check rate limited', async () => {
    const harness = await render();
    get.mockRejectedValue(failure('unavailable', 503, 30));
    await tick(POLL_FAST_MS);
    const alert = await (await harness.pollError())?.text();
    expect(alert).toContain('could not be checked');
    expect(alert).not.toContain('429');
    expect(alert).not.toContain('wait');
  });

  it('ties Check now to the rate-limit reason only while the wait is open', async () => {
    list.mockResolvedValue({ items: [runSummary('r-1', 'complete')], next_cursor: null });
    get.mockResolvedValue(runIn('complete'));
    const harness = await render();
    get.mockRejectedValue(failure('rate_limited', 429, 30));
    await (await harness.check())?.click();
    await tick(0);
    const button = await harness.check();
    expect(await button?.getAttribute('aria-disabled')).toBe('true');
    expect(await button?.getAttribute('aria-describedby')).toBe('onboarding-sample-rate-limit');
    // A finished run is not read again by itself: once the served wait is over, the visitor checks.
    get.mockResolvedValue(runIn('complete'));
    await tick(30_000);
    expect(await (await harness.check())?.getAttribute('aria-describedby')).toBeNull();
    await (await harness.check())?.click();
    await tick(0);
    expect(await harness.pollError()).toBeNull();
  });

  it('names the wait beside Check now after a check refused as unavailable', async () => {
    list.mockResolvedValue({ items: [runSummary('r-1', 'complete')], next_cursor: null });
    get.mockResolvedValue(runIn('complete'));
    const harness = await render();
    get.mockRejectedValueOnce(failure('unavailable', 503, 30));
    await (await harness.check())?.click();
    await tick(0);

    const button = await harness.check();
    expect(await button?.getAttribute('aria-disabled')).toBe('true');
    expect(await button?.getAttribute('aria-describedby')).toBe('onboarding-sample-wait');
    expect(await (await harness.wait())?.text()).toContain('wait before checking again: 30 s.');
    expect(await (await harness.card())?.text()).not.toContain('429');

    await tick(30_000);
    expect(await (await harness.check())?.getAttribute('aria-disabled')).toBe('false');
    expect(await (await harness.check())?.getAttribute('aria-describedby')).toBeNull();
    expect(await harness.wait()).toBeNull();
  });

  it.each([429, 503])(
    'names the wait beside Check now after the attempts are refused with %s',
    async (status) => {
      get.mockResolvedValue(runIn('complete'));
      listAttempts.mockRejectedValue(
        failure(status === 429 ? 'rate_limited' : 'unavailable', status, 30),
      );
      const harness = await render();

      const button = await harness.check();
      expect(await button?.getAttribute('aria-disabled')).toBe('true');
      expect(await button?.getAttribute('aria-describedby')).toBe('onboarding-sample-wait');
      expect(await (await harness.wait())?.text()).toContain('wait before checking again: 30 s.');
    },
  );

  it.each([
    ['forbidden', 403, 'forbidden'],
    ['not_found', 404, 'notFound'],
    ['unavailable', 503, 'loadError'],
  ] as const)('shows the %s state when the first read fails', async (kind, status, shown) => {
    list.mockRejectedValue(failure(kind, status));
    const harness = await render();
    expect(await harness[shown]()).not.toBeNull();
    expect(await harness.card()).toBeNull();
  });

  it('points to the run when the attempts do not fit one page', async () => {
    listAttempts.mockResolvedValue({ ...attemptPage(), next_cursor: 'next' });
    const harness = await render();
    const note = await harness.moreAttempts();
    expect(note).not.toBeNull();
    expect(await note?.text()).toContain('Open this run');
    expect(await (await harness.runLink())?.getAttribute('href')).toBe(
      '/orgs/o-1/projects/p-1/runs/r-1',
    );
  });

  it('links to no run screen and names no suite page the build does not serve', async () => {
    openEntries = [];
    listAttempts.mockResolvedValue({ ...attemptPage(), next_cursor: 'next' });
    const harness = await render();
    const shown = await text(harness);
    expect(await harness.runLink()).toBeNull();
    expect(shown).toContain('r-1');
    expect(shown).toContain('Only the first attempts are shown here.');
    expect(shown).not.toMatch(/Open this run|Open Runs|Open the run/);
    expect(await (await harness.moreAttempts())?.text()).toBe(
      'Only the first attempts are shown here.',
    );

    get.mockResolvedValue(runIn('canceled'));
    await tick(POLL_FAST_MS);
    expect(await harness.canceledNote()).not.toBeNull();
    expect(await harness.runsLink()).toBeNull();
    expect(await text(harness)).toContain('ask whoever set up the suite');
    expect(await text(harness)).not.toContain('suite composition page');
  });

  it.each([
    [['runs'], false],
    [['runs', 'suites'], true],
  ])('names the suite page only when served (%j)', async (entries, named) => {
    openEntries = entries;
    get.mockResolvedValue(runIn('canceled'));
    const harness = await render();
    expect(await harness.runsLink()).not.toBeNull();
    expect((await text(harness)).includes('suite composition page')).toBe(named);
  });

  it('stops reading when it leaves the page', async () => {
    await render();
    fixture.destroy();
    await vi.advanceTimersByTimeAsync(60_000);
    expect(get).toHaveBeenCalledTimes(1);
  });
});
