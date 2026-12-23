import { describe, expect, it } from 'vitest';

import { maskTitle, pathLooksSecret } from './secretText.js';

describe('maskTitle', () => {
  it('masks a quoted secret-shaped value and listed secrets only', () => {
    const secret = 'a'.repeat(32);
    expect(maskTitle(`Type "${secret}" into the Token field`)).toBe(
      'Type "[redacted]" into the Token field',
    );
    expect(maskTitle('Type "hunter2" into the Password field', ['hunter2'])).toBe(
      'Type "[redacted]" into the Password field',
    );
    expect(maskTitle('Click the "Save" button')).toBe('Click the "Save" button');
    expect(maskTitle('Open "Dashboard" and "Settings"')).toBe('Open "Dashboard" and "Settings"');
  });

  it('masks secret path segments and query values outside quotes', () => {
    const token = 'ghp_0123456789abcdef0123456789abcdef0123';
    expect(maskTitle(`Go to /reset/${token}`)).toBe('Go to /reset/[redacted]');
    expect(maskTitle(`Open /reset/${token} now`)).toBe('Open /reset/[redacted] now');
    expect(maskTitle('Go to /reset?token=abc123')).toBe('Go to /reset?token=[redacted]');
    expect(maskTitle('Go to /reset/?api_key=hunter2&page=2')).toBe(
      'Go to /reset/?api_key=[redacted]&page=2',
    );
    expect(maskTitle(`Go to /reset#access_token=${token}`)).toBe(
      'Go to /reset#access_token=[redacted]',
    );
    expect(maskTitle('Open the billing page.')).toBe('Open the billing page.');
  });
});

describe('pathLooksSecret', () => {
  it('flags a secret segment, query value or fragment anywhere in the path', () => {
    const token = 'a'.repeat(32);
    expect(pathLooksSecret(`/reset/${token}`)).toBe(true);
    expect(pathLooksSecret('/reset?token=hunter2')).toBe(true);
    expect(pathLooksSecret('/reset?page=2&api_key=hunter2')).toBe(true);
    expect(pathLooksSecret(`/reset#access_token=${token}`)).toBe(true);
    expect(pathLooksSecret('/reset?page=2')).toBe(false);
    expect(pathLooksSecret('')).toBe(false);
  });
});
