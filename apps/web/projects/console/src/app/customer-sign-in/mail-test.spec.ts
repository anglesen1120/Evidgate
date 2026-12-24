import type { TestRequest } from '@angular/common/http/testing';
import { afterEach, describe, expect, it, vi } from 'vitest';

import { type ConsoleUnderTest, must, page, revisionId, settle } from '../console.test-support';
import { MAIL_TEST_POLL_MS, MAIL_TEST_POLLS } from './mail-test.store';
import {
  mailBody,
  MAIL,
  MAIL_URL,
  openScreen,
  SENDER,
  serveGroup,
  TEST_ID,
  TEST_URL,
} from './sign-in.test-support';

const RESULT_URL = `${TEST_URL}/${TEST_ID}`;
const card = () => document.querySelector('ops-mail-test')?.textContent ?? '';
const send = () => page.button('Send test message');

function answer(state: string, rest: object = {}): object {
  return { id: TEST_ID, revision_id: revisionId(2), state, ...rest };
}

/** The screen with timers under the spec's control, so polling happens only when it says. */
async function screen(): Promise<ConsoleUnderTest> {
  const app = await openScreen();
  await settle(() => send());
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
  return app;
}

async function queue(app: ConsoleUnderTest): Promise<TestRequest> {
  send().click();
  const post = await app.request('POST', TEST_URL);
  post.flush(answer('queued'), { status: 202, statusText: 'Accepted' });
  await settle(() => expect(card()).toContain('Queued'));
  return post;
}

/** Lets one poll fire and answers it. */
async function poll(app: ConsoleUnderTest, body: object): Promise<void> {
  await vi.advanceTimersByTimeAsync(MAIL_TEST_POLL_MS);
  app.http.expectOne(RESULT_URL).flush(body);
  await vi.advanceTimersByTimeAsync(0);
}

function reads(app: ConsoleUnderTest): number {
  return app.http.match((request) => request.url.startsWith(TEST_URL)).length;
}

describe('the test message', () => {
  afterEach(() => vi.useRealTimers());

  it('sends no body under the revision shown and follows the queue to accepted', async () => {
    const app = await screen();
    const post = await queue(app);
    expect(post.request.headers.get('If-Match')).toBe(`"${revisionId(2)}"`);
    expect(post.request.body).toBeNull();
    expect(card()).toContain('There is no result yet');

    await poll(app, answer('provider_accepted'));

    await settle(() => expect(card()).toContain('Accepted by the provider'));
    expect(card()).toContain('Accepted does not mean delivered');
    expect(card()).not.toContain('Check status');
    await vi.advanceTimersByTimeAsync(10 * MAIL_TEST_POLL_MS);
    expect(reads(app)).toBe(0);
  });

  it.each([
    ['failed', 'provider_refused', 'The test message failed', 'provider refused the message'],
    ['suppressed', 'address_suppressed', 'was suppressed', 'on the suppression list'],
    ['failed', 'configuration_changed', 'The test message failed', 'settings changed before'],
    ['failed', 'brand_new_reason', 'The test message failed', 'does not know'],
  ])('shows a %s result and its code: %s', async (state, code, heading, text) => {
    const app = await screen();
    await queue(app);

    await poll(app, answer(state, { failure_code: code }));

    await settle(() => expect(card()).toContain(heading));
    expect(card()).toContain(text);
    expect(document.querySelector('ops-mail-test code')?.textContent).toBe(code);
  });

  it('stops checking by itself and then checks only when asked', async () => {
    const app = await screen();
    await queue(app);
    for (let read = 0; read < MAIL_TEST_POLLS; read += 1) await poll(app, answer('queued'));

    await settle(() => expect(card()).toContain('stopped checking'));
    await vi.advanceTimersByTimeAsync(10 * MAIL_TEST_POLL_MS);
    expect(reads(app)).toBe(0);

    page.button('Check now').click();
    (await app.request('GET', RESULT_URL)).flush(answer('provider_accepted'));

    await settle(() => expect(card()).toContain('Accepted by the provider'));
    await settle(() =>
      expect(document.activeElement?.textContent).toContain('Accepted by the provider'),
    );
  });

  it('reads nothing more once the screen is left', async () => {
    const app = await screen();
    await queue(app);
    await poll(app, answer('queued'));

    await app.router.navigateByUrl('/settings');
    await settle(() => expect(document.querySelector('ops-mail-test')).toBeNull());
    await vi.advanceTimersByTimeAsync(10 * MAIL_TEST_POLL_MS);

    expect(reads(app)).toBe(0);
  });

  it('stops reading and offers a check when a result cannot be read', async () => {
    const app = await screen();
    await queue(app);
    await vi.advanceTimersByTimeAsync(MAIL_TEST_POLL_MS);
    app.fail(app.http.expectOne(RESULT_URL), 500, 'internal_error');

    await settle(() => expect(card()).toContain('The result could not be read'));
    await vi.advanceTimersByTimeAsync(10 * MAIL_TEST_POLL_MS);
    expect(reads(app)).toBe(0);
    expect(card()).toContain('Check now');
  });

  it('shows the wait after too many sends and sends nothing until it is over', async () => {
    const app = await screen();
    send().click();
    (await app.request('POST', TEST_URL)).flush(
      { error: { code: 'rate_limited', message: 'x', request_id: 'req-example-9999' } },
      { status: 429, statusText: 'rate_limited', headers: { 'Retry-After': '1200' } },
    );

    await settle(() => expect(card()).toContain('Wait about 20 min'));
    expect(send().getAttribute('aria-disabled')).toBe('true');
    send().click();
    await vi.advanceTimersByTimeAsync(0);
    expect(reads(app)).toBe(0);

    await vi.advanceTimersByTimeAsync(1_200_000);
    await settle(() => expect(send().getAttribute('aria-disabled')).toBe('false'));
  });

  it('names no wait when the server asks for none', async () => {
    const app = await screen();
    send().click();
    (await app.request('POST', TEST_URL)).flush(
      { error: { code: 'rate_limited', message: 'x', request_id: 'req-example-9999' } },
      { status: 429, statusText: 'rate_limited', headers: { 'Retry-After': '0' } },
    );

    await settle(() => expect(card()).toContain('Try again later'));
    expect(card()).not.toContain('Wait about');
    expect(send().getAttribute('aria-disabled')).toBe('false');
  });

  it.each([
    ['diagnostic_recipient_missing', 'no test recipient configured'],
    ['mail_disabled', 'Outgoing mail is turned off'],
  ])('says why nothing was sent: %s', async (code, text) => {
    const app = await screen();
    send().click();
    app.fail(await app.request('POST', TEST_URL), 409, code);

    await settle(() => expect(card()).toContain(text));
    expect(card()).not.toContain('Queued');
    await vi.advanceTimersByTimeAsync(10 * MAIL_TEST_POLL_MS);
    expect(reads(app)).toBe(0);
  });

  it('reads the settings again when they changed and sends the next test under them', async () => {
    const app = await screen();
    send().click();
    app.fail(await app.request('POST', TEST_URL), 412, 'precondition_failed');
    await serveGroup(app, MAIL_URL, 3, mailBody(3, { ...MAIL, sender: `x${SENDER}` }));

    await settle(() => expect(card()).toContain('changed after this screen read them'));
    send().click();
    const again = await app.request('POST', TEST_URL);
    expect(again.request.headers.get('If-Match')).toBe(`"${revisionId(3)}"`);
  });

  it('asks for a new sign-in and returns focus to the button', async () => {
    const app = await screen();
    send().click();
    app.fail(await app.request('POST', TEST_URL), 403, 'sign_in_required');

    await settle(() => expect(page.text()).toContain('This command needs a sign-in'));
    page.button('Cancel').click();
    await settle(() => expect(document.activeElement).toBe(send()));
  });

  it('cannot be sent before a mail key exists', async () => {
    const app = await openScreen({ sender: SENDER });
    const button = await settle(() => send());

    expect(button.disabled).toBe(true);
    expect(card()).toContain('Configure mail before sending a test.');
    must(button, 'the button').click();
    app.http.expectNone(TEST_URL);
  });
});
