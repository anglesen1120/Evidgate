import { TestBed } from '@angular/core/testing';
import { ThemeService } from '@web/shared/theme/theme.service';
import { describe, expect, it } from 'vitest';

import { SessionStore } from '../session/session.store';
import {
  ConsoleUnderTest,
  must,
  OPERATOR,
  page,
  revisionId,
  SESSION_URL,
  sessionBody,
  settle,
} from '../console.test-support';

const GOOGLE_URL = '/internal/operator/settings/signin.google';
const ENTRA_URL = '/internal/operator/settings/signin.entra';
const MARKER = 'Mk7-never-render-this-secret';

interface Served {
  readonly clientId?: string;
  readonly source?: 'deployment' | 'revision';
  /** `undefined`: none configured; `null`: supplied by the deployment. */
  readonly rotatedAt?: string | null;
}

function settingsBody(url: string, seq: number, served: Served): object {
  const clientId = served.clientId ?? '';
  return {
    group: url.slice(url.lastIndexOf('/') + 1),
    schema_version: 1,
    revision: {
      id: revisionId(seq),
      seq,
      actor_type: seq === 1 ? 'system' : 'operator',
      actor_id: seq === 1 ? null : OPERATOR,
      request_id: `req-example-000${seq}`,
      created_at: `2030-01-0${seq}T09:00:00Z`,
    },
    fields: { client_id: clientId },
    applied: { client_id: { value: clientId, source: served.source ?? 'revision' } },
    secrets: {
      client_secret: {
        configured: served.rotatedAt !== undefined,
        rotated_at: served.rotatedAt ?? null,
      },
    },
  };
}

async function serve(app: ConsoleUnderTest, url: string, seq: number, served: Served) {
  const [settings, history] = await Promise.all([
    app.request('GET', url),
    app.request('GET', `${url}/history`),
  ]);
  settings.flush(settingsBody(url, seq, served), { headers: { ETag: `"${revisionId(seq)}"` } });
  history.flush({ items: [], next_cursor: null });
}

const GOOGLE: Served = { clientId: 'google-client', rotatedAt: '2030-01-02T09:00:00Z' };
const ENTRA: Served = { clientId: 'entra-client', source: 'deployment', rotatedAt: null };

async function screen(google: Served = GOOGLE, entra: Served = ENTRA): Promise<ConsoleUnderTest> {
  const app = ConsoleUnderTest.start('/customer-sign-in');
  (await app.request('GET', SESSION_URL)).flush(sessionBody());
  await serve(app, GOOGLE_URL, 2, google);
  await serve(app, ENTRA_URL, 1, entra);
  await settle(() => secretInput('google'));
  return app;
}

function input(anchor: string, name: string): HTMLInputElement {
  return must(
    document.querySelector<HTMLInputElement>(`#settings-field-${anchor}-${name}`),
    `${anchor} ${name}`,
  );
}
const clientInput = (anchor: string) => input(anchor, 'client_id');
const secretInput = (anchor: string) => input(anchor, 'client_secret');
const discardedNote = (anchor: string) =>
  document.querySelector(`#settings-field-${anchor}-client_secret-dropped`)?.textContent ?? null;

function type(element: HTMLInputElement, value: string): void {
  element.value = value;
  element.dispatchEvent(new Event('input', { bubbles: true }));
}

function publish(anchor: string): void {
  must(secretInput(anchor).closest('form'), 'the form').dispatchEvent(
    new Event('submit', { bubbles: true, cancelable: true }),
  );
}

/** Answers the sign-in check a typed secret waits for, and returns once consent is asked. */
async function consent(app: ConsoleUnderTest): Promise<HTMLButtonElement> {
  (await app.request('GET', SESSION_URL)).flush(sessionBody());
  return settle(() => page.button('Publish with the new secret'));
}

/** Everything the page keeps or shows, including the live value of every input. */
function exposed(app: ConsoleUnderTest): string {
  return [
    document.body.innerHTML,
    [...document.querySelectorAll<HTMLInputElement | HTMLTextAreaElement>('input, textarea')]
      .map((field) => field.value)
      .join('\n'),
    JSON.stringify({ ...localStorage, ...sessionStorage }),
    app.router.url,
    window.location.href,
  ].join('\n');
}

describe('the customer sign-in screen', () => {
  it('shows each provider with the value in use, where it comes from and the secret state', async () => {
    await screen(GOOGLE, ENTRA);

    expect(clientInput('google').value).toBe('google-client');
    expect(clientInput('entra').value).toBe('entra-client');
    expect(secretInput('google').value).toBe('');
    expect(secretInput('google').type).toBe('password');
    expect(secretInput('google').getAttribute('autocomplete')).toBe('new-password');
    expect(page.text()).toContain('from the published revision');
    expect(page.text()).toContain('from the deployment configuration');
    expect(page.text()).toContain('Configured · supplied by the deployment');
    expect(page.text()).toContain('Configured · last rotated');
  });

  it('asks for both values on the first save and sends nothing without the secret', async () => {
    const app = await screen({}, {});
    expect(page.text()).toContain('Not configured');
    expect(page.text()).toContain('The first save needs both');

    type(clientInput('google'), 'new-client');
    publish('google');

    await settle(() => expect(page.text()).toContain('The first save needs it'));
    await app.expectNoPublish();
  });

  it('publishes one provider and says the secret typed on the other card was discarded', async () => {
    const app = await screen();
    type(clientInput('entra'), 'entra-draft');
    type(secretInput('entra'), 'entra-half-typed');
    type(clientInput('google'), 'google-next');
    type(secretInput('google'), MARKER);
    publish('google');

    (await consent(app)).click();
    const put = await app.request('PUT', GOOGLE_URL);
    expect(put.request.headers.get('If-Match')).toBe(`"${revisionId(2)}"`);
    expect(put.request.body).toEqual({
      fields: { client_id: 'google-next' },
      secrets: { client_secret: MARKER },
    });
    expect(secretInput('google').value).toBe('');
    put.flush(settingsBody(GOOGLE_URL, 3, { ...GOOGLE, clientId: 'google-next' }), {
      headers: { ETag: `"${revisionId(3)}"` },
    });
    (await app.request('GET', `${GOOGLE_URL}/history`)).flush({ items: [], next_cursor: null });

    await settle(() => expect(page.text()).toContain('Google Workspace settings published'));
    expect(clientInput('entra').value).toBe('entra-draft');
    // The consent dialog emptied every secret field, the other card's too.
    expect(secretInput('entra').value).toBe('');
    expect(discardedNote('entra')).toContain('discarded');
    expect(discardedNote('google')).toBeNull();
    expect(exposed(app)).not.toContain(MARKER);
    await app.expectNoPublish();
  });

  it('keeps the current secret when the field is left blank', async () => {
    const app = await screen();
    type(clientInput('google'), 'google-next');
    publish('google');

    const put = await app.request('PUT', GOOGLE_URL);
    expect(put.request.body).toEqual({ fields: { client_id: 'google-next' } });
  });

  it('asks for consent first, with Cancel focused, and sends nothing when it is cancelled', async () => {
    const app = await screen();
    type(secretInput('google'), MARKER);
    publish('google');

    await consent(app);
    expect(document.querySelector('[role="alertdialog"]')?.textContent).toContain(
      'Use a new Google client secret?',
    );
    await settle(() => expect(document.activeElement?.textContent?.trim()).toBe('Cancel'));
    expect(secretInput('google').value).toBe('');
    expect(exposed(app)).not.toContain(MARKER);
    await app.expectNoPublish();

    page.button('Cancel').click();

    await settle(() =>
      expect(document.activeElement?.textContent?.trim()).toBe('Publish Google settings'),
    );
    expect(discardedNote('google')).toContain('discarded');
    expect(discardedNote('entra')).toBeNull();
    await app.expectNoPublish();
  });

  it('refuses a secret of only spaces and sends none of the card', async () => {
    const app = await screen();
    type(clientInput('google'), 'google-next');
    type(secretInput('google'), '   ');
    publish('google');

    await settle(() => expect(page.text()).toContain('only spaces, so nothing was sent'));
    expect(secretInput('google').getAttribute('aria-invalid')).toBe('true');
    expect(document.querySelector('[role="alertdialog"]')).toBeNull();
    app.http.expectNone(SESSION_URL);
    await app.expectNoPublish();

    type(secretInput('google'), MARKER);
    await settle(() => expect(secretInput('google').getAttribute('aria-invalid')).not.toBe('true'));
  });

  it('asks for a new sign-in instead of consent when the sign-in is too old', async () => {
    const app = await screen();
    type(secretInput('google'), MARKER);
    publish('google');

    (await app.request('GET', SESSION_URL)).flush({ ...sessionBody(), signed_in_recently: false });

    await settle(() => expect(page.text()).toContain('Sign in again to change a secret'));
    expect(document.querySelector('[role="alertdialog"]')).toBeNull();
    expect(secretInput('google').value).toBe('');
    await app.expectNoPublish();
  });

  it('sends nothing when the sign-in cannot be checked', async () => {
    const app = await screen();
    type(secretInput('google'), MARKER);
    publish('google');

    app.fail(await app.request('GET', SESSION_URL), 500, 'internal_error');

    await settle(() => expect(page.text()).toContain('could not be checked'));
    expect(document.querySelector('[role="alertdialog"]')).toBeNull();
    await app.expectNoPublish();
  });

  it('discards the secret on a conflict and sends nothing again', async () => {
    const app = await screen();
    type(clientInput('google'), 'google-next');
    type(secretInput('google'), MARKER);
    publish('google');

    (await consent(app)).click();
    app.fail(await app.request('PUT', GOOGLE_URL), 412, 'precondition_failed');
    await serve(app, GOOGLE_URL, 3, { ...GOOGLE, clientId: 'google-theirs' });

    await settle(() => expect(page.text()).toContain('Someone else published'));
    expect(page.text()).toContain('The secret you typed was discarded');
    expect(secretInput('google').value).toBe('');
    expect(clientInput('google').value).toBe('google-next');
    expect(clientInput('entra').value).toBe('entra-client');
    expect(exposed(app)).not.toContain(MARKER);
    await app.expectNoPublish();

    // The conflict rebuilt the form; the field still says why it is empty after a choice.
    page.button('Use the current values').click();
    await settle(() => expect(clientInput('google').value).toBe('google-theirs'));
    expect(
      document.querySelector('#settings-field-google-client_secret-dropped')?.textContent,
    ).toContain('discarded');
  });

  it.each([
    ['client_rejected', 'The server could not validate this value'],
    ['not_verified', 'The provider gave no clear answer'],
    ['validation_timeout', 'The provider did not answer in time'],
  ])('says why a secret was refused: %s', async (reason, text) => {
    const app = await screen();
    type(secretInput('google'), MARKER);
    publish('google');

    (await consent(app)).click();
    app.fail(await app.request('PUT', GOOGLE_URL), 422, 'settings_check_failed', [
      { path: '/secrets/client_secret', reason },
    ]);

    await settle(() => expect(page.text()).toContain(text));
    expect(secretInput('google').value).toBe('');
    expect(secretInput('google').getAttribute('aria-invalid')).toBe('true');
    expect(clientInput('google').value).toBe('google-client');
    expect(exposed(app)).not.toContain(MARKER);
    await app.expectNoPublish();
  });

  it('asks for a new sign-in, keeps nothing secret and returns focus on cancel', async () => {
    const app = await screen();
    type(secretInput('google'), MARKER);
    publish('google');

    (await consent(app)).click();
    app.fail(await app.request('PUT', GOOGLE_URL), 403, 'sign_in_required');

    await settle(() => expect(page.text()).toContain('Sign in again to change a secret'));
    await settle(() => expect(document.activeElement?.textContent?.trim()).toBe('Cancel'));
    expect(secretInput('google').value).toBe('');
    expect(page.link('Sign in again')).toBe('/internal/operator/auth/start');
    expect(exposed(app)).not.toContain(MARKER);

    page.button('Cancel').click();

    await settle(() =>
      expect(document.activeElement?.textContent?.trim()).toBe('Publish Google settings'),
    );
    await app.expectNoPublish();
  });

  it('refuses one card without touching the other when the server forbids the change', async () => {
    const app = await screen();
    type(clientInput('google'), 'google-next');
    publish('google');

    app.fail(await app.request('PUT', GOOGLE_URL), 403, 'forbidden');

    await settle(() => expect(page.text()).toContain('The server refused this request'));
    expect(clientInput('entra').value).toBe('entra-client');
    expect(document.querySelector('#settings-field-google-client_secret')).toBeNull();
  });

  it('empties a typed secret when the theme changes and when the page is left', async () => {
    await screen();
    type(secretInput('google'), MARKER);

    TestBed.inject(ThemeService).toggle();
    await settle(() => expect(discardedNote('google')).toContain('discarded'));
    expect(secretInput('google').value).toBe('');

    type(secretInput('entra'), MARKER);
    window.dispatchEvent(new Event('pagehide'));
    expect(secretInput('entra').value).toBe('');
  });

  it('sends one publish when the form and the consent are each pressed twice', async () => {
    const app = await screen();
    type(clientInput('google'), 'google-next');
    type(secretInput('google'), MARKER);
    publish('google');
    publish('google');
    const confirm = await consent(app);
    await app.expectNoPublish();
    app.http.expectNone((request) => request.method === 'GET' && request.url === SESSION_URL);

    confirm.click();
    confirm.click();
    const put = await app.request('PUT', GOOGLE_URL);
    expect(put.request.headers.get('If-Match')).toBe(`"${revisionId(2)}"`);
    expect(put.request.body).toEqual({
      fields: { client_id: 'google-next' },
      secrets: { client_secret: MARKER },
    });
    put.flush(settingsBody(GOOGLE_URL, 3, { ...GOOGLE, clientId: 'google-next' }), {
      headers: { ETag: `"${revisionId(3)}"` },
    });
    (await app.request('GET', `${GOOGLE_URL}/history`)).flush({ items: [], next_cursor: null });

    await settle(() => expect(page.text()).toContain('Google Workspace settings published'));
    await app.expectNoPublish();
    app.http.expectNone(
      (request) => request.method === 'GET' && request.url === `${GOOGLE_URL}/history`,
    );
  });

  it('keeps my values after a 412 with a typed secret and publishes only fields over the newer revision', async () => {
    const app = await screen();
    type(clientInput('google'), 'google-next');
    type(secretInput('google'), MARKER);
    publish('google');
    (await consent(app)).click();
    app.fail(await app.request('PUT', GOOGLE_URL), 412, 'precondition_failed');
    await serve(app, GOOGLE_URL, 3, { ...GOOGLE, clientId: 'google-theirs' });

    await settle(() => expect(page.text()).toContain('Someone else published'));
    expect(secretInput('google').value).toBe('');
    expect(exposed(app)).not.toContain(MARKER);

    page.button('Keep my values and review').click();
    await settle(() => expect(page.text()).toContain('Your values are still in the form'));
    expect(clientInput('google').value).toBe('google-next');
    expect(secretInput('google').value).toBe('');
    expect(exposed(app)).not.toContain(MARKER);
    await app.expectNoPublish();

    publish('google');
    const put = await app.request('PUT', GOOGLE_URL);
    expect(put.request.headers.get('If-Match')).toBe(`"${revisionId(3)}"`);
    expect(put.request.body).toEqual({ fields: { client_id: 'google-next' } });
    put.flush(settingsBody(GOOGLE_URL, 4, { ...GOOGLE, clientId: 'google-next' }), {
      headers: { ETag: `"${revisionId(4)}"` },
    });
    (await app.request('GET', `${GOOGLE_URL}/history`)).flush({ items: [], next_cursor: null });

    await settle(() => expect(page.text()).toContain('Google Workspace settings published'));
    expect(exposed(app)).not.toContain(MARKER);
  });

  it('closes the consent dialog when the session ends before confirming and keeps no secret', async () => {
    const app = await screen();
    type(clientInput('google'), 'google-next');
    type(secretInput('google'), MARKER);
    publish('google');
    await consent(app);
    expect(document.querySelector('[role="alertdialog"]')).not.toBeNull();
    expect(secretInput('google').value).toBe('');

    TestBed.inject(SessionStore).lost();

    await settle(() => expect(document.querySelector('[role="alertdialog"]')).toBeNull());
    await settle(() => expect(app.router.url).toBe('/sign-in'));
    expect(document.body.textContent).toContain('Your session ended');
    expect(document.querySelector('#settings-field-google-client_secret')).toBeNull();
    expect(exposed(app)).not.toContain(MARKER);
    expect(document.body.innerHTML).not.toContain('google-next');
    await app.expectNoPublish();
    app.http.expectNone(GOOGLE_URL);
  });

  it('shows one card failed when its answer cannot be read, keeps the other usable and retries', async () => {
    const app = ConsoleUnderTest.start('/customer-sign-in');
    (await app.request('GET', SESSION_URL)).flush(sessionBody());
    const [google, googleHistory] = await Promise.all([
      app.request('GET', GOOGLE_URL),
      app.request('GET', `${GOOGLE_URL}/history`),
    ]);
    google.flush({ nonsense: true }, { headers: { ETag: `"${revisionId(2)}"` } });
    googleHistory.flush({ items: [], next_cursor: null });
    await serve(app, ENTRA_URL, 1, ENTRA);

    await settle(() => expect(page.text()).toContain('This screen could not be loaded'));
    expect(page.text()).toContain('Google Workspace');
    expect(clientInput('entra').value).toBe('entra-client');
    expect(document.querySelector('#settings-field-google-client_id')).toBeNull();

    page.button('Try again').click();
    await serve(app, GOOGLE_URL, 2, GOOGLE);

    await settle(() => expect(clientInput('google').value).toBe('google-client'));
    expect(page.text()).not.toContain('This screen could not be loaded');
    await app.expectNoPublish();
  });
});
