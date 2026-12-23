// The AI screen over a fake server: what it reads, the answers it is served and what a spec does
// with its fields.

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

export const AI_URL = '/internal/operator/ai';
export const MODELS_URL = '/internal/operator/settings/ai';
export const SPEND_URL = '/internal/operator/settings/ai.spend';
export const CAP_URL = '/internal/operator/ai-spend/global-cap';
export const SWITCH_URL = '/internal/operator/healing/switch';
export const MARKER = 'sk-test-Mk7-never-render-this-key';
export const UNBOUNDED = Number.MAX_SAFE_INTEGER;

export interface Served {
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

export function overview(served: Served): object {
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

interface ViewBody {
  readonly revision: { readonly id: string };
}

function view(
  group: string,
  seq: number,
  fields: Readonly<Record<string, unknown>>,
  applied: Readonly<Record<string, unknown>>,
  secrets: object,
) {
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

export function modelsView(seq: number, served: Served) {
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

export function capView(seq: number, cap: number) {
  return view('ai.spend', seq, { daily_cap_micro: cap }, { daily_cap_micro: cap }, {});
}

export const etag = (seq: number) => ({ headers: { ETag: `"${revisionId(seq)}"` } });

export async function serveGroup(
  app: ConsoleUnderTest,
  url: string,
  body: ViewBody,
): Promise<void> {
  const [settings, history] = await Promise.all([
    app.request('GET', url),
    app.request('GET', `${url}/history`),
  ]);
  settings.flush(body, { headers: { ETag: `"${body.revision.id}"` } });
  history.flush({ items: [], next_cursor: null });
}

export async function screen(served: Served = {}): Promise<ConsoleUnderTest> {
  const app = ConsoleUnderTest.start('/ai');
  (await app.request('GET', SESSION_URL)).flush(sessionBody());
  (await app.request('GET', AI_URL)).flush(overview(served));
  await serveGroup(app, MODELS_URL, modelsView(2, served));
  await serveGroup(app, SPEND_URL, capView(2, served.cap ?? 500));
  await settle(() => {
    keyInput();
    capInput();
  });
  return app;
}

export const byId = <T extends HTMLElement>(id: string) =>
  must(document.querySelector<T>(`#${id}`), id);
export const keyInput = () => byId<HTMLInputElement>('settings-field-ai-models-provider_key');
export const capInput = () => byId<HTMLInputElement>('settings-field-ai-cap-daily_cap_micro');

export function type(element: HTMLInputElement | HTMLTextAreaElement, value: string): void {
  element.value = value;
  element.dispatchEvent(new Event('input', { bubbles: true }));
}

export function submit(element: HTMLElement): void {
  must(element.closest('form'), 'the form').dispatchEvent(
    new Event('submit', { bubbles: true, cancelable: true }),
  );
}

export async function answerSession(app: ConsoleUnderTest, recent = true): Promise<void> {
  (await app.request('GET', SESSION_URL)).flush({ ...sessionBody(), signed_in_recently: recent });
}

/** Sends the typed key past the sign-in check and the consent dialog. */
export async function publishKey(app: ConsoleUnderTest): Promise<void> {
  type(keyInput(), MARKER);
  submit(keyInput());
  await answerSession(app);
  (await settle(() => page.button('Publish with the new secret'))).click();
}

export const dialog = () => document.querySelector('[role="alertdialog"]');

/** The open consent dialog's answer button, once it is there. */
export const answer = (name: 'Cancel' | 'Save cap') =>
  settle(() =>
    must(
      [...(dialog()?.querySelectorAll('button') ?? [])].find(
        (button) => button.textContent?.trim() === name,
      ),
      `the dialog's ${name}`,
    ),
  );

/** Types a cap, saves it and confirms the question it asks. */
export async function confirmCap(value: string): Promise<void> {
  type(capInput(), value);
  submit(capInput());
  (await answer('Save cap')).click();
}

/** Everything the page keeps or shows, including the live value of every input. */
export function exposed(app: ConsoleUnderTest): string {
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

/** Picks `model` in the closed select of one model field. */
export async function chooseModel(field: string, model: string): Promise<void> {
  byId(`settings-field-ai-models-${field}`).click();
  const option = await settle(() =>
    must(
      [...document.querySelectorAll<HTMLElement>('hlm-select-item')].find(
        (item) => item.textContent?.trim() === model,
      ),
      model,
    ),
  );
  option.click();
}
