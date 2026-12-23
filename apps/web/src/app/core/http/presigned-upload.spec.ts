import {
  PRESIGNED_MIN_BYTES_PER_SECOND,
  PRESIGNED_STALL_MS,
  sendPresigned,
  type PresignedTransfer,
} from './presigned-upload';

/** A request the spec drives by hand: what was set on it, and which event it answers with. */
class FakeXhr {
  static last: FakeXhr;
  readonly upload: { onprogress: ((event: { loaded: number }) => void) | null } = {
    onprogress: null,
  };
  onload: (() => void) | null = null;
  onerror: (() => void) | null = null;
  onabort: (() => void) | null = null;
  withCredentials = true;
  status = 0;
  readonly headers: Record<string, string> = {};
  opened: [string, string] | null = null;
  sent: unknown = null;

  constructor() {
    FakeXhr.last = this;
  }
  open(method: string, url: string): void {
    this.opened = [method, url];
  }
  setRequestHeader(name: string, value: string): void {
    this.headers[name] = value;
  }
  send(body: unknown): void {
    this.sent = body;
  }
  abort(): void {
    this.onabort?.();
  }
  answer(status: number): void {
    this.status = status;
    this.onload?.();
  }
}

describe('sendPresigned', () => {
  const body = new Blob(['synthetic']);
  let controller: AbortController;
  const request = (overrides: Partial<PresignedTransfer> = {}): PresignedTransfer => ({
    url: 'https://storage.invalid/put?signature=synthetic',
    headers: { 'Content-Type': 'application/pdf' },
    body,
    signal: controller.signal,
    onProgress: () => undefined,
    ...overrides,
  });

  beforeEach(() => {
    controller = new AbortController();
    vi.stubGlobal('XMLHttpRequest', FakeXhr);
  });
  afterEach(() => {
    vi.unstubAllGlobals();
    vi.useRealTimers();
  });

  it('PUTs the bytes without credentials and with the signed headers only', async () => {
    const seen: number[] = [];
    const outcome = sendPresigned(request({ onProgress: (sent) => seen.push(sent) }));
    const xhr = FakeXhr.last;
    expect(xhr.opened).toEqual(['PUT', 'https://storage.invalid/put?signature=synthetic']);
    expect(xhr.headers).toEqual({ 'Content-Type': 'application/pdf' });
    expect(xhr.withCredentials).toBe(false);
    expect(xhr.sent).toBe(body);
    xhr.upload.onprogress?.({ loaded: 4 });
    xhr.answer(200);
    expect(await outcome).toEqual({ kind: 'sent' });
    expect(seen).toEqual([4]);
  });

  it('reports a request the browser blocked (status 0) instead of staying pending', async () => {
    const outcome = sendPresigned(request());
    FakeXhr.last.onerror?.();
    expect(await outcome).toEqual({ kind: 'blocked' });
  });

  it('reports the status of a refusing storage', async () => {
    const outcome = sendPresigned(request());
    FakeXhr.last.answer(403);
    expect(await outcome).toEqual({ kind: 'refused', status: 403 });
  });

  it('aborts with its signal, also when it was aborted before it started', async () => {
    const outcome = sendPresigned(request());
    controller.abort();
    expect(await outcome).toEqual({ kind: 'aborted' });
    expect(await sendPresigned(request())).toEqual({ kind: 'aborted' });
  });

  it('gives up on a transfer that stops moving, counting from its last progress', async () => {
    vi.useFakeTimers();
    let settled: unknown;
    void sendPresigned(request()).then((value) => (settled = value));
    await vi.advanceTimersByTimeAsync(PRESIGNED_STALL_MS - 1);
    FakeXhr.last.upload.onprogress?.({ loaded: 1 });
    await vi.advanceTimersByTimeAsync(PRESIGNED_STALL_MS - 1);
    expect(settled).toBeUndefined();
    await vi.advanceTimersByTimeAsync(1);
    expect(settled).toEqual({ kind: 'stalled' });
  });

  it('gives a same-origin transfer the time its size needs, then gives up', async () => {
    vi.useFakeTimers();
    vi.stubGlobal(
      'fetch',
      vi.fn(
        (_url: string, init: RequestInit) =>
          new Promise<Response>((_resolve, reject) => {
            init.signal?.addEventListener('abort', () => reject(new Error('aborted')));
          }),
      ),
    );
    const url = new URL('/storage/put', globalThis.location.href).href;
    // Ten seconds of data at the slowest accepted rate, on top of the stall allowance.
    const large = new Blob([new Uint8Array(PRESIGNED_MIN_BYTES_PER_SECOND * 10)]);
    let settled: unknown;
    void sendPresigned(request({ url, body: large })).then((value) => (settled = value));
    await vi.advanceTimersByTimeAsync(PRESIGNED_STALL_MS + 9_999);
    expect(settled).toBeUndefined();
    await vi.advanceTimersByTimeAsync(1);
    expect(settled).toEqual({ kind: 'stalled' });
  });

  it('sends a same-origin target through fetch with credentials omitted', async () => {
    const fetchCall = vi.fn(() => Promise.resolve(new Response(null, { status: 200 })));
    vi.stubGlobal('fetch', fetchCall);
    const url = new URL('/storage/put', globalThis.location.href).href;
    expect(await sendPresigned(request({ url }))).toEqual({ kind: 'sent' });
    expect(fetchCall).toHaveBeenCalledWith(
      url,
      expect.objectContaining({
        method: 'PUT',
        credentials: 'omit',
        headers: { 'Content-Type': 'application/pdf' },
      }),
    );
    fetchCall.mockRejectedValueOnce(new TypeError('Failed to fetch'));
    expect(await sendPresigned(request({ url }))).toEqual({ kind: 'blocked' });
  });
});
