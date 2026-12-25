// Who signs a delivery's requests. A command signs with the CI ingest token; a program with its own
// credential supplies its own and reaches the same sender, finalize and uploader.
import { getToken } from './auth/getToken.js';
import { deleteCachedToken } from './auth/tokenCache.js';

import type { ExchangeDeps } from './auth/exchange.js';
import type { ResolvedConfig } from './config.js';

export interface Bearer {
  /** The token of the next request. */
  token(): Promise<string>;
  /** The server refused the last token; it must not be answered again. */
  refused(): Promise<void>;
}

/** The CI ingest token: exchanged at the first use, kept, and purged from the cache when refused. */
export function ciBearer(config: ResolvedConfig, deps: ExchangeDeps): Bearer {
  let pending: Promise<string> | undefined;
  return {
    async token() {
      const current = (pending ??= getToken(config, deps).then((result) => result.token));
      try {
        return await current;
      } catch (error) {
        // A failed exchange is not kept: the next request tries again.
        if (pending === current) pending = undefined;
        throw error;
      }
    },
    async refused() {
      pending = undefined;
      // Best effort: the server's own answer is the error that must surface.
      await deleteCachedToken(config).catch(() => undefined);
    },
  };
}
