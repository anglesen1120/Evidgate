import { abortableDelay } from './abortable-delay';

describe('abortableDelay', () => {
  beforeEach(() => vi.useFakeTimers());
  afterEach(() => vi.useRealTimers());

  it('resolves true after the wait and false as soon as the signal aborts', async () => {
    const passed = abortableDelay(100, new AbortController().signal);
    await vi.advanceTimersByTimeAsync(100);
    expect(await passed).toBe(true);

    const controller = new AbortController();
    const abandoned = abortableDelay(100, controller.signal);
    controller.abort();
    expect(await abandoned).toBe(false);
    expect(vi.getTimerCount()).toBe(0);
    expect(await abortableDelay(100, controller.signal)).toBe(false);
  });
});
