import { provideLayoutTestStubs } from '@web/shared/testing/layout.testing';
import { describe, expect, it } from 'vitest';

import { must, page, revisionId, SESSION_URL, settle } from '../console.test-support';
import {
  byId,
  chooseModel,
  dialog,
  etag,
  exposed,
  keyInput,
  MARKER,
  MODELS_URL,
  modelsView,
  publishKey,
  screen,
  serveGroup,
  submit,
  type,
} from './ai-settings.test-support';

describe('publishing the models and the provider key', () => {
  provideLayoutTestStubs();

  it('keeps the stored models without a catalog, so the key can still be replaced', async () => {
    const app = await screen({
      catalog: [],
      models: { stored: ['', ''], applied: ['model-small', 'model-large'] },
    });
    expect(byId<HTMLInputElement>('settings-field-ai-models-small_model').readOnly).toBe(true);

    await publishKey(app);

    const put = await app.request('PUT', MODELS_URL);
    expect(put.request.body).toEqual({
      fields: { small_model: '', large_model: '' },
      secrets: { provider_key: MARKER },
    });
  });

  it('says a refused key was not stored and keeps the typed one out of the page', async () => {
    const app = await screen();
    await publishKey(app);
    const put = await app.request('PUT', MODELS_URL);
    expect(put.request.headers.get('If-Match')).toBe(`"${revisionId(2)}"`);

    app.fail(put, 422, 'settings_check_failed', [
      { path: '/secrets/provider_key', reason: 'not_verified' },
    ]);

    await settle(() =>
      expect(page.text()).toContain('did not accept this key, so it was not stored'),
    );
    expect(keyInput().value).toBe('');
    expect(document.body.innerHTML).not.toContain(MARKER);
    await app.expectNoPublish();
  });

  it('leaves the key empty after a conflict and sends nothing again', async () => {
    const app = await screen();
    await publishKey(app);

    app.fail(await app.request('PUT', MODELS_URL), 412, 'precondition_failed');
    await serveGroup(app, MODELS_URL, modelsView(3, {}));

    await settle(() => expect(page.text()).toContain('Someone else published'));
    expect(keyInput().value).toBe('');
    expect(page.text()).toContain('The secret you typed was discarded');
    expect(exposed(app)).not.toContain(MARKER);
    await app.expectNoPublish();

    page.button('Use the current values').click();
    await settle(() => expect(page.text()).toContain('The form shows the current values'));
    expect(keyInput().value).toBe('');
    expect(exposed(app)).not.toContain(MARKER);
  });

  it('keeps no key in the page, storage or address after a successful publish', async () => {
    const app = await screen();
    await publishKey(app);
    const put = await app.request('PUT', MODELS_URL);
    expect(put.request.body).toEqual({
      fields: { small_model: 'model-small', large_model: 'model-large' },
      secrets: { provider_key: MARKER },
    });
    put.flush(modelsView(3, {}), etag(3));
    (await app.request('GET', `${MODELS_URL}/history`)).flush({ items: [], next_cursor: null });

    await settle(() => expect(page.text()).toContain('The change applies from the next AI call'));
    expect(keyInput().value).toBe('');
    expect(exposed(app)).not.toContain(MARKER);
    await app.expectNoPublish();
  });

  it('says the key publish is unconfirmed when the 200 answer has no ETag and re-reads only on request', async () => {
    const app = await screen();
    await publishKey(app);
    const put = await app.request('PUT', MODELS_URL);
    put.flush(modelsView(3, {}));

    await settle(() => expect(page.text()).toContain('The server did not confirm the publish'));
    expect(keyInput().value).toBe('');
    expect(exposed(app)).not.toContain(MARKER);
    expect(page.text()).toContain('The secret you typed was discarded');
    await app.expectNoPublish();
    app.http.expectNone(MODELS_URL);

    page.button('Read the current values').click();
    await serveGroup(app, MODELS_URL, modelsView(3, {}));
    await settle(() => expect(page.text()).not.toContain('The server did not confirm the publish'));
    expect(page.text()).toContain('Revision3');
    expect(keyInput().value).toBe('');
  });

  it('calls a key of only spaces unusable and sends nothing', async () => {
    const app = await screen();
    type(keyInput(), '   ');
    submit(keyInput());

    await settle(() => expect(page.text()).toContain('only spaces, so nothing was sent'));
    expect(keyInput().getAttribute('aria-invalid')).toBe('true');
    expect(dialog()).toBeNull();
    app.http.expectNone(SESSION_URL);
    await app.expectNoPublish();
  });

  it('compares before a model left alone can replace a newer one, after an unanswered publish', async () => {
    const app = await screen({ catalog: ['model-small', 'model-large', 'model-newer'] });
    await chooseModel('small_model', 'model-large');
    submit(keyInput());
    (await app.request('PUT', MODELS_URL)).error(new ProgressEvent('error'));
    (await settle(() => page.button('Read the current values'))).click();
    // Another operator has replaced the large model meanwhile.
    const theirs = ['model-small', 'model-newer'] as const;
    await serveGroup(
      app,
      MODELS_URL,
      modelsView(3, { models: { stored: theirs, applied: theirs } }),
    );

    await settle(() => expect(page.text()).toContain('The server holds a newer revision'));
    const comparison = must(document.querySelector('ops-conflict-panel'), 'the comparison');
    expect(comparison.textContent).toContain('model-newer');
    expect(comparison.textContent).toContain('The values in the form are not the current ones');
    expect(comparison.textContent).not.toMatch(/not saved|unsaved|Someone else/);
    await app.expectNoPublish();

    page.button('Use the current values').click();
    await settle(() =>
      expect(byId('settings-field-ai-models-large_model').textContent).toContain('model-newer'),
    );
    expect(byId('settings-field-ai-models-small_model').textContent).toContain('model-small');
  });
});
