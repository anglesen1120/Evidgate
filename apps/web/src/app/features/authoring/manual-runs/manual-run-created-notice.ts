// The "run started" line a new run arrives with, carried in the history entry's state.
import { computed, signal } from '@angular/core';

import { startedText } from './manual-run.copy';
import type { ManualRunAnnouncement } from './manual-run.model';
import { createdRunFrom } from './manual-run-page.text';

/** What ends the arrival: the first change to the run, by this person or under them. */
const FIRST_ACTIONS: readonly ManualRunAnnouncement['kind'][] = [
  'saved',
  'bound',
  'closed',
  'run-closed',
];

export function endsArrival(announcement: ManualRunAnnouncement): boolean {
  return FIRST_ACTIONS.includes(announcement.kind);
}

export class CreatedNotice {
  private readonly run;
  /** The page was opened by a create: read once, before any query change replaces the state. */
  readonly arrived: boolean;
  readonly shown = computed(() => this.run() !== null);
  readonly line = computed(() => {
    const run = this.run();
    return run ? startedText(run.caseCount, run.retired, run.notApproved) : '';
  });

  constructor(private readonly history: History | undefined) {
    this.run = signal(createdRunFrom(history?.state as unknown));
    this.arrived = this.run() !== null;
  }

  /** For good: a reload of the same history entry does not bring the line back. */
  drop(): void {
    this.run.set(null);
    const state = this.history?.state as object | null | undefined;
    this.history?.replaceState({ ...state, created: undefined }, '');
  }
}
