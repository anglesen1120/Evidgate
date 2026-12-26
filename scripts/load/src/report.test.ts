import { describe, expect, it } from 'vitest';

import { observedFetch, Tally, type Attempt } from './attempts.js';
import { latencyStats, percentile } from './report.js';

describe('percentile', () => {
  it('takes the nearest rank of an unsorted sample', () => {
    const latencies = Array.from({ length: 200 }, (_, index) => 200 - index);

    expect(latencyStats(latencies)).toEqual({ p50: 100, p95: 190, p99: 198, max: 200 });
    expect(percentile([7], 99)).toBe(7);
    expect(latencyStats([])).toEqual({ p50: 0, p95: 0, p99: 0, max: 0 });
  });
});

describe('observedFetch', () => {
  it('contacts the named origin and no other', async () => {
    const sent: string[] = [];
    const seen: Attempt[] = [];
    const inner: typeof fetch = (input) => {
      sent.push(new Request(input).url);
      return Promise.resolve(new Response(null, { status: 204 }));
    };
    const fetchImpl = observedFetch(inner, 'http://127.0.0.1:8080', (a) => seen.push(a));

    await fetchImpl('http://127.0.0.1:8080/v1/ci/token');
    await expect(fetchImpl('http://127.0.0.1:9090/v1/ci/token')).rejects.toThrow('--host');

    expect(sent).toEqual(['http://127.0.0.1:8080/v1/ci/token']);
    expect(seen).toEqual([{ status: 204 }]);
  });
});

describe('Tally', () => {
  it('counts events attempts by status and 5xx from every request', () => {
    const tally = new Tally();

    tally.count({ status: 200 });
    tally.count({ status: 429 });
    tally.count({ status: 'transport' });
    tally.count({ status: 500 });
    tally.observe({ status: 502 });
    tally.observe({ status: 201 });

    expect(tally.httpStatus).toEqual({ '200': 1, '429': 1, '500': 1, transport: 1 });
    expect(tally.serverErrors).toBe(2);
  });
});
