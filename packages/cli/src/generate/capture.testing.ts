// A page and session that count every call the capture makes, shared by its specs.
import type { Page } from '@playwright/test';

import type { CaptureAllowance } from './captureTypes.js';
import type { ExplorationSession } from './types.js';

export const allowance: CaptureAllowance = {
  a11y_snapshot: true,
  screenshot: false,
  max_files: 20,
  max_screenshots: 10,
};

export interface FakePage {
  /** The page's outline, address, extra frame addresses and cookie values, all changeable. */
  yaml: string;
  url: string;
  frameUrls: string[];
  cookies: string[];
  remaining: number;
  snapshotCalls: number;
  /** One entry per `screenshot` call: the frame and selector of every mask. */
  readonly screenshotMasks: string[][];
  snapshotError?: Error;
  screenshotError?: Error;
  /** Test seam: the cookie read never answers. */
  cookiesHang: boolean;
  /** Test seam: the bytes of a screenshot, by default the outline it was taken of. */
  pixels?: string;
  readonly session: ExplorationSession;
}

export function fakePage(yaml = '- button "Save"'): FakePage {
  const fake: Omit<FakePage, 'session'> = {
    yaml,
    url: 'https://app.example.test/settings',
    frameUrls: [],
    cookies: [],
    remaining: 60_000,
    snapshotCalls: 0,
    screenshotMasks: [],
    cookiesHang: false,
  };
  const frame = (name: string, url: () => string): unknown => ({
    url,
    locator: (selector: string) => `${name}|${selector}`,
  });
  const page = Object.assign({} as Page, {
    url: () => fake.url,
    frames: () => [
      frame('main', () => fake.url),
      ...fake.frameUrls.map((url, index) => frame(`frame${index + 1}`, () => url)),
    ],
    ariaSnapshot: () => {
      fake.snapshotCalls += 1;
      return fake.snapshotError === undefined
        ? Promise.resolve(fake.yaml)
        : Promise.reject(fake.snapshotError);
    },
    context: () => ({
      cookies: () =>
        fake.cookiesHang
          ? new Promise<never>(() => undefined)
          : Promise.resolve(fake.cookies.map((value) => ({ value }))),
    }),
    screenshot: (options: { mask: string[] }) => {
      fake.screenshotMasks.push(options.mask);
      return fake.screenshotError === undefined
        ? Promise.resolve(Buffer.from(fake.pixels ?? fake.yaml))
        : Promise.reject(fake.screenshotError);
    },
  });
  const session = Object.assign({} as ExplorationSession, {
    page,
    remainingMs: () => fake.remaining,
  });
  return Object.assign(fake, { session });
}
