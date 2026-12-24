// One proof over the seven migrated settings screens
// (members, secrets, policy, quota and retention, usage and credits, audit, security events), in
// real Chromium against the FIXTURES build. The per-screen specs own behaviour; this file owns the
// cross-screen claims, so a screen cannot drop out of one of them unnoticed:
//   tokens and fonts come from the app's own origin, and axe (colour-contrast ENABLED, no
//        accepted exceptions in e2e/a11y-exceptions.json) is clean in light and dark, en and vi;
//   every status pill carries an icon and a text label (asserted as text, never as colour);
//   no sideways document scroll at 1440/900/768/390 in en and vi, no clipped status pill, body
//        text at least 12px; and no token, secret value or e-mail leaks into storage or the console.
// None of these screens ships a longest-string fixture variant; vi at 390px is the longest-copy
// case the corpus has, and the per-screen layout specs pin the long-name rows they own.
import { expect, test, type Page } from '@playwright/test';

import memberships from '../../../../fixtures/web-api/memberships-list/input.json';
import { expectNoA11yViolations } from '../a11y/axe-scan';
import {
  expectNoPlaintext,
  reveal,
  rotateButton,
  SECRET,
  visit as visitSecrets,
} from './settings-secrets.helpers';
import { POLICY_WRITE, visit as visitPolicy } from './settings-policy.support';
import {
  LOCALES,
  membersPath,
  ORG_ACME,
  seedStoredTheme,
  SETTINGS_ADMIN_GRANTS,
  SETTINGS_AUDIT_ONLY_GRANTS,
  settingsTabPath,
  THEMES,
  USAGE_READ_GRANTS,
  localePath,
  withVariants,
  type ShellLocale,
} from './support';

/** The four widths the fit claim names; 390 is the phone case, 768 the first tablet width. */
const WIDTHS = [1440, 900, 768, 390] as const;
/** Tall enough that sticky chrome never overlaps the controls axe measures (target size). */
const TALL = { width: 1440, height: 2400 } as const;

const RETENTION_WRITE_GRANTS = SETTINGS_ADMIN_GRANTS.replace(
  'settings-admin',
  'settings-retention-write',
);

interface Screen {
  readonly id: string;
  /** Opens the screen in its data-bearing state and waits for its own ready hook. */
  readonly open: (page: Page, locale: ShellLocale) => Promise<void>;
  /** Whether the ready screen is expected to show at least one status pill. */
  readonly pills: boolean;
}

async function awaitPhase(page: Page, host: string, attribute: string): Promise<void> {
  await expect(page.locator(host)).toHaveAttribute(attribute, 'ready');
  await expect(page.locator('#main-content h1').first()).toBeVisible();
  await page.evaluate(() => document.fonts.ready);
}

const SCREENS: readonly Screen[] = [
  {
    id: 'members',
    pills: true,
    async open(page, locale) {
      await page.goto(withVariants(membersPath(locale), [SETTINGS_ADMIN_GRANTS]));
      await awaitPhase(page, 'app-members-page', 'data-members-phase');
    },
  },
  {
    id: 'secrets',
    pills: true,
    async open(page, locale) {
      await visitSecrets(page, locale);
      await page.evaluate(() => document.fonts.ready);
    },
  },
  {
    id: 'policy',
    pills: true,
    async open(page, locale) {
      await visitPolicy(page, locale, [POLICY_WRITE]);
      await page.evaluate(() => document.fonts.ready);
    },
  },
  {
    id: 'quota-retention',
    pills: true,
    async open(page, locale) {
      await page.goto(
        withVariants(settingsTabPath(locale, 'quota-retention'), [
          RETENTION_WRITE_GRANTS,
          '?fixture.variant.getUsageSummary=warn',
        ]),
      );
      await awaitPhase(page, 'app-quota-panel', 'data-quota-state');
      await expect(page.locator('app-retention-form')).toBeVisible();
    },
  },
  {
    id: 'usage-credits',
    pills: false,
    async open(page, locale) {
      await page.goto(
        withVariants(localePath(locale, `/orgs/${ORG_ACME}/usage`), [
          USAGE_READ_GRANTS,
          '?fixture.variant.getAiCredit=ok',
        ]),
      );
      await awaitPhase(page, 'app-usage-credits-page', 'data-usage-phase');
    },
  },
  {
    id: 'audit',
    pills: true,
    async open(page, locale) {
      await page.goto(
        withVariants(settingsTabPath(locale, 'audit'), [
          SETTINGS_AUDIT_ONLY_GRANTS,
          '?fixture.variant.listAudit=support',
        ]),
      );
      await awaitPhase(page, 'app-audit-page', 'data-audit-phase');
    },
  },
  {
    id: 'security-events',
    pills: true,
    async open(page, locale) {
      await page.goto(
        withVariants(localePath(locale, `/dev/settings-security-events/orgs/${ORG_ACME}`), [
          SETTINGS_ADMIN_GRANTS,
        ]),
      );
      await awaitPhase(page, 'app-security-events-page', 'data-security-phase');
    },
  },
];

/** `scrollWidth - innerWidth` of the document: 0 or less means no sideways scroll. */
async function documentOverflow(page: Page): Promise<number> {
  return page.evaluate(
    () => Math.max(document.documentElement.scrollWidth, document.body.scrollWidth) - innerWidth,
  );
}

/**
 * Every status pill must sit whole inside the cell or box that holds it and inside any ancestor
 * that clips (`hidden`/`clip`), and its badge and label must not overflow themselves.
 */
async function clippedPills(page: Page): Promise<string[]> {
  return page.evaluate(() => {
    const clipped: string[] = [];
    const slack = 1;
    for (const badge of document.querySelectorAll<HTMLElement>('app-status-pill .status-pill')) {
      const label = badge.querySelector<HTMLElement>('.status-pill__label');
      const rect = badge.getBoundingClientRect();
      if (rect.width === 0 || rect.height === 0) continue;
      const text = (label?.textContent ?? '').trim();
      const reasons: string[] = [];
      if (badge.scrollWidth > badge.clientWidth + slack) reasons.push('badge overflows itself');
      if (label && label.scrollWidth > label.clientWidth + slack) {
        reasons.push('label overflows itself');
      }
      const cell = badge.closest('td, th, dd, li');
      if (cell) {
        const box = cell.getBoundingClientRect();
        if (rect.left < box.left - slack || rect.right > box.right + slack) {
          reasons.push('outside its cell');
        }
      }
      for (let node = badge.parentElement; node; node = node.parentElement) {
        const style = getComputedStyle(node);
        if (style.overflowX !== 'hidden' && style.overflowX !== 'clip') continue;
        const box = node.getBoundingClientRect();
        if (rect.left < box.left - slack || rect.right > box.right + slack) {
          reasons.push(`clipped by <${node.localName}>`);
        }
      }
      if (reasons.length > 0) clipped.push(`"${text}": ${reasons.join(', ')}`);
    }
    return clipped;
  });
}

/** Text nodes inside `<main>` whose rendered font is under 12px (body-text floor). */
async function smallText(page: Page): Promise<string[]> {
  return page.evaluate(() => {
    const small = new Set<string>();
    const main = document.querySelector('#main-content') ?? document.body;
    const walker = document.createTreeWalker(main, NodeFilter.SHOW_TEXT);
    for (let node = walker.nextNode(); node; node = walker.nextNode()) {
      const text = (node.textContent ?? '').trim();
      const parent = node.parentElement;
      if (!text || !parent) continue;
      const rect = parent.getBoundingClientRect();
      if (rect.width === 0 || rect.height === 0) continue;
      const size = Number.parseFloat(getComputedStyle(parent).fontSize);
      if (size < 12) small.add(`${size}px <${parent.localName}> "${text.slice(0, 40)}"`);
    }
    return [...small];
  });
}

const TOKEN_SHAPES = [
  /(?:egt|evgi)_[A-Za-z0-9_]{6,}/u,
  /eyJ[A-Za-z0-9_-]{10,}\./u,
  /Bearer\s+\S{8,}/iu,
  /[\w.+-]+@[\w-]+\.[\w.-]+/u,
];

/** Everything the page persisted in the browser: both Web Storage areas, keys and values. */
async function storageDump(page: Page): Promise<string> {
  return page.evaluate(() =>
    JSON.stringify([Object.entries(localStorage), Object.entries(sessionStorage)]),
  );
}

function expectNoSecretShapes(sink: string, text: string): void {
  expect(text, `${sink} must not hold a token, secret value or e-mail address`).not.toMatch(
    new RegExp(TOKEN_SHAPES.map((shape) => shape.source).join('|'), 'iu'),
  );
}

/** Console and uncaught-error text, collected from before the first request. */
function captureConsole(page: Page): string[] {
  const lines: string[] = [];
  page.on('console', (message) => lines.push(`${message.type()}: ${message.text()}`));
  page.on('pageerror', (error) => lines.push(`pageerror: ${error.message}`));
  return lines;
}

for (const screen of SCREENS) {
  test.describe(`settings fit: ${screen.id}`, () => {
    for (const locale of LOCALES) {
      // The tokens and the Inter / JetBrains Mono faces are the app's own assets.
      test(`loads every asset from the app origin (${locale})`, async ({ page }) => {
        const foreign: string[] = [];
        const origin = new URL(test.info().project.use.baseURL ?? 'http://127.0.0.1').origin;
        page.on('request', (request) => {
          const url = new URL(request.url());
          if (url.protocol === 'data:' || url.protocol === 'blob:') return;
          if (url.origin !== origin) foreign.push(request.url());
        });
        await page.setViewportSize(TALL);
        await screen.open(page, locale);
        const faces = await page.evaluate(async () => {
          await document.fonts.ready;
          return [...document.fonts].filter((face) => face.status === 'loaded').length;
        });
        expect(faces, 'at least one bundled font face is in use').toBeGreaterThan(0);
        expect(foreign, `${screen.id} ${locale} requests outside the app origin`).toEqual([]);
      });

      // Contrast: axe's colour-contrast rule runs (and must produce an outcome) in both token sets.
      for (const theme of THEMES) {
        test(`axe incl. colour-contrast is clean (${locale}, ${theme})`, async ({ page }) => {
          await seedStoredTheme(page, theme);
          await page.setViewportSize(TALL);
          await screen.open(page, locale);
          await expect(page.locator('html')).toHaveAttribute('lang', locale);
          if (theme === 'dark')
            await expect(page.locator('html')).toHaveAttribute('data-theme', 'dark');
          await expectNoA11yViolations(page, `${screen.id} ${locale} ${theme}`);
        });
      }

      // A status is an icon plus words; the words are asserted, the colour never is.
      test(`every status pill has an icon and a text label (${locale})`, async ({ page }) => {
        await page.setViewportSize(TALL);
        await screen.open(page, locale);
        const pills = page.locator('app-status-pill:visible');
        if (screen.pills) await expect(pills.first()).toBeVisible();
        const facts = await pills.evaluateAll((hosts) =>
          hosts.map((host) => {
            const label = host.querySelector('.status-pill__label');
            return {
              text: (label?.textContent ?? '').trim(),
              icon: host.querySelector('.status-pill hlm-icon') !== null,
              hidden: host.closest('[aria-hidden="true"]') !== null,
            };
          }),
        );
        if (screen.pills)
          expect(facts.length, `${screen.id} shows status pills`).toBeGreaterThan(0);
        for (const fact of facts) {
          expect(fact.text, `${screen.id} pill without a text label`).not.toBe('');
          expect(fact.icon, `${screen.id} pill "${fact.text}" has no icon`).toBe(true);
          expect(fact.hidden, `${screen.id} pill "${fact.text}" is hidden from AT`).toBe(false);
        }
      });

      // Fits at every named width without a sideways document scroll; pills whole; text >= 12px.
      test(`fits 1440/900/768/390 without sideways scroll or clipped pills (${locale})`, async ({
        page,
      }) => {
        for (const width of WIDTHS) {
          await page.setViewportSize({ width, height: width < 768 ? 844 : 1000 });
          await screen.open(page, locale);
          const context = `${screen.id} ${locale} ${width}px`;
          expect(
            await documentOverflow(page),
            `${context}: sideways document scroll`,
          ).toBeLessThanOrEqual(0);
          expect(await clippedPills(page), `${context}: clipped status pills`).toEqual([]);
          expect(await smallText(page), `${context}: text under 12px`).toEqual([]);
        }
      });

      // Storage and console of every screen.
      test(`leaves no token, secret or e-mail in storage or the console (${locale})`, async ({
        page,
      }) => {
        const lines = captureConsole(page);
        await seedStoredTheme(page, 'dark');
        await screen.open(page, locale);
        // A theme choice is the one thing the shell stores; anything token-shaped would be new.
        expectNoSecretShapes('Web Storage', await storageDump(page));
        expectNoSecretShapes('console', lines.join('\n'));
      });
    }
  });
}

// Members: the e-mail addresses in the DOM are the ones the fixture roster holds, no others.
for (const locale of LOCALES) {
  test(`members shows only the roster's own e-mail addresses (${locale})`, async ({ page }) => {
    const roster = new Set(
      memberships.body.items.flatMap((item) =>
        item.invited_email ? [item.invited_email.toLowerCase()] : [],
      ),
    );
    await page.setViewportSize(TALL);
    await SCREENS[0]!.open(page, locale);
    const shown = await page.evaluate(
      () => document.body.innerText.match(/[\w.+-]+@[\w-]+\.[\w.-]+/gu) ?? [],
    );
    for (const address of shown) expect(roster.has(address.toLowerCase())).toBe(true);
  });
}

// Secrets: metadata only. The one-time value lives in exactly one revealed control and in no
// text node, attribute, storage area, address or console line, before, during and after.
for (const locale of LOCALES) {
  test(`secrets keeps the secret value out of the DOM text, storage and console (${locale})`, async ({
    page,
  }) => {
    const lines = captureConsole(page);
    await visitSecrets(page, locale);
    await expectNoPlaintext(page);

    const dialog = await reveal(page);
    // During the reveal the value is in the one input and nowhere a text search can reach.
    expect(
      await page.evaluate(
        (value) => ({
          text: document.body.innerText.includes(value),
          html: document.documentElement.outerHTML.includes(value),
          storage: JSON.stringify([
            Object.entries(localStorage),
            Object.entries(sessionStorage),
          ]).includes(value),
        }),
        SECRET,
      ),
    ).toEqual({ text: false, html: false, storage: false });
    await dialog.getByTestId('reveal-dismiss').click();
    await expect(dialog).not.toBeVisible();
    await expect(rotateButton(page)).toBeVisible();
    await expectNoPlaintext(page);

    const consoleText = lines.join('\n');
    expect(consoleText, 'console must not carry the secret value').not.toContain(SECRET);
    expectNoSecretShapes('console', consoleText);
  });
}
