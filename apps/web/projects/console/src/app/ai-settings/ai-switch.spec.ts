import { provideLayoutTestStubs } from '@web/shared/testing/layout.testing';
import { describe, expect, it } from 'vitest';

import { must, page, SESSION_URL, settle } from '../console.test-support';
import {
  AI_URL,
  SWITCH_URL,
  overview,
  screen,
  byId,
  type,
  answerSession,
  dialog,
} from './ai-settings.test-support';

describe('the AI switch on the screen', () => {
  provideLayoutTestStubs();

  it('stops AI only after confirmation, with the reason and the current ETag', async () => {
    const app = await screen({ mode: 'enabled' });
    page.button('Stop AI…').click();
    await answerSession(app);
    await settle(() => expect(dialog()?.textContent).toContain('Stop AI for the whole'));
    await settle(() => expect(document.activeElement?.textContent?.trim()).toBe('Cancel'));
    await app.expectNoPublish();
    app.http.expectNone(SWITCH_URL);

    type(byId<HTMLTextAreaElement>('ai-switch-reason'), '  drill  ');
    page.button('Stop AI').click();

    const post = await app.request('POST', SWITCH_URL);
    expect(post.request.headers.get('If-Match')).toBe('"4"');
    expect(post.request.body).toEqual({ mode: 'disabled', reason: 'drill' });
    post.flush(
      { mode: 'disabled', reason: 'drill', at: '2030-01-06T10:00:00Z', version: 5 },
      { headers: { ETag: '"5"' } },
    );
    await settle(() => expect(page.text()).toContain('AI is stopped platform-wide'));
    expect(page.button('Restore AI…')).toBeTruthy();
  });

  it('offers no confirmation and sends nothing from an old sign-in', async () => {
    const app = await screen({ mode: 'enabled' });
    page.button('Stop AI…').click();

    await answerSession(app, false);

    await settle(() => expect(page.text()).toContain('Sign in again to continue'));
    expect(dialog()).toBeNull();
    app.http.expectNone(SWITCH_URL);
  });

  it('does not restore from a stale switch and never sends the command again', async () => {
    const app = await screen({ mode: 'disabled' });
    page.button('Restore AI…').click();
    await answerSession(app);
    await settle(() => expect(dialog()).not.toBeNull());
    const radios = [...document.querySelectorAll<HTMLInputElement>('input[type="radio"]')];
    expect(radios.map((radio) => [radio.value, radio.checked, radio.disabled])).toEqual([
      ['enabled', false, true],
      ['shadow', false, false],
    ]);
    expect(page.button('Restore AI').disabled).toBe(true);

    must(radios[1], 'shadow').click();
    await settle(() => expect(page.button('Restore AI').disabled).toBe(false));
    page.button('Restore AI').click();
    app.fail(await app.request('POST', SWITCH_URL), 412, 'precondition_failed');
    (await app.request('GET', AI_URL)).flush(overview({ mode: 'disabled' }));

    await settle(() => expect(page.text()).toContain('The switch changed before your command'));
    expect(page.text()).toContain('AI is stopped platform-wide');
    await app.expectNoPublish();
    app.http.expectNone(SWITCH_URL);
  });

  it('says the switch command is unconfirmed when the 200 answer has no ETag and reads the state only on request', async () => {
    const app = await screen({ mode: 'enabled' });
    page.button('Stop AI…').click();
    await answerSession(app);
    await settle(() => expect(dialog()).not.toBeNull());
    page.button('Stop AI').click();

    const post = await app.request('POST', SWITCH_URL);
    post.flush(
      { mode: 'disabled', reason: '', at: '2030-01-06T10:00:00Z', version: 5 },
      { headers: {} },
    );

    await settle(() => expect(page.text()).toContain('The server did not confirm the command'));
    expect(page.button('Read the current state')).toBeTruthy();
    await app.expectNoPublish();
    app.http.expectNone((request) => request.method === 'POST');

    page.button('Read the current state').click();
    (await app.request('GET', AI_URL)).flush(overview({ mode: 'disabled' }));
    await settle(() => expect(page.text()).toContain('AI is stopped platform-wide'));
    expect(page.text()).not.toContain('The server did not confirm the command');
  });

  it('sends nothing when the session read for the switch answers with an unreadable body', async () => {
    const app = await screen({ mode: 'enabled' });
    page.button('Stop AI…').click();
    (await app.request('GET', SESSION_URL)).flush({ nonsense: true });

    await settle(() => expect(page.text()).toContain('Your session could not be checked'));
    expect(dialog()).toBeNull();
    app.http.expectNone(SWITCH_URL);
  });
});
