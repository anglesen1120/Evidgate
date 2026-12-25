// An abort has to reach a request that is already waiting, also after a garbage collection has run.
import { createServer, type Server } from 'node:http';
import { setTimeout as delay } from 'node:timers/promises';
import { setFlagsFromString } from 'node:v8';
import { runInNewContext } from 'node:vm';

import { claimJob } from '@evidgate/sdk';
import { afterEach, describe, expect, it } from 'vitest';

import { createApiClient } from './client.js';

setFlagsFromString('--expose-gc');
const collect = runInNewContext('gc') as () => void;

const stalls = [
  { label: 'the headers', partial: false },
  { label: 'the body', partial: true },
];

describe('the API client while a request is waiting', () => {
  let server: Server | undefined;

  afterEach(() => {
    server?.closeAllConnections();
    server?.close();
  });

  async function stalled(partial: boolean): Promise<string> {
    server = createServer((_request, response) => {
      if (partial) {
        response.writeHead(200, { 'content-type': 'application/json' });
        response.write('{"jo');
      }
    });
    await new Promise<void>((resolve) => {
      server?.listen(0, '127.0.0.1', resolve);
    });
    const address = server.address();
    return `http://127.0.0.1:${String(typeof address === 'object' ? address?.port : '')}`;
  }

  it.each(stalls)('ends on abort when the server holds back $label', async ({ partial }) => {
    const client = createApiClient({ apiUrl: await stalled(partial) });
    const stop = new AbortController();
    const settled = claimJob({
      client,
      headers: { 'Idempotency-Key': 'k' },
      signal: AbortSignal.any([stop.signal, AbortSignal.timeout(30_000)]),
    }).then(
      () => 'ended',
      () => 'ended',
    );
    await delay(100);
    for (let pass = 0; pass < 3; pass += 1) {
      collect();
      await delay(20);
    }
    stop.abort();

    expect(await Promise.race([settled, delay(1_000, 'still waiting')])).toBe('ended');
  });
});
