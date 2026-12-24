import { InjectionToken, type Type } from '@angular/core';
import type { HlmDialogService } from '@evidgate/ui/dialog';
import type { AttemptRow } from '../../../run/attempt-summary';

/**
 * What an attempt action leaves behind: the inspector closes with it, then the page runs it once no
 * dialog is on screen. It returns the handle that closes whatever it opened.
 */
export type AttemptFollowUp = (
  dialogs: HlmDialogService,
  returnFocus: HTMLElement | null,
  refresh: () => void,
) => { close(): void };

export interface AttemptAction {
  /** Rendered in the inspector footer with the inputs `runId` and `attempt`. */
  readonly footer: Type<unknown>;
  offered(attempt: AttemptRow): boolean;
}

/**
 * Absent unless a route provides it, so a screen without the feature neither renders nor loads it.
 */
export const ATTEMPT_ACTION = new InjectionToken<AttemptAction>('ATTEMPT_ACTION');
