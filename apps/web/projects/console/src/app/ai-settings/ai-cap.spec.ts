import { provideLayoutTestStubs } from '@web/shared/testing/layout.testing';
import { describe, expect, it } from 'vitest';

import { page, revisionId, settle } from '../console.test-support';
import {
  MODELS_URL,
  SPEND_URL,
  CAP_URL,
  UNBOUNDED,
  answer,
  capView,
  confirmCap,
  dialog,
  etag,
  screen,
  capInput,
  type,
  submit,
  publishKey,
} from './ai-settings.test-support';

describe('the daily spend cap', () => {
  provideLayoutTestStubs();

  it('refuses a raised cap in its own panel and leaves the rest usable', async () => {
    const app = await screen();
    await confirmCap('900');
    const put = await app.request('PUT', CAP_URL);
    expect(put.request.body).toEqual({ daily_cap_micro: 900 });
    expect(put.request.headers.get('If-Match')).toBe(`"${revisionId(2)}"`);

    app.fail(put, 403, 'billing_write_required');

    await settle(() => expect(page.text()).toContain('You may not change the spend cap'));
    expect(capInput().value).toBe('900');
    expect(page.button('Stop AI…').getAttribute('aria-disabled')).toBe('false');
    await publishKey(app);
    await app.request('PUT', MODELS_URL);
  });

  it('names the old and the new cap, and sends nothing when cancelled', async () => {
    const app = await screen();
    type(capInput(), '100');
    submit(capInput());
    const cancel = await answer('Cancel');

    expect(dialog()?.textContent).toContain('now 500, new 100');
    expect(dialog()?.textContent).toContain('cannot be raised again from the console');
    expect(dialog()?.textContent).not.toContain('every AI call');
    app.http.expectNone(CAP_URL);
    cancel.click();

    await settle(() => expect(dialog()).toBeNull());
    await app.expectNoPublish();
    app.http.expectNone(CAP_URL);
    expect(capInput().value).toBe('100');
  });

  it('says a cap of 0 refuses every AI call before it is sent', async () => {
    const app = await screen();
    type(capInput(), '0');
    submit(capInput());
    await answer('Cancel');

    expect(dialog()?.textContent).toContain('now 500, new 0');
    expect(dialog()?.textContent).toContain('every AI call will be refused');
    app.http.expectNone(CAP_URL);
  });

  it('names an unpublished old cap instead of its stored number', async () => {
    await screen({ cap: UNBOUNDED });
    type(capInput(), '100');
    submit(capInput());
    await answer('Cancel');

    expect(dialog()?.textContent).toContain('now Not published, new 100');
    expect(dialog()?.textContent).not.toContain(String(UNBOUNDED));
  });

  it('saves an unchanged cap without asking', async () => {
    const app = await screen();
    submit(capInput());

    const put = await app.request('PUT', CAP_URL);
    expect(put.request.body).toEqual({ daily_cap_micro: 500 });
    expect(dialog()).toBeNull();
  });

  it('saves a lowered cap and says today is not reset', async () => {
    const app = await screen();
    await confirmCap('100');

    (await app.request('PUT', CAP_URL)).flush(capView(3, 100), etag(3));
    (await app.request('GET', `${SPEND_URL}/history`)).flush({ items: [], next_cursor: null });

    await settle(() => expect(page.text()).toContain('Spend cap saved'));
    expect(page.text()).toContain("Today's spend is not reset");
  });

  it('sends one cap publish when Save cap is pressed twice and confirmed', async () => {
    const app = await screen();
    type(capInput(), '100');
    submit(capInput());
    submit(capInput());
    (await answer('Save cap')).click();
    const put = await app.request('PUT', CAP_URL);
    expect(put.request.body).toEqual({ daily_cap_micro: 100 });
    put.flush(capView(3, 100), etag(3));
    (await app.request('GET', `${SPEND_URL}/history`)).flush({ items: [], next_cursor: null });

    await settle(() => expect(page.text()).toContain('Spend cap saved'));
    await app.expectNoPublish();
  });

  it.each(['-1', '1.5', String(UNBOUNDED)])(
    'refuses the cap value %s before sending',
    async (value) => {
      const app = await screen();
      type(capInput(), value);
      submit(capInput());

      await settle(() =>
        expect(page.text()).toContain(
          'Enter a whole number of 0 or more. The current cap is still in use.',
        ),
      );
      expect(capInput().getAttribute('aria-invalid')).toBe('true');
      expect(dialog()).toBeNull();
      await app.expectNoPublish();
      app.http.expectNone(CAP_URL);
    },
  );

  it('sends the two cap edges: 0 and one below no ceiling', async () => {
    const app = await screen();
    await confirmCap('0');
    const zero = await app.request('PUT', CAP_URL);
    expect(zero.request.body).toEqual({ daily_cap_micro: 0 });
    zero.flush(capView(3, 0), etag(3));
    (await app.request('GET', `${SPEND_URL}/history`)).flush({ items: [], next_cursor: null });
    await settle(() => expect(page.text()).toContain('AI calls are refused: the cap is 0'));
    await settle(() => expect(page.button('Save cap').getAttribute('aria-busy')).toBe('false'));

    await confirmCap(String(UNBOUNDED - 1));
    const edge = await app.request('PUT', CAP_URL);
    expect(edge.request.headers.get('If-Match')).toBe(`"${revisionId(3)}"`);
    expect(edge.request.body).toEqual({ daily_cap_micro: UNBOUNDED - 1 });
    edge.flush(capView(4, UNBOUNDED - 1), etag(4));
    (await app.request('GET', `${SPEND_URL}/history`)).flush({ items: [], next_cursor: null });
    await settle(() => expect(page.text()).toContain('Spend cap saved'));
  });

  it('says the cap save is unconfirmed when the 200 answer cannot be read', async () => {
    const app = await screen();
    await confirmCap('100');
    const put = await app.request('PUT', CAP_URL);
    put.flush({ not: 'a settings view' }, etag(3));

    await settle(() => expect(page.text()).toContain('The server did not confirm the publish'));
    expect(capInput().value).toBe('100');
    await app.expectNoPublish();
    app.http.expectNone(CAP_URL);
  });
});
