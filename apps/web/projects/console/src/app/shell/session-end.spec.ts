import { describe, expect, it, vi } from 'vitest';

import {
  ConsoleUnderTest,
  HISTORY,
  must,
  OPERATOR,
  page,
  SESSION_URL,
  SETTINGS_URL,
  sessionBody,
} from '../console.test-support';

/** Signed in with an idle deadline `idleMs` away. */
async function signedIn(idleMs: number): Promise<ConsoleUnderTest> {
  const app = ConsoleUnderTest.start('/settings');
  (await app.request('GET', SESSION_URL)).flush(sessionBody(idleMs));
  return app;
}

async function expectSignedOut(app: ConsoleUnderTest, heading: string): Promise<void> {
  await vi.waitFor(() => expect(page.text()).toContain(heading));
  expect(app.router.url).toBe('/sign-in');
  expect(page.text()).not.toContain(OPERATOR);
  expect(document.querySelector('input')).toBeNull();
  await vi.waitFor(() => expect(document.activeElement?.textContent?.trim()).toBe(heading));
}

describe('the end of a session', () => {
  it('removes data and typed input when the server refuses the session', async () => {
    const app = await ConsoleUnderTest.settings();
    page.type('180');
    page.submit();

    app.fail(await app.request('PUT', SETTINGS_URL), 401, 'unauthorized');

    await expectSignedOut(app, 'Your session ended');
    await app.expectNoPublish();
    expect(JSON.stringify({ ...localStorage, ...sessionStorage })).not.toContain('180');
  });

  it('signs out on request', async () => {
    const app = await ConsoleUnderTest.settings();

    page.button('Sign out').click();
    (await app.request('POST', '/internal/operator/session/sign-out')).flush(null, {
      status: 204,
      statusText: 'No Content',
    });

    await expectSignedOut(app, 'You are signed out');
  });

  it('stays signed in and says so when sign-out is not confirmed', async () => {
    const app = await ConsoleUnderTest.settings();

    page.button('Sign out').click();
    app.fail(await app.request('POST', '/internal/operator/session/sign-out'), 503, 'unavailable');

    await vi.waitFor(() => expect(page.text()).toContain('Sign-out could not be confirmed'));
    expect(page.input().value).toBe('90');
  });

  it('ends at the idle deadline without waiting for the server', async () => {
    const app = await signedIn(400);
    await app.serveSettings(3, 90, HISTORY);

    await expectSignedOut(app, 'Your session ended');
  });

  it('warns before the idle deadline and reads the session to stay signed in', async () => {
    const app = await signedIn(90_000);
    await app.serveSettings(3, 90, HISTORY);
    await vi.waitFor(() => expect(page.text()).toContain('Your session is about to expire'));

    page.button('Stay signed in').click();
    (await app.request('GET', SESSION_URL)).flush(sessionBody());

    await vi.waitFor(() => expect(page.text()).not.toContain('Your session is about to expire'));
    expect(must(page.input(), 'the field').value).toBe('90');
  });
});
