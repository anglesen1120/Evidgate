import { describe, expect, it } from 'vitest';

import { page, revisionId, settle } from '../console.test-support';
import {
  field,
  groupCard,
  magicBody,
  MAGIC_URL,
  openScreen,
  serveGroup,
  submit,
} from './sign-in.test-support';

const card = () => groupCard('magic-link').textContent ?? '';
const box = () => field('magic-link', 'default_enabled');
const checked = () => box().getAttribute('aria-checked');
const toggle = () => box().click();

describe('the email sign-in link default', () => {
  it.each([
    [true, false, 'turned off'],
    [false, true, 'turned on'],
  ])('publishes a default of %s changed to %s', async (before, after, said) => {
    const app = await openScreen(undefined, before);
    expect(checked()).toBe(String(before));
    expect(card()).toContain('Applies only to organizations created after publishing');
    toggle();
    await settle(() => expect(checked()).toBe(String(after)));
    submit('magic-link');

    const put = await app.request('PUT', MAGIC_URL);
    expect(put.request.headers.get('If-Match')).toBe(`"${revisionId(1)}"`);
    expect(put.request.body).toEqual({ fields: { default_enabled: after } });
    put.flush(magicBody(2, after), { headers: { ETag: `"${revisionId(2)}"` } });
    (await app.request('GET', `${MAGIC_URL}/history`)).flush({ items: [], next_cursor: null });

    await settle(() => expect(page.text()).toContain('Default published'));
    expect(page.text()).toContain(
      `start with the email sign-in link ${said}. Existing organizations did not change.`,
    );
  });

  it('compares a stale default with the newer one and sends nothing again', async () => {
    const app = await openScreen(undefined, true);
    toggle();
    await settle(() => expect(checked()).toBe('false'));
    submit('magic-link');
    app.fail(await app.request('PUT', MAGIC_URL), 412, 'precondition_failed');
    await serveGroup(app, MAGIC_URL, 3, magicBody(3, true));

    await settle(() => expect(page.text()).toContain('Someone else published'));
    const row = document.querySelector('tbody tr')?.textContent ?? '';
    expect(row).toContain('Off');
    expect(row).toContain('On');
    await app.expectNoPublish();
  });

  it('keeps the choice and says so when the server refuses it', async () => {
    const app = await openScreen(undefined, true);
    toggle();
    await settle(() => expect(checked()).toBe('false'));
    submit('magic-link');
    app.fail(await app.request('PUT', MAGIC_URL), 422, 'settings_check_failed', [
      { path: '/fields/default_enabled', reason: 'invalid_type' },
    ]);

    await settle(() => expect(card()).toContain('did not accept this value'));
    expect(checked()).toBe('false');
    expect(page.text()).not.toContain('Default published');
    await app.expectNoPublish();
  });
});
