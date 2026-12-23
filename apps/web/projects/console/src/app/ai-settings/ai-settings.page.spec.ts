import { provideLayoutTestStubs } from '@web/shared/testing/layout.testing';
import { describe, expect, it } from 'vitest';

import {
  ConsoleUnderTest,
  must,
  OPERATOR,
  page,
  SESSION_URL,
  sessionBody,
  settle,
} from '../console.test-support';
import {
  AI_URL,
  MODELS_URL,
  SPEND_URL,
  UNBOUNDED,
  overview,
  modelsView,
  capView,
  etag,
  serveGroup,
  screen,
  byId,
  keyInput,
  capInput,
  submit,
} from './ai-settings.test-support';

describe('the AI settings screen', () => {
  provideLayoutTestStubs();

  it('shows the value in use and its source when nothing is stored', async () => {
    await screen({
      models: { stored: ['', ''], applied: ['model-small', 'model-large'] },
      cap: UNBOUNDED,
    });

    expect(byId('settings-field-ai-models-small_model').textContent).toContain('model-small');
    expect(page.text()).toContain('from the published revision');
    expect(page.text()).toContain('ai.example.test');
    expect(page.text()).toContain('no daily ceiling applies');
    expect(page.text()).not.toContain('AI calls are refused');
    expect(page.text()).not.toContain('Set by');
    expect(capInput().value).toBe('');
  });

  it('says AI calls are refused while the cap is 0', async () => {
    await screen({ cap: 0 });

    expect(page.text()).toContain('AI calls are refused: the cap is 0');
    expect(page.text()).toContain('Raising it needs the billing:write permission');
  });

  it('names who stopped AI in the banner and the switch facts', async () => {
    await screen({ mode: 'disabled' });

    const tail = `…${OPERATOR.slice(-4)}`;
    expect(must(document.querySelector('ops-banner'), 'banner').textContent).toContain(tail);
    expect(must(document.querySelector('ops-ai-switch dl'), 'facts').textContent).toContain(tail);
  });

  it('asks to replace a model in use that the catalog no longer lists', async () => {
    const app = await screen({
      models: { stored: ['model-old', 'model-large'], applied: ['model-old', 'model-large'] },
    });
    expect(byId('settings-field-ai-models-small_model').textContent).toContain(
      'model-old (not in the catalog)',
    );

    submit(keyInput());

    await settle(() => expect(page.text()).toContain('Choose a model from the catalog'));
    await app.expectNoPublish();
  });

  it('shows the load-failure view when the overview cannot be read and recovers on Try again', async () => {
    const app = ConsoleUnderTest.start('/ai');
    (await app.request('GET', SESSION_URL)).flush(sessionBody());
    (await app.request('GET', AI_URL)).flush({ provider: 'broken' });
    await serveGroup(app, MODELS_URL, modelsView(2, {}));
    await serveGroup(app, SPEND_URL, capView(2, 500));

    await settle(() => expect(page.text()).toContain('This screen could not be loaded'));
    expect(document.querySelector('#settings-field-ai-models-provider_key')).toBeNull();

    page.button('Try again').click();
    (await app.request('GET', AI_URL)).flush(overview({}));
    await serveGroup(app, MODELS_URL, modelsView(2, {}));
    await serveGroup(app, SPEND_URL, capView(2, 500));

    await settle(() => expect(keyInput()).toBeTruthy());
    expect(page.text()).not.toContain('This screen could not be loaded');
  });

  it('shows the load-failure view for one unreadable group, keeps the other usable and retries', async () => {
    const app = ConsoleUnderTest.start('/ai');
    (await app.request('GET', SESSION_URL)).flush(sessionBody());
    (await app.request('GET', AI_URL)).flush(overview({}));
    const [models, modelsHistory] = await Promise.all([
      app.request('GET', MODELS_URL),
      app.request('GET', `${MODELS_URL}/history`),
    ]);
    const [cap, capHistory] = await Promise.all([
      app.request('GET', SPEND_URL),
      app.request('GET', `${SPEND_URL}/history`),
    ]);
    models.flush({ not: 'a settings view' }, etag(2));
    modelsHistory.flush({ items: [], next_cursor: null });
    cap.flush(capView(2, 500), etag(2));
    capHistory.flush({ items: [], next_cursor: null });

    await settle(() => expect(page.text()).toContain('This screen could not be loaded'));
    expect(page.text()).toContain('Provider and model');
    expect(capInput().value).toBe('500');
    expect(document.querySelector('#settings-field-ai-models-provider_key')).toBeNull();

    page.button('Try again').click();
    await serveGroup(app, MODELS_URL, modelsView(2, {}));

    await settle(() => expect(keyInput()).toBeTruthy());
    expect(page.text()).not.toContain('This screen could not be loaded');
  });
});
