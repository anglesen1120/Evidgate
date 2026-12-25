// The browser proofs of the HTML report viewer: the answer of the content host, served by a small
// server of the suite with the headers and prefix of `e2e/viewer/report-response.json` (the host's own
// integration test asserts the real answer equals that file), opened in three engines. The app is
// `localhost` and the content origin is `127.0.0.1`: two host names, so no cookie is shared.
//
// Needs `npx playwright install firefox webkit` and a system Chrome.
import { defineConfig } from '@playwright/test';

export default defineConfig({
  testDir: './e2e/viewer',
  testMatch: '**/*.proof.spec.ts',
  forbidOnly: Boolean(process.env['CI']),
  timeout: 90_000,
  reporter: [['list']],
  projects: [
    { name: 'chrome', use: { browserName: 'chromium', channel: 'chrome' } },
    { name: 'firefox', use: { browserName: 'firefox' } },
    { name: 'webkit', use: { browserName: 'webkit' } },
  ],
});
