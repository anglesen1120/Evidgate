// What the built console must hold on the mail screen: a typed key leaves no trace, and the sign-in
// link default says in both languages that only later organizations get it.
import { expect, test, type ConsoleMessage, type Page } from '@playwright/test';

import { OperatorMock, refuse, type Answer } from './operator-mock';
import {
  consent,
  MAGIC_SWITCH,
  MAIL_KEY,
  openSignIn,
  publishMail,
  SEND_TEST,
} from './sign-in-states';

const MARKER = 'e2e-marker-mail-key-51c9';

/** Everything the browser keeps, shows or has logged. */
async function exposed(page: Page, logged: readonly string[], calls: readonly string[]) {
  const kept = await page.evaluate(() =>
    [
      document.documentElement.outerHTML,
      [...document.querySelectorAll<HTMLInputElement>('input')].map((input) => input.value).join(),
      JSON.stringify({ ...localStorage, ...sessionStorage }),
      window.location.href,
    ].join('\n'),
  );
  return [kept, ...logged, ...calls].join('\n');
}

const OUTCOMES: readonly (readonly [string, Answer | null])[] = [
  ['accepted', null],
  ['stale', refuse(412, 'precondition_failed')],
  [
    'key refused',
    refuse(422, 'settings_check_failed', {
      path: '/secrets/api_key',
      reason: 'invalid_credential',
    }),
  ],
  ['sign-in too old', refuse(403, 'sign_in_required')],
  ['lost', { kind: 'lost' }],
];

for (const [outcome, answer] of OUTCOMES) {
  test(`a typed mail key leaves no trace when the publish is ${outcome}`, async ({ page }) => {
    const logged: string[] = [];
    page.on('console', (message: ConsoleMessage) => logged.push(message.text()));
    const mock = await OperatorMock.install(page);
    await openSignIn(page, 'en');
    if (answer !== null) mock.script('mailPublish', answer);

    await publishMail(page, MARKER);
    await consent(page);

    await expect(page.locator(MAIL_KEY)).toHaveValue('');
    await expect(
      page.locator('ops-banner, [role="dialog"], input[aria-invalid="true"]').first(),
    ).toBeVisible();
    expect(await exposed(page, logged, mock.calls)).not.toContain(MARKER);
  });
}

for (const [locale, text] of [
  [
    'en',
    'Applies only to organizations created after publishing. Existing organizations do not change.',
  ],
  ['vi', 'Chỉ áp dụng cho tổ chức tạo sau khi công bố. Tổ chức đã có không đổi.'],
] as const) {
  test(`the sign-in link default names later organizations only (${locale})`, async ({ page }) => {
    await OperatorMock.install(page);
    await openSignIn(page, locale);

    await expect(page.locator(MAGIC_SWITCH)).toHaveAttribute('aria-checked', 'true');
    await expect(page.getByText(text)).toBeVisible();
  });
}

test('the test result is read no more once the screen is left', async ({ page }) => {
  const mock = await OperatorMock.install(page);
  await openSignIn(page, 'en');
  await page.locator(SEND_TEST).click();
  const reads = () => mock.calls.filter((call) => call.includes('/mail/diagnostics/')).length;
  await mock.elapse(3000);
  await expect.poll(reads).toBe(1);

  await page.locator('a[href$="/settings"]').first().click();
  await expect(page.locator('ops-mail-test')).toHaveCount(0);
  await mock.elapse(60_000);

  expect(reads()).toBe(1);
});
