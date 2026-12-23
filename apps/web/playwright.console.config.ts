// The operator console's real-browser gate. It runs the built bundle behind the console's own CSP
// (`e2e/console/serve-console.mjs`) with a mocked operator API; `npm run build:console` comes first.
import { randomInt } from 'node:crypto';
import { defineConfig } from '@playwright/test';

import { E2E_PORT_MAX, E2E_PORT_MIN } from './e2e/infra-tag';

// A per-run port, pinned in the environment for the workers and the server (see the fixtures config).
const PORT_ENV = 'EVIDGATE_CONSOLE_E2E_PORT';
const presetPort = Number.parseInt(process.env[PORT_ENV] ?? '', 10);
const PORT =
  Number.isInteger(presetPort) && presetPort > 0
    ? presetPort
    : randomInt(E2E_PORT_MIN, E2E_PORT_MAX);
process.env[PORT_ENV] = String(PORT);

const baseURL = `http://127.0.0.1:${PORT}`;

export default defineConfig({
  testDir: './e2e/console',
  testMatch: '**/*.spec.ts',
  fullyParallel: true,
  forbidOnly: Boolean(process.env['CI']),
  retries: process.env['CI'] ? 2 : 0,
  timeout: 60_000,
  reporter: [
    ['list'],
    ['html', { open: 'never', outputFolder: 'playwright-report-console' }],
    ['junit', { outputFile: 'test-results/e2e-console-junit.xml' }],
  ],
  // Its own folder: another suite running beside this one empties the default one.
  outputDir: 'test-results/console',
  use: {
    baseURL,
    trace: 'retain-on-failure',
    screenshot: 'only-on-failure',
  },
  projects: [{ name: 'chrome', use: { browserName: 'chromium', channel: 'chrome' } }],
  webServer: {
    command: 'node e2e/console/serve-console.mjs',
    url: `${baseURL}/internal/operator/console/en/`,
    env: { [PORT_ENV]: String(PORT) },
    reuseExistingServer: false,
  },
});
