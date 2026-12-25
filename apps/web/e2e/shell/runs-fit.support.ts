// Shared probes for the fit proofs of the overview, run, evidence and comparison screens. Each
// screen's `runs-fit-*.spec.ts` drives its own states and asserts with these.
import { expect, type Page } from '@playwright/test';

import { THEMES, type ShellLocale } from './support';

/** The four widths the fit claim names; 390 is the phone case, 768 the first tablet width. */
export const FIT_WIDTHS = [1440, 900, 768, 390] as const;

export function fitViewport(width: number): { width: number; height: number } {
  return { width, height: width < 768 ? 844 : 1000 };
}

/** `scrollWidth - innerWidth` of the document: 0 or less means no sideways scroll. */
export async function documentOverflow(page: Page): Promise<number> {
  return page.evaluate(
    () => Math.max(document.documentElement.scrollWidth, document.body.scrollWidth) - innerWidth,
  );
}

/** Lengthens every visible text node by 40 %, the way a longer translation would. */
export async function inflateCopy(page: Page): Promise<void> {
  await page.evaluate(() => {
    const walker = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT);
    const nodes: Text[] = [];
    for (let node = walker.nextNode(); node; node = walker.nextNode()) {
      const parent = node.parentElement;
      if (parent && !parent.closest('script, style, svg') && node.textContent?.trim()) {
        nodes.push(node as Text);
      }
    }
    for (const node of nodes) {
      const text = node.data.trim();
      const extra = 'dài thêm '.repeat(Math.ceil((text.length * 0.4) / 9));
      node.data = `${node.data} ${extra.slice(0, Math.ceil(text.length * 0.4))}`;
    }
  });
}

/** Text at 200 %: the root font size doubles, so every rem-based size follows. */
export async function enlargeText(page: Page): Promise<void> {
  await page.evaluate(() => {
    document.documentElement.style.fontSize = '200%';
  });
}

/**
 * Status that reads by colour alone: a status pill or verdict badge inside `<main>` without a
 * text label, or a status pill without an icon. Returns one line per offender.
 */
export async function colourOnlyStatuses(page: Page): Promise<string[]> {
  return page.evaluate(() => {
    const offenders: string[] = [];
    for (const host of document.querySelectorAll<HTMLElement>('app-status-pill')) {
      if (host.getBoundingClientRect().width === 0) continue;
      const label = host.querySelector('.status-pill__label')?.textContent?.trim() ?? '';
      if (!label) offenders.push(`status pill without text: ${host.outerHTML.slice(0, 200)}`);
      else if (!host.querySelector('.status-pill hlm-icon')) {
        offenders.push(`status pill without icon: ${label}`);
      }
    }
    for (const badge of document.querySelectorAll<HTMLElement>(
      'main [hlmBadge], main [data-tone]',
    )) {
      if (badge.getBoundingClientRect().width === 0) continue;
      if (!badge.textContent?.trim()) {
        offenders.push(`badge without text: ${badge.outerHTML.slice(0, 200)}`);
      }
    }
    return offenders;
  });
}

const SECRET_SHAPES =
  /(?:egt|evgi)_[A-Za-z0-9_]{6,}|eyJ[A-Za-z0-9_-]{10,}\.|Bearer\s+\S{8,}|[?&](?:X-Amz-Signature|X-Amz-Credential|sig|signature|token)=/iu;

/** Console and uncaught-error text; call before the first navigation. */
export function captureConsole(page: Page): string[] {
  const lines: string[] = [];
  page.on('console', (message) => lines.push(`${message.type()}: ${message.text()}`));
  page.on('pageerror', (error) => lines.push(`pageerror: ${error.message}`));
  return lines;
}

/** No token or signed address in the markup, either Web Storage area or the console. */
export async function expectNoSecretShapes(page: Page, consoleLines: string[]): Promise<void> {
  const sinks = await page.evaluate(() => ({
    dom: document.documentElement.outerHTML,
    storage: JSON.stringify([Object.entries(localStorage), Object.entries(sessionStorage)]),
  }));
  for (const [sink, text] of [...Object.entries(sinks), ['console', consoleLines.join('\n')]]) {
    expect(text, `${sink} must not hold a token or a signed address`).not.toMatch(SECRET_SHAPES);
  }
}

/**
 * Writes `<EVIDGATE_SHOTS>/<name>.png` when the variable is set; a plain run takes no screenshots.
 */
export async function shot(page: Page, name: string): Promise<void> {
  const root = process.env['EVIDGATE_SHOTS'];
  if (!root) return;
  await page.screenshot({ path: `${root}/${name}.png`, fullPage: true });
}

/** `<screen>-<state>-<locale>-<theme>-<width>`: the one naming rule of the proof screenshots. */
export function shotName(
  screen: string,
  state: string,
  locale: ShellLocale,
  theme: (typeof THEMES)[number],
  width: number,
): string {
  return `${screen}-${state}-${locale}-${theme}-${width}`;
}
