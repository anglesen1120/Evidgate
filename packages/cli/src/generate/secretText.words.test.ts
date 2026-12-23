import { describe, expect, it } from 'vitest';

import { maskTitle, textLooksSecret } from './secretText.js';

// "user:pass123456" style credential as padded base64 (ends in '==').
const PADDED = 'dXNlcjpzZWNyZXRwYXNzMTIzNDU2Nzg5MDEyMzQ1Ng==';

describe('padded and keyed secrets', () => {
  it('masks padded base64 in a query value and keeps the path flagged', () => {
    expect(textLooksSecret(`/cb?code=${PADDED}`)).toBe(true);
    expect(maskTitle(`Go to /cb?code=${PADDED}`)).toBe('Go to /cb?code=[redacted]');
  });

  it('masks a value that ends in = after a secret key', () => {
    expect(textLooksSecret('/reset?token=hunter2=')).toBe(true);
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
  const token = `ghp_${'0123456789abcdef'.repeat(3).slice(0, 36)}`;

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
    // Joined here so the repository's literal-secret scan does not read a credential URL.
    const userinfo = ['admin', 'pw'].join(':');
    expect(maskTitle(`Open https://${userinfo}@example.test/home`)).toBe(
      'Open https://[redacted]@example.test/home',
    );
    expect(maskTitle('Open https://example.test/a@b')).toBe('Open https://example.test/a@b');
  });

  it('redacts a whole path flagged only as a whole, and every listed secret', () => {
    const wholeOnly = '/AbCd1234/EfGh5678/IjKl9012/MnOp3456';
    expect(textLooksSecret(wholeOnly)).toBe(true);
    expect(maskTitle(`Open ${wholeOnly} now`)).toBe('Open [redacted] now');
    expect(maskTitle('Open /files/a1b2 now', ['/files/a1b2'])).toBe('Open [redacted] now');
  });
});

describe('query and fragment values', () => {
  const slashy = 'AbCd1234/EfGh5678/IjKl9012+MnOp3456==';
  const slashPadded = 'dXNlcjpz/ZWNyZXRwYXNz+MTIzNDU2Nzg5MDEyMzQ1Ng==';

  it('masks a whole value that contains / and =', () => {
    expect(textLooksSecret(`/cb?code=${slashy}`)).toBe(true);
    expect(maskTitle(`Go to /cb?code=${slashy}`)).toBe('Go to /cb?code=[redacted]');
    expect(maskTitle(`Go to /cb?code=${slashPadded}`)).toBe('Go to /cb?code=[redacted]');
  });

  it('masks the whole value of a secret key, slash included', () => {
    expect(textLooksSecret('/reset?token=hunter2/rest')).toBe(true);
    expect(maskTitle('Go to /reset?token=hunter2/rest')).toBe('Go to /reset?token=[redacted]');
  });

  it('keeps pairs separate and masks a fragment value', () => {
    expect(maskTitle('Go to /a?page=2/3&token=x/y;sort=name#top')).toBe(
      'Go to /a?page=2/3&token=[redacted];sort=name#top',
    );
    expect(maskTitle(`Go to /a?page=1#access_token=${slashy}`)).toBe(
      'Go to /a?page=1#access_token=[redacted]',
    );
  });
});

describe('listed values', () => {
  it('replaces a short listed value only where it stands alone', () => {
    expect(maskTitle('Type "a" into the Password field', ['a'])).toBe(
      'Type "[redacted]" into the Password field',
    );
    expect(maskTitle('Use hunter2 now', ['hunter2'])).toBe('Use [redacted] now');
    expect(maskTitle('Use key=hunter2.', ['hunter2'])).toBe('Use key=[redacted].');
  });
});

describe('a token inside a longer text', () => {
  it('is flagged wherever it stands', () => {
    const token = `ghp_${'0123456789abcdef'.repeat(3).slice(0, 36)}`;
    expect(textLooksSecret(`Copy ${token}`)).toBe(true);
    expect(textLooksSecret(`my key ${token}`)).toBe(true);
    expect(textLooksSecret('token:hunter2')).toBe(true);
    expect(textLooksSecret('Display name')).toBe(false);
  });
});
