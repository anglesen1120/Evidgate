import { TestBed } from '@angular/core/testing';
import { afterEach, describe, expect, it, vi } from 'vitest';

import {
  ConsoleUnderTest,
  HISTORY,
  must,
  OPERATOR,
  page,
  SESSION_URL,
  SETTINGS_URL,
  sessionBody,
  settle,
} from '../console.test-support';
import { SessionStore } from '../session/session.store';

/** Signed in with an idle deadline `idleMs` away. */
async function signedIn(idleMs: number): Promise<ConsoleUnderTest> {
  const app = ConsoleUnderTest.start('/settings');
  (await app.request('GET', SESSION_URL)).flush(sessionBody(idleMs));
  return app;
}

async function expectSignedOut(app: ConsoleUnderTest, heading: string): Promise<void> {
  await settle(() => expect(page.text()).toContain(heading));
  expect(app.router.url).toBe('/sign-in');
  expect(page.text()).not.toContain(OPERATOR);
  expect(document.querySelector('input')).toBeNull();
  await settle(() => expect(document.activeElement?.textContent?.trim()).toBe(heading));
}

describe('the end of a session', () => {
  afterEach(() => vi.restoreAllMocks());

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

    await settle(() => expect(page.text()).toContain('Sign-out could not be confirmed'));
    expect(page.input().value).toBe('90');
  });

  it('offers a new sign-in when the sign-out request cannot be verified', async () => {
    const app = await ConsoleUnderTest.settings();

    page.button('Sign out').click();
    const request = await app.request('POST', '/internal/operator/session/sign-out');
    app.fail(request, 403, 'csrf_failed');

    await settle(() => expect(page.link('Sign in again')).toContain('/auth/start'));
    expect(page.text()).toContain('The sign-out request could not be verified');
  });

  it.each([
    [412, 'precondition_failed', true],
    [422, 'validation_failed', true],
    [429, 'rate_limited', true],
    [403, 'forbidden', true],
    [503, 'unavailable', false],
    [0, 'lost', false],
  ])('moves the idle deadline after a %i answer: %#', async (status, code, moves) => {
    const app = await ConsoleUnderTest.settings();
    const session = TestBed.inject(SessionStore);
    const idle = (): string => {
      const state = session.state();
      return state.status === 'signed-in' ? state.session.idleExpiresAt : '';
    };
    const before = idle();
    page.type('180');
    page.submit();
    const put = await app.request('PUT', SETTINGS_URL);
    const later = vi.spyOn(Date, 'now').mockReturnValue(Date.now() + 60_000);

    if (status === 0) put.error(new ProgressEvent('error'));
    else app.fail(put, status, code);

    await new Promise((resolve) => setTimeout(resolve, 20));
    later.mockRestore();
    expect(idle() > before).toBe(moves);
  });

  it('reads the session once reads answer after a failed entry check', async () => {
    const app = ConsoleUnderTest.start('/settings');
    app.fail(await app.request('GET', SESSION_URL), 503, 'unavailable');
    await app.serveSettings(3, 90, HISTORY);

    (await app.request('GET', SESSION_URL)).flush(sessionBody(400));

    await expectSignedOut(app, 'Your session ended');
  });

  it('ends at the idle deadline without waiting for the server', async () => {
    const app = await signedIn(400);
    await app.serveSettings(3, 90, HISTORY);

    await expectSignedOut(app, 'Your session ended');
  });

  it('still ends when its timer fires before the wall clock reaches the deadline', async () => {
    const app = await signedIn(400);
    await app.serveSettings(3, 90, HISTORY);
    await settle(() => expect(page.text()).toContain(OPERATOR));
    const clock = Date.now.bind(Date);
    vi.spyOn(Date, 'now').mockImplementation(() => clock() - 1_000);

    await expectSignedOut(app, 'Your session ended');
  });

  it('warns before the idle deadline and reads the session to stay signed in', async () => {
    const app = await signedIn(90_000);
    await app.serveSettings(3, 90, HISTORY);
    await settle(() => expect(page.text()).toContain('Your session is about to expire'));

    page.button('Stay signed in').click();
    (await app.request('GET', SESSION_URL)).flush(sessionBody());

    await settle(() => expect(page.text()).not.toContain('Your session is about to expire'));
    expect(must(page.input(), 'the field').value).toBe('90');
  });
});
