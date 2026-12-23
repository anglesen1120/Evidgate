import { describe, expect, it } from 'vitest';

import {
  ConsoleUnderTest,
  HISTORY,
  HISTORY_URL,
  historyItem,
  OTHER_OPERATOR,
  page,
  revisionId,
  SESSION_URL,
  SETTINGS_URL,
  sessionBody,
  settle,
} from '../console.test-support';

const etag = (seq: number) => `"${revisionId(seq)}"`;
const NEWER = [historyItem(4, 120, 90, OTHER_OPERATOR), ...HISTORY];

describe('publishing over a newer revision', () => {
  async function refusedAsStale(): Promise<ConsoleUnderTest> {
    const app = await ConsoleUnderTest.settings();
    page.type('180');
    page.submit();
    const put = await app.request('PUT', SETTINGS_URL);
    expect(put.request.headers.get('If-Match')).toBe(etag(3));
    app.fail(put, 412, 'precondition_failed');
    await app.serveSettings(4, 120, NEWER);
    await settle(() => expect(page.text()).toContain('Someone else published a newer revision'));
    expect(page.text()).toContain('Your change was not saved');
    return app;
  }

  async function publishesOverNewer(app: ConsoleUnderTest): Promise<void> {
    await settle(() => expect(page.button('Publish new revision').disabled).toBe(false));
    page.submit();
    const again = await app.request('PUT', SETTINGS_URL);
    expect(again.request.headers.get('If-Match')).toBe(etag(4));
    expect(again.request.body).toEqual({ fields: { max_lifetime_days: 180 } });
  }

  it('keeps the typed value and sends it over the newer revision only on a press', async () => {
    const app = await refusedAsStale();

    expect(page.input().value).toBe('180');
    expect(page.text()).toContain(OTHER_OPERATOR);
    await app.expectNoPublish();

    await publishesOverNewer(app);
  });

  it('sends nothing when the operator keeps the typed value, until publish is pressed', async () => {
    const app = await refusedAsStale();

    page.button('Keep my values and review').click();
    await app.expectNoPublish();

    await publishesOverNewer(app);
  });

  it('drops the typed value on request and waits for a new change', async () => {
    const app = await refusedAsStale();

    page.button('Use the current values').click();

    await settle(() => expect(page.input().value).toBe('120'));
    page.submit();
    await app.expectNoPublish();
  });

  it('cannot publish when the newer revision cannot be read', async () => {
    const app = await ConsoleUnderTest.settings();
    page.type('180');
    page.submit();
    app.fail(await app.request('PUT', SETTINGS_URL), 412, 'precondition_failed');

    app.fail(await app.request('GET', SETTINGS_URL), 503, 'unavailable');

    await settle(() => expect(page.text()).toContain('This screen could not be loaded'));
    expect(document.querySelector('form')).toBeNull();
    await app.expectNoPublish();

    // The history asked for alongside the failed read is still open; its answer changes nothing.
    (await app.request('GET', HISTORY_URL)).flush({ items: NEWER, next_cursor: null });
    page.button('Try again').click();
    await app.serveSettings(4, 120, NEWER);
    await settle(() => expect(page.input().value).toBe('180'));
    await app.expectNoPublish();
  });
});

describe('a refused publish', () => {
  it.each([
    [428, 'precondition_required', 'did not receive the revision to publish over'],
    [503, 'unavailable', 'The operator service is not available right now'],
    [403, 'forbidden', 'The server refused this request'],
    [400, 'validation_failed', 'The server did not accept these values'],
    [500, 'internal_error', 'may or may not have been saved'],
  ])('explains a %i and does not send again', async (status, code, message) => {
    const app = await ConsoleUnderTest.settings();
    page.type('180');
    page.submit();

    app.fail(await app.request('PUT', SETTINGS_URL), status, code);

    await settle(() => expect(page.text()).toContain(message));
    await app.expectNoPublish();
  });

  it('marks the field the server refused', async () => {
    const app = await ConsoleUnderTest.settings();
    page.type('180');
    page.submit();

    app.fail(await app.request('PUT', SETTINGS_URL), 422, 'validation_failed', [
      { path: '/fields/max_lifetime_days', reason: 'out_of_range' },
    ]);

    await settle(() => expect(page.input().getAttribute('aria-invalid')).toBe('true'));
    expect(page.text()).toContain('Enter a whole number from 1 to 3650. Nothing was saved.');
    expect(page.input().value).toBe('180');
  });

  it('offers a read, not a resend, after a lost connection', async () => {
    const app = await ConsoleUnderTest.settings();
    page.type('180');
    page.submit();

    (await app.request('PUT', SETTINGS_URL)).error(new ProgressEvent('error'));
    await settle(() => page.button('Read the current values'));
    await app.expectNoPublish();
    page.button('Read the current values').click();

    await app.serveSettings(3, 90, HISTORY);
    await app.expectNoPublish();
    expect(page.input().value).toBe('180');
  });

  it('does not send a value outside the range', async () => {
    const app = await ConsoleUnderTest.settings();
    page.type('5000');
    page.submit();

    await settle(() => expect(page.input().getAttribute('aria-invalid')).toBe('true'));
    await app.expectNoPublish();
  });
});

describe('an unanswered publish followed by a failed read', () => {
  /** Publishes, loses the answer, fails the read it offers, then retries to a newer revision. */
  async function retriedAfter(typed: string | null): Promise<ConsoleUnderTest> {
    const app = await ConsoleUnderTest.settings();
    if (typed !== null) page.type(typed);
    page.submit();
    (await app.request('PUT', SETTINGS_URL)).error(new ProgressEvent('error'));
    await settle(() => page.button('Read the current values'));
    page.button('Read the current values').click();
    app.fail(await app.request('GET', SETTINGS_URL), 503, 'unavailable');
    (await app.request('GET', HISTORY_URL)).flush({ items: HISTORY, next_cursor: null });
    await settle(() => page.button('Try again'));
    page.button('Try again').click();
    await app.serveSettings(4, 120, NEWER);
    await settle(() => page.input());
    return app;
  }

  it('keeps the typed value and compares it with the newer revision', async () => {
    const app = await retriedAfter('180');

    expect(page.input().value).toBe('180');
    await settle(() => expect(page.text()).toContain('The server holds a newer revision'));
    expect(page.text()).not.toContain('Your change was not saved');
    expect(page.text()).not.toContain('Yours (not saved)');
    await app.expectNoPublish();
  });

  it('takes the newer value into a form nothing was typed in', async () => {
    await retriedAfter(null);

    await settle(() => expect(page.input().value).toBe('120'));
  });
});

describe('the re-read after an unanswered publish', () => {
  it('takes the newer value into a form nothing was typed in', async () => {
    const app = await ConsoleUnderTest.settings();
    page.submit();
    (await app.request('PUT', SETTINGS_URL)).error(new ProgressEvent('error'));
    await settle(() => page.button('Read the current values'));

    page.button('Read the current values').click();
    await app.serveSettings(4, 120, NEWER);

    await settle(() => expect(page.input().value).toBe('120'));
  });
});

describe('while a publish is awaited', () => {
  it('lets nothing be typed into the field', async () => {
    const app = await ConsoleUnderTest.settings();
    page.type('180');
    page.submit();
    await app.request('PUT', SETTINGS_URL);

    await settle(() => expect(page.input().readOnly).toBe(true));
  });

  it('keeps a value copied from the history', async () => {
    const app = await ConsoleUnderTest.settings();
    page.type('180');
    page.submit();
    const put = await app.request('PUT', SETTINGS_URL);

    page.labelled('View revision 2').click();
    await settle(() => page.button('Copy these values into the form'));
    page.button('Copy these values into the form').click();
    app.answerSettings(put, 4, 180);
    (await app.request('GET', HISTORY_URL)).flush({ items: NEWER, next_cursor: null });

    await settle(() => expect(page.input().readOnly).toBe(false));
    expect(page.input().value).toBe('365');
  });
});

describe('a refused request token', () => {
  it('offers a new sign-in that returns here, and reads nothing to retry', async () => {
    const app = await ConsoleUnderTest.settings();
    page.type('180');
    page.submit();

    app.fail(await app.request('PUT', SETTINGS_URL), 403, 'csrf_failed');

    await settle(() =>
      expect(page.link('Sign in again')).toMatch(/^\/internal\/operator\/auth\/start/),
    );
    expect(page.text()).toContain('Publishing again will not help');
    app.http.expectNone(SESSION_URL);
  });
});

describe('revision history', () => {
  it('appends the older page asked for with the cursor', async () => {
    const app = await ConsoleUnderTest.settings(HISTORY, 'cursor-1');
    expect(page.rows()).toBe(2);

    page.button('Load older').click();
    const older = await app.request('GET', HISTORY_URL);
    expect(older.request.params.get('cursor')).toBe('cursor-1');
    older.flush({ items: [historyItem(1, 730, null, null)], next_cursor: null });

    await settle(() => expect(page.rows()).toBe(3));
    // Not `disabled`: the button that was just pressed keeps the focus.
    expect(page.button('Load older').getAttribute('aria-disabled')).toBe('true');
    expect(page.button('Load older').disabled).toBe(false);
    expect(page.text()).toContain('System (first read)');
  });

  it('says that no operator has changed a group with only its first revision', async () => {
    const app = ConsoleUnderTest.start('/settings');
    (await app.request('GET', SESSION_URL)).flush(sessionBody());

    await app.serveSettings(1, 730, [historyItem(1, 730, null, null)]);

    await settle(() => expect(page.text()).toContain('No operator has changed this group yet.'));
  });

  it('copies an old value into the form and publishes it over the current revision', async () => {
    const app = await ConsoleUnderTest.settings();

    page.labelled('View revision 2').click();
    await settle(() => page.button('Copy these values into the form'));
    page.button('Copy these values into the form').click();

    await settle(() => expect(page.input().value).toBe('365'));
    await app.expectNoPublish();
    page.submit();
    const put = await app.request('PUT', SETTINGS_URL);
    expect(put.request.headers.get('If-Match')).toBe(etag(3));
    expect(put.request.body).toEqual({ fields: { max_lifetime_days: 365 } });
  });
});
