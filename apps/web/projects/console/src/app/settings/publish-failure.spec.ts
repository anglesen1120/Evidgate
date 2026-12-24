import type { ApiError } from '@web/core/http/api-error';
import { describe, expect, it } from 'vitest';

import { publishFailure } from './publish-failure';

function limited(retryAfterSeconds: number | null): ApiError {
  return {
    kind: 'rate_limited',
    status: 429,
    code: 'rate_limited',
    message: 'x',
    requestId: null,
    retryable: true,
    details: [],
    retryAfterSeconds,
  };
}

describe('a publish refused for being one too many', () => {
  it('names the pause the server asked for', () => {
    expect(publishFailure(limited(30)).message).toContain('Wait 30 seconds');
  });

  it.each([null, 0, -5, Number.NaN, Number.POSITIVE_INFINITY])(
    'names no wait for %s',
    (seconds) => {
      expect(publishFailure(limited(seconds)).message).toBe(
        'Too many requests. Nothing was saved. Try again shortly.',
      );
    },
  );
});
