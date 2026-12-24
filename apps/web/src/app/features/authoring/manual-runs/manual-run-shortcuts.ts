// Single-key shortcuts of the run page (design §7): a pure mapping from a key event to one
// command, plus the one stored preference — on or off — in localStorage. Every action also has
// a button, and the keys are shown beside it while they are on (WCAG 2.1.4).
import { DOCUMENT } from '@angular/common';
import { Injectable, inject, signal } from '@angular/core';

import type { ResultStatus } from './manual-run.model';

/** The flag's storage key; its value is `'on'` or `'off'`, absent means on. */
export const SHORTCUT_STORAGE_KEY = 'evidgate-manual-run-shortcuts';

/** The single keys shown beside the controls and listed in the shortcut help (design §7). */
export const KEY_LABELS = {
  passed: 'P',
  failed: 'F',
  blocked: 'B',
  skipped: 'S',
  next: 'J',
  previous: 'K',
  nextOpen: 'U',
  note: 'N',
  attach: 'A',
} as const;

export type Command =
  | { readonly kind: 'record'; readonly status: ResultStatus }
  | { readonly kind: 'next' }
  | { readonly kind: 'previous' }
  | { readonly kind: 'next-without-result' }
  | { readonly kind: 'note' }
  | { readonly kind: 'attach' };

/** What the page knows about its state that decides whether a key acts. */
export interface ShortcutScope {
  /** The visitor's preference; off hides the keys and ignores them all. */
  readonly enabled: boolean;
  /** False when read-only, closed, sending or unconfirmed: result, N and A are ignored. */
  readonly canRecord: boolean;
  /** The Summary tab is open. */
  readonly summary: boolean;
  /** At 390 the case list view is showing (no case is being read). */
  readonly narrowList: boolean;
  /** Any open dialog, menu or listbox is on the page, outside the event target's ancestry. */
  readonly overlay: boolean;
}

export interface ShortcutEvent {
  readonly key: string;
  readonly ctrlKey: boolean;
  readonly metaKey: boolean;
  readonly altKey: boolean;
  readonly shiftKey: boolean;
  readonly repeat: boolean;
  readonly isComposing?: boolean;
  readonly target: EventTarget | null;
}

const STATUS_KEYS: Readonly<Record<string, ResultStatus>> = {
  p: 'passed',
  f: 'failed',
  b: 'blocked',
  s: 'skipped',
};

const EDITABLE_TAGS = ['INPUT', 'TEXTAREA', 'SELECT'];
const OVERLAY_SELECTOR = '[role="dialog"], [role="alertdialog"], [role="menu"], [role="listbox"]';

/** True when the event target is a text field or any element inside an editable region. */
export function isEditableTarget(target: EventTarget | null): boolean {
  if (!(target instanceof Element)) return false;
  if (EDITABLE_TAGS.includes(target.tagName)) return true;
  const editable = target.closest('[contenteditable=""], [contenteditable="true"]');
  return editable !== null || (target as HTMLElement).isContentEditable === true;
}

/** True when the event target sits inside a dialog, menu or listbox. */
export function isOverlayTarget(target: EventTarget | null): boolean {
  return target instanceof Element && target.closest(OVERLAY_SELECTOR) !== null;
}

/** True when the document holds an open dialog, menu or listbox that took focus away. */
export function hasOpenOverlay(document: Document): boolean {
  return document.querySelector(OVERLAY_SELECTOR) !== null;
}

const DEFAULT_SCOPE: ShortcutScope = {
  enabled: true,
  canRecord: true,
  summary: false,
  narrowList: false,
  overlay: false,
};

/**
 * Maps one keydown to one command, or null when the event must be left alone: off, a modifier
 * (Ctrl, Meta, Alt or Shift), an auto-repeat, an IME composition, a text field or editable
 * target, inside a dialog/menu/listbox, the Summary tab, the narrow list view, or — for the
 * result, note and attach keys — a read-only, closed, sending or unconfirmed run.
 */
export function shortcutFor(
  event: ShortcutEvent,
  scope: Partial<ShortcutScope> = {},
): Command | null {
  const state = { ...DEFAULT_SCOPE, ...scope };
  if (!state.enabled) return null;
  if (event.ctrlKey || event.metaKey || event.altKey || event.shiftKey) return null;
  if (event.repeat || event.isComposing === true) return null;
  if (state.summary || state.narrowList || state.overlay) return null;
  if (isEditableTarget(event.target) || isOverlayTarget(event.target)) return null;
  if (event.key.length !== 1) return null;
  const key = event.key.toLowerCase();
  const status = STATUS_KEYS[key];
  if (status !== undefined) {
    return state.canRecord ? { kind: 'record', status } : null;
  }
  switch (key) {
    case 'j':
      return { kind: 'next' };
    case 'k':
      return { kind: 'previous' };
    case 'u':
      return { kind: 'next-without-result' };
    case 'n':
      return state.canRecord ? { kind: 'note' } : null;
    case 'a':
      return state.canRecord ? { kind: 'attach' } : null;
    default:
      return null;
  }
}

const ON = 'on';
const OFF = 'off';

/**
 * The visitor's on/off choice for the single-key shortcuts. It is the only stored value of the
 * screens; storage can be denied, in which case the choice lasts for the visit.
 */
@Injectable({ providedIn: 'root' })
export class ManualRunShortcutPreference {
  private readonly document = inject(DOCUMENT);
  private readonly value = signal(true);
  readonly enabled = this.value.asReadonly();

  constructor() {
    try {
      const stored = this.document.defaultView?.localStorage.getItem(SHORTCUT_STORAGE_KEY);
      if (stored === OFF) this.value.set(false);
    } catch {
      // Storage can be denied; the toggle still works for this visit.
    }
  }

  set(enabled: boolean): void {
    this.value.set(enabled);
    try {
      this.document.defaultView?.localStorage.setItem(SHORTCUT_STORAGE_KEY, enabled ? ON : OFF);
    } catch {
      // Persistence is optional; the toggle still works for this visit.
    }
  }
}
