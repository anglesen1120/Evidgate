import { inject } from '@angular/core';
import { signalStore, withMethods, withProps } from '@ngrx/signals';
import type { TestReportSummaryDto } from '@evidgate/sdk';
import { ReportsDataService } from '../../../core/data/reports-data.service';
import { REPORT_HISTORY_COPY } from './report-history.copy';
import { withReportPages } from './report-pages.feature';

export const ReportHistoryStore = signalStore(
  withReportPages<TestReportSummaryDto>((row) => row.report_id, REPORT_HISTORY_COPY),
  withProps(() => ({ _data: inject(ReportsDataService) })),
  withMethods((store) => ({
    async open(project: string | null): Promise<void> {
      await store.openPages(
        project === null
          ? null
          : {
              key: project,
              read: (query, signal) => store._data.listReports(project, query, signal),
            },
      );
    },
  })),
);
