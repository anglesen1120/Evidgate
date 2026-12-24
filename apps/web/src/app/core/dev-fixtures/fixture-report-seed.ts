// Seeded published reports and the deterministic bytes each download format answers with.

import type { ReportFormat, TestReportDetailDto } from '@evidgate/sdk';
import { REPORT_MEDIA_TYPES } from '../data/reports-data.service';
import { RELEASE_BINDINGS } from './fixture-catalog-release-rows';
import {
  RELEASE_SECTION_IDS,
  REPORT_SECTION_IDS,
  buildReportPayload,
  reportSeedInstant,
  type ReportLanguage,
  type ReportScopeKind,
  type ReportSectionId,
} from './fixture-report-payload';
import { bodyDigest, requirementId } from './fixture-requirement-seed';

const REPORT_ID_PREFIX = 'b7140000-0000-4000-9000-';
const JOB_ID_PREFIX = 'b7150000-0000-4000-9000-';

export function reportId(n: number): string {
  return REPORT_ID_PREFIX + n.toString(16).padStart(12, '0');
}

export function reportJobId(n: number): string {
  return JOB_ID_PREFIX + n.toString(16).padStart(12, '0');
}

const FIRST_NODE = '018f0000-0000-7000-8000-000000000101';
const SECOND_NODE = '018f0000-0000-7000-8000-000000000102';

interface SeedReport {
  readonly n: number;
  readonly job: number;
  readonly scopeKind: ReportScopeKind;
  readonly language: ReportLanguage;
  readonly selectedIds: readonly string[];
  readonly sections: readonly ReportSectionId[];
  readonly strategy: string | null;
  readonly environment: string | null;
  readonly minutes: number;
}

const SEEDS: readonly SeedReport[] = [
  {
    n: 1,
    job: 1,
    scopeKind: 'requirements',
    language: 'vi',
    selectedIds: [requirementId(1), requirementId(2)],
    sections: REPORT_SECTION_IDS,
    strategy: 'Kiểm thử khói thanh toán',
    environment: 'Chrome 128, Linux',
    minutes: 40,
  },
  {
    n: 2,
    job: 2,
    scopeKind: 'feature_nodes',
    language: 'en',
    selectedIds: [FIRST_NODE, SECOND_NODE],
    sections: REPORT_SECTION_IDS,
    strategy: 'Smoke checkout <b>only</b>',
    environment: 'Chromium on Linux',
    minutes: 30,
  },
  {
    n: 3,
    job: 3,
    scopeKind: 'requirements',
    language: 'en',
    selectedIds: [requirementId(2), requirementId(8)],
    sections: ['test_plan', 'test_cases'],
    strategy: null,
    environment: null,
    minutes: 20,
  },
  {
    n: 4,
    job: 4,
    scopeKind: 'feature_nodes',
    language: 'vi',
    selectedIds: [FIRST_NODE],
    sections: ['traceability', 'execution'],
    strategy: null,
    environment: null,
    minutes: 10,
  },
  {
    n: 24,
    job: 24,
    scopeKind: 'release',
    language: 'en',
    selectedIds: [RELEASE_BINDINGS[0].release_id],
    sections: RELEASE_SECTION_IDS,
    strategy: 'Release smoke and regression',
    environment: null,
    minutes: 35,
  },
  ...Array.from({ length: 19 }, (_, index): SeedReport => {
    const n = index + 5;
    const requirements = n % 2 === 1;
    return {
      n,
      job: n,
      scopeKind: requirements ? 'requirements' : 'feature_nodes',
      language: n % 3 === 0 ? 'en' : 'vi',
      selectedIds: requirements ? [requirementId(1 + (index % 8))] : [FIRST_NODE],
      sections: REPORT_SECTION_IDS,
      strategy: null,
      environment: null,
      minutes: 10 + index,
    };
  }),
];

export function buildPublishedReport(options: {
  readonly reportId: string;
  readonly jobId: string;
  readonly scopeKind: ReportScopeKind;
  readonly language: ReportLanguage;
  readonly selectedIds: readonly string[];
  readonly sections: readonly ReportSectionId[];
  readonly strategy?: string | null;
  readonly environment?: string | null;
  readonly createdAt: string;
}): TestReportDetailDto {
  const payload = buildReportPayload({
    language: options.language,
    scopeKind: options.scopeKind,
    selectedIds: options.selectedIds,
    sections: options.sections,
    ...(options.strategy === undefined ? {} : { strategy: options.strategy }),
    ...(options.environment === undefined ? {} : { environment: options.environment }),
  });
  return {
    report_id: options.reportId,
    job_id: options.jobId,
    scope_kind: options.scopeKind,
    language: options.language,
    content_hash: bodyDigest(JSON.stringify(payload)),
    created_at: options.createdAt,
    schema_version: 1,
    selected_ids: [...options.selectedIds],
    sections: [...options.sections],
    payload,
  };
}

export function seedReports(): TestReportDetailDto[] {
  return SEEDS.map((seed) =>
    buildPublishedReport({
      reportId: reportId(seed.n),
      jobId: reportJobId(seed.job),
      scopeKind: seed.scopeKind,
      language: seed.language,
      selectedIds: seed.selectedIds,
      sections: seed.sections,
      strategy: seed.strategy,
      environment: seed.environment,
      createdAt: reportSeedInstant(seed.minutes),
    }),
  ).sort((left, right) => right.created_at.localeCompare(left.created_at));
}

export function reportDownloadText(reportIdValue: string, format: ReportFormat): string {
  if (format === 'pdf') return '%PDF-1.4\n% test-report ' + reportIdValue + ' pdf\n%%EOF\n';
  return 'PK\u0003\u0004 test-report ' + reportIdValue + ' ' + format + '\n';
}

export function reportDownloadBase64(reportIdValue: string, format: ReportFormat): string {
  const text = reportDownloadText(reportIdValue, format);
  const bytes = new Uint8Array(text.length);
  for (let index = 0; index < text.length; index += 1) bytes[index] = text.charCodeAt(index);
  return btoa(String.fromCharCode(...bytes));
}

export function reportMediaType(format: ReportFormat): string {
  const media = REPORT_MEDIA_TYPES[format];
  if (!media) throw new Error('unsupported report format: ' + format);
  return media;
}

export function reportDownloadHeaders(
  reportIdValue: string,
  format: ReportFormat,
  requestId: string,
): Record<string, string> {
  return {
    'X-Request-Id': requestId,
    'Content-Type': reportMediaType(format),
    'Content-Disposition': `attachment; filename="test-report-${reportIdValue}.${format}"`,
    'Cache-Control': 'no-store',
    'X-Content-Type-Options': 'nosniff',
  };
}
