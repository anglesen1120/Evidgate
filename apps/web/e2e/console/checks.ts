// What must hold on every rendered state: no axe violation, no sideways scroll, no console error or
// CSP violation, a name on every control, and nothing left in English on the Vietnamese bundle.
import { expect, type Page } from '@playwright/test';
import axe from 'axe-core';
import type { AxeResults, RunOptions } from 'axe-core';

import { AXE_RUN_OPTIONS, formatViolations, unexceptedViolations } from '../a11y/axe-config';

/** Roles that must carry an accessible name. */
const NAMED_ROLES: Readonly<Record<string, true>> = {
  DisclosureTriangle: true,
  alertdialog: true,
  button: true,
  checkbox: true,
  combobox: true,
  dialog: true,
  link: true,
  navigation: true,
  radio: true,
  spinbutton: true,
  table: true,
  textbox: true,
};

/** Text that is the same in every language: product names, ids, wire names and times. */
const NOT_TRANSLATED = [
  /Evidgate|Google Workspace|Microsoft Entra ID|OpenID Connect|Client ID|Tiếng Việt|English|ETag|UTC/g,
  /identity\.api_token|max_lifetime_days(: \d+)?/g,
  /signin\.(google|entra)|client_id: \S*|client_secret|\S+\.apps\.googleusercontent\.com/g,
  /signin\.magic_link|default_enabled|mail\.provider|api_key|(provider: |sender: )?(Resend|resend|\S+@example\.test)/g,
  /provider_refused|address_suppressed|configuration_changed/g,
  /ai\.spend|(small_model|large_model|daily_cap_micro)(: [\w-]+)?|provider_key|billing:write/g,
  /Anthropic|api\.example\.test|example-model-\w+|example drill|enabled|disabled|shadow/g,
  /[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}|…[0-9a-f]{4}/g,
  /req-example-\d+|example-hash-\d+/g,
  /\d{4}-\d\d-\d\dT[\d:.]+(Z|[+-]\d\d:\d\d)/g,
];

/**
 * Collects console errors, uncaught exceptions and CSP violations from before the first load. The
 * failed-resource line Chrome prints for a mocked refusal is the refusal itself, not a fault.
 */
export async function watchProblems(page: Page): Promise<string[]> {
  const problems: string[] = [];
  page.on('pageerror', (error) => problems.push(`uncaught: ${error.message}`));
  page.on('console', (message) => {
    if (message.type() !== 'error') return;
    const { url } = message.location();
    const mocked =
      message.text().startsWith('Failed to load resource') &&
      url.includes('/internal/operator/') &&
      !url.includes('/internal/operator/console/');
    if (!mocked) problems.push(message.text());
  });
  await page.addInitScript(() => {
    document.addEventListener('securitypolicyviolation', (event) => {
      console.error(`CSP violation: ${event.violatedDirective} ${event.blockedURI}`);
    });
  });
  return problems;
}

export async function axeViolations(page: Page): Promise<string[]> {
  // Evaluated over the DevTools protocol: an injected script tag is what the console's CSP refuses.
  await page.evaluate(axe.source);
  const results = await page.evaluate((options: RunOptions) => {
    const scope = window as typeof window & {
      axe: { run: (context: Document, options: RunOptions) => Promise<AxeResults> };
    };
    return scope.axe.run(document, options);
  }, AXE_RUN_OPTIONS);
  return formatViolations(unexceptedViolations(results.violations, []));
}

interface NamedNode {
  readonly role: string;
  readonly name: string;
}

async function accessibleNodes(page: Page): Promise<NamedNode[]> {
  const session = await page.context().newCDPSession(page);
  const { nodes } = await session.send('Accessibility.getFullAXTree');
  await session.detach();
  return (
    nodes
      // A text box is one rendered line of a text node, which is listed whole.
      .filter((node) => !node.ignored && node.role?.value !== 'InlineTextBox')
      .map((node) => ({
        role: String(node.role?.value ?? ''),
        name: String(node.name?.value ?? '').trim(),
      }))
  );
}

/** The names of every control, in document order; an empty one is a failure. */
export async function controlNames(page: Page): Promise<NamedNode[]> {
  return (await accessibleNodes(page)).filter((node) => NAMED_ROLES[node.role] === true);
}

/** Every string a sighted or a screen-reader user meets on this screen. */
export async function screenStrings(page: Page): Promise<string[]> {
  const shown = await page.evaluate(() => {
    const strings = [document.title];
    const walker = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT);
    for (let node = walker.nextNode(); node !== null; node = walker.nextNode()) {
      const parent = node.parentElement;
      if (parent && !['SCRIPT', 'STYLE'].includes(parent.tagName) && parent.checkVisibility()) {
        strings.push(node.textContent ?? '');
      }
    }
    for (const element of document.body.querySelectorAll('*')) {
      for (const name of ['aria-label', 'title', 'alt', 'placeholder']) {
        const value = element.getAttribute(name);
        if (value) strings.push(value);
      }
    }
    return strings;
  });
  const names = (await accessibleNodes(page)).map((node) => node.name);
  return [...shown, ...names].map((text) => text.replace(/\s+/g, ' ').trim()).filter(Boolean);
}

/** The strings of the Vietnamese screen that the English screen shows letter for letter. */
export function untranslated(english: readonly string[], vietnamese: readonly string[]): string[] {
  const source = new Set(english);
  const hasWords = (text: string) =>
    /[A-Za-z]{2}/.test(NOT_TRANSLATED.reduce((rest, allowed) => rest.replace(allowed, ''), text));
  return [...new Set(vietnamese.filter((text) => source.has(text) && hasWords(text)))];
}

export async function sidewaysOverflow(page: Page): Promise<number> {
  return page.evaluate(
    () => document.documentElement.scrollWidth - document.documentElement.clientWidth,
  );
}

/** The assertions every state passes at every width, theme and language. */
export async function expectSoundScreen(
  page: Page,
  problems: readonly string[],
  context: string,
): Promise<void> {
  const titleRing = await page.evaluate(() => {
    const element = document.activeElement;
    return element?.matches('h1, h2, h3, h4, h5, h6') === true
      ? getComputedStyle(element).outlineStyle
      : 'none';
  });
  expect(titleRing, `${context}: the focused title draws a ring`).toBe('none');
  expect(await sidewaysOverflow(page), `${context}: sideways overflow`).toBeLessThanOrEqual(0);
  expect(problems, `${context}: console errors and CSP violations`).toEqual([]);
  const unnamed = (await controlNames(page)).filter((node) => node.name === '');
  expect(unnamed, `${context}: controls without a name`).toEqual([]);
  expect(await axeViolations(page), `${context}: axe`).toEqual([]);
}

/**
 * At a zoomed viewport: what each control or text block cannot do. Empty when every control can be
 * scrolled to and hit, nothing is cut off, and an open dialog stays inside the window.
 */
export async function unreachable(page: Page): Promise<string[]> {
  return page.evaluate(() => {
    const dialog = document.querySelector('[role="dialog"], [role="alertdialog"]');
    const scope = dialog ?? document.body;
    const faults: string[] = [];
    const inside = (box: DOMRect) =>
      box.left >= -1 &&
      box.top >= -1 &&
      box.right <= window.innerWidth + 1 &&
      box.bottom <= window.innerHeight + 1;
    const label = (element: Element) =>
      `<${element.tagName.toLowerCase()}> ${(element.textContent ?? '').trim().slice(0, 40)}`;
    const shown = (element: Element) => {
      const box = element.getBoundingClientRect();
      // A screen-reader-only element is one pixel: not something to reach by sight.
      return element.checkVisibility() && box.width > 1 && box.height > 1;
    };
    if (dialog && !inside(dialog.getBoundingClientRect())) faults.push('dialog outside the window');
    for (const element of scope.querySelectorAll('*')) {
      if (!shown(element)) continue;
      const style = getComputedStyle(element);
      // A text input scrolls a long value itself.
      const cuts = (overflow: string, over: number) =>
        !(element instanceof HTMLInputElement) &&
        (overflow === 'hidden' || overflow === 'clip') &&
        over > 1;
      if (
        cuts(style.overflowX, element.scrollWidth - element.clientWidth) ||
        cuts(style.overflowY, element.scrollHeight - element.clientHeight)
      ) {
        faults.push(`clipped ${label(element)}`);
      }
      if (!element.matches('a[href], button, input, summary, [tabindex="0"]')) continue;
      // The skip link waits above the window until it is focused, so it is measured that way.
      if (element instanceof HTMLAnchorElement && element.hash === '#content') element.focus();
      element.scrollIntoView({ block: 'center', inline: 'nearest', behavior: 'instant' });
      const box = element.getBoundingClientRect();
      const hit = document.elementFromPoint(box.x + box.width / 2, box.y + box.height / 2);
      if (!inside(box) || !hit || !(element.contains(hit) || hit.contains(element))) {
        faults.push(`cannot reach ${label(element)}`);
      }
    }
    return faults;
  });
}
