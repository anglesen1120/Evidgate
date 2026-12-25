// The one way out for everything a job delivers: once the server says the lease is another's, or
// the job's signal aborts, no further request leaves this host.
import { CliError, readBoundedText } from '@evidgate/cli/shared';
import { isErrorEnvelope } from '@evidgate/sdk';

import type { Clock } from '../clock.js';

export interface LeaseGate {
  /** Refuses to send after the lease is stale or the signal aborted. */
  readonly fetch: typeof fetch;
  /** Aborts with the job's signal or a stale lease. */
  readonly signal: AbortSignal;
  /** A wait that ends at once when the gate closes. */
  readonly sleep: (ms: number) => Promise<void>;
  /** The server answered `stale_lease`. */
  readonly stale: boolean;
}

// An error envelope is a code, an id and a short message.
const maxRefusalBytes = 16 * 1024;

export function createLeaseGate(options: {
  readonly fetch: typeof fetch;
  readonly signal: AbortSignal;
  readonly clock: Clock;
}): LeaseGate {
  const closed = new AbortController();
  const signal = AbortSignal.any([options.signal, closed.signal]);
  const shut = (): CliError => new CliError('nothing more is sent', { code: 'delivery_stopped' });
  let stale = false;

  const gated: typeof fetch = async (input, init) => {
    if (signal.aborted) {
      throw shut();
    }
    const own = init?.signal ?? (input instanceof Request ? input.signal : undefined);
    const response = await options.fetch(input, {
      ...init,
      signal: own ? AbortSignal.any([signal, own]) : signal,
    });
    if (response.status === 409 && (await refusalCode(response.clone())) === 'stale_lease') {
      stale = true;
      closed.abort();
    }
    return response;
  };

  return {
    fetch: gated,
    signal,
    async sleep(ms) {
      if (signal.aborted) {
        throw shut();
      }
      await options.clock.sleep(ms, signal);
    },
    get stale() {
      return stale;
    },
  };
}

async function refusalCode(response: Response): Promise<string | undefined> {
  try {
    const body: unknown = JSON.parse(await readBoundedText(response, maxRefusalBytes));
    return isErrorEnvelope(body) ? body.error.code : undefined;
  } catch {
    return undefined;
  }
}
