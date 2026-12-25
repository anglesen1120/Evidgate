// The shared redactor's registry only grows, so the agent keeps the lasting secrets and a short
// window of short-lived ones and rebuilds the registry after the window overflows.
import { redact, redacted, resetSecrets } from '@evidgate/cli/shared';
import { beforeEach, describe, expect, it } from 'vitest';

import { keepSecret, passingSecret, tokenSecret } from './redaction.js';

beforeEach(() => {
  resetSecrets();
});

describe('passingSecret', () => {
  it('keeps lasting secrets and the newest short-lived ones masked after the window overflows', () => {
    const lasting = 'lasting-secret-value-0123456789';
    keepSecret(lasting);
    const passing = Array.from(
      { length: 20 },
      (_, index) => `passing-secret-${String(index).padStart(2, '0')}-0123456789`,
    );

    for (const value of passing) {
      passingSecret(value);
    }

    // Positive control: with no registration, text passes through unchanged.
    expect(redact('plain text')).toBe('plain text');
    // The lasting secret survived every rebuild of the registry.
    expect(redact(`lasting ${lasting} end`)).toBe(`lasting ${redacted} end`);
    // The newest short-lived secrets are still masked.
    const newest = passing.slice(-8);
    for (const value of newest) {
      const output = redact(`newest ${value} end`);
      expect(output).toContain(redacted);
      expect(output).not.toContain(value);
    }
    // The oldest ones fell out of the window.
    const oldest = passing.slice(0, 8);
    expect(redact(oldest[0] ?? '')).toBe(oldest[0]);
  });

  it('keeps the token in use masked however many sign-in attempts follow it', () => {
    const token = 'token-in-use-0123456789';
    tokenSecret(token);
    for (let attempt = 0; attempt < 40; attempt += 1) {
      passingSecret(`assertion-${String(attempt).padStart(2, '0')}-0123456789`);
    }

    expect(redact(`sent ${token} again`)).toBe(`sent ${redacted} again`);
  });

  it('masks short-lived secrets below the window limit too', () => {
    const first = 'short-lived-first-0123456789';
    const second = 'short-lived-second-0123456789';

    passingSecret(first);
    passingSecret(second);

    expect(redact(first)).toBe(redacted);
    expect(redact(second)).toBe(redacted);
  });
});

describe('keepSecret', () => {
  it('masks a lasting secret in the raw and base64 forms', () => {
    const value = 'key-material-value-0123456789';
    keepSecret(value);

    expect(redact(`raw ${value}`)).toBe(`raw ${redacted}`);
    expect(redact(Buffer.from(value, 'utf8').toString('base64'))).toBe(redacted);
  });
});
