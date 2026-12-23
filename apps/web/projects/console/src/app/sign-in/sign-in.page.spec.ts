import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { ConsoleUnderTest, must, page, SESSION_URL } from '../console.test-support';
import { requireSession } from '../session/session.guard';

const BASE = '/internal/operator/console/en/';
const START = '/internal/operator/auth/start?returnUrl=';

function signInAddress(): string {
  const link = must(document.querySelector('a[href^="/internal/operator/auth/"]'), 'the link');
  return must(link.getAttribute('href'), 'its address');
}

async function open(query: Record<string, string>): Promise<ConsoleUnderTest> {
  const search = new URLSearchParams(query).toString();
  const app = ConsoleUnderTest.start(`/sign-in?${search}`);
  await vi.waitFor(() => signInAddress());
  return app;
}

describe('sign-in', () => {
  let base: HTMLBaseElement;

  beforeEach(() => {
    base = document.createElement('base');
    base.setAttribute('href', BASE);
    document.head.append(base);
  });
  afterEach(() => base.remove());

  it.each([
    ['refused', 'Sign-in refused'],
    ['attempt', 'The sign-in could not be verified'],
    ['unavailable', 'The identity provider is not available'],
    ['throttled', 'Too many sign-in attempts'],
    ['closed', 'Operator sign-in is closed'],
  ])('shows the %s refusal', async (reason, heading) => {
    await open({ reason });

    expect(page.text()).toContain(heading);
  });

  it('never shows an unknown reason', async () => {
    await open({ reason: '<img src=x onerror=alert(1)>', wait: 'hostile-wait' });

    expect(page.text()).toContain('The sign-in could not be verified');
    expect(document.body.innerHTML).not.toContain('onerror');
    expect(page.text()).not.toContain('hostile-wait');
  });

  it.each([
    ['60', 'Wait 60 seconds, then try again.'],
    ['1', 'Wait 1 second, then try again.'],
    ['-5', 'Try again shortly.'],
  ])('words a wait of %s', async (wait, message) => {
    await open({ reason: 'throttled', wait });

    expect(page.text()).toContain(message);
  });

  it('returns to the console path the server names', async () => {
    await open({ returnUrl: '/internal/operator/console/vi/settings' });

    expect(signInAddress()).toBe(
      START + encodeURIComponent('/internal/operator/console/vi/settings'),
    );
  });

  it('returns a signed-out visitor to the route they asked for', async () => {
    // A route below settings: for /settings itself the fallback is the same address.
    const app = ConsoleUnderTest.start('/settings/history', [
      { path: 'settings/history', canActivate: [requireSession], children: [] },
    ]);
    app.fail(await app.request('GET', SESSION_URL), 401, 'unauthenticated');

    await vi.waitFor(() =>
      expect(signInAddress()).toBe(START + encodeURIComponent(`${BASE}settings/history`)),
    );
  });

  it.each([
    'https://evil.example/',
    '//evil.example/internal/operator/console/',
    '/internal/operator/console/../../session',
    '/internal/operator/console/en/settings?next=//evil.example',
    '/v1/projects',
  ])('ignores the return address %s', async (returnUrl) => {
    await open({ returnUrl });

    expect(signInAddress()).toBe(START + encodeURIComponent(`${BASE}settings`));
  });
});
