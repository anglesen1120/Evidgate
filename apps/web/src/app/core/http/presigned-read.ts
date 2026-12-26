// Reads a stored file's bytes from a presigned storage URL, for a screen that shows them itself. The
// URL is a bearer credential: nothing here logs it or puts it in an outcome. `fetch`, not
// `HttpClient`, so no interceptor can add the XSRF token, the tenant header or any other application
// header; the browser is told to send no cookie and no referrer, and to cache nothing.
import { InjectionToken } from '@angular/core';

import { isWebAddress } from '../../shared/browser/signed-url';

/** A file that is not answered within this time is given up. */
export const PRESIGNED_READ_TIMEOUT_MS = 60_000;

export interface PresignedReading {
  readonly url: string;
  /** Reading stops, and nothing is returned, once the file proves longer than this. */
  readonly maxBytes: number;
  readonly signal: AbortSignal;
}

/**
 * `blocked` is a request the browser never completed (network, CORS, content security policy, the
 * deadline or not a web address), `refused` an answer outside 2xx.
 */
export type PresignedReadOutcome =
  | { readonly kind: 'read'; readonly bytes: Uint8Array<ArrayBuffer> }
  | { readonly kind: 'aborted' }
  | { readonly kind: 'blocked' }
  | { readonly kind: 'refused' }
  | { readonly kind: 'too-large' };

export type PresignedRead = (request: PresignedReading) => Promise<PresignedReadOutcome>;

export const readPresigned: PresignedRead = async ({ url, maxBytes, signal }) => {
  if (!isWebAddress(url)) return { kind: 'blocked' };
  try {
    const response = await fetch(url, {
      credentials: 'omit',
      referrerPolicy: 'no-referrer',
      cache: 'no-store',
      signal: AbortSignal.any([signal, AbortSignal.timeout(PRESIGNED_READ_TIMEOUT_MS)]),
    });
    if (!response.ok) {
      void response.body?.cancel();
      return { kind: 'refused' };
    }
    const bytes = await readAtMost(response, maxBytes);
    return bytes === null ? { kind: 'too-large' } : { kind: 'read', bytes };
  } catch {
    return { kind: signal.aborted ? 'aborted' : 'blocked' };
  }
};

async function readAtMost(
  response: Response,
  maxBytes: number,
): Promise<Uint8Array<ArrayBuffer> | null> {
  const reader = response.body?.getReader();
  const chunks: Uint8Array[] = [];
  let length = 0;
  while (reader) {
    const { done, value } = await reader.read();
    if (done) break;
    length += value.byteLength;
    if (length > maxBytes) {
      await reader.cancel();
      return null;
    }
    chunks.push(value);
  }
  const bytes = new Uint8Array(length);
  let offset = 0;
  for (const chunk of chunks) {
    bytes.set(chunk, offset);
    offset += chunk.byteLength;
  }
  return bytes;
}

/** The reader a screen uses; a spec and the fixtures build replace it. */
export const PRESIGNED_READ = new InjectionToken<PresignedRead>('evidgate.presigned-read', {
  providedIn: 'root',
  factory: () => readPresigned,
});
