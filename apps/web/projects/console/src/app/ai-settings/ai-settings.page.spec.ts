import { provideLayoutTestStubs } from '@web/shared/testing/layout.testing';
import { describe, expect, it, vi } from 'vitest';

import {
  ConsoleUnderTest,
  must,
  OPERATOR,
  page,
  revisionId,
  SESSION_URL,
  sessionBody,
} from '../console.test-support';

const AI_URL = '/internal/operator/ai';
const MODELS_URL = '/internal/operator/settings/ai';
const SPEND_URL = '/internal/operator/settings/ai.spend';
const CAP_URL = '/internal/operator/ai-spend/global-cap';
const SWITCH_URL = '/internal/operator/healing/switch';
const MARKER = 'sk-test-Mk7-never-render-this-key';
const UNBOUNDED = Number.MAX_SAFE_INTEGER;

interface Served {
  readonly catalog?: readonly string[];
  readonly models?: {
    readonly stored: readonly [string, string];
    readonly applied: readonly [string, string];
  };
  readonly cap?: number;
  readonly mode?: 'disabled' | 'shadow' | 'enabled' | null;
  readonly canEnable?: boolean;
}

const CATALOG = ['model-small', 'model-large'];

function overview(served: Served): object {
  const mode = served.mode ?? null;
  return {
    provider: { name: 'ai.example.test', kind: 'http' },
    catalog: {
      version: null,
      models: (served.catalog ?? CATALOG).map((id) => ({ id, reserve_micro: 100 })),
    },
    system_switch: {
      etag: mode === null ? '"0"' : '"4"',
      mode,
      reason: mode === null ? null : 'drill',
      set_by: mode === null ? null : OPERATOR,
      at: mode === null ? null : '2030-01-05T10:00:00Z',
      version: mode === null ? 0 : 4,
    },
    permissions: {
      can_publish: true,
      can_raise_cap: false,
      can_set_switch: true,
      can_enable: served.canEnable ?? false,
    },
  };
}

function view(
  group: string,
  seq: number,
  fields: Readonly<Record<string, unknown>>,
  applied: Readonly<Record<string, unknown>>,
  secrets: object,
): object {
  return {
    group,
    schema_version: 1,
    revision: {
      id: revisionId(seq),
      seq,
      actor_type: seq === 1 ? 'system' : 'operator',
      actor_id: seq === 1 ? null : OPERATOR,
      request_id: `req-example-000${seq}`,
      created_at: `2030-01-0${seq}T09:00:00Z`,
    },
    fields,
    applied: Object.fromEntries(
      Object.entries(applied).map(([name, value]) => [
        name,
        { value, source: seq === 1 ? 'deployment' : 'revision' },
      ]),
    ),
    secrets,
  };
}

function modelsView(seq: number, served: Served): object {
  const { stored, applied } = served.models ?? {
    stored: ['model-small', 'model-large'],
    applied: ['model-small', 'model-large'],
  };
  return view(
    'ai',
    seq,
    { small_model: stored[0], large_model: stored[1] },
    { small_model: applied[0], large_model: applied[1] },
    { provider_key: { configured: true, rotated_at: '2030-01-02T09:00:00Z' } },
  );
}

function capView(seq: number, cap: number): object {
  return view('ai.spend', seq, { daily_cap_micro: cap }, { daily_cap_micro: cap }, {});
}

const etag = (seq: number) => ({ headers: { ETag: `"${revisionId(seq)}"` } });

async function serveGroup(app: ConsoleUnderTest, url: string, body: object): Promise<void> {
  const [settings, history] = await Promise.all([
    app.request('GET', url),
    app.request('GET', `${url}/history`),
  ]);
  settings.flush(body, etag(2));
  history.flush({ items: [], next_cursor: null });
}

async function screen(served: Served = {}): Promise<ConsoleUnderTest> {
  const app = ConsoleUnderTest.start('/ai');
  (await app.request('GET', SESSION_URL)).flush(sessionBody());
  (await app.request('GET', AI_URL)).flush(overview(served));
  await serveGroup(app, MODELS_URL, modelsView(2, served));
  await serveGroup(app, SPEND_URL, capView(2, served.cap ?? 500));
  await vi.waitFor(() => {
    keyInput();
    capInput();
  });
  return app;
}

const byId = <T extends HTMLElement>(id: string) => must(document.querySelector<T>(`#${id}`), id);
const keyInput = () => byId<HTMLInputElement>('settings-field-ai-models-provider_key');
const capInput = () => byId<HTMLInputElement>('settings-field-ai-cap-daily_cap_micro');

function type(element: HTMLInputElement | HTMLTextAreaElement, value: string): void {
  element.value = value;
  element.dispatchEvent(new Event('input', { bubbles: true }));
}

function submit(element: HTMLElement): void {
  must(element.closest('form'), 'the form').dispatchEvent(
    new Event('submit', { bubbles: true, cancelable: true }),
  );
}

async function answerSession(app: ConsoleUnderTest, recent = true): Promise<void> {
  (await app.request('GET', SESSION_URL)).flush({ ...sessionBody(), signed_in_recently: recent });
}

/** Sends the typed key past the sign-in check and the consent dialog. */
async function publishKey(app: ConsoleUnderTest): Promise<void> {
  type(keyInput(), MARKER);
  submit(keyInput());
  await answerSession(app);
  (await vi.waitFor(() => page.button('Publish with the new secret'))).click();
}

const dialog = () => document.querySelector('[role="alertdialog"]');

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

    await vi.waitFor(() => expect(page.text()).toContain('Choose a model from the catalog'));
    await app.expectNoPublish();
  });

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

    await vi.waitFor(() =>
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

    await vi.waitFor(() => expect(page.text()).toContain('Someone else published'));
    expect(keyInput().value).toBe('');
    expect(page.text()).toContain('The secret you typed was discarded');
    await app.expectNoPublish();
  });

  it('refuses a raised cap in its own panel and leaves the rest usable', async () => {
    const app = await screen();
    type(capInput(), '900');
    submit(capInput());
    const put = await app.request('PUT', CAP_URL);
    expect(put.request.body).toEqual({ daily_cap_micro: 900 });
    expect(put.request.headers.get('If-Match')).toBe(`"${revisionId(2)}"`);

    app.fail(put, 403, 'billing_write_required');

    await vi.waitFor(() => expect(page.text()).toContain('You may not change the spend cap'));
    expect(capInput().value).toBe('900');
    expect(page.button('Stop AI…').getAttribute('aria-disabled')).toBe('false');
    await publishKey(app);
    await app.request('PUT', MODELS_URL);
  });

  it('saves a lowered cap and says today is not reset', async () => {
    const app = await screen();
    type(capInput(), '100');
    submit(capInput());

    (await app.request('PUT', CAP_URL)).flush(capView(3, 100), etag(3));
    (await app.request('GET', `${SPEND_URL}/history`)).flush({ items: [], next_cursor: null });

    await vi.waitFor(() => expect(page.text()).toContain('Spend cap saved'));
    expect(page.text()).toContain("Today's spend is not reset");
  });

  it('stops AI only after confirmation, with the reason and the current ETag', async () => {
    const app = await screen({ mode: 'enabled' });
    page.button('Stop AI…').click();
    await answerSession(app);
    await vi.waitFor(() => expect(dialog()?.textContent).toContain('Stop AI for the whole'));
    await vi.waitFor(() => expect(document.activeElement?.textContent?.trim()).toBe('Cancel'));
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
    await vi.waitFor(() => expect(page.text()).toContain('AI is stopped platform-wide'));
    expect(page.button('Restore AI…')).toBeTruthy();
  });

  it('offers no confirmation and sends nothing from an old sign-in', async () => {
    const app = await screen({ mode: 'enabled' });
    page.button('Stop AI…').click();

    await answerSession(app, false);

    await vi.waitFor(() => expect(page.text()).toContain('Sign in again to continue'));
    expect(dialog()).toBeNull();
    app.http.expectNone(SWITCH_URL);
  });

  it('does not restore from a stale switch and never sends the command again', async () => {
    const app = await screen({ mode: 'disabled' });
    page.button('Restore AI…').click();
    await answerSession(app);
    await vi.waitFor(() => expect(dialog()).not.toBeNull());
    const radios = [...document.querySelectorAll<HTMLInputElement>('input[type="radio"]')];
    expect(radios.map((radio) => [radio.value, radio.checked, radio.disabled])).toEqual([
      ['enabled', false, true],
      ['shadow', false, false],
    ]);
    expect(page.button('Restore AI').disabled).toBe(true);

    must(radios[1], 'shadow').click();
    await vi.waitFor(() => expect(page.button('Restore AI').disabled).toBe(false));
    page.button('Restore AI').click();
    app.fail(await app.request('POST', SWITCH_URL), 412, 'precondition_failed');
    (await app.request('GET', AI_URL)).flush(overview({ mode: 'disabled' }));

    await vi.waitFor(() => expect(page.text()).toContain('The switch changed before your command'));
    expect(page.text()).toContain('AI is stopped platform-wide');
    await app.expectNoPublish();
    app.http.expectNone(SWITCH_URL);
  });
});
