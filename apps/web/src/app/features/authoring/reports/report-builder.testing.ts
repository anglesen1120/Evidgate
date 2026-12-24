import { ComponentHarness } from '@angular/cdk/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { computed, provideZonelessChangeDetection, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { vi } from 'vitest';
import type { NodeDto, RequirementListItemDto, TestReportJobDto } from '@evidgate/sdk';
import { RequirementsDataService } from '../../../core/data/requirements-data.service';
import { ManualRunsDataService } from '../../../core/data/manual-runs-data.service';
import { ReleasesDataService } from '../../../core/data/releases-data.service';
import { ReportsDataService } from '../../../core/data/reports-data.service';
import { ApiRequestError, type ApiError } from '../../../core/http/api-error';
import { SessionStore } from '../../../core/session/session.store';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow/narrow-mutation-policy';
import { AuthoringDataService } from '../authoring-data.service';
import { ReportBuilderPage } from './report-builder.page';

export const node = (id: string, extra: Partial<NodeDto> = {}): NodeDto => ({
  node_id: id,
  parent_id: null,
  kind: 'feature',
  title: 'Node ' + id,
  position: 0,
  version: 1,
  child_count: 0,
  item_count: 0,
  ...extra,
});

export const requirement = (id: string): RequirementListItemDto => ({
  requirement_id: id,
  kind: 'user_story',
  title: 'Requirement ' + id,
  external_ref: null,
  feature_node_id: null,
  parent_requirement_id: null,
  head_version_no: 1,
  version: 1,
  created_at: '2026-11-01T12:00:00Z',
  updated_at: '2026-11-01T12:00:00Z',
});

export const job = (
  state: TestReportJobDto['state'],
  extra: Partial<TestReportJobDto> = {},
): TestReportJobDto => ({
  job_id: 'j1',
  state,
  report_id: state === 'complete' ? 'r1' : null,
  failure_reason: null,
  ...extra,
});

/** The project's TS lib predates `Promise.withResolvers`. */
export function deferred<T>() {
  let resolve!: (value: T) => void;
  let reject!: (reason: unknown) => void;
  const promise = new Promise<T>((done, fail) => {
    resolve = done;
    reject = fail;
  });
  return { promise, resolve, reject };
}

export const refused = (extra: Partial<ApiError>): ApiRequestError =>
  new ApiRequestError({
    kind: 'unexpected',
    status: 500,
    code: 'refused',
    message: 'Refused',
    details: [],
    retryable: false,
    requestId: 'req-1',
    retryAfterSeconds: null,
    ...extra,
  });

export class BuilderHarness extends ComponentHarness {
  static hostSelector = 'app-report-builder-page';
  readonly form = this.locatorForOptional('app-report-builder-form form');
  readonly create = this.locatorFor('[data-create]');
  readonly summary = this.locatorForOptional('app-form-error-summary [role="region"]');
  readonly jobState = this.locatorForOptional('[data-job-state]');
  readonly open = this.locatorForOptional('[data-open]');
  readonly pollError = this.locatorForOptional('[data-poll-error]');
  readonly failure = this.locatorForOptional('[data-submit-failure]');
  readonly retryPanel = this.locatorForOptional('app-retry-after');
  readonly forbidden = this.locatorForOptional('app-forbidden-pattern');
  readonly notFound = this.locatorForOptional('app-not-found-pattern');
  readonly heading = this.locatorForOptional('#report-job-heading');
  readonly announcement = this.locatorFor('app-live-status');
  readonly desktopNotice = this.locatorForOptional('app-desktop-required-notice [role="note"]');
  readonly downloads = this.locatorForAll('a[download], [data-download]');

  async click(selector: string): Promise<void> {
    await (await this.locatorFor(selector)()).click();
  }
  async exists(selector: string): Promise<boolean> {
    return (await this.locatorForOptional(selector)()) !== null;
  }
  async text(selector: string): Promise<string> {
    return (await this.locatorFor(selector)()).text();
  }
  async attribute(selector: string, name: string): Promise<string | null> {
    return (await this.locatorFor(selector)()).getAttribute(name);
  }
  async type(selector: string, value: string): Promise<void> {
    const field = await this.locatorFor(selector)();
    await field.setInputValue(value);
    await field.dispatchEvent('input');
  }
  async chooseScope(value: 'feature_nodes' | 'requirements' | 'release'): Promise<void> {
    await this.click('#report-builder-scope');
    const items = this.documentRootLocatorFactory();
    await (await items.locatorFor(`hlm-select-item[value="${value}"]`)()).click();
  }
}

export interface SetupOptions {
  readonly url?: string;
  readonly permissions?: readonly string[];
  readonly desktop?: boolean;
  readonly jobs?: readonly TestReportJobDto[];
  readonly manualRun?: ManualRunsDataService['get'];
  readonly release?: ReleasesDataService['get'];
}

/** The page over fake data services; fake timers drive polling and every Retry-After wait. */
export async function setupBuilder(options: SetupOptions = {}) {
  const permissions = options.permissions ?? ['authoring:read', 'authoring:write'];
  const desktop = signal(options.desktop ?? true);
  const answers = [...(options.jobs ?? [job('complete')])];
  const reports = {
    createReport: vi.fn<ReportsDataService['createReport']>().mockResolvedValue({ job_id: 'j1' }),
    getJob: vi.fn<ReportsDataService['getJob']>(() => {
      const next = answers.length > 1 ? answers.shift() : answers[0];
      return Promise.resolve(next ?? job('complete'));
    }),
  };
  const tree = {
    listTree: vi.fn((_project: string, read: { parentId?: string }) =>
      Promise.resolve({
        items: read.parentId
          ? [node('n2', { parent_id: read.parentId })]
          : [node('n1', { child_count: 1 }), node('n3')],
        next_cursor: null,
      }),
    ),
  };
  const requirements = {
    listRequirements: vi.fn(() =>
      Promise.resolve({ items: [requirement('q1'), requirement('q2')], next_cursor: null }),
    ),
  };
  const manualRuns = {
    get: vi.fn<ManualRunsDataService['get']>(
      options.manualRun ?? (() => Promise.reject(refused({ kind: 'not_found', status: 404 }))),
    ),
  };
  const releases = {
    get: vi.fn<ReleasesDataService['get']>(
      options.release ?? (() => Promise.reject(refused({ kind: 'not_found', status: 404 }))),
    ),
  };
  TestBed.configureTestingModule({
    providers: [
      provideZonelessChangeDetection(),
      provideRouter([
        { path: 'reports/new', component: ReportBuilderPage, data: { pageHeadingLevel: 1 } },
      ]),
      { provide: ManualRunsDataService, useValue: manualRuns },
      { provide: ReleasesDataService, useValue: releases },
      { provide: ReportsDataService, useValue: reports },
      { provide: AuthoringDataService, useValue: tree },
      { provide: RequirementsDataService, useValue: requirements },
      {
        provide: SessionStore,
        useValue: {
          has: (permission: string) => permissions.includes(permission),
          currentOrg: signal({ id: 'o1' }),
          currentProject: signal({ id: 'p1' }),
        },
      },
      {
        provide: NarrowMutationPolicy,
        useValue: {
          canMutate: desktop,
          narrow: computed(() => !desktop()),
          allowsMutation: () => desktop(),
        },
      },
    ],
  });
  const router = await RouterTestingHarness.create();
  await router.navigateByUrl(options.url ?? '/reports/new');
  const page = await TestbedHarnessEnvironment.loader(router.fixture).getHarness(BuilderHarness);
  /** Lets time pass, then renders what it produced. */
  const advance = async (ms: number): Promise<void> => {
    await vi.advanceTimersByTimeAsync(ms);
    router.detectChanges();
  };
  return { page, reports, manualRuns, releases, tree, requirements, desktop, advance, answers };
}
