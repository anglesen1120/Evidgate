// Shared setup for the screen state specs: the synthetic link token, the active-element read, the
// screenshot pause, and the login and link page arrivals.
import { expect, type Page } from '@playwright/test';

import { ApiDouble, INVITE, localePath, MAGIC, shot, syntheticToken } from './support';

export const TOKEN = syntheticToken('states');
export const MEMBER = 'ana.member@example.test';

export interface Active {
  tag: string;
  id: string;
  className: string;
  text: string;
}

export async function active(page: Page): Promise<Active> {
  return page.evaluate(() => {
    const element = document.activeElement;
    return {
      tag: element?.tagName.toLowerCase() ?? '',
      id: element?.id ?? '',
      className: element?.className ?? '',
      text: (element?.textContent ?? '').trim().replace(/\s+/g, ' ').slice(0, 60),
    };
  });
}

/** Waits for fonts and a paint, then photographs the current screen. */
export async function snap(page: Page, name: string): Promise<Buffer> {
  await page.evaluate(async () => {
    await document.fonts.ready;
    await new Promise<void>((resolve) => requestAnimationFrame(() => resolve()));
  });
  return shot(page, name);
}

export function tokenTail(key: string): string {
  return `#${key}=${TOKEN}`;
}

export async function loginPage(page: Page, api: ApiDouble, query = ''): Promise<void> {
  await api.install(page);
  await page.goto(`${localePath('en', '/login')}${query}`);
  await expect(page.locator('#login-heading')).toBeVisible();
}

export async function sendAddress(page: Page, address: string): Promise<void> {
  await expect(page.locator('#mail-link-email')).toBeVisible();
  await page.locator('#mail-link-email').fill(address);
  await page.locator('.mail-submit').click();
}

export type LinkKind = 'magic' | 'invite';

export const ROUTES: Readonly<Record<LinkKind, { route: string; key: string }>> = {
  magic: { route: MAGIC, key: 't' },
  invite: { route: INVITE, key: 'invite_token' },
};

export async function linkReady(page: Page, api: ApiDouble, kind: LinkKind): Promise<void> {
  const { route, key } = ROUTES[kind];
  await api.install(page);
  await page.goto(localePath('en', route, tokenTail(key)));
  await expect(page.locator('.submit')).toBeVisible();
}
