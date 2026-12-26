// A run's raw reports and how each one compares with what the platform counted.

import { inject, Injectable } from '@angular/core';
import {
  getReportComparison,
  listRunReports,
  type GetReportComparisonData,
  type ListRunReportsData,
  type ReportComparison,
  type RunReportPage,
} from '@evidgate/sdk';

import { ApiGateway } from '../http/api-gateway';

type ReportListQuery = NonNullable<ListRunReportsData['query']>;
type ReportComparisonQuery = NonNullable<GetReportComparisonData['query']>;

@Injectable({ providedIn: 'root' })
export class ReportComparisonDataService {
  private readonly gateway = inject(ApiGateway);

  /** One page of a run's reports, newest first (`GET /v1/runs/{r}/reports`). */
  listReports(runId: string, query: ReportListQuery = {}): Promise<RunReportPage> {
    return this.gateway.call((client) => listRunReports({ client, path: { r: runId }, query }));
  }

  /** One page of a report's cases with its report-level counts and codes. */
  getComparison(
    runId: string,
    reportId: string,
    query: ReportComparisonQuery = {},
  ): Promise<ReportComparison> {
    return this.gateway.call((client) =>
      getReportComparison({ client, path: { r: runId, report_id: reportId }, query }),
    );
  }
}
