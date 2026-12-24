import { describe, expect, it } from 'vitest';

import {
  FAILED_LOCATOR_NAME_MAX,
  FAILED_LOCATOR_VALUE_MAX,
  failedLocator,
  type FailedLocatorError,
} from './failedLocator.js';

const USERINFO = ['user', 'secret'].join(':');
const bareTimeout = { message: 'Test timeout of 3000ms exceeded.' };

function message(body: string): FailedLocatorError {
  return { message: body };
}

function withCallLog(firstLine: string, ...lines: string[]): string {
  return `${firstLine}\nCall log:\n${lines.map((line) => `  - ${line}`).join('\n')}`;
}

describe('failedLocator', () => {
  it('reads the bare test-timeout error from the next error, with call log', () => {
    const next = message(
      withCallLog(
        'Error: locator.click: Test timeout of 3000ms exceeded.',
        "waiting for getByRole('button', { name: 'Missing' })",
      ),
    );
    expect(failedLocator([bareTimeout, next])).toEqual({
      strategy: 'role',
      value: 'button',
      name: 'Missing',
      action: 'click',
      match: 'none',
    });
  });

  it('uses the first error when it is not the bare timeout line', () => {
    const first = message(
      withCallLog(
        "Error: locator.click: Error: strict mode violation: getByRole('button', { name: 'Save' }) resolved to 2 elements:",
        "waiting for getByRole('button', { name: 'Save' })",
      ),
    );
    const second = message(
      withCallLog(
        'Error: locator.fill: Timeout 500ms exceeded.',
        "waiting for getByLabel('Other')",
      ),
    );
    expect(failedLocator([first, second])).toEqual({
      strategy: 'role',
      value: 'button',
      name: 'Save',
      action: 'click',
      match: 'many',
    });
  });

  it('does not fall through when the first error only resembles a bare timeout', () => {
    const other = message(
      withCallLog(
        'Error: locator.click: Timeout 300ms exceeded.',
        "waiting for getByRole('button')",
      ),
    );
    expect(
      failedLocator([message('Test timeout of 3000ms exceeded. extra'), other]),
    ).toBeUndefined();
    expect(failedLocator([bareTimeout])).toBeUndefined();
  });

  it('parses role, label, testid, text, css, xpath and other forms', () => {
    const cases: Array<[string, unknown]> = [
      [
        "waiting for getByRole('button', { name: 'Save' })",
        { strategy: 'role', value: 'button', name: 'Save', action: 'click', match: 'none' },
      ],
      [
        "waiting for getByRole('button', { name: 'Save', exact: true })",
        { strategy: 'role', value: 'button', name: 'Save', action: 'click', match: 'none' },
      ],
      [
        "waiting for getByRole('button')",
        { strategy: 'role', value: 'button', action: 'click', match: 'none' },
      ],
      [
        "waiting for getByLabel('Name')",
        { strategy: 'label', value: 'Name', action: 'click', match: 'none' },
      ],
      [
        "waiting for getByTestId('title')",
        { strategy: 'testid', value: 'title', action: 'click', match: 'none' },
      ],
      [
        "waiting for getByText('hello')",
        { strategy: 'text', value: 'hello', action: 'click', match: 'none' },
      ],
      [
        "waiting for locator('button.primary')",
        { strategy: 'css', value: 'button.primary', action: 'click', match: 'none' },
      ],
      [
        "waiting for locator('css=button.primary')",
        { strategy: 'css', value: 'css=button.primary', action: 'click', match: 'none' },
      ],
      [
        'waiting for locator(\'//button[@id="x"]\')',
        { strategy: 'xpath', value: '//button[@id="x"]', action: 'click', match: 'none' },
      ],
      [
        "waiting for locator('xpath=//a')",
        { strategy: 'xpath', value: 'xpath=//a', action: 'click', match: 'none' },
      ],
      [
        "waiting for locator('..')",
        { strategy: 'xpath', value: '..', action: 'click', match: 'none' },
      ],
      [
        "waiting for getByPlaceholder('Search')",
        {
          strategy: 'other',
          value: "getByPlaceholder('Search')",
          action: 'click',
          match: 'none',
        },
      ],
    ];
    for (const [waiting, expected] of cases) {
      const error = message(withCallLog('Error: locator.click: Timeout 300ms exceeded.', waiting));
      expect(failedLocator([error]), waiting).toEqual(expected);
    }
  });

  it('keeps a chain, regex or unsupported option whole as strategy other', () => {
    const expressions = [
      "getByRole('button', { name: 'Save' }).first()",
      'getByText(/save/i)',
      "getByRole('button', { name: 'Save', pressed: true })",
      "locator('div').locator('span')",
      "frameLocator('iframe').getByRole('button')",
      "getByRole('button', { name: 'Save' }).nth(1)",
    ];
    for (const expression of expressions) {
      const error = message(
        withCallLog('Error: locator.click: Timeout 300ms exceeded.', `waiting for ${expression}`),
      );
      expect(failedLocator([error]), expression).toEqual({
        strategy: 'other',
        value: expression,
        action: 'click',
        match: 'none',
      });
    }
  });

  it('falls back to other when a recognized form carries an invalid role or options', () => {
    for (const expression of [
      "getByRole('Button')",
      "getByRole('button', { name: 42 })",
      "getByRole('button', 'extra')",
      "getByLabel('Name', { exact: true })",
    ]) {
      const error = message(
        withCallLog('Error: locator.click: Timeout 300ms exceeded.', `waiting for ${expression}`),
      );
      expect(failedLocator([error]), expression).toEqual({
        strategy: 'other',
        value: expression,
        action: 'click',
        match: 'none',
      });
    }
  });

  it('decodes JS string escapes and keeps the decoded value', () => {
    const error = message(
      withCallLog(
        'Error: locator.click: Timeout 300ms exceeded.',
        String.raw`waiting for getByText('it\'s \\ fine \u0041')`,
      ),
    );
    expect(failedLocator([error])).toEqual({
      strategy: 'text',
      value: "it's \\ fine A",
      action: 'click',
      match: 'none',
    });
  });

  it('derives action and match from matcher failures', () => {
    const error = message(
      [
        'Error: expect(locator).toHaveText(expected) failed',
        '',
        'Expected: "expected-text"',
        'Received: "received-text"',
        '',
        'Call log:',
        '  - Expect "toHaveText" getByTestId("title") with timeout 500ms',
        "  - waiting for getByTestId('title')",
        '    7 × locator resolved to <h1 data-testid="title">received-text</h1>',
        '      - unexpected value "received-text"',
      ].join('\n'),
    );
    expect(failedLocator([error])).toEqual({
      strategy: 'testid',
      value: 'title',
      action: 'toHaveText',
      match: 'one',
    });

    const hidden = message(
      [
        'Error: expect(locator).not.toBeVisible() failed',
        '',
        "Locator: getByRole('button', { name: 'Shown' })",
        '',
        'Call log:',
        '  - Expect "not toBeVisible" with timeout 500ms',
        "  - waiting for getByRole('button', { name: 'Shown' })",
        '    6 × locator resolved to <button>Shown</button>',
      ].join('\n'),
    );
    expect(failedLocator([hidden])).toEqual({
      strategy: 'role',
      value: 'button',
      name: 'Shown',
      action: 'toBeVisible',
      match: 'one',
    });
  });

  it('uses explicit element(s) not found as match none', () => {
    const error = message(
      [
        'Error: expect(locator).toBeVisible() failed',
        '',
        "Locator: getByTestId('nope')",
        'Expected: visible',
        'Timeout: 500ms',
        'Error: element(s) not found',
        '',
        'Call log:',
        '  - Expect "toBeVisible" with timeout 500ms',
        "  - waiting for getByTestId('nope')",
      ].join('\n'),
    );
    expect(failedLocator([error])).toEqual({
      strategy: 'testid',
      value: 'nope',
      action: 'toBeVisible',
      match: 'none',
    });
  });

  it('omits the member when waiting lines name differing locators or none', () => {
    const differing = message(
      [
        'Error: locator.click: Timeout 300ms exceeded.',
        'Call log:',
        "  - waiting for getByRole('button', { name: 'A' })",
        "  - waiting for getByRole('button', { name: 'B' })",
      ].join('\n'),
    );
    expect(failedLocator([differing])).toBeUndefined();

    const repeated = message(
      [
        'Error: locator.click: Timeout 300ms exceeded.',
        'Call log:',
        "  - waiting for getByRole('button', { name: 'A' })",
        "  - waiting for getByRole('button', { name: 'A' })",
        '  - waiting for element to be visible, enabled and stable',
        '  - element is not visible',
      ].join('\n'),
    );
    expect(failedLocator([repeated])).toMatchObject({ strategy: 'role', name: 'A' });

    expect(
      failedLocator([message('Error: locator.click: Timeout 300ms exceeded.')]),
    ).toBeUndefined();
    expect(
      failedLocator([
        message(
          'Error: locator.click: Timeout 300ms exceeded.\nCall log:\n  - waiting for element to be visible',
        ),
      ]),
    ).toBeUndefined();
    expect(failedLocator([])).toBeUndefined();
    expect(failedLocator(undefined)).toBeUndefined();
  });

  it('caps value and name without truncating: over cap or empty omits the member', () => {
    const exactValue = 'v'.repeat(FAILED_LOCATOR_VALUE_MAX);
    const exactName = 'n'.repeat(FAILED_LOCATOR_NAME_MAX);
    const ok = message(
      withCallLog(
        'Error: locator.click: Timeout 300ms exceeded.',
        `waiting for getByRole('button', { name: '${exactName}' })`,
      ),
    );
    expect(failedLocator([ok])?.name).toBe(exactName);

    const valueAtMax = message(
      withCallLog(
        'Error: locator.click: Timeout 300ms exceeded.',
        `waiting for getByText('${exactValue}')`,
      ),
    );
    expect(failedLocator([valueAtMax])?.value).toBe(exactValue);

    for (const waiting of [
      `waiting for getByText('${'v'.repeat(FAILED_LOCATOR_VALUE_MAX + 1)}')`,
      `waiting for getByRole('button', { name: '${'n'.repeat(FAILED_LOCATOR_NAME_MAX + 1)}' })`,
      "waiting for getByLabel('')",
    ]) {
      const error = message(withCallLog('Error: locator.click: Timeout 300ms exceeded.', waiting));
      expect(failedLocator([error]), waiting).toBeUndefined();
    }
  });

  it('redacts URL credentials and query strings in value and name', () => {
    const error = message(
      withCallLog(
        'Error: locator.click: Timeout 300ms exceeded.',
        `waiting for getByRole('button', { name: 'Login https://${USERINFO}@host/path?token=abc' })`,
      ),
    );
    const locator = failedLocator([error]);
    expect(locator?.name).toBe('Login https://[redacted]@host/path?[redacted]');
    expect(locator?.name).not.toContain('secret');
    expect(locator?.name).not.toContain('token=abc');

    const url = message(
      withCallLog(
        'Error: locator.click: Timeout 300ms exceeded.',
        `waiting for locator('https://${USERINFO}@host/x?token=abc')`,
      ),
    );
    const css = failedLocator([url]);
    expect(css?.value).toBe('https://[redacted]@host/x?[redacted]');
    expect(css?.value).not.toContain('secret');
  });

  it('strips ANSI escapes from the message and the parsed value', () => {
    const error = message(
      [
        '\u001b[31mError: locator.click: Timeout 300ms exceeded.\u001b[39m',
        'Call log:',
        "  - waiting for getByRole('button', { name: '\u001b[1mSave\u001b[22m' })",
      ].join('\n'),
    );
    expect(failedLocator([error])).toEqual({
      strategy: 'role',
      value: 'button',
      name: 'Save',
      action: 'click',
      match: 'none',
    });
  });

  it('omits the member for control characters, RTL/bidi marks and lone surrogates', () => {
    const hostile: string[] = [
      "getByText('a\\u0000b')",
      "getByText('a\\u0007b')",
      "getByText('a\\u001bb')",
      "getByText('a\\u0085b')",
      "getByText('a\\u202Eb')",
      "getByText('a\\u2066b')",
      "getByText('a\\u061Cb')",
      "getByText('a\\uD800b')",
      "getByRole('button', { name: 'a\\u0000b' })",
      "getByRole('button', { name: 'a\\u202Eb' })",
      "getByRole('button', { name: 'a\\uD800b' })",
      "getByText('line\\nbreak')",
    ];
    for (const expression of hostile) {
      const error = message(
        withCallLog('Error: locator.click: Timeout 300ms exceeded.', `waiting for ${expression}`),
      );
      expect(failedLocator([error]), expression).toBeUndefined();
    }

    const rawRtl = message(
      withCallLog(
        'Error: locator.click: Timeout 300ms exceeded.',
        `waiting for getByText('abc\u202Edef')`,
      ),
    );
    expect(failedLocator([rawRtl])).toBeUndefined();
  });

  it('ignores user DOM text that imitates the strict-mode wording outside error lines', () => {
    const error = message(
      [
        'Error: locator.click: Timeout 300ms exceeded.',
        '',
        'Call log:',
        "  - waiting for getByRole('button')",
        '',
        '    1) <p>resolved to 2 elements</p>',
      ].join('\n'),
    );
    const locator = failedLocator([error]);
    expect(locator?.match).toBe('none');
    expect(locator?.value).toBe('button');
  });

  it('leaves the match out when a list matcher resolves several elements', () => {
    const error = message(
      withCallLog(
        'Error: expect(locator).toHaveText(expected) failed',
        "waiting for getByRole('listitem')",
        'locator resolved to 3 elements',
      ),
    );
    const locator = failedLocator([error]);
    expect(locator).toEqual({ strategy: 'role', value: 'listitem', action: 'toHaveText' });
  });

  it('leaves the match out for a list matcher behind a custom expect message', () => {
    const error = message(
      [
        'Error: cart items',
        '',
        'expect(locator).toHaveText(expected) failed',
        'Call log:',
        "  - waiting for getByRole('listitem')",
        '  - locator resolved to 3 elements',
      ].join('\n'),
    );
    expect(failedLocator([error])).toEqual({ strategy: 'role', value: 'listitem' });
  });

  it('keeps many for a strict mode violation of a single-value matcher', () => {
    const error = message(
      [
        'Error: expect(locator).toHaveText(expected) failed',
        '',
        "Error: strict mode violation: getByRole('listitem') resolved to 2 elements:",
        'Call log:',
        "  - waiting for getByRole('listitem')",
      ].join('\n'),
    );
    expect(failedLocator([error])?.match).toBe('many');
  });

  it.each(['visible', 'hidden', 'detached'])(
    'drops the awaited %s state from a waitFor expression',
    (state) => {
      const error = message(
        withCallLog(
          'TimeoutError: locator.waitFor: Timeout 300ms exceeded.',
          `waiting for getByRole('button', { name: 'Save' }) to be ${state}`,
        ),
      );
      expect(failedLocator([error])).toMatchObject({
        strategy: 'role',
        value: 'button',
        name: 'Save',
        action: 'waitFor',
      });
    },
  );

  it.each(['\u2028', '\u2029', '\u0085'])(
    'omits a locator holding the line separator %j instead of cutting it',
    (separator) => {
      const error = message(
        withCallLog(
          'Error: locator.click: Timeout 300ms exceeded.',
          `waiting for getByText('before${separator}after')`,
        ),
      );
      expect(failedLocator([error])).toBeUndefined();
    },
  );

  it('refuses a very long dotted value without matching it for URLs', () => {
    const error = message(
      withCallLog(
        'Error: locator.click: Timeout 300ms exceeded.',
        `waiting for getByText('${'a.'.repeat(30_000)}')`,
      ),
    );
    const started = performance.now();
    expect(failedLocator([error])).toBeUndefined();
    // The unguarded match takes around a second; the guarded path about a millisecond.
    expect(performance.now() - started).toBeLessThan(250);
  });
});
