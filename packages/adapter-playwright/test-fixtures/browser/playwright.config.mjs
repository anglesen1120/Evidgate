// A real-chromium fixture project: reporter-failed-locator.e2e.test.ts drives it with the
// real `playwright test` CLI. Kept apart from ../playwright.config.mjs, whose fixtures are
// browserless on purpose. The 3 s test timeout is the default-config shape of a missing element.
import { defineConfig } from '@playwright/test';

export default defineConfig({
  testDir: './tests',
  workers: 1,
  fullyParallel: false,
  retries: 0,
  timeout: 3000,
  reporter: [
    [
      '@evidgate/playwright-reporter',
      { spool_dir: process.env.EVIDGATE_SPOOL_DIR, producer_id: 'pw-browser-0' },
    ],
  ],
  outputDir: process.env.EVIDGATE_E2E_OUTPUT_DIR ?? './test-results',
  use: { browserName: 'chromium', headless: true },
});
