// A browserless Playwright project the conformance test runs through the reporter, loaded by
// its package name; the spool directory and run id come from EVIDGATE_* variables.
import { defineConfig } from '@playwright/test';

export default defineConfig({
  testDir: '.',
  workers: 1,
  fullyParallel: false,
  retries: 1,
  reporter: [['@evidgate/playwright-reporter']],
  outputDir: process.env.EVIDGATE_CORPUS_OUTPUT_DIR ?? './test-results',
});
