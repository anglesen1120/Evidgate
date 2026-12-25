import type { Page } from '@playwright/test';

/**
 * Text-only zoom to 200%: the type tokens are pixel values, which a root font size cannot move,
 * so every element's computed size and line height are doubled.
 */
export async function doubleTextSize(page: Page): Promise<void> {
  await page.evaluate(() => {
    const measured = [...document.body.querySelectorAll<HTMLElement>('*')].map((element) => {
      const style = getComputedStyle(element);
      return {
        element,
        size: Number.parseFloat(style.fontSize),
        line: Number.parseFloat(style.lineHeight),
      };
    });
    for (const { element, size, line } of measured) {
      element.style?.setProperty('font-size', `${size * 2}px`, 'important');
      if (!Number.isNaN(line))
        element.style?.setProperty('line-height', `${line * 2}px`, 'important');
    }
  });
}
