// The sample step's run is the project's oldest run that was not canceled. The resume read and the
// step that watches the run both choose it here, so they cannot disagree.

import type { RunPage, RunStateDto, RunSummary } from '@evidgate/sdk';

export const SAMPLE_RUN_PAGE_SIZE = 50;
/** Bounds one selection; a project with more canceled runs than this keeps waiting. */
export const SAMPLE_RUN_PAGE_CAP = 4;

export interface SampleRunReads {
  /** One page of the project's runs, oldest first. */
  list(query: { limit: number; cursor?: string }): Promise<RunPage>;
  get(runId: string): Promise<RunStateDto>;
  /** True once nobody wants the answer; nothing more is asked for then. */
  abandoned?(): boolean;
}

export interface SampleRunSelection {
  readonly run: RunStateDto | null;
  /** No run was chosen and at least one canceled run was passed over. */
  readonly canceled: boolean;
}

/** A run that turned canceled is no longer the sample run. */
export function sampleRunSelection(run: RunStateDto): SampleRunSelection {
  return run.state === 'canceled' ? { run: null, canceled: true } : { run, canceled: false };
}

export async function selectSampleRun(reads: SampleRunReads): Promise<SampleRunSelection> {
  let cursor: string | null = null;
  let canceled = false;
  for (let page = 0; page < SAMPLE_RUN_PAGE_CAP; page += 1) {
    const { items, next_cursor }: RunPage = await reads.list(
      cursor === null ? { limit: SAMPLE_RUN_PAGE_SIZE } : { limit: SAMPLE_RUN_PAGE_SIZE, cursor },
    );
    if (reads.abandoned?.()) break;
    const oldest = pickOldestRun(items.filter((item) => item.state !== 'canceled'));
    if (oldest !== null) return sampleRunSelection(await reads.get(oldest.run_id));
    canceled ||= items.length > 0;
    cursor = next_cursor;
    if (cursor === null) break;
  }
  return { run: null, canceled };
}

/**
 * The server orders `(created_at, id)` ascending, so the first row is normally the oldest; choosing
 * explicitly keeps that true of any page, and `<` keeps the cursor order on an equal `created_at`.
 */
function pickOldestRun(items: readonly RunSummary[]): RunSummary | null {
  let oldest: RunSummary | null = null;
  for (const item of items) {
    if (oldest === null || item.created_at < oldest.created_at) oldest = item;
  }
  return oldest;
}
