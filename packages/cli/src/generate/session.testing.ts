// Shared test-only helpers for the real-browser exploration session specs.
import { fileURLToPath } from 'node:url';

import { loadPlaywright, type Playwright } from './playwrightHost.js';
import { openExplorationSession } from './session.js';
import type { ExplorationCaps, ExplorationSession } from './types.js';

export const HUGE_CAPS: ExplorationCaps = {
  pages: 50,
  steps: 500,
  seconds: 30,
  dom_bytes: 4_000_000,
};

let loaded: Promise<Playwright> | undefined;

/** The workspace's own @playwright/test install, loaded once per spec file. */
export function testPlaywright(): Promise<Playwright> {
  loaded ??= loadPlaywright(fileURLToPath(new URL('../../../../', import.meta.url)));
  return loaded;
}

export interface OpenSessionOptions {
  readonly caps?: ExplorationCaps;
  readonly seedPath?: string;
  readonly allowedOrigins?: readonly string[];
}

export async function openSession(
  baseUrl: string,
  options: OpenSessionOptions = {},
): Promise<ExplorationSession> {
  return openExplorationSession({
    playwright: await testPlaywright(),
    baseUrl,
    allowedOrigins: options.allowedOrigins ?? [baseUrl],
    caps: options.caps ?? HUGE_CAPS,
    ...(options.seedPath === undefined ? {} : { seedPath: options.seedPath }),
  });
}

export function html(body: string): string {
  return `<!doctype html><html><body>${body}</body></html>`;
}
