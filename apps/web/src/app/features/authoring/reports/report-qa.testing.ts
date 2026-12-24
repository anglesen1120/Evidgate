// Mounts shared by the report screen boundary specs.
import { ComponentHarness } from '@angular/cdk/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import {
  computed,
  provideZonelessChangeDetection,
  signal,
  type WritableSignal,
} from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { vi } from 'vitest';
import type { TestReportDetailDto, TestReportJobDto } from '@evidgate/sdk';
import {
  ReportsDataService,
  REPORT_MEDIA_TYPES,
  type ReportFile,
  type ReportFormat,
} from '../../../core/data/reports-data.service';
import { RequirementsDataService } from '../../../core/data/requirements-data.service';
import { buildPublishedReport, reportId } from '../../../core/dev-fixtures/fixture-report-seed';
import {
  REPORT_FEATURE_NODE_IDS,
  REPORT_SECTION_IDS,
} from '../../../core/dev-fixtures/fixture-report-payload';
import { SessionStore } from '../../../core/session/session.store';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow/narrow-mutation-policy';
import { AuthoringDataService } from '../authoring-data.service';
import { ManualRunsDataService } from '../../../core/data/manual-runs-data.service';
import { ReleasesDataService } from '../../../core/data/releases-data.service';
import { ReportBuilderPage } from './report-builder.page';
import { BuilderHarness, job, node, requirement } from './report-builder.testing';
import { ReportViewPage } from './report-view.page';

export const A = reportId(2);
export const B = reportId(3);
export const VIEW = '/orgs/org/projects/project/authoring/reports';

interface Deferred<T> {
  readonly promise: Promise<T>;
  readonly resolve: (value: T) => void;
}

/** The project's TS lib predates Promise.withResolvers. */
export function deferred<T>(): Deferred<T> {
  let resolve!: (value: T) => void;
  const promise = new Promise<T>((done) => {
    resolve = done;
  });
  return { promise, resolve };
}

export function detailOf(id: string, strategy = 'Smoke'): TestReportDetailDto {
  return buildPublishedReport({
    reportId: id,
    jobId: 'job-' + id,
    scopeKind: 'feature_nodes',
    language: 'en',
    selectedIds: REPORT_FEATURE_NODE_IDS.slice(0, 2),
    sections: REPORT_SECTION_IDS,
    strategy,
    environment: null,
    createdAt: '2026-11-20T08:00:00Z',
  });
}

export function fileOf(id: string, format: ReportFormat): ReportFile {
  return {
    blob: new Blob(['file ' + id], { type: REPORT_MEDIA_TYPES[format] }),
    filename: `test-report-${id}.${format}`,
  };
}

interface BuilderMount {
  readonly url?: string;
  readonly project?: () => WritableSignal<{ id: string } | undefined>;
  readonly jobs?: readonly TestReportJobDto[];
  readonly create?: ReportsDataService['createReport'];
  readonly getJob?: ReportsDataService['getJob'];
}

export async function mountBuilder(options: BuilderMount = {}) {
  const desktop = signal(true);
  const currentProject = options.project
    ? options.project()
    : signal<{ id: string } | undefined>({ id: 'p1' });
  const answers = [...(options.jobs ?? [job('complete')])];
  const reports = {
    createReport: vi.fn<ReportsDataService['createReport']>(
      options.create ?? (() => Promise.resolve({ job_id: 'j1' })),
    ),
    getJob: vi.fn<ReportsDataService['getJob']>(
      options.getJob ??
        (() => {
          const next = answers.length > 1 ? answers.shift() : answers[0];
          return Promise.resolve(next ?? job('complete'));
        }),
    ),
  };
  const tree = {
    listTree: vi.fn((project: string, read: { parentId?: string }) =>
      Promise.resolve({
        items: read.parentId
          ? [node('n2', { parent_id: read.parentId })]
          : [node('n1', { child_count: 1 }), node('n3'), node('n-' + project)],
        next_cursor: null,
      }),
    ),
  };
  const requirements = {
    listRequirements: vi.fn(() =>
      Promise.resolve({ items: [requirement('q1'), requirement('q2')], next_cursor: null }),
    ),
  };
  TestBed.configureTestingModule({
    providers: [
      provideZonelessChangeDetection(),
      provideRouter([
        { path: 'reports/new', component: ReportBuilderPage, data: { pageHeadingLevel: 1 } },
      ]),
      { provide: ManualRunsDataService, useValue: { get: vi.fn() } },
      { provide: ReleasesDataService, useValue: { get: vi.fn() } },
      { provide: ReportsDataService, useValue: reports },
      { provide: AuthoringDataService, useValue: tree },
      { provide: RequirementsDataService, useValue: requirements },
      {
        provide: SessionStore,
        useValue: {
          has: (permission: string) => ['authoring:read', 'authoring:write'].includes(permission),
          currentOrg: signal({ id: 'o1' }),
          currentProject,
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
  const advance = async (ms: number): Promise<void> => {
    await vi.advanceTimersByTimeAsync(ms);
    router.detectChanges();
  };
  return { page, router, reports, tree, requirements, project: currentProject, advance };
}

export class ViewHarness extends ComponentHarness {
  static hostSelector = 'app-report-view-page';
  readonly download = (format: ReportFormat) => this.locatorFor(`#report-download-${format}`)();
  readonly notice = this.locatorForOptional('app-report-download-notice [data-tone]');
  readonly body = this.locatorForOptional('[data-report-body]');
  readonly unreadable = this.locatorForOptional('[data-report-unreadable]');
}

export async function mountView(
  options: {
    readonly getReport?: ReportsDataService['getReport'];
    readonly downloadReport?: ReportsDataService['downloadReport'];
  } = {},
) {
  const getReport =
    options.getReport ??
    vi.fn<ReportsDataService['getReport']>((_p, id) => Promise.resolve(detailOf(id)));
  const downloadReport =
    options.downloadReport ??
    vi.fn<ReportsDataService['downloadReport']>((_p, id, format) =>
      Promise.resolve(fileOf(id, format)),
    );
  TestBed.configureTestingModule({
    providers: [
      provideZonelessChangeDetection(),
      provideRouter([
        { path: 'orgs/:o/projects/:p/authoring/reports/:reportId', component: ReportViewPage },
      ]),
      { provide: ReportsDataService, useValue: { getReport, downloadReport } },
      {
        provide: SessionStore,
        useValue: {
          currentOrg: signal({ id: 'o1' }),
          currentProject: signal({ id: 'project' }),
          has: (permission: string) => permission === 'authoring:read',
          onSessionEnd: () => () => undefined,
        },
      },
    ],
  });
  const router = await RouterTestingHarness.create();
  const loader = TestbedHarnessEnvironment.loader(router.fixture);
  const settle = async (): Promise<void> => {
    for (let index = 0; index < 4; index += 1) {
      await Promise.resolve();
      router.detectChanges();
    }
  };
  const open = async (id: string) => {
    await router.navigateByUrl(`${VIEW}/${id}`);
    await settle();
    return loader.getHarness(ViewHarness);
  };
  return { router, settle, open };
}
