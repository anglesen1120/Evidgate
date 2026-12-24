import { DOCUMENT } from '@angular/common';
import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import {
  ManualRunShortcutPreference,
  SHORTCUT_STORAGE_KEY,
  shortcutFor,
  type ShortcutEvent,
} from './manual-run-shortcuts';

function ev(key: string, extra: Partial<ShortcutEvent> = {}): ShortcutEvent {
  return {
    key,
    ctrlKey: false,
    metaKey: false,
    altKey: false,
    shiftKey: false,
    repeat: false,
    target: null,
    ...extra,
  };
}

describe('manual-run shortcut mapping', () => {
  it('maps the result, navigation, note and attach keys', () => {
    expect(shortcutFor(ev('p'))).toEqual({ kind: 'record', status: 'passed' });
    expect(shortcutFor(ev('f'))).toEqual({ kind: 'record', status: 'failed' });
    expect(shortcutFor(ev('b'))).toEqual({ kind: 'record', status: 'blocked' });
    expect(shortcutFor(ev('s'))).toEqual({ kind: 'record', status: 'skipped' });
    expect(shortcutFor(ev('j'))).toEqual({ kind: 'next' });
    expect(shortcutFor(ev('k'))).toEqual({ kind: 'previous' });
    expect(shortcutFor(ev('u'))).toEqual({ kind: 'next-without-result' });
    expect(shortcutFor(ev('n'))).toEqual({ kind: 'note' });
    expect(shortcutFor(ev('a'))).toEqual({ kind: 'attach' });
    expect(shortcutFor(ev('x'))).toBeNull();
  });

  it('ignores off, modifiers, repeat, composition, overlays, summary and the narrow list', () => {
    expect(shortcutFor(ev('p'), { enabled: false })).toBeNull();
    expect(shortcutFor(ev('p', { ctrlKey: true }))).toBeNull();
    expect(shortcutFor(ev('p', { metaKey: true }))).toBeNull();
    expect(shortcutFor(ev('p', { altKey: true }))).toBeNull();
    expect(shortcutFor(ev('p', { shiftKey: true }))).toBeNull();
    expect(shortcutFor(ev('p', { repeat: true }))).toBeNull();
    expect(shortcutFor(ev('p', { isComposing: true }))).toBeNull();
    expect(shortcutFor(ev('p'), { summary: true })).toBeNull();
    expect(shortcutFor(ev('p'), { narrowList: true })).toBeNull();
    expect(shortcutFor(ev('p'), { overlay: true })).toBeNull();
  });

  it('ignores an input, textarea, select or contenteditable target', () => {
    for (const tag of ['input', 'textarea', 'select']) {
      const target = document.createElement(tag);
      expect(shortcutFor(ev('p', { target }))).toBeNull();
    }
    const editable = document.createElement('div');
    editable.setAttribute('contenteditable', 'true');
    const inner = document.createElement('span');
    editable.appendChild(inner);
    expect(shortcutFor(ev('p', { target: inner }))).toBeNull();
  });

  it('ignores a target inside a dialog, alertdialog, menu or listbox', () => {
    for (const role of ['dialog', 'alertdialog', 'menu', 'listbox']) {
      const overlay = document.createElement('div');
      overlay.setAttribute('role', role);
      const button = document.createElement('button');
      overlay.appendChild(button);
      expect(shortcutFor(ev('j', { target: button }))).toBeNull();
    }
  });

  it('ignores result, note and attach when the run cannot record, but keeps navigation', () => {
    const scope = { canRecord: false };
    expect(shortcutFor(ev('p'), scope)).toBeNull();
    expect(shortcutFor(ev('n'), scope)).toBeNull();
    expect(shortcutFor(ev('a'), scope)).toBeNull();
    expect(shortcutFor(ev('j'), scope)).toEqual({ kind: 'next' });
    expect(shortcutFor(ev('k'), scope)).toEqual({ kind: 'previous' });
    expect(shortcutFor(ev('u'), scope)).toEqual({ kind: 'next-without-result' });
  });
});

describe('ManualRunShortcutPreference', () => {
  afterEach(() => {
    localStorage.clear();
    TestBed.resetTestingModule();
  });

  it('defaults on, stores only the on/off flag and reloads it', () => {
    TestBed.configureTestingModule({ providers: [provideZonelessChangeDetection()] });
    const preference = TestBed.inject(ManualRunShortcutPreference);
    expect(preference.enabled()).toBe(true);
    preference.set(false);
    expect(preference.enabled()).toBe(false);
    expect(localStorage.getItem(SHORTCUT_STORAGE_KEY)).toBe('off');

    TestBed.resetTestingModule();
    TestBed.configureTestingModule({ providers: [provideZonelessChangeDetection()] });
    const reopened = TestBed.inject(ManualRunShortcutPreference);
    expect(reopened.enabled()).toBe(false);
    reopened.set(true);
    expect(localStorage.getItem(SHORTCUT_STORAGE_KEY)).toBe('on');
  });

  it('keeps the choice for the visit when storage is denied', () => {
    const deniedStorage = {
      getItem: () => {
        throw new Error('denied');
      },
      setItem: () => {
        throw new Error('denied');
      },
    };
    const fakeDocument = { defaultView: { localStorage: deniedStorage } } as unknown as Document;
    TestBed.configureTestingModule({
      providers: [provideZonelessChangeDetection(), { provide: DOCUMENT, useValue: fakeDocument }],
    });
    const preference = TestBed.inject(ManualRunShortcutPreference);
    expect(preference.enabled()).toBe(true);
    expect(() => preference.set(false)).not.toThrow();
    expect(preference.enabled()).toBe(false);
  });
});
