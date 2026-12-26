// @vitest-environment node
import { existsSync, readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { chromium, type Browser } from '@playwright/test';
import { afterAll, beforeAll, describe, expect, it } from 'vitest';

function stylesheet(file: string): string {
  const path = [resolve('src/styles', file), resolve('apps/web/src/styles', file)].find(existsSync);
  if (!path) throw new Error(`Cannot locate stylesheet ${file}`);
  return readFileSync(path, 'utf8');
}

const textSizes = ['default', 'xs', 'sm', 'lg'];
const iconSizes = ['icon', 'icon-xs', 'icon-sm', 'icon-lg'];
const controls = [
  ...[...textSizes, ...iconSizes].map((size) => ({ size, variant: 'default' })),
  { size: 'default', variant: 'link' },
  { size: 'content', variant: 'ghost' },
];
const documentHtml = `<!doctype html><style>@layer tokens, base, components;
  ${stylesheet('tokens.css')}${stylesheet('spartan-base.css')}${stylesheet('helm/button.css')}
  </style>${controls
    .map(
      ({ size, variant }) =>
        `<button data-slot="button" hlmBtn aria-label="Action" class="spartan-button spartan-button-variant-${variant} spartan-button-size-${size}">${size.startsWith('icon') ? '' : 'Action'}</button>`,
    )
    .join('')}`;
const touch = controls.map(() => 44);

describe('Helm button target geometry', () => {
  let browser: Browser;
  beforeAll(async () => {
    browser = await chromium.launch({ channel: 'chrome' });
  });
  afterAll(async () => {
    await browser?.close();
  });

  // Every button size is one 36px box; a link keeps 32px and a content control hugs its text.
  it.each([
    { width: 768, hasTouch: false, heights: [...Array<number>(8).fill(36), 32, 30] },
    { width: 767, hasTouch: false, heights: touch },
    { width: 1280, hasTouch: true, heights: touch },
  ])(
    'sizes text and icon targets at $width px (touch: $hasTouch)',
    async ({ width, hasTouch, heights }) => {
      const page = await browser.newPage({ viewport: { width, height: 720 }, hasTouch });
      try {
        await page.setContent(documentHtml);
        const geometry = await page.locator('button').evaluateAll((buttons) =>
          buttons.map((button) => {
            const { width, height } = button.getBoundingClientRect();
            const { fontSize, fontWeight } = getComputedStyle(button);
            return { width, height, fontSize, fontWeight };
          }),
        );
        const icons = [textSizes.length, textSizes.length + iconSizes.length] as const;
        expect(geometry.map((button) => button.height)).toEqual(heights);
        expect(geometry.slice(...icons).map((icon) => icon.width)).toEqual(heights.slice(...icons));
        for (const button of geometry.slice(0, textSizes.length)) {
          expect(button).toMatchObject({ fontSize: '13px', fontWeight: '500' });
        }
      } finally {
        await page.close();
      }
    },
  );
});
