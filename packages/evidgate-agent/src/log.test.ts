// One JSON line per event, with only the closed set of fields, registered values masked, and
// control characters escaped so nothing in a field can start a second line.
import { redacted, registerSecret, resetSecrets } from '@evidgate/cli/shared';
import { beforeEach, describe, expect, it } from 'vitest';

import { createLogSink } from './logSink.testing.js';

const fixedTime = Date.parse('2026-01-01T00:00:00.000Z');

beforeEach(() => {
  resetSecrets();
});

describe('createLog', () => {
  it('writes one JSON line per event with only the closed fields', () => {
    const sink = createLogSink(() => fixedTime);
    const extraFields = {
      code: 'ok',
      epoch: 7,
      request_id: 'req-1',
      token: 'leaked-token',
      repository: 'https://example.invalid/private',
      nested: { command: 'rm -rf /' },
      flag: true,
    };

    sink.log('claim', extraFields);
    sink.log('heartbeat');

    expect(sink.lines).toHaveLength(2);
    expect(sink.lines.every((line) => line.endsWith('\n'))).toBe(true);
    expect(sink.lines.join('').split('\n')).toHaveLength(3);
    expect(sink.events()).toEqual([
      {
        time: '2026-01-01T00:00:00.000Z',
        event: 'claim',
        code: 'ok',
        epoch: 7,
        request_id: 'req-1',
      },
      { time: '2026-01-01T00:00:00.000Z', event: 'heartbeat' },
    ]);
  });

  it('masks registered secret values in field text', () => {
    const secret = 'registered-secret-value-0123456789';
    registerSecret(secret);
    const sink = createLogSink(() => fixedTime);

    sink.log('request', { code: `failed for ${secret}`, keyword: 'plain-value' });

    const [line] = sink.lines;
    expect(line).not.toContain(secret);
    expect(sink.events()[0]).toEqual({
      time: '2026-01-01T00:00:00.000Z',
      event: 'request',
      code: `failed for ${redacted}`,
      keyword: 'plain-value',
    });
  });

  it('keeps control characters and U+2028 on the same line', () => {
    const sink = createLogSink(() => fixedTime);
    const value = 'a\nb\rc\u2028d\u2029e\u0000f\u001b[31mg';

    sink.log('tick\u2028line', { code: value });

    expect(sink.lines).toHaveLength(1);
    const [line = ''] = sink.lines;
    expect(line.endsWith('\n')).toBe(true);
    expect(line.split('\n')).toHaveLength(2);
    expect(line).not.toContain('\r');
    expect(line).not.toContain('\u2028');
    expect(line).not.toContain('\u2029');
    const parsed = JSON.parse(line) as { event: string; code: string };
    expect(parsed).toEqual({
      time: '2026-01-01T00:00:00.000Z',
      event: 'tick\u2028line',
      code: value,
    });
  });

  it('cuts long field strings to 256 characters', () => {
    const sink = createLogSink(() => fixedTime);

    sink.log('long', { code: 'x'.repeat(400), pointer: 'y'.repeat(300), keyword: 'short' });

    const parsed = sink.events()[0] ?? {};
    expect(parsed['code']).toBe('x'.repeat(256));
    expect(parsed['pointer']).toBe('y'.repeat(256));
    expect(parsed['keyword']).toBe('short');
  });
});
