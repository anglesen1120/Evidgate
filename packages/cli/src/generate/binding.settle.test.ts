// Delayed results and raw browser failures during binding: a result that arrives shortly after
// a click settles before the step is judged, and a raw Playwright error leaves as fixed text.
import {
  chromium,
  type Browser,
  type Locator as PlaywrightLocator,
  type Page,
} from '@playwright/test';
import { afterAll, beforeAll, describe, expect, it } from 'vitest';

import { CliError } from '../errors.js';
import { bindSteps } from './binding.js';
import { startFixtureApp, type FixtureRoute } from './fixtureApp.testing.js';
import type { BoundStep, CaseStep, ExplorationCaps, ExplorationSession } from './types.js';

let browser: Browser;

beforeAll(async () => {
  browser = await chromium.launch();
});

afterAll(async () => {
  await browser.close();
});

const CAPS: ExplorationCaps = { pages: 10, steps: 20, seconds: 30, dom_bytes: 1_000_000 };

class PlainSession implements ExplorationSession {
  readonly page: Page;
  private readonly origin: string;

  constructor(page: Page, origin: string) {
    this.page = page;
    this.origin = origin;
  }

  async goto(path: string): Promise<void> {
    await this.page.goto(`${this.origin}${path}`);
  }

  async checkpoint(): Promise<void> {
    await this.page.waitForLoadState('load');
  }

  takeRefusal(): boolean {
    return false;
  }

  remainingMs(): number {
    return 30_000;
  }

  withinDeadline<T>(work: () => Promise<T>): Promise<T> {
    return work();
  }

  async close(): Promise<void> {}
}

function step(no: number, action: string, expected = ''): CaseStep {
  return { no, action, expected };
}

async function bind(
  routes: Readonly<Record<string, FixtureRoute>>,
  steps: readonly CaseStep[],
  wrap: (page: Page) => Page = (page) => page,
): Promise<BoundStep[]> {
  const app = await startFixtureApp(routes);
  const context = await browser.newContext();
  const page = await context.newPage();
  try {
    const session = new PlainSession(wrap(page), app.origin);
    return await bindSteps(session, steps, CAPS);
  } finally {
    await context.close();
    await app.close();
  }
}

/** Wraps every locator returned by getByRole so one method can be overridden for the test. */
function wrapRoleLocators(
  page: Page,
  override: (real: PlaywrightLocator) => Partial<PlaywrightLocator>,
): Page {
  return new Proxy(page, {
    get(target, property) {
      if (property === 'getByRole') {
        return (role: string, options?: { name?: string }) => {
          const real = target.getByRole(role as never, options);
          const patched = override(real);
          return new Proxy(real, {
            get(locator, key) {
              const value: unknown = Reflect.get(patched, key) ?? Reflect.get(locator, key);
              return typeof value === 'function' ? (value.bind(locator) as unknown) : value;
            },
          });
        };
      }
      const value: unknown = Reflect.get(target, property);
      return typeof value === 'function' ? (value.bind(target) as unknown) : value;
    },
  });
}

describe('delayed results after a click', () => {
  it('waits for a fetch started after the click before binding the next target and assertion', async () => {
    const routes: Record<string, FixtureRoute> = {
      '/': `<button id="save">Save</button>
        <script>
          document.getElementById('save').addEventListener('click', () => {
            // Real timer on purpose: the browser app must render after the page reports load.
            setTimeout(() => fetch('/saved').then(() => {
              const p = document.createElement('p'); p.textContent = 'Saved'; document.body.appendChild(p);
              const b = document.createElement('button'); b.textContent = 'Done'; document.body.appendChild(b);
            }), 250);
          });
        </script>`,
      '/saved': (_request, response) => {
        // Real timer on purpose: a slow server response arrives after the delayed fetch starts.
        setTimeout(
          () => response.writeHead(200, { 'content-type': 'application/json' }).end('{}'),
          250,
        );
      },
    };
    const bound = await bind(routes, [
      step(1, 'Click the Save button'),
      step(2, 'Click the Done button', 'The "Saved" message is visible'),
    ]);
    expect(bound[0]?.state).toBe('bound');
    expect(bound[1]?.state).toBe('bound');
    expect(bound[1]?.operations[0]).toEqual({
      op: 'click',
      target: { strategy: 'role', value: 'button', name: 'Done' },
    });
    expect(bound[1]?.operations[1]).toEqual({
      op: 'expectVisible',
      target: { strategy: 'text', value: 'Saved' },
    });
  });
});

describe('raw browser failures during binding', () => {
  const routes: Record<string, FixtureRoute> = { '/': '<button>Vanishing</button>' };

  it('reports a target that disappears during the pre-check as pre_check_failed', async () => {
    const wrap = (page: Page): Page =>
      wrapRoleLocators(page, (real) => ({
        isEnabled: async () => {
          await page.evaluate("document.querySelector('button')?.remove()");
          return real.isEnabled({ timeout: 100 });
        },
      }));
    const bound = await bind(routes, [step(1, 'Click the Vanishing button')], wrap);
    expect(bound[0]).toMatchObject({ state: 'unbound', reason: 'pre_check_failed' });
  });

  it('turns a raw locator error into fixed-text exploration_failed without the element name', async () => {
    const elementName = 'SecretWidgetButton';
    const wrap = (page: Page): Page =>
      wrapRoleLocators(page, () => ({
        count: () =>
          Promise.reject(
            new Error(
              `strict mode violation: getByRole('button', { name: '${elementName}' }) resolved to <button>${elementName}</button>`,
            ),
          ),
      }));
    let caught: unknown;
    try {
      await bind(
        { '/': `<button>${elementName}</button>` },
        [step(1, `Click the ${elementName} button`)],
        wrap,
      );
    } catch (error) {
      caught = error;
    }
    expect(caught).toBeInstanceOf(CliError);
    const cli = caught as CliError;
    expect(cli.code).toBe('exploration_failed');
    expect(cli.message).toBe('the exploration could not continue');
    expect(
      String(caught) + JSON.stringify(caught) + String((caught as Error).stack ?? ''),
    ).not.toContain(elementName);
  });
});
