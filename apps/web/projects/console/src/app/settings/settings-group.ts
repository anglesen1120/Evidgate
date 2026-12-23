// What one settings screen must know about its group. Screen, store, history, conflict handling and
// the revision dialog are shared, so a further group is a descriptor plus a route.

import { InjectionToken } from '@angular/core';
import { escapeFormatChars } from '@web/shared/ui/values/ref-name-display';

/** A whole-number field: the only kind a group has today. */
export interface SettingsField {
  readonly name: string;
  readonly label: string;
  readonly hint: string;
  /** Said for a value outside the range, whether the console or the server refuses it. */
  readonly invalid: string;
  readonly min: number;
  readonly max: number;
}

export interface SettingsGroup {
  readonly id: string;
  readonly title: string;
  readonly description: string;
  readonly changeColumn: string;
  readonly fields: readonly SettingsField[];
  published(revision: number, values: Readonly<Record<string, unknown>>): string;
}

export const SETTINGS_GROUP = new InjectionToken<SettingsGroup>('console settings group');

/** A stored value as text; anything a field cannot hold reads as absent. */
export function fieldText(value: unknown): string {
  if (typeof value === 'number' || typeof value === 'boolean') return String(value);
  return typeof value === 'string' ? escapeFormatChars(value) : '';
}
