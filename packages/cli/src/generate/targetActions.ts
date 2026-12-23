// The live checks and the one live action of an element step. A Playwright failure here
// (wrong element kind, missing option, a state that did not change, a strict-mode clash) means
// only that this step cannot be bound; it is never an error that carries the element's markup.
import type { Locator as PlaywrightLocator } from '@playwright/test';

import { CliError } from '../errors.js';
import { capError } from './sessionDeadline.js';
import type { Action } from './stepRules.js';
import type { ExplorationSession } from './types.js';

/** Upper bound of a live check, fill, select or hover, so a stuck control cannot use the whole session. */
export const ACTION_TIMEOUT_MS = 5000;

/**
 * Returns false for a refusal of this step; rethrows what ends the session: a CliError, a
 * closed page or browser, or an expired deadline.
 */
export function refusal(session: ExplorationSession, error: unknown): false {
  if (error instanceof CliError) throw error;
  if (session.remainingMs() <= 1) throw capError('seconds');
  const page = session.page;
  if (page.isClosed() || page.context().browser()?.isConnected() === false) throw error;
  return false;
}

export async function checkTarget(
  session: ExplorationSession,
  handle: PlaywrightLocator,
  action: Action,
  timeout: number,
): Promise<boolean> {
  try {
    if (!(await handle.isEnabled({ timeout }))) return false;
    if (action.kind === 'fill' && !(await handle.isEditable({ timeout }))) return false;
    switch (action.kind) {
      case 'check':
        await handle.check({ trial: true, timeout });
        break;
      case 'uncheck':
        await handle.uncheck({ trial: true, timeout });
        break;
      case 'hover':
        await handle.hover({ trial: true, timeout });
        break;
      default:
        await handle.click({ trial: true, timeout });
        break;
    }
  } catch (error) {
    return refusal(session, error);
  }
  return true;
}

export async function performAction(
  session: ExplorationSession,
  handle: PlaywrightLocator,
  action: Action,
): Promise<boolean> {
  const timeout = Math.min(ACTION_TIMEOUT_MS, session.remainingMs());
  try {
    switch (action.kind) {
      case 'click':
        // A click waits for the navigation it starts, which can be slow: the trial click
        // already proved the control is actionable, so only the session budget bounds it.
        await handle.click({ timeout: session.remainingMs() });
        break;
      case 'check':
        await handle.check({ timeout });
        break;
      case 'uncheck':
        await handle.uncheck({ timeout });
        break;
      case 'hover':
        await handle.hover({ timeout });
        break;
      case 'fill':
        await handle.fill(action.value, { timeout });
        break;
      case 'select':
        await handle.selectOption(action.value, { timeout });
        break;
    }
  } catch (error) {
    return refusal(session, error);
  }
  return true;
}

export type InputType =
  { readonly readable: true; readonly type: string | null } | { readonly readable: false };

/** A failed read is its own result: it must not look like an input without a type attribute. */
export async function inputType(
  session: ExplorationSession,
  handle: PlaywrightLocator,
  timeout: number,
): Promise<InputType> {
  try {
    return { readable: true, type: await handle.getAttribute('type', { timeout }) };
  } catch (error) {
    refusal(session, error);
    return { readable: false };
  }
}
