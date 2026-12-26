import { describe, expect, it } from 'vitest';

import { runCommand } from './command.js';
import { burstArgs, harness, ingestTokens } from './fakes.testing.js';

const without = (flag: string, takesValue: boolean): string[] => {
  const argv = burstArgs(100, 10);
  argv.splice(argv.indexOf(flag), takesValue ? 2 : 1);
  return argv;
};

const replaced = (flag: string, value: string): string[] => {
  const argv = burstArgs(100, 10);
  argv[argv.indexOf(flag) + 1] = value;
  return argv;
};

describe('refusals before any request', () => {
  it.each([
    ['no --host', without('--host', true), '--host'],
    ['no --synthetic-tenant', without('--synthetic-tenant', false), '--synthetic-tenant'],
    ['plain http to a remote host', replaced('--host', 'http://load.example:8080'), 'loopback'],
    ['a 501-event batch size', replaced('--batch-size', '501'), '--batch-size'],
    ['an odd event count', replaced('--events', '101'), '--events'],
  ])('%s', async (_name, argv, mention) => {
    const test = harness();

    await expect(runCommand(argv, test.runtime)).resolves.toBe(2);

    expect(test.server.urls).toEqual([]);
    expect(test.err.join('')).toContain(mention);
  });

  it('names a missing token variable without reading another tenant into a request', async () => {
    const test = harness({ env: { EVIDGATE_LOAD_TOKEN_1: 'synthetic-ingest-token-one' } });

    await expect(runCommand(burstArgs(100, 10), test.runtime)).resolves.toBe(2);

    expect(test.server.urls).toEqual([]);
    expect(test.err.join('')).toContain('EVIDGATE_LOAD_TOKEN_2');
  });

  it('refuses a tenant that is not marked synthetic', async () => {
    const test = harness({ tenants: [{ name: 'org-a', role: 'burst' }], env: ingestTokens });

    await expect(runCommand(burstArgs(100, 10), test.runtime)).resolves.toBe(2);

    expect(test.server.urls).toEqual([]);
  });
});
