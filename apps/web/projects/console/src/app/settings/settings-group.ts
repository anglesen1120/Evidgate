// What one settings screen must know about its group. Screen, store, history, conflict handling and
// the revision dialog are shared, so a further group is a descriptor plus a route.

import { InjectionToken } from '@angular/core';
import { escapeFormatChars } from '@web/shared/ui/values/ref-name-display';

import type { CurrentSettings, OperatorApi } from '../api/operator-api';
import type { SettingsView } from '../api/operator-wire';

interface FieldCopy {
  readonly name: string;
  readonly label: string;
  /** Said for a value the field does not accept, whether the console or the server refuses it. */
  readonly invalid: string;
  readonly hint?: string;
  /** The row's name in a conflict comparison, where `label` alone would be ambiguous. */
  readonly rowLabel?: string;
  /** The text for a refusal reason this field words itself; `null` leaves it to `invalid`. */
  refusal?(reason: string): string | null;
}

export type SettingsField = FieldCopy &
  (
    | {
        readonly kind: 'number';
        readonly min: number;
        readonly max: number;
        /** A stored number that means nothing is set: the input is empty and `label` stands for it. */
        readonly unset?: { readonly from: number; readonly label: string };
      }
    /** Text without spaces or control characters, such as an identifier. */
    | { readonly kind: 'text' }
    /** One line that may hold spaces, such as a sender with a display name. */
    | { readonly kind: 'line' }
    /** A switch, held in the draft as `true` or `false`; `on` and `off` name the two values. */
    | { readonly kind: 'boolean'; readonly on: string; readonly off: string }
    /** The one value the server takes: shown as `shown`, never edited, sent as stored. */
    | { readonly kind: 'fixed'; readonly shown: string }
    /** One of the values the server offers; without any, the stored value can only be kept. */
    | {
        readonly kind: 'choice';
        readonly choices: () => readonly string[];
        readonly placeholder: string;
        /** Says a value in use is no longer offered. */
        readonly outside: (value: string) => string;
        readonly fixed: string;
      }
  );

export interface SettingsSecret {
  readonly name: string;
  readonly label: string;
  /** Set when the first save needs a value; said when it has none. */
  readonly required?: string;
  /** What publishing a typed value changes; the operator confirms it before anything is sent. */
  readonly consent: { readonly title: string; readonly body: string };
  /** The text for a refusal reason this slot words itself; `null` leaves it to the shared text. */
  refusal?(reason: string): string | null;
}

export interface PublishedNotice {
  readonly heading: string;
  readonly body: string;
}

/** A question the operator answers before a publish is sent. */
export interface Confirmation {
  readonly title: string;
  /** What publishing changes. */
  readonly body: string;
  readonly confirmLabel: string;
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
  /**
   * Set for a group whose publish is confirmed for what it changes, asked only about a form that
   * passed validation. `null` publishes without asking. A typed secret brings its own `consent`.
   */
  confirmation?(view: SettingsView, draft: Readonly<Record<string, string>>): Confirmation | null;
  /** Set for a group whose publish has a route of its own. */
  write?(
    api: OperatorApi,
    fields: Readonly<Record<string, unknown>>,
    etag: string,
  ): Promise<CurrentSettings>;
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
  return typeof value === 'number' || typeof value === 'string' || typeof value === 'boolean'
    ? String(value)
    : '';
}

/** The fields an operator can change. */
export function editableFields(group: SettingsGroup): readonly SettingsField[] {
  return group.fields.filter((field) => field.kind !== 'fixed');
}

function isUnset(field: SettingsField, value: unknown): boolean {
  return (
    field.kind === 'number' &&
    field.unset !== undefined &&
    typeof value === 'number' &&
    value >= field.unset.from
  );
}

/** A field's stored value as text to show, naming the number that means nothing is set. */
export function shownValue(field: SettingsField, value: unknown): string {
  if (field.kind === 'number' && field.unset && isUnset(field, value)) return field.unset.label;
  if (field.kind === 'boolean' && typeof value === 'boolean') return value ? field.on : field.off;
  return fieldText(value);
}

/** A typed value as text to show. */
export function shownDraft(field: SettingsField, draft: string): string {
  return field.kind === 'boolean' ? shownValue(field, draft === 'true') : escapeFormatChars(draft);
}

/** A field's stored value as its input holds it. */
export function draftValue(field: SettingsField, value: unknown): string {
  return isUnset(field, value) ? '' : fieldDraft(value);
}

/** What publishing sends for a field, from the typed `draft` and the `stored` value. */
export function sentValue(field: SettingsField, draft: string, stored: unknown): unknown {
  if (field.kind === 'number') return Number(draft);
  if (field.kind === 'boolean') return draft === 'true';
  if (field.kind === 'fixed') return stored;
  // With nothing to choose from, the server takes only the stored value back, even a blank one.
  return field.kind === 'choice' && field.choices().length === 0 ? stored : draft;
}

/** What is in force for a field: the applied value where the server names one. */
export function inForce(view: SettingsView | undefined, name: string): unknown {
  const applied = view?.applied[name];
  return applied ? applied.value : view?.fields[name];
}

export function accepts(field: SettingsField, draft: string): boolean {
  if (field.kind === 'text') return draft !== '' && !/[\s\p{Cc}]/u.test(draft);
  if (field.kind === 'line') return draft.trim() !== '' && !/\p{Cc}/u.test(draft);
  if (field.kind === 'boolean') return draft === 'true' || draft === 'false';
  if (field.kind === 'fixed') return true;
  if (field.kind === 'choice') {
    const choices = field.choices();
    return choices.length === 0 || choices.includes(draft);
  }
  return /^\d+$/.test(draft) && Number(draft) >= field.min && Number(draft) <= field.max;
}
