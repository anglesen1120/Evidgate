// Live action and pre-check failures: a Playwright error on one step leaves that step unbound
// with a closed reason (and no browser text), while a closed page or spent deadline still ends
// the session.
import { chromium, type Browser } from '@playwright/test';
import { afterAll, beforeAll, describe, expect, it } from 'vitest';

import { CliError } from '../errors.js';
import { bind, step, wrapRoleLocators } from './binding.harness.testing.js';

let browser: Browser;

beforeAll(async () => {
  browser = await chromium.launch();
});

afterAll(async () => {
  await browser.close();
});

const NEXT = '<button>Next</button>';

describe('an action the page cannot take', () => {
  it('leaves a select on a div combobox unbound and still binds the next step', async () => {
    const routes = { '/': `<div role="combobox" aria-label="Country">Pick</div>${NEXT}` };
    const bound = await bind(browser, routes, [
      step(1, 'Select "France" from the Country dropdown'),
      step(2, 'Click the Next button'),
    ]);
    expect(bound[0]).toMatchObject({
      state: 'unbound',
      reason: 'pre_check_failed',
      operations: [],
    });
    expect(bound[1]?.state).toBe('bound');
    expect(JSON.stringify(bound)).not.toMatch(/not a <select>|Element is not|strict mode/u);
  });

  it('leaves a select of a missing option unbound within the remaining budget', async () => {
    const routes = { '/': `<select aria-label="Country"><option>Vietnam</option></select>${NEXT}` };
    const started = Date.now();
    const bound = await bind(
      browser,
      routes,
      [step(1, 'Select "France" from the Country dropdown'), step(2, 'Click the Next button')],
      { remaining: 2500 },
    );
    expect(bound[0]).toMatchObject({ state: 'unbound', reason: 'pre_check_failed' });
    expect(bound[1]?.state).toBe('bound');
    expect(Date.now() - started).toBeLessThan(12_000);
  }, 30_000);

  it('leaves a check whose state does not change unbound', async () => {
    const routes = {
      '/': `<input type="checkbox" aria-label="Agree" onclick="event.preventDefault()">${NEXT}`,
    };
    const bound = await bind(browser, routes, [
      step(1, 'Check the Agree checkbox'),
      step(2, 'Click the Next button'),
    ]);
    expect(bound[0]).toMatchObject({ state: 'unbound', reason: 'pre_check_failed' });
    expect(bound[1]?.state).toBe('bound');
  }, 30_000);

  it('leaves a fill of text into a number input unbound', async () => {
    const routes = { '/': `<input type="number" aria-label="Quantity">${NEXT}` };
    const bound = await bind(browser, routes, [
      step(1, 'Type "abc" into the Quantity field'),
      step(2, 'Click the Next button'),
    ]);
    expect(bound[0]).toMatchObject({ state: 'unbound', reason: 'pre_check_failed' });
    expect(bound[1]?.state).toBe('bound');
  });

  it('bounds one live action to five seconds however much budget is left', async () => {
    let seen: number | undefined;
    const bound = await bind(
      browser,
      { '/': '<button>Proceed</button>' },
      [step(1, 'Click the Proceed button')],
      {
        wrap: (page) =>
          wrapRoleLocators(page, (real) => ({
            click: (options) => {
              if (options?.trial !== true) {
                seen = options?.timeout;
                return Promise.reject(new Error('click failed'));
              }
              return real.click(options);
            },
          })),
        remaining: 60_000,
      },
    );
    expect(bound[0]).toMatchObject({ state: 'unbound', reason: 'pre_check_failed' });
    expect(seen).toBeLessThanOrEqual(5000);
  });

  it('refuses a step whose trial action throws, keeping the error text out of the output', async () => {
    const bound = await bind(
      browser,
      { '/': '<button>Proceed</button>' },
      [step(1, 'Click the Proceed button')],
      {
        wrap: (page) =>
          wrapRoleLocators(page, () => ({
            hover: () =>
              Promise.reject(new Error('strict mode violation <button>Proceed</button>')),
            isEnabled: () =>
              Promise.reject(new Error('strict mode violation <button>Proceed</button>')),
          })),
      },
    );
    expect(bound[0]).toMatchObject({ state: 'unbound', reason: 'pre_check_failed' });
    expect(JSON.stringify(bound)).not.toContain('strict mode');
  });
});

describe('failures that end the session', () => {
  it('rethrows once the page is closed', async () => {
    const run = bind(
      browser,
      { '/': '<button>Proceed</button>' },
      [step(1, 'Click the Proceed button')],
      {
        wrap: (page) =>
          wrapRoleLocators(page, () => ({
            isEnabled: async () => {
              await page.close();
              throw new Error('Target page, context or browser has been closed');
            },
          })),
      },
    );
    await expect(run).rejects.toBeInstanceOf(CliError);
    await expect(run).rejects.toMatchObject({ code: 'exploration_failed' });
  });

  it('ends with the seconds cap error once the budget is spent', async () => {
    const run = bind(
      browser,
      { '/': '<button>Proceed</button>' },
      [step(1, 'Click the Proceed button')],
      {
        wrap: (page, session) =>
          wrapRoleLocators(page, () => ({
            isEnabled: () => {
              session().remaining = 1;
              return Promise.reject(new Error('timeout'));
            },
          })),
      },
    );
    await expect(run).rejects.toMatchObject({
      code: 'exploration_failed',
      message: 'exploration exceeded its seconds cap',
    });
  });
});

describe('reading the input type', () => {
  const routes = { '/': '<input aria-label="Email" type="text">' };

  it('does not type when the type attribute cannot be read, and masks the value', async () => {
    let typed = '';
    const bound = await bind(browser, routes, [step(1, 'Type "hunter2" into the Email field')], {
      wrap: (page) =>
        wrapRoleLocators(page, () => ({
          getAttribute: () => Promise.reject(new Error('detached')),
        })),
      inspect: async (page) => {
        typed = await page.locator('input').inputValue();
      },
    });
    expect(bound[0]).toEqual({
      no: 1,
      title: 'Type "[redacted]" into the Email field',
      state: 'unbound',
      reason: 'pre_check_failed',
      operations: [],
    });
    expect(typed).toBe('');
  });

  it('treats a timed out read the same way', async () => {
    const bound = await bind(browser, routes, [step(1, 'Type "hunter2" into the Email field')], {
      wrap: (page) =>
        wrapRoleLocators(page, () => ({
          getAttribute: () => {
            const error = new Error('timeout');
            error.name = 'TimeoutError';
            return Promise.reject(error);
          },
        })),
    });
    expect(bound[0]).toMatchObject({ state: 'unbound', reason: 'pre_check_failed' });
    expect(bound[0]?.title).toBe('Type "[redacted]" into the Email field');
  });
});
