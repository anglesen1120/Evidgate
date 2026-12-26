import { describe, expect, it } from 'vitest';

import { runCommand } from './command.js';
import { errorAnswer, harness, uuidFrom, type EventsCall, type Harness } from './fakes.testing.js';

const argv = [
  'refusals',
  ...['--host', 'localhost:8080', '--synthetic-tenant', '--fixture', 'f.json'],
  ...['--output', 'refusals.json'],
];

/** The fake's quota tenant is number 3. */
const overQuota = (call: EventsCall) =>
  call.projectId === uuidFrom(30)
    ? errorAnswer(429, 'quota_exceeded', { 'Retry-After': '86400' })
    : undefined;

const reportOf = (test: Harness): unknown => JSON.parse(test.files.get('refusals.json') ?? '');

describe('refusals', () => {
  it('records one 429 attempt, a duplicate resend and the server refusing 501 events', async () => {
    const test = harness({ hooks: { events: overQuota } });

    await expect(runCommand(argv, test.runtime)).resolves.toBe(0);

    expect(reportOf(test)).toMatchObject({
      quota: { attempts: 1, status: 429, code: 'quota_exceeded', retryAfter: '86400' },
      duplicate: {
        first: { accepted: 10, duplicates: 0 },
        second: { accepted: 0, duplicates: 10 },
      },
      oversize: { events: 501, status: 413, code: 'batch_too_large' },
      ok: true,
    });
    expect(test.server.calls.map((call) => call.events.length)).toEqual([500, 10, 10, 501]);
  });

  it('fails when the quota tenant is not refused', async () => {
    const test = harness();

    await expect(runCommand(argv, test.runtime)).resolves.toBe(1);

    expect(reportOf(test)).toMatchObject({ quota: { status: 200, ok: false }, ok: false });
    expect(test.out.join('')).toContain('FAIL refusals: quota=false');
  });
});
