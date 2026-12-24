import { expect, test } from '@playwright/test';
import { expectNoA11yViolations } from '../a11y/axe-scan';
import { LOCALES, withVariant } from './support';
import {
  card,
  expectNoHorizontalPageScroll,
  incompletePath,
  PROVIDER_NAME,
  TRACKER_PROVIDERS,
  TRACKER_READER,
  TRACKER_WRITER,
  trackersPath,
  variant,
} from './tracker.support';

const LIST = 'listTrackerConnections';

const STATE_CASES: readonly {
  readonly name: string;
  readonly list: string;
  readonly pill: string;
  readonly connect?: (provider: string) => string;
  readonly summary?: (provider: string) => string;
  readonly reauth?: (provider: string) => string;
  readonly work: boolean;
}[] = [
  {
    name: 'not connected',
    list: 'jira-none,linear-none',
    pill: 'Not connected',
    connect: (provider) => `Connect ${provider}`,
    summary: (provider) =>
      `Optional. Import epics, stories and acceptance criteria from ${provider}. Read access only.`,
    work: false,
  },
  {
    name: 'connected',
    list: 'jira-active,linear-active',
    pill: 'Connected',
    summary: () => 'Connected on ',
    work: true,
  },
  {
    name: 'needs reauth',
    list: 'jira-needs-reauth,linear-needs-reauth',
    pill: 'Reconnect needed',
    connect: (provider) => `Reconnect ${provider}`,
    reauth: (provider) =>
      `${provider} has to be authorised again before Evidgate can read from it. Reconnect to import and sync again. Imported requirements stay.`,
    work: true,
  },
  {
    name: 'disconnected',
    list: 'jira-disconnected,linear-disconnected',
    pill: 'Disconnected',
    connect: (provider) => `Connect ${provider} again`,
    summary: () => 'Disconnected. Imported requirements stay in this project.',
    work: false,
  },
];

for (const state of STATE_CASES) {
  for (const provider of TRACKER_PROVIDERS) {
    test(`a ${provider} card in the ${state.name} state shows its status and controls`, async ({
      page,
    }) => {
      const name = PROVIDER_NAME[provider];
      await page.goto(trackersPath('en', [TRACKER_WRITER, variant(LIST, state.list)]));
      const cardLocator = card(page, provider);
      await expect(cardLocator.locator('[data-tracker-state]')).toContainText(state.pill);

      if (state.connect) {
        const connect = cardLocator.locator('[data-tracker-connect]');
        await expect(connect).toHaveText(state.connect(name));
        await expect(connect).toBeVisible();
      } else {
        await expect(cardLocator.locator('[data-tracker-connect]')).toHaveCount(0);
      }

      if (state.summary) {
        await expect(cardLocator.locator('[data-tracker-summary]')).toContainText(
          state.summary(name),
        );
      }
      if (state.reauth) {
        await expect(cardLocator.locator('[data-tracker-reauth]')).toContainText(
          state.reauth(name),
        );
        await expect(cardLocator.locator('[data-open-import]')).toHaveCount(0);
        await expect(cardLocator.locator('[data-sync-line]')).toContainText(
          `Reconnect ${name} first. Then import once to choose what sync keeps up to date.`,
        );
      }
      if (state.work) {
        await expect(cardLocator.locator('app-tracker-work')).toBeVisible();
        await expect(cardLocator.locator('[data-tracker-disconnect]')).toBeVisible();
      } else {
        await expect(cardLocator.locator('app-tracker-work')).toHaveCount(0);
        await expect(cardLocator.locator('[data-tracker-disconnect]')).toHaveCount(0);
      }
      if (state.name === 'connected') {
        await expect(cardLocator.locator('[data-open-import]')).toBeVisible();
      }
      await expectNoA11yViolations(page, `${provider} ${state.name}`);
    });
  }
}

for (const provider of TRACKER_PROVIDERS) {
  test(`a ${provider} consent return of connected succeeds and strips the query`, async ({
    page,
  }) => {
    const name = PROVIDER_NAME[provider];
    await page.goto(
      trackersPath('en', [
        TRACKER_WRITER,
        variant(LIST, 'jira-active,linear-active'),
        `tracker=${provider}`,
        'consent=connected',
      ]),
    );
    const notice = page.locator('app-tracker-consent-notice [data-variant="connected"]');
    await expect(notice).toContainText(`${name} is connected.`);
    await expect(notice).toContainText(
      `Open Import on the ${name} card to choose what to bring in.`,
    );
    await expect.poll(() => new URL(page.url()).searchParams.has('tracker')).toBe(false);
    const search = new URL(page.url()).searchParams;
    expect(search.has('consent')).toBe(false);
    expect(search.get('fixture.variant.listTrackerConnections')).toBe('jira-active,linear-active');
    await expectNoA11yViolations(page, `${provider} connected consent`);
  });
}

for (const provider of TRACKER_PROVIDERS) {
  for (const outcome of ['cancelled', 'failed'] as const) {
    test(`a ${provider} consent return of ${outcome} explains that nothing changed`, async ({
      page,
    }) => {
      const name = PROVIDER_NAME[provider];
      // A read consent is only offered while the connection is not active.
      await page.goto(
        trackersPath('en', [
          TRACKER_WRITER,
          variant(LIST, 'jira-none,linear-none'),
          `tracker=${provider}`,
          `consent=${outcome}`,
        ]),
      );
      const notice = page.locator(`app-tracker-consent-notice [data-variant="${outcome}"]`);
      if (outcome === 'cancelled') {
        await expect(notice).toContainText(`${name} connection cancelled.`);
        await expect(notice).toContainText('Nothing was changed.');
      } else {
        await expect(notice).toContainText(`The ${name} connection was not completed.`);
        await expect(notice).toContainText('Nothing was stored. Try connecting again.');
      }
      const search = new URL(page.url()).searchParams;
      expect(search.has('tracker')).toBe(false);
      expect(search.has('consent')).toBe(false);
      await expectNoA11yViolations(page, `${provider} ${outcome} consent`);
    });
  }
}

for (const provider of TRACKER_PROVIDERS) {
  test(`a forged ${provider} consent shows no connected card`, async ({ page }) => {
    const name = PROVIDER_NAME[provider];
    await page.goto(
      trackersPath('en', [
        TRACKER_WRITER,
        variant(LIST, 'empty'),
        `tracker=${provider}`,
        'consent=connected',
      ]),
    );
    const notice = page.locator('app-tracker-consent-notice [data-variant="unconfirmed"]');
    await expect(notice).toContainText(`We could not confirm the ${name} connection.`);
    await expect(notice).toContainText('Check the card below and try again.');
    const cardLocator = card(page, provider);
    await expect(cardLocator.locator('[data-tracker-state]')).toHaveText('Not connected');
    await expect(cardLocator.locator('app-tracker-work')).toHaveCount(0);
    await expect(cardLocator.locator('[data-open-import]')).toHaveCount(0);
    await expect(page.locator('.status-pill--success')).toHaveCount(0);
    const search = new URL(page.url()).searchParams;
    expect(search.has('tracker')).toBe(false);
    expect(search.has('consent')).toBe(false);
    await expectNoA11yViolations(page, `forged ${provider} consent`);
  });
}

test('a reader sees status only and no action control', async ({ page }) => {
  await page.goto(trackersPath('en', [TRACKER_READER]));
  await expect(page.locator('[data-tracker-read-only]')).toContainText(
    'You can see tracker status. Connecting and importing need permission to change this project.',
  );
  const jira = card(page, 'jira_cloud');
  await expect(jira.locator('[data-tracker-state]')).toContainText('Connected');
  await expect(jira.locator('[data-sync-line]')).toBeVisible();
  for (const selector of [
    '[data-tracker-connect]',
    '[data-tracker-disconnect]',
    '[data-open-import]',
    '[data-sync-now]',
    '[data-preview]',
    '[data-import]',
  ]) {
    await expect(page.locator(selector), selector).toHaveCount(0);
  }
  await expectNoA11yViolations(page, 'reader session');
});

test('loading shows the loading state', async ({ page }) => {
  await page.goto(trackersPath('en', [TRACKER_WRITER, variant(LIST, 'loading')]));
  await expect(page.locator('app-tracker-integrations-page app-loading-pattern')).toBeVisible();
  await expect(page.locator('[data-tracker-card]')).toHaveCount(0);
  await expectNoA11yViolations(page, 'tracker loading');
});

test('an unavailable list offers a retry', async ({ page }) => {
  await page.goto(trackersPath('en', [TRACKER_WRITER, variant(LIST, 'unavailable')]));
  await expect(page.locator('app-tracker-integrations-page app-retry-after')).toBeVisible();
  await expect(page.locator('[data-tracker-card]')).toHaveCount(0);
  await expectNoA11yViolations(page, 'tracker unavailable');
});

test('a forbidden list renders the forbidden pattern', async ({ page }) => {
  await page.goto(trackersPath('en', [TRACKER_WRITER, variant(LIST, 'forbidden')]));
  await expect(page.locator('app-tracker-integrations-page app-forbidden-pattern')).toBeVisible();
  await expect(page.locator('[data-tracker-card]')).toHaveCount(0);
  await expectNoA11yViolations(page, 'tracker forbidden');
});

test('a missing project renders the not-found pattern', async ({ page }) => {
  await page.goto(trackersPath('en', [TRACKER_WRITER, variant(LIST, 'not-found')]));
  await expect(page.locator('app-tracker-integrations-page app-not-found-pattern')).toBeVisible();
  await expect(page.locator('[data-tracker-card]')).toHaveCount(0);
  await expectNoA11yViolations(page, 'tracker not found');
});

test('an expired session goes to sign-in with the expired reason', async ({ page }) => {
  await page.goto(withVariant(trackersPath('en'), variant('listProjects', 'unauthenticated')));
  await expect.poll(() => new URL(page.url()).pathname).toBe('/en/login');
  expect(new URL(page.url()).searchParams.get('reason')).toBe('expired');
  await expect(page.locator('.login-notice')).toContainText('Your session expired');
  await expectNoA11yViolations(page, 'tracker expired session');
});

test('the main page in vi uses the vi units', async ({ page }) => {
  await page.goto(trackersPath('vi', [TRACKER_WRITER]));
  await expect(page.locator('#main-content h1')).toHaveText('Tích hợp');
  const nav = page.locator('app-shell-nav nav a[href$="/trackers"]');
  await expect(nav).toHaveText('Tích hợp');
  const jira = card(page, 'jira_cloud');
  await expect(jira.locator('[data-tracker-state]')).toContainText('Đã kết nối');
  await expect(jira.locator('[data-tracker-summary]')).toHaveText('Đã kết nối vào 01/12/2026.');
  await expect(jira.locator('[data-open-import]')).toContainText('Nhập từ Jira Cloud');
  await expect(jira.locator('[data-sync-line]')).toContainText('Đã đồng bộ');
  const linear = card(page, 'linear');
  await expect(linear.locator('[data-tracker-state]')).toContainText('Chưa kết nối');
  await expect(linear.locator('[data-tracker-connect]')).toContainText('Kết nối Linear');
  await expectNoA11yViolations(page, 'tracker vi main page');
});

for (const locale of LOCALES) {
  test(`the main page has no horizontal page scroll at 390px (${locale})`, async ({ page }) => {
    await page.setViewportSize({ width: 390, height: 844 });
    await page.goto(
      trackersPath(locale, [TRACKER_WRITER, variant(LIST, 'jira-active,linear-needs-reauth')]),
    );
    await expect(card(page, 'jira_cloud').locator('[data-sync-line]')).toBeVisible();
    await expect(card(page, 'linear').locator('[data-tracker-reauth]')).toBeVisible();
    await expectNoHorizontalPageScroll(page, `tracker page 390px ${locale}`);
    await expectNoA11yViolations(page, `tracker narrow ${locale}`);
  });
}

const INCOMPLETE = {
  en: {
    heading: 'The authorisation was not completed',
    text: "Nothing was changed; an existing connection keeps working. The request may have expired or been used already. Sign in if asked, open your project's Integrations page and try again.",
    link: 'Go to Evidgate',
  },
  vi: {
    heading: 'Việc cấp quyền chưa hoàn tất',
    text: 'Không có gì thay đổi; kết nối hiện có vẫn hoạt động. Yêu cầu có thể đã hết hạn hoặc đã được dùng. Đăng nhập nếu được hỏi, mở trang Tích hợp của dự án và thử lại.',
    link: 'Đến Evidgate',
  },
} as const;

for (const locale of LOCALES) {
  test(`the incomplete page stands alone without an API call (${locale})`, async ({ page }) => {
    const apiCalls: string[] = [];
    page.on('request', (request) => {
      if (new URL(request.url()).pathname.startsWith('/v1/')) apiCalls.push(request.url());
    });
    await page.setViewportSize({ width: 390, height: 844 });
    await page.goto(incompletePath(locale));
    await expect(page.locator('app-shell')).toHaveCount(0);
    await expect(page.locator('main#main-content h1')).toHaveText(INCOMPLETE[locale].heading);
    await expect(page.locator('main#main-content')).toContainText(INCOMPLETE[locale].text);
    await expect(page.locator('main#main-content a')).toHaveText(INCOMPLETE[locale].link);
    expect(apiCalls).toEqual([]);
    await expectNoHorizontalPageScroll(page, `incomplete page ${locale}`);
    await expectNoA11yViolations(page, `incomplete page ${locale}`);
  });
}
