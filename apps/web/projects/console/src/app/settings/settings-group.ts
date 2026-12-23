// What one settings screen must know about its group. Screen, store, history, conflict handling and
// the revision dialog are shared, so a further group is a descriptor plus a route.

import { InjectionToken } from '@angular/core';
import { escapeFormatChars } from '@web/shared/ui/values/ref-name-display';

import type { SettingsView } from '../api/operator-wire';

interface FieldCopy {
  readonly name: string;
  readonly label: string;
  /** Said for a value the field does not accept, whether the console or the server refuses it. */
  readonly invalid: string;
  readonly hint?: string;
  /** The row's name in a conflict comparison, where `label` alone would be ambiguous. */
  readonly rowLabel?: string;
}

export type SettingsField = FieldCopy &
  (
    | { readonly kind: 'number'; readonly min: number; readonly max: number }
    /** Text without spaces or control characters, such as an identifier. */
    | { readonly kind: 'text' }
  );

export interface SettingsSecret {
  readonly name: string;
  readonly label: string;
  /** Set when the first save needs a value; said when it has none. */
  readonly required?: string;
}

export interface PublishedNotice {
  readonly heading: string;
  readonly body: string;
}

export interface SettingsGroup {
  readonly id: string;
  /** Keeps element ids apart when one screen shows several groups. */
  readonly anchor: string;
  readonly title: string;
  readonly description: string;
  readonly changeColumn: string;
  readonly fields: readonly SettingsField[];
  readonly secrets?: readonly SettingsSecret[];
  readonly formTitle: string;
  readonly publishLabel: string;
  /** Names the group in banners and headings when the screen shows more than one. */
  readonly context?: string;
  /** Says under each field whether its value comes from the deployment or a revision. */
  readonly namesSource?: boolean;
  /** Said on a group with nothing to keep secret. */
  readonly footnote?: string;
  /** Said while nothing is configured; afterwards the form names the active revision instead. */
  readonly firstSaveNote?: string;
  published(revision: number, values: Readonly<Record<string, unknown>>): PublishedNotice;
}

export const SETTINGS_GROUP = new InjectionToken<SettingsGroup>('console settings group');

export function fieldId(group: SettingsGroup, name: string): string {
  return `settings-field-${group.anchor}-${name}`;
}

/** A stored value as text to show; anything a field cannot hold reads as absent. */
export function fieldText(value: unknown): string {
  if (typeof value === 'number' || typeof value === 'boolean') return String(value);
  return typeof value === 'string' ? escapeFormatChars(value) : '';
}

/** A stored value as the input holds it, unescaped so that publishing sends it back unchanged. */
export function fieldDraft(value: unknown): string {
  return typeof value === 'number' || typeof value === 'string' ? String(value) : '';
}

/** What is in force for a field: the applied value where the server names one. */
export function inForce(view: SettingsView | undefined, name: string): unknown {
  const applied = view?.applied[name];
  return applied ? applied.value : view?.fields[name];
}

export function accepts(field: SettingsField, draft: string): boolean {
  if (field.kind === 'text') return draft !== '' && !/[\s\p{Cc}]/u.test(draft);
  return /^\d+$/.test(draft) && Number(draft) >= field.min && Number(draft) <= field.max;
}
