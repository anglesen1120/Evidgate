// The run whose HTML report the viewer proofs open: one test passes, one fails with a screenshot. The trace
// proofs name their own sample and record its trace.
import { defineConfig } from '@playwright/test';

export default defineConfig({
  testDir: '.',
  testMatch: process.env['SAMPLE_MATCH'] ?? 'sample.run.ts',
  outputDir: process.env['SAMPLE_RESULTS'] ?? 'sample-results',
  reporter: [
    ['html', { open: 'never', outputFolder: process.env['SAMPLE_REPORT'] ?? 'sample-report' }],
  ],
  use: {
    channel: 'chrome',
    screenshot: 'only-on-failure',
    trace: process.env['SAMPLE_MATCH'] ? 'on' : 'off',
  },
});
