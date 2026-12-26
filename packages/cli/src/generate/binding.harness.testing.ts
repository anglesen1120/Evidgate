// Shared harness of the browser specs of `bindSteps`: a plain chromium page behind a minimal
// session, and a page proxy that overrides single methods of the locators getByRole returns.
import type { Browser, Locator as PlaywrightLocator, Page } from '@playwright/test';

import { bindSteps } from './binding.js';
import type { StepCapture } from './capture.js';
import { startFixtureApp, type FixtureRoute } from './fixtureApp.testing.js';
import type { BoundStep, CaseStep, ExplorationCaps, ExplorationSession } from './types.js';

export const CAPS: ExplorationCaps = { pages: 10, steps: 20, seconds: 30, dom_bytes: 1_000_000 };

export class PlainSession implements ExplorationSession {
  readonly page: Page;
  /** Test seam: the budget `remainingMs` reports. */
  remaining: number;
  /** Test seam: runs at every checkpoint, after the page settled. */
  onCheckpoint: () => void = () => undefined;
  private readonly origin: string;

  constructor(page: Page, origin: string, remaining = 30_000) {
    this.page = page;
    this.origin = origin;
    this.remaining = remaining;
  }

  async goto(path: string): Promise<void> {
    await this.page.goto(`${this.origin}${path}`);
  }

  async checkpoint(): Promise<void> {
    await this.page.waitForLoadState('load');
    this.onCheckpoint();
  }

  takeRefusal(): boolean {
    return false;
  }

  remainingMs(): number {
    return this.remaining;
  }

  withinDeadline<T>(work: () => Promise<T>): Promise<T> {
    return work();
  }

  async close(): Promise<void> {}
}

export function step(no: number, action: string, expected = ''): CaseStep {
  return { no, action, expected };
}

export interface BindOptions {
  readonly wrap?: (page: Page, session: () => PlainSession) => Page;
  readonly remaining?: number;
  readonly onCheckpoint?: () => void;
  readonly inspect?: (page: Page) => Promise<void>;
  readonly capture?: StepCapture;
}

export async function bind(
  browser: Browser,
  routes: Readonly<Record<string, FixtureRoute>>,
  steps: readonly CaseStep[],
  options: BindOptions = {},
): Promise<BoundStep[]> {
  const app = await startFixtureApp(routes);
  const context = await browser.newContext();
  const page = await context.newPage();
  try {
    const wrapped = options.wrap?.(page, () => session) ?? page;
    const session: PlainSession = new PlainSession(wrapped, app.origin, options.remaining);
    if (options.onCheckpoint !== undefined) session.onCheckpoint = options.onCheckpoint;
    const bound = await bindSteps(session, steps, CAPS, options.capture);
    await options.inspect?.(page);
    return bound;
  } finally {
    await context.close();
    await app.close();
  }
}

/** Wraps every locator returned by getByRole so one method can be overridden for the test. */
export function wrapRoleLocators(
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
