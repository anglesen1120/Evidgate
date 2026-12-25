// The run whose HTML report the viewer proofs open: one test passes, one fails with a screenshot.
import { defineConfig } from '@playwright/test';

export default defineConfig({
  testDir: '.',
  testMatch: 'sample.run.ts',
  outputDir: process.env['SAMPLE_RESULTS'],
  reporter: [['html', { open: 'never', outputFolder: process.env['SAMPLE_REPORT'] }]],
  use: { channel: 'chrome', screenshot: 'only-on-failure' },
});
