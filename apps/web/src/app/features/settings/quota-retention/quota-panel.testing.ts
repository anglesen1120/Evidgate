import { ComponentHarness } from '@angular/cdk/testing';
import type { UsageSummaryMetricDto, UsageSummaryProjectDto } from '@evidgate/sdk';

export class QuotaPanelHarness extends ComponentHarness {
  static hostSelector = 'app-quota-panel';
  readonly metrics = this.locatorForAll('[data-quota-metric]');
  readonly pageTitle = this.locatorForOptional('h1#quota-title');
  readonly sectionTitle = this.locatorForOptional('h2#quota-title');
  readonly subsectionTitles = this.locatorForAll('h3');
  readonly metricTerm = this.locatorFor('[data-page-count] dt');
  readonly projectHeading = this.locatorFor('[data-quota-projects] h3');
  readonly projectRows = this.locatorForAll('app-data-table [data-row-id]');
  readonly viewActions = this.locatorForAll('button[data-quota-view]');
  readonly viewIcons = this.locatorForAll('button[data-quota-view] hlm-icon');
  readonly recordedRows = this.locatorForAll('table[aria-labelledby="quota-state-title"] tbody tr');
  readonly pagers = this.locatorForAll('app-data-table-pager');
  readonly pagerNext = this.locatorFor('app-data-table-pager [data-page="next"]');
  readonly pagerPrevious = this.locatorFor('app-data-table-pager [data-page="previous"]');
  readonly pageError = this.locatorForOptional('[data-quota-page-error]');
  readonly retryPage = this.locatorFor('[data-quota-page-error] button');
  readonly sizeTrigger = this.locatorFor('app-data-table-pager hlm-select-trigger button');
  readonly sizeOptions = this.documentRootLocatorFactory().locatorForAll('[role="option"]');
  readonly retry = this.locatorFor('[data-quota-unavailable] button');
  readonly refresh = this.locatorFor('[data-quota-refresh]');
}

export function metric(changes: Partial<UsageSummaryMetricDto> = {}): UsageSummaryMetricDto {
  return {
    metric: 'egress_gb',
    scope: 'tenant',
    used: null,
    limit: null,
    warned_at: null,
    blocked_at: null,
    retry_after_seconds: null,
    unavailable_reason: 'The egress producer is unavailable.',
    projects: [],
    projects_status: { blocked_count: 0, warned_count: 0 },
    ...changes,
  };
}

/** One project's counter under a metric; below both lines unless the test says otherwise. */
export function project(changes: Partial<UsageSummaryProjectDto> = {}): UsageSummaryProjectDto {
  return {
    project_id: 'project-one',
    scope: 'project',
    used: 1,
    limit: 100,
    warned_at: null,
    blocked_at: null,
    retry_after_seconds: null,
    ...changes,
  };
}
