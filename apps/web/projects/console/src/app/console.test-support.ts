// The whole console over a fake server: specs drive it through what an operator sees and check
// what it sends.

import { provideLocationMocks } from '@angular/common/testing';
import { provideHttpClient } from '@angular/common/http';
import {
  HttpTestingController,
  provideHttpClientTesting,
  type TestRequest,
} from '@angular/common/http/testing';
import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter, Router, withComponentInputBinding, type Routes } from '@angular/router';
import { vi } from 'vitest';

import { App } from './app';
import { routes } from './app.routes';

export const SESSION_URL = '/internal/operator/session';
export const SETTINGS_URL = '/internal/operator/settings/identity.api_token';
export const HISTORY_URL = `${SETTINGS_URL}/history`;
export const OPERATOR = '00000000-0000-4000-8000-00000000a001';
export const OTHER_OPERATOR = '00000000-0000-4000-8000-00000000a002';

export function revisionId(seq: number): string {
  return `00000000-0000-7000-8000-00000000000${seq}`;
}

export function sessionBody(idleMs = 30 * 60_000): object {
  return {
    display_id: OPERATOR,
    idle_expires_at: new Date(Date.now() + idleMs).toISOString(),
    absolute_expires_at: new Date(Date.now() + 8 * 3_600_000).toISOString(),
    signed_in_recently: true,
  };
}

function revision(seq: number, actor: string | null): object {
  return {
    id: revisionId(seq),
    seq,
    actor_type: actor === null ? 'system' : 'operator',
    actor_id: actor,
    request_id: `req-example-000${seq}`,
    created_at: `2030-01-0${seq}T09:00:00Z`,
  };
}

export function historyItem(
  seq: number,
  after: number,
  before: number | null,
  actor: string | null = OPERATOR,
): object {
  return {
    ...revision(seq, actor),
    predecessor_id: before === null ? null : revisionId(seq - 1),
    schema_version: 1,
    before: before === null ? null : { max_lifetime_days: before },
    after: { max_lifetime_days: after },
    previous_hash: before === null ? null : `example-hash-000${seq - 1}`,
    new_hash: `example-hash-000${seq}`,
    changed_secrets: [],
  };
}

export const HISTORY = [historyItem(3, 90, 365), historyItem(2, 365, 730, OTHER_OPERATOR)];

export function must<T>(value: T | null | undefined, what: string): T {
  if (value === null || value === undefined) throw new Error(`${what} is not there`);
  return value;
}

export const page = {
  text: (): string => document.body.textContent ?? '',
  button(name: string): HTMLButtonElement {
    const buttons = [...document.querySelectorAll('button')];
    return must(
      buttons.find((button) => button.textContent?.trim() === name),
      `button "${name}"`,
    );
  },
  labelled(label: string): HTMLButtonElement {
    return must(
      document.querySelector<HTMLButtonElement>(`button[aria-label="${label}"]`),
      `button labelled "${label}"`,
    );
  },
  link(name: string): string {
    const links = [...document.querySelectorAll('a')];
    const link = links.find((candidate) => candidate.textContent?.trim() === name);
    return must(link?.getAttribute('href'), `link "${name}"`);
  },
  input(): HTMLInputElement {
    return must(document.querySelector<HTMLInputElement>('input[type="number"]'), 'the field');
  },
  type(value: string): void {
    const input = page.input();
    input.value = value;
    input.dispatchEvent(new Event('input', { bubbles: true }));
  },
  submit(): void {
    must(document.querySelector('form'), 'the form').dispatchEvent(
      new Event('submit', { bubbles: true, cancelable: true }),
    );
  },
  rows: (): number => document.querySelectorAll('tbody[hlmTBody] tr').length,
};

// A lazy screen chunk can take longer than the default second to load on a busy machine.
export const settle = <T>(check: () => T | Promise<T>): Promise<T> =>
  vi.waitFor(check, { timeout: 4_000 });

export class ConsoleUnderTest {
  private constructor(
    readonly http: HttpTestingController,
    readonly router: Router,
  ) {}

  /** `extra` routes are matched before the console's own. */
  static start(url: string, extra: Routes = []): ConsoleUnderTest {
    TestBed.configureTestingModule({
      providers: [
        provideZonelessChangeDetection(),
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([...extra, ...routes], withComponentInputBinding()),
        provideLocationMocks(),
      ],
    });
    TestBed.createComponent(App).autoDetectChanges();
    const router = TestBed.inject(Router);
    void router.navigateByUrl(url);
    return new ConsoleUnderTest(TestBed.inject(HttpTestingController), router);
  }

  /** The settings screen of a signed-in operator, with revision 3 current. */
  static async settings(history: readonly object[] = HISTORY, cursor: string | null = null) {
    const app = ConsoleUnderTest.start('/settings');
    (await app.request('GET', SESSION_URL)).flush(sessionBody());
    await app.serveSettings(3, 90, history, cursor);
    await settle(() => page.input());
    return app;
  }

  request(method: string, url: string): Promise<TestRequest> {
    return settle(() =>
      this.http.expectOne((request) => request.method === method && request.url === url),
    );
  }

  async serveSettings(
    seq: number,
    days: number,
    history: readonly object[],
    cursor: string | null = null,
  ): Promise<void> {
    const [settings, rows] = await Promise.all([
      this.request('GET', SETTINGS_URL),
      this.request('GET', HISTORY_URL),
    ]);
    this.answerSettings(settings, seq, days);
    rows.flush({ items: history, next_cursor: cursor });
  }

  answerSettings(request: TestRequest, seq: number, days: number): void {
    const actor = seq > 3 ? OTHER_OPERATOR : OPERATOR;
    request.flush(
      {
        group: 'identity.api_token',
        schema_version: 1,
        revision: revision(seq, actor),
        fields: { max_lifetime_days: days },
        secrets: {},
      },
      { headers: { ETag: `"${revisionId(seq)}"` } },
    );
  }

  fail(request: TestRequest, status: number, code: string, details: object[] = []): void {
    request.flush(
      { error: { code, message: code, request_id: 'req-example-9999', retryable: false, details } },
      { status, statusText: code },
    );
  }

  /** Lets anything that was going to be sent leave before asserting it did not. */
  async expectNoPublish(): Promise<void> {
    await new Promise((resolve) => setTimeout(resolve, 20));
    this.http.expectNone((request) => request.method === 'PUT');
  }
}
