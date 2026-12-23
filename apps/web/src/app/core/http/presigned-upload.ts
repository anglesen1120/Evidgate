// Sends a file's bytes to a presigned storage URL. The URL is a bearer credential: nothing here
// logs it or puts it in an outcome. The request bypasses `HttpClient` on purpose, so no
// interceptor can add the XSRF token, the tenant header or any other application header, and the
// browser is told to send no credentials.
import { InjectionToken } from '@angular/core';

/** No byte accepted and no answer for this long ends a transfer that reports its progress. */
export const PRESIGNED_STALL_MS = 60_000;

/** The slowest rate at which a transfer without progress events is still waited for. */
export const PRESIGNED_MIN_BYTES_PER_SECOND = 64 * 1024;

/**
 * The total time a transfer without progress events may take: its size at the slowest accepted
 * rate, plus the stall allowance.
 */
export function presignedDeadlineMs(bytes: number): number {
  return PRESIGNED_STALL_MS + Math.ceil((bytes * 1000) / PRESIGNED_MIN_BYTES_PER_SECOND);
}

export interface PresignedTransfer {
  readonly url: string;
  /** The signed headers the server named; sent verbatim and nothing else is added. */
  readonly headers: Readonly<Record<string, string>>;
  readonly body: Blob;
  readonly signal: AbortSignal;
  readonly onProgress: (sentBytes: number) => void;
}

/**
 * `blocked` is a request the browser never completed (network, CORS or content security policy),
 * `refused` an answer outside 2xx, `stalled` a transfer that stopped moving or, where progress
 * cannot be seen, outlived its total deadline.
 */
export type PresignedUploadOutcome =
  | { readonly kind: 'sent' }
  | { readonly kind: 'aborted' }
  | { readonly kind: 'blocked' }
  | { readonly kind: 'stalled' }
  | { readonly kind: 'refused'; readonly status: number };

export type PresignedUpload = (request: PresignedTransfer) => Promise<PresignedUploadOutcome>;

/**
 * `XMLHttpRequest`, the only browser transport that reports upload progress. It sends cookies to
 * its own origin whatever `withCredentials` says, so a same-origin target goes through `fetch`,
 * which can omit them and reports no progress: it is bounded by a total deadline instead.
 */
export const sendPresigned: PresignedUpload = (request) => {
  const target = new URL(request.url, globalThis.location.href);
  return target.origin === globalThis.location.origin
    ? sendWithoutCredentials(request)
    : sendWithProgress(request);
};

async function sendWithoutCredentials(request: PresignedTransfer): Promise<PresignedUploadOutcome> {
  const deadline = new AbortController();
  const timer = setTimeout(() => deadline.abort(), presignedDeadlineMs(request.body.size));
  try {
    const response = await fetch(request.url, {
      method: 'PUT',
      headers: request.headers,
      body: request.body,
      credentials: 'omit',
      signal: AbortSignal.any([request.signal, deadline.signal]),
    });
    return response.ok ? { kind: 'sent' } : { kind: 'refused', status: response.status };
  } catch {
    if (request.signal.aborted) return { kind: 'aborted' };
    return { kind: deadline.signal.aborted ? 'stalled' : 'blocked' };
  } finally {
    clearTimeout(timer);
  }
}

function sendWithProgress(request: PresignedTransfer): Promise<PresignedUploadOutcome> {
  const { signal } = request;
  if (signal.aborted) return Promise.resolve({ kind: 'aborted' });
  return new Promise((resolve) => {
    const xhr = new XMLHttpRequest();
    let timer: ReturnType<typeof setTimeout> | undefined;
    let stalled = false;
    const abort = (): void => xhr.abort();
    const finish = (outcome: PresignedUploadOutcome): void => {
      clearTimeout(timer);
      signal.removeEventListener('abort', abort);
      resolve(outcome);
    };
    const watch = (): void => {
      clearTimeout(timer);
      timer = setTimeout(() => {
        stalled = true;
        xhr.abort();
      }, PRESIGNED_STALL_MS);
    };
    xhr.upload.onprogress = (event) => {
      watch();
      request.onProgress(event.loaded);
    };
    xhr.onload = () =>
      finish(
        xhr.status >= 200 && xhr.status < 300
          ? { kind: 'sent' }
          : { kind: 'refused', status: xhr.status },
      );
    xhr.onerror = () => finish({ kind: 'blocked' });
    xhr.onabort = () => finish({ kind: stalled ? 'stalled' : 'aborted' });
    try {
      xhr.open('PUT', request.url);
      xhr.withCredentials = false;
      for (const [name, value] of Object.entries(request.headers)) {
        xhr.setRequestHeader(name, value);
      }
      signal.addEventListener('abort', abort, { once: true });
      watch();
      xhr.send(request.body);
    } catch {
      // A malformed URL or a policy that throws instead of firing `error`.
      finish({ kind: 'blocked' });
    }
  });
}

/** The transport the upload data service uses; the fixtures build replaces it. */
export const PRESIGNED_UPLOAD = new InjectionToken<PresignedUpload>('PRESIGNED_UPLOAD', {
  providedIn: 'root',
  factory: () => sendPresigned,
});
