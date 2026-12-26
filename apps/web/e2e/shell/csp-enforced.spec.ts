// The shell suite bypasses CSP for axe, so this file turns enforcement back on and walks every
// route of the app's own table: product, review-only and pattern routes, in both locale bundles.
// Each document and each lazily loaded surface must raise no `securitypolicyviolation` event and no
// CSP console error. `e2e/csp.spec.ts` asserts the policy text on the production build; this
// asserts that the app itself can run inside it.
import { expect, test, type Page } from '@playwright/test';

import { openConnectStep } from './onboarding-connection-support';
import { seedQuery } from './onboarding-support';
import { fillParams, type Surface } from './route-surfaces';
import { dataVariants, IDS, READY, SURFACES, WALK, WIZARD } from './route-walk';
import { LOCALES, SETTINGS_NO_TAB_GRANTS, localePath, overviewPath, withVariants } from './support';

test.use({ bypassCSP: false });

interface ViolationRecord {
  readonly directive: string;
  readonly blockedURI: string;
  readonly sample: string;
}

interface ProbeWindow extends Window {
  __violations?: ViolationRecord[];
}

/** Only the console messages a policy refusal produces. */
const CSP_CONSOLE = /content security policy|trusted ?types|trustedhtml|trustedscript/i;

/** The components that replace their own history entry, so the address is not the one requested. */
const REPLACES_HISTORY: Readonly<Record<string, true>> = { CallbackPage: true };

/** Records violations from the first byte of the document, plus the console errors they emit. */
async function installProbe(page: Page): Promise<string[]> {
  const consoleErrors: string[] = [];
  page.on('console', (message) => {
    if (message.type() === 'error' && CSP_CONSOLE.test(message.text())) {
      consoleErrors.push(message.text());
    }
  });
  await page.addInitScript(() => {
    const probe = window as ProbeWindow;
    probe.__violations = [];
    document.addEventListener(
      'securitypolicyviolation',
      (event) => {
        probe.__violations?.push({
          directive: event.effectiveDirective,
          blockedURI: event.blockedURI,
          sample: event.sample,
        });
      },
      true,
    );
  });
  return consoleErrors;
}

async function violations(page: Page): Promise<ViolationRecord[]> {
  return page.evaluate(() => (window as ProbeWindow).__violations ?? []);
}

/** Lets the settled surface paint and queue its events before the probe is read. */
async function assertClean(page: Page, errors: readonly string[], path: string): Promise<void> {
  await page.evaluate(async () => {
    await new Promise((done) => requestAnimationFrame(done));
    await new Promise((done) => requestAnimationFrame(done));
    await new Promise((done) => setTimeout(done, 0));
  });
  expect(await violations(page), `CSP events on ${path}`).toEqual([]);
  expect(errors, `CSP console errors on ${path}`).toEqual([]);
}

/** The project address of the wizard, the one a resumed step can hang off. */
function resumedWizard(): Surface {
  const surface = SURFACES.find(
    ({ component, path }) =>
      component === 'OnboardingShellComponent' && path.endsWith(':projectId'),
  );
  if (surface === undefined) throw new Error('The route table no longer mounts the wizard');
  return surface;
}

/** The resumed wizard states on top of the two addresses the walk itself visits. */
const RESUMED_SEEDS = [
  'onboarding-token',
  'onboarding-run-complete',
  'onboarding-evidence',
] as const;

test('the walk covers the route table and names every surface', () => {
  expect(SURFACES.length).toBeGreaterThanOrEqual(20);
  expect(new Set(SURFACES.map(({ path }) => path)).size).toBe(SURFACES.length);
  for (const surface of SURFACES) {
    expect(READY[surface.component], `${surface.path} renders ${surface.component}`).toBeDefined();
    expect(fillParams(surface.path, IDS), `${surface.path} has no corpus id`).not.toMatch(/:/);
  }
  // The Settings index is a surface of its own when the session holds no tab, and it is the one
  // surface whose session cannot be derived from its guards.
  const noTabs = WALK.filter(({ surface }) => surface.component === 'SettingsNoTabsPage');
  expect(noTabs.map(({ grant }) => grant.query)).toEqual([SETTINGS_NO_TAB_GRANTS]);
});

for (const locale of LOCALES) {
  for (const { surface, grant } of WALK) {
    test(`the policy allows ${surface.path} (${locale})`, async ({ page }) => {
      const errors = await installProbe(page);
      const path = withVariants(localePath(locale, fillParams(surface.path, IDS)), [
        // The wizard seed carries its own grant toggle, so a second one would be ambiguous.
        ...(surface.component === 'OnboardingShellComponent' ? [] : [grant.query]),
        ...dataVariants(surface),
      ]);
      const response = await page.goto(path);
      expect(
        response?.headers()['content-security-policy'] ?? '',
        `the document of ${path} carries the policy`,
      ).toContain("require-trusted-types-for 'script'");

      const ready = READY[surface.component];
      if (ready === undefined) throw new Error(`No readiness contract for ${surface.component}`);
      await expect(page.locator(ready), path).toBeVisible();
      if (REPLACES_HISTORY[surface.component] !== true) {
        expect(new URL(page.url()).pathname, `${path} stayed on its own address`).toBe(
          localePath(locale, fillParams(surface.path, IDS)),
        );
      }
      await assertClean(page, errors, path);
    });
  }

  // The wizard is one component with five server-derived steps, so the resumed states need a seed.
  for (const seed of RESUMED_SEEDS) {
    test(`the policy allows the resumed wizard ${seed} (${locale})`, async ({ page }) => {
      const errors = await installProbe(page);
      const path = withVariants(localePath(locale, fillParams(resumedWizard().path, IDS)), [
        seedQuery(seed),
      ]);
      await page.goto(path);
      await expect(page.locator(WIZARD), path).toBeVisible();
      // The token seed resumes on the first run; its credential page is one Back away.
      if (seed === 'onboarding-token') await openConnectStep(page);
      await assertClean(page, errors, path);
    });
  }

  test(`a sidebar navigation stays inside the policy (${locale})`, async ({ page }) => {
    const errors = await installProbe(page);
    await page.goto(overviewPath(locale));
    await expect(page.locator('#main-content h1')).toBeVisible();
    // A client-side navigation loads another lazy chunk in the document already running, which no
    // fresh page load reproduces.
    const target = page.locator('app-shell-nav nav a:not([aria-current="page"])').first();
    const href = await target.getAttribute('href');
    expect(href).not.toBeNull();
    await target.click();
    await expect.poll(() => new URL(page.url()).pathname).toBe(href);
    await expect(page.locator('#main-content h1')).toBeVisible();
    await assertClean(page, errors, `the sidebar navigation of ${locale}`);
  });

  test(`the probe observes an enforced refusal (${locale})`, async ({ page }) => {
    const errors = await installProbe(page);
    await page.goto(overviewPath(locale));
    await expect(page.locator('#main-content h1')).toBeVisible();
    await assertClean(page, errors, 'the positive control');
    // Negative control: the policy is enforced, not merely sent. A raw string written into a
    // script sink must be refused by Trusted Types and reach the probe; with `bypassCSP` on the
    // write would succeed silently and this step would fail.
    const refused = await page.evaluate(() => {
      try {
        document.createElement('script').textContent = 'void 0';
        return false;
      } catch {
        return true;
      }
    });
    expect(refused, 'Trusted Types refuses a raw script write').toBe(true);
    await expect
      .poll(async () => (await violations(page)).map(({ directive }) => directive))
      .toContain('require-trusted-types-for');
  });
}
