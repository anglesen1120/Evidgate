// The SDK client of the agent's three routes, with the caps of the bodies they send.
import { createApiClient } from '@evidgate/cli/shared';
import type { Client } from '@evidgate/sdk';

/** The server's caps of the two routes that take a body. */
export const agentBodyCaps: Readonly<Record<string, number>> = {
  'POST /agents/token': 4096,
  'POST /jobs/{j}/heartbeat': 1024,
};

export function createAgentClient(apiUrl: string, fetchImpl: typeof fetch = fetch): Client {
  return createApiClient({ apiUrl }, undefined, fetchImpl, undefined, agentBodyCaps);
}
