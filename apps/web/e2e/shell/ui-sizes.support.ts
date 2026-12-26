// The size contract of buttons, titles, KPI words and empty states, measured in a real browser.
// Each probe returns plain facts from the page; the judging happens here in Node, so every probe
// stays self-contained and every rule is readable in one place.
import type { Locator, Page } from '@playwright/test';

export const DESKTOP = 1440;
export const TABLET = 768;
export const PHONE = 390;

const BUTTONS = '[data-slot="button"], .spartan-button';

interface ButtonFacts {
  readonly label: string;
  /** The component that draws the button, so a violation names where to fix it. */
  readonly owner: string;
  readonly classes: string;
  readonly exception: string | null;
  readonly width: number;
  readonly height: number;
  readonly fontSize: string;
  readonly fontWeight: string;
  readonly hasText: boolean;
  readonly iconOnly: boolean;
  readonly wrapped: boolean;
  readonly clipped: boolean;
}

interface TextFacts {
  readonly kind: 'h1' | 'kpi' | 'kpi-card' | 'empty' | 'strip';
  readonly label: string;
  readonly problems: readonly string[];
  readonly fontSize: number;
  readonly fontWeight: string;
  readonly words: boolean;
  readonly page: boolean;
}

export interface Measurement {
  readonly violations: string[];
  /** `label — reason` of every button the size rule deliberately leaves alone. */
  readonly exceptions: Set<string>;
  buttons: number;
  titles: number;
  kpis: number;
  emptyStates: number;
}

export function emptyMeasurement(): Measurement {
  return { violations: [], exceptions: new Set(), buttons: 0, titles: 0, kpis: 0, emptyStates: 0 };
}

/** Lets lazy chunks, fonts and entry animations finish, so boxes are read at rest. */
export async function settle(page: Page): Promise<void> {
  await page.waitForLoadState('networkidle');
  await page.evaluate(async () => {
    await document.fonts.ready;
    await Promise.all(
      document
        .getAnimations()
        .filter((a) => a.playState === 'running' && a.effect?.getTiming().iterations !== Infinity)
        .map((a) => a.finished.catch(() => undefined)),
    );
    await new Promise((done) => requestAnimationFrame(() => requestAnimationFrame(done)));
  });
}

/** One entry per matching element, in document order, so the two button probes line up. */
function probeBoxes(elements: Element[]) {
  return elements.map((el) => {
    const box = el.getBoundingClientRect();
    const style = getComputedStyle(el);
    const role = el.getAttribute('role') ?? '';
    const slot = el.getAttribute('data-slot') ?? '';
    // Only elements that ARE a tab, menu item, tree row and so on: an action inside a tree row
    // or a tab panel is an ordinary button.
    const reasons: readonly (readonly [boolean, string])[] = [
      [el.classList.contains('spartan-button-variant-link'), 'link variant'],
      [el.classList.contains('spartan-button-size-content'), 'content size'],
      [/^(tab|menuitem|menuitemcheckbox|menuitemradio|option|radio)$/.test(role), `role ${role}`],
      [role === 'treeitem', 'tree row'],
      [/^(tabs-trigger|toggle-group-item|chip)$|^sidebar-|menu-item$/.test(slot), `slot ${slot}`],
      [el.closest('[role="menu"]') !== null, 'menu item'],
      [el.closest('[role="tablist"]') !== null, 'tab'],
      [el.closest('[role="radiogroup"]') !== null, 'segmented control'],
      [el.matches('app-shell-nav nav a'), 'sidebar entry'],
    ];
    const data = Array.from(el.attributes, (a) => a.name).find((n) => /^data-(?!slot)/.test(n));
    let host = el.parentElement;
    while (host !== null && !host.tagName.startsWith('APP-')) host = host.parentElement;
    return {
      owner: host?.tagName.toLowerCase() ?? 'overlay',
      // A 1px box is a visually hidden control (a skip link at rest), not a drawn button.
      visible: box.width > 1 && box.height > 1 && el.checkVisibility({ visibilityProperty: true }),
      name:
        el.getAttribute('aria-label') ??
        el.getAttribute('title') ??
        (el.textContent?.trim() || data || el.tagName),
      classes: el.getAttribute('class') ?? '',
      exception: reasons.find(([applies]) => applies)?.[1] ?? null,
      width: box.width,
      height: box.height,
      fontSize: style.fontSize,
      fontWeight: style.fontWeight,
      hasIcon: el.querySelector('hlm-icon, svg') !== null,
    };
  });
}

/** What the drawn text of each element does: its words, and whether it wraps or is cut. */
function probeLabels(elements: Element[]) {
  return elements.map((el) => {
    const box = el.getBoundingClientRect();
    const lines: number[] = [];
    let spills = false;
    let text = '';
    const walker = document.createTreeWalker(el, NodeFilter.SHOW_TEXT);
    for (let node = walker.nextNode(); node !== null; node = walker.nextNode()) {
      const parent = node.parentElement;
      const content = node.textContent?.trim() ?? '';
      if (content === '' || parent === null) continue;
      // Screen-reader text sits in a 1px box; an inline child of that box still has its own width.
      let spoken = false;
      for (let box = parent; box !== el && !spoken; box = box.parentElement ?? el) {
        spoken =
          box.getBoundingClientRect().width <= 1 && getComputedStyle(box).display !== 'contents';
      }
      if (spoken) continue;
      if (!parent.checkVisibility({ visibilityProperty: true })) continue;
      text += `${content} `;
      const range = document.createRange();
      range.selectNodeContents(node);
      for (const rect of Array.from(range.getClientRects())) {
        if (rect.width === 0) continue;
        const middle = rect.top + rect.height / 2;
        if (!lines.some((line) => Math.abs(line - middle) < rect.height / 2)) lines.push(middle);
        spills ||= rect.left < box.left - 1 || rect.right > box.right + 1;
      }
    }
    const truncated = [el, ...Array.from(el.querySelectorAll('*'))].some(
      (node) =>
        node.clientWidth > 1 &&
        node.scrollWidth > node.clientWidth + 1 &&
        getComputedStyle(node).overflowX !== 'visible' &&
        (node.textContent?.trim() ?? '') !== '',
    );
    return {
      text: text.trim(),
      wrapped: lines.length > 1,
      clipped: spills || truncated,
    };
  });
}

/** Every drawn button under `root`. */
async function buttonsOf(root: Locator): Promise<ButtonFacts[]> {
  const elements = root.locator(BUTTONS);
  const boxes = await elements.evaluateAll(probeBoxes);
  const labels = await elements.evaluateAll(probeLabels);
  return boxes.flatMap((box, index) => {
    const label = labels[index];
    if (!box.visible || label === undefined) return [];
    return [
      {
        ...box,
        ...label,
        label: (label.text || box.name).replace(/\s+/g, ' ').slice(0, 60),
        hasText: label.text !== '',
        iconOnly: label.text === '' && box.hasIcon,
      },
    ];
  });
}

function judgeButton(button: ButtonFacts, width: number, into: Measurement): void {
  const size = /spartan-button-size-([a-z-]+)/.exec(button.classes)?.[1] ?? 'none';
  const who = `button "${button.label}" (size=${size}, in ${button.owner})`;
  const fail = (problem: string): void => {
    into.violations.push(`${width}px ${who}: ${problem}`);
  };
  // A link inside a sentence and a content-sized tile may wrap; every other label may not.
  if (button.exception !== 'link variant' && button.exception !== 'content size') {
    if (button.wrapped) fail('label wraps');
    if (button.clipped) fail('label is cut');
  }
  if (button.exception !== null) {
    into.exceptions.add(`${button.label} — ${button.exception}`);
    // Content-sized controls stay touch targets.
    if (width === PHONE && button.exception === 'content size' && button.height < 43.5) {
      fail(`height ${button.height.toFixed(1)}px, expected >= 44px`);
    }
    return;
  }
  if (width === TABLET) return;
  if (width === DESKTOP && Math.abs(button.height - 36) > 0.5) {
    fail(`height ${button.height.toFixed(1)}px, expected 36px`);
  }
  if (width === PHONE && button.height < 43.5) {
    fail(`height ${button.height.toFixed(1)}px, expected >= 44px`);
  }
  const square = button.iconOnly || size.startsWith('icon');
  if (square && Math.abs(button.width - button.height) > 0.5) {
    fail(`icon button ${button.width.toFixed(1)}x${button.height.toFixed(1)}, expected square`);
  }
  if (width === DESKTOP && button.hasText && !square) {
    if (button.fontSize !== '13px' || button.fontWeight !== '500') {
      fail(`label ${button.fontSize}/${button.fontWeight}, expected 13px/500`);
    }
  }
}

function probeTitles(root: Element): TextFacts[] {
  return Array.from(root.querySelectorAll<HTMLElement>('h1'))
    .filter((el) => el.getBoundingClientRect().width > 1 && el.checkVisibility())
    .map((el) => ({
      kind: 'h1' as const,
      label: (el.textContent ?? '').trim().slice(0, 60),
      problems: [],
      fontSize: Number.parseFloat(getComputedStyle(el).fontSize),
      fontWeight: getComputedStyle(el).fontWeight,
      words: false,
      page: false,
    }));
}

function probeKpis(root: Element): TextFacts[] {
  const cells = Array.from(
    root.querySelectorAll<HTMLElement>(
      'app-dashboard-kpi .reading, .eg-kpi-card > .spartan-card-content',
    ),
  ).filter((el) => el.checkVisibility());
  return cells.map((el) => {
    const card = !el.classList.contains('reading');
    const target = (card ? el.querySelector<HTMLElement>('.words') : null) ?? el;
    const style = getComputedStyle(target);
    const text = (el.textContent ?? '').trim().replace(/\s+/g, ' ');
    const marked = target.classList.contains('words');
    // Words where a number would stand: letters and no digit at all.
    const words = marked || (!card && /\p{L}/u.test(text) && !/\d/.test(text));
    const problems: string[] = [];
    if (words && !marked) problems.push('words in place of a number lack class "words"');
    if (words) {
      const range = document.createRange();
      range.selectNodeContents(target);
      const tops = new Set(Array.from(range.getClientRects(), (rect) => Math.round(rect.top)));
      if (tops.size > 1) problems.push('words take more than one line');
    }
    return {
      kind: card ? ('kpi-card' as const) : ('kpi' as const),
      label:
        `${el.closest('.metric, .eg-kpi-card')?.querySelector('dt, .spartan-card-title')?.textContent?.trim() ?? '?'} = ${text}`.slice(
          0,
          80,
        ),
      problems,
      fontSize: Number.parseFloat(style.fontSize),
      fontWeight: style.fontWeight,
      words,
      page: false,
    };
  });
}

/** Cells sharing a row of a KPI strip keep one height and one baseline. */
function probeStrips(root: Element): TextFacts[] {
  return Array.from(root.querySelectorAll<HTMLElement>('app-dashboard-kpi .metric-strip'))
    .filter((strip) => strip.checkVisibility())
    .map((strip) => {
      const rows = new Map<number, { height: number; baseline: number }[]>();
      for (const cell of Array.from(strip.querySelectorAll<HTMLElement>(':scope > .metric'))) {
        const reading = cell.querySelector<HTMLElement>('.reading');
        if (reading === null) continue;
        // An empty inline block sits on the baseline, which the DOM does not report otherwise.
        const marker = document.createElement('span');
        marker.style.cssText = 'display:inline-block;width:0;height:0;vertical-align:baseline';
        reading.prepend(marker);
        const box = cell.getBoundingClientRect();
        const top = Math.round(box.top);
        const baseline = marker.getBoundingClientRect().bottom;
        marker.remove();
        rows.set(top, [...(rows.get(top) ?? []), { height: box.height, baseline }]);
      }
      const problems: string[] = [];
      for (const cells of rows.values()) {
        const spread = (values: number[]): number => Math.max(...values) - Math.min(...values);
        const height = spread(cells.map((cell) => cell.height));
        const baseline = spread(cells.map((cell) => cell.baseline));
        if (height > 0.5) problems.push(`cell heights differ by ${height.toFixed(1)}px`);
        if (baseline > 1) problems.push(`reading baselines differ by ${baseline.toFixed(1)}px`);
      }
      return {
        kind: 'strip' as const,
        label: strip.getAttribute('aria-label') ?? 'KPI strip',
        problems,
        fontSize: 0,
        fontWeight: '',
        words: false,
        page: false,
      };
    });
}

function probeEmptyStates(root: Element): TextFacts[] {
  return Array.from(root.querySelectorAll<HTMLElement>('.state-panel--empty'))
    .filter((el) => el.checkVisibility())
    .map((el) => {
      const message =
        el.querySelector<HTMLElement>('.state-panel__title') ??
        el.querySelector<HTMLElement>('.state-panel__description') ??
        el;
      const style = getComputedStyle(message);
      const page = el.classList.contains('state-panel--page');
      const inCard = el.parentElement?.closest('.spartan-card') != null;
      return {
        kind: 'empty' as const,
        label: (message.textContent ?? '').trim().replace(/\s+/g, ' ').slice(0, 60),
        problems: page && inCard ? ['a panel inside a card claims to be the whole page'] : [],
        fontSize: Number.parseFloat(style.fontSize),
        fontWeight: style.fontWeight,
        words: false,
        page,
      };
    });
}

function expectedFontSize(fact: TextFacts, width: number): number {
  switch (fact.kind) {
    case 'h1':
      return width === PHONE ? 20 : 22;
    case 'empty':
      return fact.page ? 16 : 14;
    default:
      return fact.words ? 14 : 22;
  }
}

function judgeText(fact: TextFacts, width: number, into: Measurement): void {
  const fail = (problem: string): void => {
    into.violations.push(`${width}px ${fact.kind} "${fact.label}": ${problem}`);
  };
  fact.problems.forEach(fail);
  if (fact.kind === 'strip') return;
  const expected = expectedFontSize(fact, width);
  if (Math.abs(fact.fontSize - expected) > 0.1) {
    fail(`font-size ${fact.fontSize}px, expected ${expected}px`);
  }
  const regular = (fact.kind === 'empty' && !fact.page) || (fact.kind === 'kpi' && fact.words);
  if (regular && fact.fontWeight !== '400') fail(`font-weight ${fact.fontWeight}, expected 400`);
}

/** No sideways scroll of the page, nor of the main region that stands in for it. */
async function scrollViolations(page: Page, width: number): Promise<string[]> {
  const found = await page.evaluate(() => {
    const regions = [document.documentElement, ...Array.from(document.querySelectorAll('main'))];
    return regions
      .filter(
        (el) =>
          el.scrollWidth > el.clientWidth + 1 &&
          (el === document.documentElement || /auto|scroll/.test(getComputedStyle(el).overflowX)),
      )
      .map((el) => `${el.tagName.toLowerCase()} is ${el.scrollWidth}px in ${el.clientWidth}px`);
  });
  return found.map((what) => `${width}px horizontal scroll: ${what}`);
}

/**
 * Measures `root` (the body, or an open dialog) at the current viewport. Sizes are judged at the
 * desktop and phone widths; the tablet width only checks scroll and labels.
 */
export async function measure(
  page: Page,
  root: Locator,
  width: number,
  into: Measurement,
): Promise<void> {
  await settle(page);
  const buttons = await buttonsOf(root);
  buttons.forEach((button) => judgeButton(button, width, into));
  into.buttons += buttons.length;
  into.violations.push(...(await scrollViolations(page, width)));
  if (width === TABLET) return;
  const titles = await root.evaluate(probeTitles);
  const kpis = await root.evaluate(probeKpis);
  const strips = await root.evaluate(probeStrips);
  const empties = await root.evaluate(probeEmptyStates);
  [...titles, ...kpis, ...strips, ...empties].forEach((fact) => judgeText(fact, width, into));
  if (width === DESKTOP) {
    into.titles += titles.length;
    into.kpis += kpis.length;
    into.emptyStates += empties.length;
  }
}

/** Prints what the run left unmeasured and what it found, one greppable line each. */
export function report(where: string, result: Measurement): void {
  for (const exception of result.exceptions) console.log(`EXCEPTION\t${where}\t${exception}`);
  for (const violation of result.violations) console.log(`VIOLATION\t${where}\t${violation}`);
}
