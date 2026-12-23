// Secret-shaped element names are never bound, and an absence check probes exactly what the
// spec will assert on.
import { chromium, type Browser } from '@playwright/test';
import { afterAll, beforeAll, describe, expect, it } from 'vitest';

import { bind, step } from './binding.harness.testing.js';

let browser: Browser;

beforeAll(async () => {
  browser = await chromium.launch();
});

afterAll(async () => {
  await browser.close();
});

const SECRET = 'a1'.repeat(20);

describe('secret-shaped names', () => {
  const routes = {
    '/': `<button onclick="document.title='clicked'">${SECRET}</button>
      <input aria-label="${SECRET}"><h1>${SECRET}</h1>`,
  };

  it('never clicks, hovers or fills a target with a secret-shaped name', async () => {
    const bound = await bind(
      browser,
      routes,
      [
        step(1, `Click the "${SECRET}" button`),
        step(2, `Hover over the "${SECRET}" button`),
        step(3, `Type "plain" into the "${SECRET}" field`),
      ],
      {
        inspect: async (page) => {
          expect(await page.title()).toBe('');
          expect(await page.locator('input').inputValue()).toBe('');
        },
      },
    );
    for (const item of bound) {
      expect(item).toMatchObject({ state: 'not_applicable', reason: 'data_setup', operations: [] });
      expect(item.title).toContain('[redacted]');
    }
    expect(JSON.stringify(bound)).not.toContain(SECRET);
  });

  it('never asserts on a secret-shaped name', async () => {
    const bound = await bind(browser, routes, [
      step(1, 'Open /', `The "${SECRET}" heading is visible`),
      step(2, 'Open /', `The "${SECRET}" heading is not visible`),
      step(3, 'Open /', `The "${SECRET}" field has the value "x"`),
    ]);
    for (const item of bound) {
      expect(item).toMatchObject({ state: 'not_applicable', reason: 'data_setup', operations: [] });
    }
    expect(JSON.stringify(bound)).not.toContain(SECRET);
  });
});

describe('a secret inside a longer name or value', () => {
  const token = `ghp_${'0123456789abcdef'.repeat(3).slice(0, 36)}`;
  const routes = {
    '/': `<button>Copy ${token}</button><input aria-label="Note"><p>Your key: ${token}</p>`,
  };

  it('never binds or prints it', async () => {
    const bound = await bind(
      browser,
      routes,
      [
        step(1, `Click the "Copy ${token}" button`),
        step(2, `Type "my key ${token}" into the "Note" field`),
        step(3, 'Type "token:hunter2" into the "Note" field'),
        step(4, 'Open /', `The "Your key: ${token}" text is visible`),
      ],
      {
        inspect: async (page) => {
          expect(await page.locator('input').inputValue()).toBe('');
        },
      },
    );
    for (const item of bound) {
      expect(item).toMatchObject({ state: 'not_applicable', reason: 'data_setup', operations: [] });
    }
    expect(JSON.stringify(bound)).not.toContain(token);
    expect(JSON.stringify(bound)).not.toContain('hunter2');
  });
});

describe('a value typed into a password-like field name', () => {
  it('is data_setup and masked when the field is not found', async () => {
    const bound = await bind(browser, { '/': '<p>empty</p>' }, [
      step(1, 'Type "hunter2" into the "Password" field'),
    ]);
    expect(bound[0]).toEqual({
      no: 1,
      title: 'Type "[redacted]" into the "Password" field',
      state: 'not_applicable',
      reason: 'data_setup',
      operations: [],
    });
  });

  it('is never typed into a text input labelled Password', async () => {
    const bound = await bind(
      browser,
      { '/': '<input type="text" aria-label="Password">' },
      [step(1, 'Type "hunter2" into the "Password" field')],
      {
        inspect: async (page) => {
          expect(await page.locator('input').inputValue()).toBe('');
        },
      },
    );
    expect(bound[0]).toMatchObject({
      state: 'not_applicable',
      reason: 'data_setup',
      operations: [],
    });
    expect(JSON.stringify(bound)).not.toContain('hunter2');
  });
});

describe('absence checks', () => {
  it('does not accept several hidden matches the strict assertion would reject', async () => {
    const routes = { '/': '<p>home</p>', '/page': '<p hidden>Err</p><p hidden>Err</p>' };
    const bound = await bind(browser, routes, [step(1, 'Open /page', 'There is no "Err"')]);
    expect(bound[0]).toMatchObject({ state: 'unbound', reason: 'ambiguous_match', operations: [] });
  });

  it('accepts one hidden match', async () => {
    const routes = { '/': '<p>home</p>', '/page': '<p hidden>Err</p>' };
    const bound = await bind(browser, routes, [step(1, 'Open /page', 'There is no "Err"')]);
    expect(bound[0]).toMatchObject({ state: 'not_applicable', reason: 'assertion_on_absence' });
  });

  it('probes only the role the step names, not a same-named link', async () => {
    const routes = { '/': '<p>home</p>', '/page': '<a href="/x">Edit</a>' };
    const bound = await bind(browser, routes, [
      step(1, 'Open /page', 'The "Edit" button is not visible'),
    ]);
    expect(bound[0]).toMatchObject({ state: 'not_applicable', reason: 'assertion_on_absence' });
    expect(bound[0]?.operations[1]).toEqual({
      op: 'expectHidden',
      target: { strategy: 'role', value: 'button', name: 'Edit' },
    });
  });

  it('still refuses when an element of the named role is visible', async () => {
    const routes = { '/': '<p>home</p>', '/page': '<button>Edit</button>' };
    const bound = await bind(browser, routes, [
      step(1, 'Open /page', 'The "Edit" button is not visible'),
    ]);
    expect(bound[0]).toMatchObject({ state: 'unbound', reason: 'pre_check_failed' });
  });

  it('emits the #id selector as well as the text when no element kind is named', async () => {
    const routes = { '/': '<p>home</p>', '/page': '<p>fine</p>' };
    const bound = await bind(browser, routes, [step(1, 'Open /page', 'There is no "#error"')]);
    expect(bound[0]?.operations.slice(1)).toEqual([
      { op: 'expectHidden', target: { strategy: 'text', value: '#error' } },
      { op: 'expectHidden', target: { strategy: 'css', value: '#error' } },
    ]);
  });

  it('refuses a named #id that is visible even though no text matches it', async () => {
    const routes = { '/': '<p>home</p>', '/page': '<div id="error">Something broke</div>' };
    const bound = await bind(browser, routes, [step(1, 'Open /page', 'There is no "#error"')]);
    expect(bound[0]).toMatchObject({ state: 'unbound', reason: 'pre_check_failed' });
  });
});
