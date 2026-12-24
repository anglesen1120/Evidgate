import type { RunPage, RunSummary } from '@evidgate/sdk';

import {
  SAMPLE_RUN_PAGE_CAP,
  SAMPLE_RUN_PAGE_SIZE,
  selectSampleRun,
  type SampleRunReads,
} from './sample-run-selection';
import { runPage, runState, runSummary } from './onboarding-progress.service.test-support';

const canceledPage = (next: string | null): RunPage => ({
  items: Array.from({ length: SAMPLE_RUN_PAGE_SIZE }, (_, index) =>
    runSummary(`r-${index}`, '2026-10-20T08:00:00Z', 'canceled'),
  ),
  next_cursor: next,
});

describe('selectSampleRun', () => {
  const list = vi.fn<SampleRunReads['list']>();
  const get = vi.fn<SampleRunReads['get']>();
  const select = () => selectSampleRun({ list, get });
  const rows = (...items: RunSummary[]) => list.mockResolvedValue(runPage(items));

  beforeEach(() => {
    list.mockReset();
    get.mockReset();
    get.mockImplementation((runId) => Promise.resolve(runState(runId, 'complete')));
  });

  it('passes over a canceled run for the completed one after it', async () => {
    rows(
      runSummary('r-canceled', '2026-10-20T08:00:00Z', 'canceled'),
      runSummary('r-later', '2026-10-22T08:00:00Z', 'complete'),
      runSummary('r-next', '2026-10-21T08:00:00Z', 'complete'),
    );

    const selection = await select();

    expect(selection.run?.run_id).toBe('r-next');
    expect(selection.canceled).toBe(false);
    expect(list).toHaveBeenCalledWith({ limit: 50 });
  });

  it('chooses nothing and says so when every run was canceled', async () => {
    rows(runSummary('r-1', '2026-10-20T08:00:00Z', 'canceled'));

    expect(await select()).toEqual({ run: null, canceled: true });
    expect(get).not.toHaveBeenCalled();
  });

  it('claims no canceled run for a project without runs', async () => {
    rows();

    expect(await select()).toEqual({ run: null, canceled: false });
  });

  it('reads the next page past more than 50 canceled runs', async () => {
    list
      .mockResolvedValueOnce(canceledPage('page-2'))
      .mockResolvedValueOnce(runPage([runSummary('r-51', '2026-10-21T08:00:00Z', 'running')]));

    const selection = await select();

    expect(selection.run?.run_id).toBe('r-51');
    expect(list).toHaveBeenLastCalledWith({ limit: 50, cursor: 'page-2' });
  });

  it('stops at the page cap and keeps waiting', async () => {
    list.mockResolvedValue(canceledPage('more'));

    expect(await select()).toEqual({ run: null, canceled: true });
    expect(list).toHaveBeenCalledTimes(SAMPLE_RUN_PAGE_CAP);
  });

  it('drops a run that was canceled between the list and its own read', async () => {
    rows(runSummary('r-1', '2026-10-20T08:00:00Z', 'running'));
    get.mockResolvedValue(runState('r-1', 'canceled'));

    expect(await select()).toEqual({ run: null, canceled: true });
  });
});
