// Live action and pre-check failures: a Playwright error on one step leaves that step unbound
// with a closed reason (and no browser text), while a closed page or spent deadline still ends
// the session.
import { chromium, type Browser, type Page } from '@playwright/test';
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

  it('bounds a live fill to five seconds, but a click gets the whole remaining budget', async () => {
    const seen: Record<string, number | undefined> = {};
    const routes = { '/': '<button>Proceed</button><input aria-label="Email" type="text">' };
    const wrap = (page: Page): Page =>
      wrapRoleLocators(page, (real) => ({
        click: (options) => {
          if (options?.trial === true) return real.click(options);
          seen.click = options?.timeout;
          return Promise.reject(new Error('click failed'));
        },
        fill: (_value, options) => {
          seen.fill = options?.timeout;
          return Promise.reject(new Error('fill failed'));
        },
      }));
    const bound = await bind(
      browser,
      routes,
      [step(1, 'Click the Proceed button'), step(2, 'Type "Ada" into the Email field')],
      { wrap, remaining: 60_000 },
    );
    expect(bound.map((item) => item.reason)).toEqual(['pre_check_failed', 'pre_check_failed']);
    expect(seen.fill).toBeLessThanOrEqual(5000);
    expect(seen.click).toBeGreaterThan(5000);
  });

  it('still checkpoints after a failed action, so a fatal navigation ends the run', async () => {
    let failed = false;
    const run = bind(
      browser,
      { '/': '<button>Proceed</button>' },
      [step(1, 'Click the Proceed button')],
      {
        wrap: (page) =>
          wrapRoleLocators(page, (real) => ({
            click: (options) => {
              if (options?.trial === true) return real.click(options);
              failed = true;
              return Promise.reject(new Error('click failed'));
            },
          })),
        onCheckpoint: () => {
          if (failed) throw new CliError('off origin', { code: 'origin_not_allowed' });
        },
      },
    );
    await expect(run).rejects.toMatchObject({ code: 'origin_not_allowed' });
  });

  it('refuses an enabled check that fails with a browser error instead of ending the run', async () => {
    const bound = await bind(
      browser,
      { '/': '<button>Proceed</button>' },
      [step(1, 'Open /', 'The "Proceed" button is visible')],
      {
        wrap: (page) =>
          wrapRoleLocators(page, () => ({
            isEnabled: () => Promise.reject(new Error('strict mode violation')),
          })),
      },
    );
    expect(bound[0]).toMatchObject({ state: 'unbound', reason: 'pre_check_failed' });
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
