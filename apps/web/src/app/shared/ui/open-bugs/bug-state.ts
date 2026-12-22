import type { TrackerBugDto } from '@evidgate/sdk';
import type { StatusTone } from '../chips/status-pill.component';
import { BUG_STATE_LABELS } from './open-bugs.copy';

export interface BugState {
  readonly tone: StatusTone;
  readonly label: string;
}

/** An unreported state is shown as unknown, never as confirmed open. */
export function bugStateOf(bug: TrackerBugDto): BugState {
  if (bug.is_open === true) return { tone: 'info', label: BUG_STATE_LABELS.open };
  if (bug.is_open === false) return { tone: 'neutral', label: BUG_STATE_LABELS.closed };
  return { tone: 'neutral', label: BUG_STATE_LABELS.unknown };
}
