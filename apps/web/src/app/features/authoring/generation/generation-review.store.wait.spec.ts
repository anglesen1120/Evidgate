import { TestBed } from '@angular/core/testing';

import { AuthoringGenerationDataService } from '../../../core/data/authoring-generation-data.service';
import { GenerationReviewStore } from './generation-review.store';
import {
  PROJECT,
  RUN,
  apiFailure,
  checklistItem,
  detailWith,
  outputRef,
} from './generation-stages.testing';

const OTHER_RUN = '018f0000-0000-7000-8000-0000b7421008';
const REFS = [outputRef('checklist_item', 'c1'), outputRef('manual_test_case', 'm1')];
const WAIT_SECONDS = 30;

describe('GenerationReviewStore Retry-After wait', () => {
  const listChecklistItems = vi.fn<AuthoringGenerationDataService['listChecklistItems']>();
  const readManualCase = vi.fn<AuthoringGenerationDataService['readManualCase']>();
  const read = vi.fn<AuthoringGenerationDataService['read']>();
  const accept = vi.fn<AuthoringGenerationDataService['accept']>();
  let store: InstanceType<typeof GenerationReviewStore>;

  beforeEach(() => {
    vi.resetAllMocks();
    listChecklistItems.mockResolvedValue({ items: [checklistItem('c1')], complete: true });
    // One draft that cannot be read, so the list offers its Reload.
    readManualCase.mockRejectedValue(apiFailure());
    read.mockResolvedValue({ detail: detailWith(REFS), etag: '"1"', retryAfterSeconds: null });
    TestBed.configureTestingModule({
      providers: [
        GenerationReviewStore,
        {
          provide: AuthoringGenerationDataService,
          useValue: { listChecklistItems, readManualCase, read, accept },
        },
      ],
    });
    store = TestBed.inject(GenerationReviewStore);
    store.configure({ canWrite: true, narrow: false });
  });
  afterEach(() => {
    TestBed.resetTestingModule();
    vi.useRealTimers();
  });

  async function refuseOnce(kind: 'rate_limited' | 'unavailable', status: number): Promise<void> {
    accept.mockRejectedValue(apiFailure({ kind, status, retryAfterSeconds: WAIT_SECONDS }));
    store.setRun(PROJECT, RUN, detailWith(REFS), '"1"');
    await vi.waitFor(() => expect(store.loading()).toBe(false));
    store.toggle('checklist_item:c1');
    vi.useFakeTimers();
    await store.accept();
    expect(accept).toHaveBeenCalledTimes(1);
  }

  async function expectHeld(kind: 'rate_limited' | 'unavailable'): Promise<void> {
    expect(store.waiting()).toBe(true);
    expect(store.canAccept()).toBe(false);
    expect(store.acceptError()?.kind).toBe(kind);
    expect(store.acceptError()?.retryAfterSeconds).toBe(WAIT_SECONDS);
    await store.accept();
    expect(accept).toHaveBeenCalledTimes(1);
  }

  it.each([
    ['rate_limited', 429],
    ['unavailable', 503],
  ] as const)('keeps a %s wait and its reason across a reload', async (kind, status) => {
    await refuseOnce(kind, status);

    await store.reload();

    expect(store.selectedKeys()).toEqual(['checklist_item:c1']);
    await expectHeld(kind);
    await vi.advanceTimersByTimeAsync(WAIT_SECONDS * 1000 - 1);
    await expectHeld(kind);
    await vi.advanceTimersByTimeAsync(1);
    expect(store.canAccept()).toBe(true);
    await store.accept();
    expect(accept).toHaveBeenCalledTimes(2);
  });

  it('keeps the wait when the same generation is read again with a newer ETag', async () => {
    await refuseOnce('rate_limited', 429);

    store.setRun(PROJECT, RUN, detailWith(REFS), '"2"');
    await vi.advanceTimersByTimeAsync(0);

    expect(store.loading()).toBe(false);
    await expectHeld('rate_limited');
  });

  it('shows the refusal again when a reload that failed is repeated', async () => {
    await refuseOnce('rate_limited', 429);
    read.mockRejectedValueOnce(apiFailure({ kind: 'network', status: 0 }));

    await store.reload();
    expect(store.stale()).toBe(true);
    expect(store.canAccept()).toBe(false);
    await store.reload();

    expect(store.stale()).toBe(false);
    await expectHeld('rate_limited');
  });

  it('does not bring an elapsed wait back on a later reload', async () => {
    await refuseOnce('rate_limited', 429);
    await vi.advanceTimersByTimeAsync(WAIT_SECONDS * 1000);

    await store.reload();

    expect(store.acceptError()).toBeNull();
    expect(store.canAccept()).toBe(true);
  });

  it('does not keep A waiting after a switch to B and back to A', async () => {
    await refuseOnce('rate_limited', 429);

    store.setRun(PROJECT, OTHER_RUN, detailWith(REFS, { generation_id: OTHER_RUN }), '"1"');
    await vi.advanceTimersByTimeAsync(0);
    store.setRun(PROJECT, RUN, detailWith(REFS), '"1"');
    await vi.advanceTimersByTimeAsync(0);
    store.toggle('checklist_item:c1');

    expect(store.waiting()).toBe(false);
    expect(store.acceptError()).toBeNull();
    expect(store.canAccept()).toBe(true);
    await store.accept();
    expect(accept).toHaveBeenCalledTimes(2);
    expect(accept.mock.calls[1]?.[1]).toBe(RUN);
  });

  it.each([
    ['the page resets for a new route', true],
    ['another run is set directly', false],
  ])('leaves the wait behind when %s', async (_what, reset) => {
    await refuseOnce('rate_limited', 429);

    if (reset) store.reset();
    store.setRun(PROJECT, OTHER_RUN, detailWith(REFS, { generation_id: OTHER_RUN }), '"1"');
    await vi.advanceTimersByTimeAsync(0);
    store.toggle('checklist_item:c1');

    expect(store.waiting()).toBe(false);
    expect(store.acceptError()).toBeNull();
    expect(store.canAccept()).toBe(true);
    await store.accept();
    expect(accept).toHaveBeenCalledTimes(2);
    expect(accept.mock.calls[1]?.[1]).toBe(OTHER_RUN);
  });
});
