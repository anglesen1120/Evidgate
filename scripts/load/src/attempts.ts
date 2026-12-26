// Every HTTP attempt is observed where it leaves: status or transport failure, the server's
// error code and Retry-After. The same seam refuses any origin but the target's.
import { isErrorEnvelope } from '@evidgate/sdk';

export interface Attempt {
  readonly status: number | 'transport';
  /** The server's `error.code` of a non-2xx answer. */
  readonly code?: string;
  readonly retryAfter?: string;
}

export function observedFetch(
  fetchImpl: typeof fetch,
  origin: string,
  record: (attempt: Attempt) => void,
): typeof fetch {
  return async (input, init) => {
    const url = input instanceof Request ? input.url : input.toString();
    if (new URL(url).origin !== origin) {
      throw new Error('refused a request to a host other than --host');
    }
    let response: Response;
    try {
      response = await fetchImpl(input, init);
    } catch (error) {
      record({ status: 'transport' });
      throw error;
    }
    record(await attemptOf(response));
    return response;
  };
}

async function attemptOf(response: Response): Promise<Attempt> {
  const retryAfter = response.headers.get('retry-after');
  const base = {
    status: response.status,
    ...(retryAfter === null ? {} : { retryAfter }),
  };
  if (response.ok) {
    return base;
  }
  let body: unknown;
  try {
    body = await response.clone().json();
  } catch {
    return base;
  }
  return isErrorEnvelope(body) ? { ...base, code: body.error.code } : base;
}

/** Status counts and whether any attempt was a 5xx, retried or not. */
export class Tally {
  readonly httpStatus: Record<string, number> = {};
  serverErrors = 0;

  /** A request that is not an events POST: only a 5xx matters. */
  readonly observe = (attempt: Attempt): void => {
    if (typeof attempt.status === 'number' && attempt.status >= 500) {
      this.serverErrors += 1;
    }
  };

  readonly count = (attempt: Attempt): void => {
    this.observe(attempt);
    const key = String(attempt.status);
    this.httpStatus[key] = (this.httpStatus[key] ?? 0) + 1;
  };
}
