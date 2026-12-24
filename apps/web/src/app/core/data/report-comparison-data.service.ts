// A run's raw reports and how each one compares with what the platform counted, plus the raw bytes
// of one report behind the artifact download gate.

import { inject, Injectable } from '@angular/core';
import {
  getArtifactDownloadUrl,
  getReportComparison,
  listRunReports,
  type DownloadUrlResponse,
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

  /** A short-lived storage URL; the server applies the permission and the sensitivity gate. */
  getDownloadUrl(artifactId: string): Promise<DownloadUrlResponse> {
    return this.gateway.call((client) =>
      getArtifactDownloadUrl({ client, path: { a: artifactId } }),
    );
  }
}
