import { describe, expect, it } from 'vitest';

import { maskTitle, pathLooksSecret } from './secretText.js';

// "user:pass123456" style credential as padded base64 (ends in '==').
const PADDED = 'dXNlcjpzZWNyZXRwYXNzMTIzNDU2Nzg5MDEyMzQ1Ng==';

describe('padded and keyed secrets', () => {
  it('masks padded base64 in a query value and keeps the path flagged', () => {
    expect(pathLooksSecret(`/cb?code=${PADDED}`)).toBe(true);
    expect(maskTitle(`Go to /cb?code=${PADDED}`)).toBe('Go to /cb?code=[redacted]');
  });

  it('masks a value that ends in = after a secret key', () => {
    expect(pathLooksSecret('/reset?token=hunter2=')).toBe(true);
    expect(maskTitle('Go to /reset?token=hunter2= now')).toBe('Go to /reset?token=[redacted] now');
  });

  it('masks padded base64 in prose', () => {
    expect(maskTitle(`Paste ${PADDED} into the box`)).toBe('Paste [redacted] into the box');
    expect(maskTitle(`Paste (${PADDED}).`)).toBe('Paste ([redacted]).');
  });

  it('keeps an ordinary key= query readable', () => {
    expect(maskTitle('Go to /list?page=2&sort=name')).toBe('Go to /list?page=2&sort=name');
  });
});

describe('secret shapes the piece split misses', () => {
  const token = 'ghp_0123456789abcdef0123456789abcdef0123';

  it('masks a bare secret word however it is wrapped', () => {
    expect(maskTitle(`Use \`${token}\` to sign in`)).toBe('Use `[redacted]` to sign in');
    expect(maskTitle(`Use <${token}>, then continue`)).toBe('Use <[redacted]>, then continue');
    expect(maskTitle(`Use (${token}).`)).toBe('Use ([redacted]).');
  });

  it('masks a secret base64 word that contains slashes', () => {
    const slashy = 'dXNlcjpz/ZWNyZXRwYXNz+MTIzNDU2Nzg5MDEyMzQ1Ng==';
    expect(maskTitle(`Paste ${slashy} here`)).toBe('Paste [redacted] here');
  });

  it('masks the value of token:VALUE', () => {
    expect(maskTitle('Send token:hunter2 now')).toBe('Send token:[redacted] now');
    expect(maskTitle('Open the token page')).toBe('Open the token page');
  });

  it('redacts URL userinfo', () => {
    expect(maskTitle('Open https://admin:pw@example.test/home')).toBe(
      'Open https://[redacted]@example.test/home',
    );
    expect(maskTitle('Open https://example.test/a@b')).toBe('Open https://example.test/a@b');
  });

  it('redacts a whole path flagged only as a whole, and every listed secret', () => {
    const wholeOnly = '/AbCd1234/EfGh5678/IjKl9012/MnOp3456';
    expect(pathLooksSecret(wholeOnly)).toBe(true);
    expect(maskTitle(`Open ${wholeOnly} now`)).toBe('Open [redacted] now');
    expect(maskTitle('Open /files/a1b2 now', ['/files/a1b2'])).toBe('Open [redacted] now');
  });
});
