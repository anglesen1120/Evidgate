import { describe, expect, it } from 'vitest';

import { ConsoleUnderTest, page, SETTINGS_URL, settle } from '../console.test-support';

const focused = () =>
  document.activeElement?.matches('ops-settings-notices h2')
    ? document.activeElement.textContent?.trim()
    : null;

async function refuse(app: ConsoleUnderTest, status: number, code: string): Promise<void> {
  await settle(() => expect(page.button('Publish new revision').disabled).toBe(false));
  page.button('Publish new revision').focus();
  page.submit();
  const put = await app.request('PUT', SETTINGS_URL);
  // As over a network: the last banner has left the screen before the answer arrives.
  await settle(() => expect(document.querySelector('ops-settings-notices h2')).toBeNull());
  app.fail(put, status, code);
}

describe('the banner of a refused publish', () => {
  it.each([
    [503, 'unavailable', 'The change was not saved'],
    [500, 'internal_error', 'The change may not have been saved'],
  ])(
    'takes focus after a %i, under a heading that says what is known',
    async (status, code, heading) => {
      const app = await ConsoleUnderTest.settings();
      page.type('180');

      await refuse(app, status, code);

      await settle(() => expect(focused()).toBe(heading));
    },
  );

  it('takes focus again when the next publish is refused too', async () => {
    const app = await ConsoleUnderTest.settings();
    page.type('180');
    await refuse(app, 503, 'unavailable');
    await settle(() => expect(focused()).toBe('The change was not saved'));

    await refuse(app, 503, 'unavailable');

    await settle(() => expect(focused()).toBe('The change was not saved'));
  });
});
