// Shared builders and drivers for the manual-run state walk, the width matrix and the links spec.
import { mkdirSync } from 'node:fs';
import { expect, type Page } from '@playwright/test';
import {
  grant,
  installUploads,
  manualPath,
  newRunPath,
  pngFile,
  RUN,
  runPath,
  shotsDir,
  variant,
} from './manual-runs.support';
import { ORG_ACME, PROJECT_STOREFRONT } from './support';

export const WRITE = [grant('write')];
export const REQUIREMENT_WITH_CASES = 'a7130000-0000-4000-8000-000000000002';
export const UNKNOWN_NODE = '018f0000-0000-7000-8000-0000000000ee';
export const PROJECT_PATH = `/orgs/${ORG_ACME}/projects/${PROJECT_STOREFRONT}`;

export async function shot(page: Page, name: string): Promise<void> {
  mkdirSync(shotsDir(), { recursive: true });
  await page.screenshot({ path: `${shotsDir()}/${name}.png`, fullPage: true });
}

export async function fillCreate(page: Page, mode: number): Promise<void> {
  await page.locator('#manual-run-name').fill('Checkout pass');
  await page.locator('#manual-run-build').fill('storefront 2026.12.4');
  const modeLabel = ['Feature node', 'Requirements', 'Chosen cases'][mode] ?? 'Chosen cases';
  await page.locator('#manual-run-mode').click();
  await page.getByRole('option', { name: modeLabel, exact: true }).click();
  await expect(page.locator('#manual-run-mode')).toContainText(modeLabel);
  const boxes = mode === 2 ? 'app-manual-run-case-picker' : 'app-report-picker-list';
  await expect(page.locator(`${boxes} [role="checkbox"]`).first()).toBeVisible();
  for (let index = 0; index < 2; index += 1) {
    await page.locator(`${boxes} [role="checkbox"]`).nth(index).focus();
    await page.keyboard.press('Space');
  }
}

export async function checkReference(page: Page, field: string, id: string): Promise<void> {
  await page.locator(field).fill(id);
  await page.locator(field).blur();
  await expect(page.locator('[data-check-result]').first()).toBeVisible();
}

export function releasePath(id: string): string {
  return `${PROJECT_PATH}/authoring/reports/new?manual_run_id=${id}`;
}

export async function pressResult(page: Page, status: string): Promise<void> {
  await page.locator(`[data-result-buttons] [data-result="${status}"]`).click();
}

export async function openClose(page: Page): Promise<void> {
  await page.locator('[data-close-run]').click();
  await expect(page.locator('[data-close-dialog]')).toBeVisible();
}

export async function startFreshRun(page: Page): Promise<void> {
  await page.goto(newRunPath('en', [...WRITE, variant('listManualCases', 'bulk')]));
  await fillCreate(page, 2);
  await page.locator('[data-start]').click();
  await expect(page.locator('[data-created]')).toBeVisible();
  await expect(page.locator('[data-case-heading]')).toBeVisible();
}

export async function attach(page: Page, name: string, phase: string): Promise<void> {
  await page.locator('[data-file-input]').setInputFiles(pngFile(name));
  await expect(page.locator('[data-file]').last()).toHaveAttribute('data-phase', phase);
}

export interface State {
  readonly id: string;
  readonly open: (page: Page) => Promise<void>;
}

export const go = (path: string) => async (page: Page) => {
  await page.goto(path);
};
export const listState = (id: string, queries: readonly string[], ready: string): State => ({
  id,
  open: async (page) => {
    await page.goto(manualPath('en', '', queries));
    await expect(page.locator(ready).first()).toBeVisible();
  },
});
export const runState = (
  id: string,
  run: string,
  queries: readonly string[],
  ready: string,
  position?: number,
): State => ({
  id,
  open: async (page) => {
    await page.goto(runPath('en', run, queries, position));
    await expect(page.locator(ready).first()).toBeVisible();
  },
});
export const recordState = (id: string, queries: readonly string[], ready: string): State => ({
  id,
  open: async (page) => {
    await page.goto(runPath('en', RUN.open, [...WRITE, ...queries], 5));
    await expect(page.locator('[data-case-heading]')).toBeVisible();
    await pressResult(page, 'passed');
    await expect(page.locator(ready).first()).toBeVisible();
  },
});
export const createState = (
  id: string,
  queries: readonly string[],
  ready: string,
  drive?: (page: Page) => Promise<void>,
): State => ({
  id,
  open: async (page) => {
    await page.goto(newRunPath('en', queries));
    await expect(page.locator('#manual-run-name, app-forbidden-pattern').first()).toBeVisible();
    if (drive !== undefined) await drive(page);
    await expect(page.locator(ready).first()).toBeVisible();
  },
});
export const fileState = (
  id: string,
  name: string,
  phase: string,
  queries: readonly string[] = [],
): State => ({
  id,
  open: async (page) => {
    await installUploads(page, { delayMs: 60_000 });
    await page.goto(runPath('en', RUN.open, [...WRITE, ...queries], 5));
    await expect(page.locator('[data-case-heading]')).toBeVisible();
    await attach(page, name, phase);
  },
});
export const closeState = (
  id: string,
  run: string,
  queries: readonly string[],
  ready: string,
): State => ({
  id,
  open: async (page) => {
    await page.goto(runPath('en', run, [...WRITE, ...queries]));
    await expect(page.locator('[data-case-heading]')).toBeVisible();
    await page.locator('[data-close-run]').click();
    await expect(page.locator('[data-close-dialog]')).toBeVisible();
    await expect(page.locator(ready).first()).toBeVisible();
  },
});
export const summaryState = (
  id: string,
  run: string,
  queries: readonly string[],
  ready: string,
): State => ({
  id,
  open: async (page) => {
    await page.goto(manualPath('en', `/${run}?view=summary`, [...WRITE, ...queries]));
    await expect(page.locator(ready).first()).toBeVisible();
  },
});
