// Shared addresses and assertions for the project Integrations page's real-browser specs.
import { expect, type Locator, type Page } from '@playwright/test';
import {
  LIMITED_GRANTS,
  localePath,
  ORG_ACME,
  PROJECT_STOREFRONT,
  withVariants,
  type ShellLocale,
} from './support';

/** A session that reads and may change the project (`project:read`, `project:write`). */
export const TRACKER_WRITER = '?fixture.variant.listPermissions=ai-settings-write';
/** A session with `project:read` and no `project:write`: status is readable, nothing is actionable. */
export const TRACKER_READER = LIMITED_GRANTS;

export type TrackerProvider = 'jira_cloud' | 'linear';

export const TRACKER_PROVIDERS: readonly TrackerProvider[] = ['jira_cloud', 'linear'];

export const PROVIDER_NAME: Readonly<Record<TrackerProvider, string>> = {
  jira_cloud: 'Jira Cloud',
  linear: 'Linear',
};

export const variant = (operation: string, name: string): string =>
  `?fixture.variant.${operation}=${name}`;

export function trackersPath(
  locale: ShellLocale,
  queries: readonly (string | undefined)[] = [],
): string {
  const given = queries.filter((query): query is string => query !== undefined && query !== '');
  return withVariants(
    localePath(locale, `/orgs/${ORG_ACME}/projects/${PROJECT_STOREFRONT}/trackers`),
    given,
  );
}

export function card(page: Page, provider: TrackerProvider): Locator {
  return page.locator(`[data-tracker-card="${provider}"]`);
}

export function incompletePath(locale: ShellLocale): string {
  return localePath(locale, '/tracker-connection-incomplete');
}

/** The page itself never scrolls sideways: `documentElement.scrollWidth <= innerWidth`. */
export async function expectNoHorizontalPageScroll(page: Page, context: string): Promise<void> {
  await expect
    .poll(() => page.evaluate(() => document.documentElement.scrollWidth - window.innerWidth), {
      message: `horizontal page overflow on ${context}`,
    })
    .toBeLessThanOrEqual(0);
}
