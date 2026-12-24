// The customer sign-in screen over a fake server: the answers of its four settings groups and the
// helpers its specs drive it with.

import { vi } from 'vitest';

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

export const GOOGLE_URL = '/internal/operator/settings/signin.google';
export const ENTRA_URL = '/internal/operator/settings/signin.entra';
export const MAGIC_URL = '/internal/operator/settings/signin.magic_link';
export const MAIL_URL = '/internal/operator/settings/mail.provider';
export const TEST_URL = '/internal/operator/mail/diagnostics';
export const TEST_ID = '00000000-0000-7000-8000-00000000c001';
/** Typed as a key; it must be nowhere once the publish is answered. */
export const MARKER = 'Mk7-never-render-this-mail-key';
export const SENDER = 'Evidgate <no-reply@example.test>';

export interface ServedMail {
  readonly sender?: string;
  readonly source?: 'deployment' | 'revision';
  /** `undefined`: none configured; `null`: supplied by the deployment. */
  readonly rotatedAt?: string | null;
}

export const MAIL: ServedMail = { sender: SENDER, rotatedAt: '2030-01-02T09:00:00Z' };

function group(url: string, seq: number, rest: object): object {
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
    ...rest,
  };
}

export function mailBody(seq: number, served: ServedMail = MAIL): object {
  const sender = served.sender ?? '';
  const source = served.source ?? 'revision';
  return group(MAIL_URL, seq, {
    fields: { provider: 'resend', sender },
    applied: { provider: { value: 'resend', source }, sender: { value: sender, source } },
    secrets: {
      api_key: {
        configured: served.rotatedAt !== undefined,
        rotated_at: served.rotatedAt ?? null,
      },
    },
  });
}

export function magicBody(seq: number, enabled: boolean): object {
  return group(MAGIC_URL, seq, { fields: { default_enabled: enabled }, secrets: {} });
}

function providerBody(url: string, seq: number): object {
  return group(url, seq, {
    fields: { client_id: 'example-client' },
    secrets: { client_secret: { configured: true, rotated_at: null } },
  });
}

/** Answers one group's read of its value and its revisions. */
export async function serveGroup(app: ConsoleUnderTest, url: string, seq: number, body: object) {
  const [settings, history] = await Promise.all([
    app.request('GET', url),
    app.request('GET', `${url}/history`),
  ]);
  settings.flush(body, { headers: { ETag: `"${revisionId(seq)}"` } });
  history.flush({ items: [], next_cursor: null });
}

export async function serveMailGroups(
  app: ConsoleUnderTest,
  mail: ServedMail = MAIL,
  enabled = true,
): Promise<void> {
  await serveGroup(app, MAGIC_URL, 1, magicBody(1, enabled));
  await serveGroup(app, MAIL_URL, 2, mailBody(2, mail));
}

export async function openScreen(
  mail: ServedMail = MAIL,
  enabled = true,
): Promise<ConsoleUnderTest> {
  const app = ConsoleUnderTest.start('/customer-sign-in');
  (await app.request('GET', SESSION_URL)).flush(sessionBody());
  await serveGroup(app, GOOGLE_URL, 2, providerBody(GOOGLE_URL, 2));
  await serveGroup(app, ENTRA_URL, 1, providerBody(ENTRA_URL, 1));
  await serveMailGroups(app, mail, enabled);
  await settle(() => field('mail', 'api_key'));
  return app;
}

export function field(anchor: string, name: string): HTMLInputElement {
  const id = `#settings-field-${anchor}-${name}`;
  return must(document.querySelector<HTMLInputElement>(id), id);
}

/** One group's card on the screen. */
export function groupCard(anchor: string): HTMLElement {
  const selector = `[id^="settings-field-${anchor}-"]`;
  return must(
    document.querySelector(selector)?.closest<HTMLElement>('ops-group-card'),
    `the ${anchor} card`,
  );
}

export function typeInto(anchor: string, name: string, value: string): void {
  const input = field(anchor, name);
  input.value = value;
  input.dispatchEvent(new Event('input', { bubbles: true }));
}

export function submit(anchor: string): void {
  must(groupCard(anchor).querySelector('form'), `the ${anchor} form`).dispatchEvent(
    new Event('submit', { bubbles: true, cancelable: true }),
  );
}

/** Answers the sign-in check a typed key waits for, and confirms the consent. */
export async function confirmKey(app: ConsoleUnderTest): Promise<void> {
  (await app.request('GET', SESSION_URL)).flush(sessionBody());
  (await settle(() => page.button('Publish with the new secret'))).click();
}

/** Watches what the page writes to the console, for the exposure check. */
export function watchConsole(): () => string {
  const methods = ['log', 'info', 'warn', 'error', 'debug', 'trace'] as const;
  const spies = methods.map((method) => vi.spyOn(console, method));
  return () =>
    JSON.stringify(
      spies.flatMap((spy) => spy.mock.calls),
      (_key, value: unknown) =>
        value instanceof Error ? `${value.message}\n${value.stack}` : value,
    );
}

/** Everything the page keeps or shows, including the live value of every input. */
export function exposed(app: ConsoleUnderTest): string {
  return [
    document.documentElement.outerHTML,
    [...document.querySelectorAll<HTMLInputElement | HTMLTextAreaElement>('input, textarea')]
      .map((input) => input.value)
      .join('\n'),
    JSON.stringify({ ...localStorage, ...sessionStorage }),
    app.router.url,
    window.location.href,
  ].join('\n');
}
