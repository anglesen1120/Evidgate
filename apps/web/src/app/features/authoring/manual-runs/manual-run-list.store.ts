// The manual-run list: one keyset page at a time, newest first, no request per row. The paging
// rules (subject switch abort, stale-answer drop, retry wait, cursor loop refusal) are the shared
// report-pages feature; this store only binds the manual-run read and its own copy.
import { computed, inject } from '@angular/core';
import { signalStore, withComputed, withMethods, withProps } from '@ngrx/signals';
import type { ManualRunSummaryDto } from '@evidgate/sdk';

import { ManualRunsDataService } from '../../../core/data/manual-runs-data.service';
import { withReportPages } from '../reports/report-pages.feature';
import type { Load } from './manual-run.model';
import { MANUAL_RUN_LIST_COPY } from './manual-runs.copy';

export const ManualRunListStore = signalStore(
  withReportPages<ManualRunSummaryDto>((row) => row.run_id, MANUAL_RUN_LIST_COPY),
  withProps(() => ({ _data: inject(ManualRunsDataService) })),
  withComputed((store) => ({
    status: computed<Load>(() => store.phase()),
  })),
  withMethods((store) => ({
    /** Opens the list of one project; `null` drops what is shown and any read in flight. */
    async open(projectId: string | null): Promise<void> {
      await store.openPages(
        projectId === null
          ? null
          : {
              key: projectId,
              read: (query, signal) => store._data.list(projectId, query, signal),
            },
      );
    },
  })),
);
