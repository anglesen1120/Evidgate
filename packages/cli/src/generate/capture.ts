// What one exploration keeps of the pages it bound steps on: the masked outline of every
// distinct page state and, only where the server allows it, a screenshot with every form field
// covered. Nothing here may fail the run or change a step: a page that cannot be captured in
// its small share of the session is only counted.
import type { Frame } from '@playwright/test';

import { canonicalizeJson } from '../canonical.js';
import { outlineDocument } from '../outline/ariaSnapshot.js';
import { redact, redacted } from '../redact.js';
import {
  MAX_SCRIPT_FILES,
  MAX_SESSION_SCREENSHOTS,
  type CaptureAllowance,
  type CaptureOutcome,
  type CapturedFile,
} from './captureTypes.js';
import type { ExplorationSession } from './types.js';

/** The most one page's capture takes, and the share of the session's rest it never passes. */
const CAPTURE_TIMEOUT_MS = 5000;
const CAPTURE_SHARE = 4;

/** Everything a person types into or chooses from, in any frame and open shadow root. */
export const FIELD_SELECTOR = [
  'input',
  'textarea',
  'select',
  '[contenteditable]:not([contenteditable="false" i])',
  ...[
    'textbox',
    'combobox',
    'spinbutton',
    'searchbox',
    'slider',
    'listbox',
    'checkbox',
    'radio',
    'switch',
  ].map((role) => `[role~="${role}" i]`),
].join(', ');

const TOOLS = { redact, canonicalize: canonicalizeJson, mask: redacted };

/** What the binding engine tells the capture. Neither call ever throws. */
export interface StepCapture {
  /** A value of the case: no outline taken from here on may repeat it. */
  withhold(value: string): void;
  /** The live page of a step whose check passed, before the step's action. */
  step(session: ExplorationSession, stepNo: number): Promise<void>;
}

interface PageState {
  readonly stepNos: number[];
  screenshot?: Buffer;
  /** Set when the session had no screenshot left for this state. */
  overLimit?: boolean;
}

/** The time one page's capture still has; throws once it is spent. */
type Budget = () => number;

function budgetOf(session: ExplorationSession): Budget {
  const total = Math.min(CAPTURE_TIMEOUT_MS, Math.floor(session.remainingMs() / CAPTURE_SHARE));
  const endsAt = Date.now() + total;
  return () => {
    const left = endsAt - Date.now();
    // Playwright reads a timeout of 0 as "no timeout".
    if (left < 1) throw new Error('capture budget spent');
    return left;
  };
}

/** For the calls Playwright gives no timeout. */
async function within<T>(budget: Budget, work: Promise<T>): Promise<T> {
  let timer: NodeJS.Timeout | undefined;
  const expired = new Promise<never>((_resolve, reject) => {
    timer = setTimeout(() => reject(new Error('capture budget spent')), budget());
  });
  try {
    return await Promise.race([work, expired]);
  } finally {
    clearTimeout(timer);
  }
}

function decoded(value: string): string {
  try {
    return decodeURIComponent(value);
  } catch {
    return value;
  }
}

/** The values of a query string, both as decoded and as written. */
function addPairValues(into: Set<string>, query: string): void {
  for (const value of new URLSearchParams(query).values()) into.add(value);
  for (const pair of query.split('&')) {
    const at = pair.indexOf('=');
    if (at >= 0) into.add(pair.slice(at + 1));
  }
}

function addAddressValues(into: Set<string>, frame: Pick<Frame, 'url'>): void {
  const url = new URL(frame.url());
  addPairValues(into, url.search.slice(1));
  const fragment = url.hash.slice(1);
  into.add(fragment);
  into.add(decoded(fragment));
  // A fragment that is a query itself (`#token=x`), and a route's query (`#/invite?token=x`).
  addPairValues(into, fragment);
  addPairValues(into, fragment.slice(fragment.indexOf('?') + 1));
}

export class PageCapture implements StepCapture {
  private readonly caseValues = new Set<string>();
  /** Keyed by the outline document: that is what makes two pages the same state. */
  private readonly states = new Map<string, PageState>();
  private readonly failed = new Set<number>();
  private screenshots = 0;

  constructor(private readonly allowance: CaptureAllowance) {}

  withhold(value: string): void {
    this.caseValues.add(value);
  }

  async step(session: ExplorationSession, stepNo: number): Promise<void> {
    try {
      const budget = budgetOf(session);
      const document = await this.outline(session, budget);
      let state = this.states.get(document);
      if (state === undefined) {
        state = { stepNos: [] };
        this.states.set(document, state);
      }
      state.stepNos.push(stepNo);
      await this.screenshot(session, state, budget);
    } catch {
      // Raw Playwright errors carry page text: only the count leaves.
      this.failed.add(stepNo);
    }
  }

  private async outline(session: ExplorationSession, budget: Budget): Promise<string> {
    const page = session.page;
    const scope = page.frames().length > 1 ? 'element' : 'page';
    const yaml = await page.ariaSnapshot({ timeout: budget() });
    // Read after the snapshot, so a value the page set while it was taken is dropped too. A
    // failed read throws: without these values the outline is not safe to keep.
    const dropped = new Set(this.caseValues);
    for (const frame of page.frames()) addAddressValues(dropped, frame);
    for (const { value } of await within(budget, page.context().cookies())) {
      dropped.add(value);
      dropped.add(decoded(value));
    }
    const document = outlineDocument({ yaml, scope }, TOOLS, dropped);
    if (document === undefined) throw new Error('no outline');
    return document;
  }

  private async screenshot(
    session: ExplorationSession,
    state: PageState,
    budget: Budget,
  ): Promise<void> {
    if (!this.allowance.screenshot || state.screenshot !== undefined) return;
    const limit = Math.min(this.allowance.max_screenshots, MAX_SESSION_SCREENSHOTS);
    if (this.screenshots >= limit) {
      state.overLimit = true;
      return;
    }
    this.screenshots += 1;
    const page = session.page;
    state.screenshot = await page.screenshot({
      type: 'png',
      mask: page.frames().map((frame) => frame.locator(FIELD_SELECTOR)),
      timeout: budget(),
    });
  }

  /** The files of the steps that ended bound, outlines first; the rest is discarded. */
  outcome(boundSteps: ReadonlySet<number>): CaptureOutcome {
    const outlines: CapturedFile[] = [];
    const screenshots: { bytes: Buffer; stepNos: number[] }[] = [];
    let overLimit = 0;
    for (const [document, state] of this.states) {
      const stepNos = state.stepNos.filter((no) => boundSteps.has(no));
      if (stepNos.length === 0) continue;
      if (this.allowance.a11y_snapshot) {
        outlines.push({ kind: 'a11y_snapshot', bytes: Buffer.from(document, 'utf8'), stepNos });
      }
      if (state.screenshot === undefined) {
        if (state.overLimit === true) overLimit += 1;
        continue;
      }
      // Two states can look alike once the fields are covered: the server keeps one file.
      const bytes = state.screenshot;
      const same = screenshots.find((shot) => shot.bytes.equals(bytes));
      if (same === undefined) screenshots.push({ bytes, stepNos });
      else same.stepNos = [...same.stepNos, ...stepNos].sort((a, b) => a - b);
    }
    return {
      files: [
        ...outlines,
        ...screenshots.map((shot) => ({ kind: 'screenshot' as const, ...shot })),
      ],
      unavailable: [...this.failed].filter((no) => boundSteps.has(no)).length,
      overLimit,
    };
  }
}

/** The files a script may still be sent. */
export function fileLimit(allowance: CaptureAllowance): number {
  return Math.min(allowance.max_files, MAX_SCRIPT_FILES);
}

/** No capture at all when the server allows neither kind. */
export function openCapture(allowance: CaptureAllowance | undefined): PageCapture | undefined {
  if (allowance === undefined || (!allowance.a11y_snapshot && !allowance.screenshot)) {
    return undefined;
  }
  return new PageCapture(allowance);
}
