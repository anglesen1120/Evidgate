import { TestBed } from '@angular/core/testing';
import type { RunStateDto } from '@evidgate/sdk';

import { RunsDataService } from '../../../core/data/runs-data.service';
import { POLL_FAST_MS, POLL_SLOW_MS, POLL_STOP_AFTER_MS } from '../../../shared/time/poll-cadence';
import { runSummary } from '../onboarding.store.test-support';
import { SampleRunStore } from './sample-run.store';
import {
  attemptPage,
  deferred,
  failure,
  FAILED_DECISION,
  PENDING_DECISION,
  revisionRow,
  runIn,
} from './sample-run.testing';

describe('SampleRunStore', () => {
  const list = vi.fn<RunsDataService['list']>();
  const get = vi.fn<RunsDataService['get']>();
  const listAttempts = vi.fn<RunsDataService['listAttempts']>();
  const getDecision = vi.fn<RunsDataService['getDecision']>();
  const listEvidenceRevisions = vi.fn<RunsDataService['listEvidenceRevisions']>();
  let store: InstanceType<typeof SampleRunStore>;
  let hidden = false;

  beforeEach(() => {
    vi.useFakeTimers();
    hidden = false;
    Object.defineProperty(document, 'hidden', { configurable: true, get: () => hidden });
    for (const mock of [list, get, listAttempts, getDecision, listEvidenceRevisions])
      mock.mockReset();
    listEvidenceRevisions.mockResolvedValue({ items: [], next_cursor: null });
    list.mockResolvedValue({ items: [runSummary('r-1', 'running')], next_cursor: null });
    get.mockResolvedValue(runIn('running'));
    listAttempts.mockResolvedValue(attemptPage());
    getDecision.mockResolvedValue(PENDING_DECISION);
    TestBed.configureTestingModule({
      providers: [
        SampleRunStore,
        {
          provide: RunsDataService,
          useValue: { list, get, listAttempts, getDecision, listEvidenceRevisions },
        },
      ],
    });
    store = TestBed.inject(SampleRunStore);
  });

  afterEach(() => {
    Reflect.deleteProperty(document, 'hidden');
    vi.useRealTimers();
  });

  const tick = (milliseconds = 0) => vi.advanceTimersByTimeAsync(milliseconds);
  const setHidden = async (value: boolean) => {
    hidden = value;
    document.dispatchEvent(new Event('visibilitychange'));
    await tick();
  };

  it('looks for a run until one exists, then reads only that run', async () => {
    list.mockResolvedValueOnce({ items: [], next_cursor: null });
    store.start('p-1');
    await tick();
    expect(store.phase()).toBe('ready');
    expect(store.run()).toBeNull();
    expect(get).not.toHaveBeenCalled();

    await tick(POLL_FAST_MS);
    expect(list).toHaveBeenLastCalledWith('p-1', { limit: 50 });
    expect(store.run()?.state).toBe('running');

    await tick(POLL_FAST_MS);
    expect(list).toHaveBeenCalledTimes(2);
  });

  it('reads every 2 s at first and every 10 s after 30 s', async () => {
    store.start('p-1');
    await tick(30_000);
    const fast = get.mock.calls.length;
    expect(fast).toBe(30_000 / POLL_FAST_MS + 1);

    await tick(POLL_SLOW_MS - 1);
    expect(get).toHaveBeenCalledTimes(fast);
    await tick(1);
    expect(get).toHaveBeenCalledTimes(fast + 1);
  });

  it('never has two reads of the run in flight', async () => {
    const pending = deferred<RunStateDto>();
    get.mockReturnValueOnce(pending.promise);
    store.start('p-1');
    await tick(60_000);
    store.checkNow();
    await tick();
    expect(get).toHaveBeenCalledTimes(1);

    pending.resolve(runIn('running'));
    await tick();
    expect(get).toHaveBeenCalledTimes(2);
  });

  it.each([
    ['the step is left', () => TestBed.resetTestingModule()],
    ['the project changes', () => store.start('p-2')],
  ])('asks for no run when %s while the list is in flight', async (_why, leave) => {
    const runs = deferred<Awaited<ReturnType<RunsDataService['list']>>>();
    list.mockReturnValueOnce(runs.promise);
    list.mockResolvedValue({ items: [], next_cursor: null });
    store.start('p-1');
    await tick();

    leave();
    runs.resolve({ items: [runSummary('r-1', 'running')], next_cursor: null });
    await tick();
    expect(get).not.toHaveBeenCalled();
  });

  it('never lets an older answer replace the one a retry asked for', async () => {
    get.mockResolvedValue(runIn('complete'));
    const slow = deferred<unknown>();
    getDecision.mockReturnValueOnce(slow.promise);
    getDecision.mockResolvedValue(FAILED_DECISION);
    store.start('p-1');
    await tick();

    store.retryResults();
    await tick();
    slow.resolve(PENDING_DECISION);
    await tick();
    expect(store.decision()).not.toBeNull();
    expect(store.decision()?.kind).not.toBe('pending');
  });

  it('runs a check asked for during a read once that read has ended', async () => {
    get.mockResolvedValue(runIn('complete'));
    const slow = deferred<unknown>();
    getDecision.mockReturnValueOnce(slow.promise);
    getDecision.mockResolvedValue(FAILED_DECISION);
    store.start('p-1');
    await tick();

    store.checkNow();
    await tick();
    expect(store.check()).toBe('busy');
    expect(get).toHaveBeenCalledTimes(1);

    slow.resolve(PENDING_DECISION);
    await tick();
    expect(get).toHaveBeenCalledTimes(2);
    expect(store.check()).toBe('done');
    expect(store.decision()?.kind).not.toBe('pending');
  });

  it('reports no outcome for a check whose decision read failed', async () => {
    get.mockResolvedValue(runIn('complete'));
    getDecision.mockResolvedValueOnce(PENDING_DECISION);
    store.start('p-1');
    await tick();
    getDecision.mockRejectedValueOnce(failure('unavailable', 503));

    store.checkNow();
    await tick();

    expect(store.decisionError()).not.toBeNull();
    expect(store.check()).toBe('none');
  });

  it('still runs that check when the tab was hidden before the read ended', async () => {
    get.mockResolvedValue(runIn('complete'));
    const slow = deferred<unknown>();
    getDecision.mockReturnValueOnce(slow.promise);
    store.start('p-1');
    await tick();
    store.checkNow();
    await setHidden(true);
    slow.resolve(PENDING_DECISION);
    await tick();
    expect(get).toHaveBeenCalledTimes(1);

    await setHidden(false);
    expect(get).toHaveBeenCalledTimes(2);
    expect(store.check()).toBe('done');
  });

  it('holds while the tab is hidden and resumes when it returns', async () => {
    store.start('p-1');
    await tick();
    await setHidden(true);
    await tick(60_000);
    expect(get).toHaveBeenCalledTimes(1);

    await setHidden(false);
    expect(get).toHaveBeenCalledTimes(2);
  });

  it('goes back to waiting when the followed run is canceled, then takes the next one', async () => {
    store.start('p-1');
    await tick();
    expect(store.attempts()).not.toBeNull();

    get.mockResolvedValue(runIn('canceled'));
    list.mockResolvedValue({ items: [runSummary('r-1', 'canceled')], next_cursor: null });
    await tick(POLL_FAST_MS);
    expect(store.run()).toBeNull();
    expect(store.canceled()).toBe(true);
    expect(store.attempts()).toBeNull();
    expect(store.decision()).toBeNull();

    list.mockResolvedValue({
      items: [runSummary('r-1', 'canceled'), runSummary('r-2', 'running')],
      next_cursor: null,
    });
    get.mockResolvedValue({ ...runIn('complete'), run_id: 'r-2' });
    await tick(POLL_FAST_MS);
    expect(store.run()?.run_id).toBe('r-2');
    expect(store.canceled()).toBe(false);
    expect(store.terminal()).toBe(true);
  });

  it('keeps looking while every run is canceled, within the 15 minutes', async () => {
    list.mockResolvedValue({ items: [runSummary('r-1', 'canceled')], next_cursor: null });
    store.start('p-1');
    await tick(POLL_STOP_AFTER_MS);
    expect(store.phase()).toBe('ready');
    expect(store.canceled()).toBe(true);
    expect(store.stopped()).toBe(true);
    expect(get).not.toHaveBeenCalled();
    const calls = list.mock.calls.length;

    store.checkNow();
    await tick();
    expect(list).toHaveBeenCalledTimes(calls + 1);
    expect(store.stopped()).toBe(false);
  });

  it.each(['complete', 'incomplete'] as const)(
    'stops reading once the run is %s, after one fresh read of its results',
    async (state) => {
      get.mockResolvedValueOnce(runIn('running')).mockResolvedValue(runIn(state));
      store.start('p-1');
      await tick();
      await tick(POLL_FAST_MS);
      expect(store.terminal()).toBe(true);
      expect(listAttempts).toHaveBeenCalledTimes(2);
      expect(getDecision).toHaveBeenCalledTimes(2);

      await tick(POLL_STOP_AFTER_MS);
      await setHidden(true);
      await setHidden(false);
      expect(get).toHaveBeenCalledTimes(2);
      expect(store.stopped()).toBe(false);
    },
  );

  it('stops after 15 minutes and starts a new wait on demand', async () => {
    store.start('p-1');
    await tick(POLL_STOP_AFTER_MS);
    expect(store.stopped()).toBe(true);
    const calls = get.mock.calls.length;
    await tick(POLL_STOP_AFTER_MS);
    expect(get).toHaveBeenCalledTimes(calls);

    store.checkNow();
    await tick();
    expect(store.stopped()).toBe(false);
    await tick(POLL_FAST_MS);
    expect(get).toHaveBeenCalledTimes(calls + 2);
  });

  it('stops reading when the step is destroyed', async () => {
    store.start('p-1');
    await tick();
    TestBed.resetTestingModule();
    await tick(60_000);
    expect(get).toHaveBeenCalledTimes(1);
  });

  it('waits out Retry-After, keeps the run on screen, then reads again', async () => {
    store.start('p-1');
    await tick();
    get.mockRejectedValueOnce(failure('rate_limited', 429, 30));
    await tick(POLL_FAST_MS);
    expect(store.run()?.state).toBe('running');
    expect(store.pollError()?.kind).toBe('rate_limited');
    expect(store.waiting()).toBe(true);
    store.checkNow();
    await tick(29_999);
    expect(get).toHaveBeenCalledTimes(2);

    await tick(1);
    expect(get).toHaveBeenCalledTimes(3);
    expect(store.pollError()).toBeNull();
  });

  it.each([
    ['rate_limited', 429],
    ['unavailable', 503],
  ] as const)('holds a check after the attempts are refused as %s', async (kind, status) => {
    get.mockResolvedValue(runIn('complete'));
    listAttempts.mockRejectedValueOnce(failure(kind, status, 30));
    store.start('p-1');
    await tick();
    expect(store.waiting()).toBe(true);
    expect(store.retryAfterSeconds()).toBe(30);
    store.checkNow();
    await tick(29_999);
    expect(get).toHaveBeenCalledTimes(1);

    await tick(1);
    expect(store.waiting()).toBe(false);
  });

  it('never reads a finished run on a timer after a failed check', async () => {
    get.mockResolvedValue(runIn('complete'));
    store.start('p-1');
    await tick();
    get.mockRejectedValueOnce(failure('unavailable', 503, 30));

    store.checkNow();
    await tick();
    expect(store.stopped()).toBe(true);
    expect(store.pollError()?.kind).toBe('unavailable');

    await tick(POLL_STOP_AFTER_MS);
    await setHidden(true);
    await setHidden(false);
    expect(get).toHaveBeenCalledTimes(2);
  });

  it('withdraws everything it showed when access is refused', async () => {
    store.start('p-1');
    await tick();
    get.mockRejectedValueOnce(failure('forbidden', 403));
    await tick(POLL_FAST_MS);
    expect(store.phase()).toBe('failed');
    expect(store.run()).toBeNull();
    expect(store.attempts()).toBeNull();
    await tick(POLL_STOP_AFTER_MS);
    expect(get).toHaveBeenCalledTimes(2);
  });

  it('reports a failed first read and recovers on demand', async () => {
    list.mockRejectedValueOnce(failure('unavailable', 503));
    store.start('p-1');
    await tick(60_000);
    expect(store.phase()).toBe('failed');
    expect(list).toHaveBeenCalledTimes(1);

    store.checkNow();
    await tick();
    expect(store.phase()).toBe('ready');
    expect(store.run()?.state).toBe('running');
  });

  it('says there are more attempts when the first page is not the last', async () => {
    listAttempts.mockResolvedValue({ ...attemptPage(), next_cursor: 'next' });
    store.start('p-1');
    await tick();
    expect(listAttempts).toHaveBeenCalledWith('r-1', { limit: 20 });
    expect(store.moreAttempts()).toBe(true);
  });

  it('reads no results for a run that has not started', async () => {
    get.mockResolvedValue(runIn('queued'));
    store.start('p-1');
    await tick(POLL_FAST_MS);
    expect(listAttempts).not.toHaveBeenCalled();
    expect(getDecision).not.toHaveBeenCalled();
  });

  it('reads the frozen revision only once the run is finished, and keeps it', async () => {
    store.start('p-1');
    await tick();
    expect(listEvidenceRevisions).not.toHaveBeenCalled();

    get.mockResolvedValue({ ...runIn('complete'), current_evidence_revision_id: 'ev-2' });
    listEvidenceRevisions.mockResolvedValue({ items: [revisionRow(2)], next_cursor: null });
    await tick(POLL_FAST_MS);
    expect(listEvidenceRevisions).toHaveBeenCalledExactlyOnceWith('r-1', { limit: 1 });
    expect(store.revision()?.revision_no).toBe(2);

    get.mockRejectedValueOnce(failure('unavailable', 503));
    store.checkNow();
    await tick();
    expect(store.pollError()?.kind).toBe('unavailable');
    expect(store.revision()?.revision_no).toBe(2);
  });

  it('offers a new check when the frozen revision cannot be read', async () => {
    get.mockResolvedValue({ ...runIn('incomplete'), current_evidence_revision_id: 'ev-1' });
    listEvidenceRevisions.mockRejectedValueOnce(failure('unavailable', 503));
    listEvidenceRevisions.mockResolvedValue({ items: [revisionRow(1)], next_cursor: null });
    store.start('p-1');
    await tick();
    expect(store.revision()).toBeNull();
    expect(store.pollError()?.kind).toBe('unavailable');
    expect(store.stopped()).toBe(true);

    store.checkNow();
    await tick();
    expect(store.revision()?.revision_no).toBe(1);
    expect(store.pollError()).toBeNull();
    expect(store.stopped()).toBe(false);
  });
});
