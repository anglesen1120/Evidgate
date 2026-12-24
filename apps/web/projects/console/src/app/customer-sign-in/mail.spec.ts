import { afterEach, describe, expect, it, vi } from 'vitest';

import { page, revisionId, SESSION_URL, sessionBody, settle } from '../console.test-support';
import {
  confirmKey,
  exposed,
  field,
  groupCard,
  mailBody,
  MAIL,
  MAIL_URL,
  MARKER,
  openScreen,
  SENDER,
  serveGroup,
  submit,
  typeInto,
  watchConsole,
} from './sign-in.test-support';

const NEXT = 'Evidgate <alerts@example.test>';
const card = () => groupCard('mail').textContent ?? '';

describe('the outgoing mail settings', () => {
  afterEach(() => vi.restoreAllMocks());

  it('publishes the sender and the key over the revision shown and keeps no key anywhere', async () => {
    const written = watchConsole();
    const app = await openScreen();
    expect(card()).toContain('Resend (fixed)');
    typeInto('mail', 'sender', NEXT);
    typeInto('mail', 'api_key', MARKER);
    submit('mail');
    await confirmKey(app);

    const put = await app.request('PUT', MAIL_URL);
    expect(put.request.headers.get('If-Match')).toBe(`"${revisionId(2)}"`);
    expect(put.request.body).toEqual({
      fields: { provider: 'resend', sender: NEXT },
      secrets: { api_key: MARKER },
    });
    put.flush(mailBody(3, { ...MAIL, sender: NEXT }), {
      headers: { ETag: `"${revisionId(3)}"` },
    });
    (await app.request('GET', `${MAIL_URL}/history`)).flush({ items: [], next_cursor: null });

    await settle(() => expect(page.text()).toContain('Mail settings published'));
    expect(page.text()).toContain('Publishing does not turn outgoing mail on');
    expect(field('mail', 'api_key').value).toBe('');
    expect(exposed(app)).not.toContain(MARKER);
    expect(written()).not.toContain(MARKER);
    await app.expectNoPublish();
  });

  it('refuses a first publish without a key even when the deployment supplies one', async () => {
    const app = await openScreen({ sender: SENDER, source: 'deployment', rotatedAt: null });
    expect(card()).toContain('supplied by the deployment');
    submit('mail');

    await settle(() =>
      expect(card()).toContain('even if the deployment supplies one. Nothing was saved'),
    );
    expect(field('mail', 'api_key').getAttribute('aria-invalid')).toBe('true');
    await app.expectNoPublish();
  });

  it('compares a stale draft with the newer settings and keeps no key', async () => {
    const written = watchConsole();
    const app = await openScreen();
    typeInto('mail', 'sender', NEXT);
    typeInto('mail', 'api_key', MARKER);
    submit('mail');
    await confirmKey(app);
    app.fail(await app.request('PUT', MAIL_URL), 412, 'precondition_failed');
    await serveGroup(app, MAIL_URL, 3, mailBody(3, { ...MAIL, sender: 'theirs@example.test' }));

    await settle(() => expect(page.text()).toContain('Someone else published'));
    const compared = [...document.querySelectorAll('tbody tr')].map((row) => row.textContent);
    expect(compared).toHaveLength(1);
    expect(compared[0]).toContain(NEXT);
    expect(compared[0]).toContain('theirs@example.test');
    expect(field('mail', 'api_key').value).toBe('');
    expect(exposed(app)).not.toContain(MARKER);
    expect(written()).not.toContain(MARKER);
    await app.expectNoPublish();
  });

  it.each([
    ['provider', 'invalid', 'accepts only Resend as the provider'],
    ['sender', 'invalid', 'Enter one sender'],
    ['sender', 'required', 'Enter the sender address'],
    ['sender', 'domain_not_allowed', 'does not allow sending from that domain'],
    ['sender', 'unverified_sender', 'Resend has not verified'],
    ['api_key', 'required', 'The first publish needs it. Nothing was saved'],
    ['api_key', 'invalid_credential', 'Resend rejected the key'],
    ['api_key', 'send_only_key', 'Use a Full access key'],
    ['api_key', 'validation_timeout', 'Resend did not answer in time'],
    ['api_key', 'not_verified', 'could not be checked'],
  ])('shows beside %s why the server refused it: %s', async (name, reason, text) => {
    const written = watchConsole();
    const app = await openScreen();
    typeInto('mail', 'api_key', MARKER);
    submit('mail');
    await confirmKey(app);
    const path = name === 'api_key' ? `/secrets/${name}` : `/fields/${name}`;
    app.fail(await app.request('PUT', MAIL_URL), 422, 'settings_check_failed', [{ path, reason }]);

    const error = await settle(() => {
      const found = document.querySelector(`[id="settings-field-mail-${name}-error"]`);
      expect(found?.textContent).toContain(text);
      return found;
    });
    expect(error).not.toBeNull();
    if (name !== 'provider') {
      expect(field('mail', name).getAttribute('aria-invalid')).toBe('true');
    }
    expect(field('mail', 'api_key').value).toBe('');
    expect(exposed(app)).not.toContain(MARKER);
    expect(written()).not.toContain(MARKER);
    await app.expectNoPublish();
  });

  it('asks for a new sign-in when the key is typed on an old sign-in', async () => {
    const app = await openScreen();
    typeInto('mail', 'api_key', MARKER);
    submit('mail');
    (await app.request('GET', SESSION_URL)).flush({ ...sessionBody(), signed_in_recently: false });

    await settle(() => expect(page.text()).toContain('Sign in again to change a secret'));
    expect(field('mail', 'api_key').value).toBe('');
    expect(exposed(app)).not.toContain(MARKER);
    await app.expectNoPublish();
  });

  it.each([
    ['with a new key', MARKER, 'The server accepts a secret only from a sign-in'],
    ['without a key', '', 'This command needs a sign-in'],
  ])('asks for a new sign-in when the server refuses a publish %s', async (_, key, text) => {
    const app = await openScreen();
    typeInto('mail', 'sender', NEXT);
    typeInto('mail', 'api_key', key);
    submit('mail');
    if (key !== '') await confirmKey(app);
    app.fail(await app.request('PUT', MAIL_URL), 403, 'sign_in_required');

    await settle(() => expect(page.text()).toContain(text));
    expect(field('mail', 'api_key').value).toBe('');
    expect(field('mail', 'sender').value).toBe(NEXT);
    expect(exposed(app)).not.toContain(MARKER);
    await app.expectNoPublish();
  });
});
