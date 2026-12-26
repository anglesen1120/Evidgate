// Served shapes and a mounted screen for the generated-scripts specs. Only the data seams and the
// browser's download and file read are replaced: the real list page, stores and dialog run.

import { provideZonelessChangeDetection, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import type {
  DownloadUrlResponse,
  GeneratedScriptArtifactList,
  GeneratedScriptDetailDto,
  GeneratedScriptListItemDto,
  GeneratedScriptListResponse,
  ProjectTestabilityDto,
  ScriptRetireReason,
} from '@evidgate/sdk';
import { vi, type Mock } from 'vitest';

import { ArtifactDataService } from '../../../core/data/artifact-data.service';
import {
  GeneratedScriptsDataService,
  type GeneratedScriptHead,
  type GeneratedScriptSource,
  type GeneratedScriptsQuery,
} from '../../../core/data/generated-scripts-data.service';
import { ApiRequestError, type ApiError } from '../../../core/http/api-error';
import type { Intent } from '../../../core/http/intent';
import { PRESIGNED_READ, type PresignedRead } from '../../../core/http/presigned-read';
import { SessionStore } from '../../../core/session/session.store';
import { OPEN_DOWNLOAD } from '../../../shared/browser/signed-url';
import { ScriptListPage } from '../list/script-list.page';

export const PROJECT = 'p-1';
export const CASE_ID = '018f0000-0000-7000-8000-00000000c001';
export const OTHER_CASE_ID = '018f0000-0000-7000-8000-00000000c002';
export const SCRIPT_ID = '018f0000-0000-7000-8000-00000000a001';
export const OTHER_SCRIPT_ID = '018f0000-0000-7000-8000-00000000a002';
export const SCRIPT_URL = `/projects/${PROJECT}/scripts`;

const CASE = { id: CASE_ID, code: 'AUTH-001', version_no: 2 };

export function listItem(
  id: string,
  patch: Partial<GeneratedScriptListItemDto> = {},
): GeneratedScriptListItemDto {
  return {
    script_id: id,
    manual_case: CASE,
    environment_key: 'staging',
    state: 'draft',
    bound_count: 3,
    unbound_count: 0,
    not_applicable_count: 0,
    lint_state: 'passed',
    revision_state: 'none',
    created_at: '2026-12-01T00:00:00Z',
    stability: { signal: 'no_evidence' },
    ...patch,
  };
}

export function scriptDetail(
  id: string,
  patch: Partial<GeneratedScriptDetailDto> = {},
): GeneratedScriptDetailDto {
  return {
    script_id: id,
    manual_case: CASE,
    environment_key: 'staging',
    state: 'draft',
    version: 4,
    content_hash: 'sha256:stored',
    lint_state: 'passed',
    revision: { state: 'none' },
    steps: [],
    created_at: '2026-12-01T00:00:00Z',
    stability: { signal: 'no_evidence', runs: [] },
    ...patch,
  };
}

export const TESTABILITY: ProjectTestabilityDto = {
  score: 80,
  measured_at: '2026-12-02T00:00:00Z',
  formula_version: 1,
  evidence_counts: {
    bound: 8,
    not_applicable: 0,
    unbound: 2,
    cases: 3,
    cases_without_element_steps: 0,
  },
};

export function refusal(
  kind: ApiError['kind'],
  status: number,
  patch: Partial<ApiError> = {},
): ApiRequestError {
  return new ApiRequestError({
    kind,
    status,
    code: kind,
    message: 'Refused.',
    requestId: null,
    retryable: false,
    details: [],
    retryAfterSeconds: null,
    ...patch,
  });
}

export function transition(reason: string, patch: Partial<ApiError> = {}): ApiRequestError {
  return refusal('conflict', 409, {
    code: 'invalid_transition',
    details: [{ reason }],
    ...patch,
  });
}

export function sourceOf(
  id: string,
  text: string,
  etag = '"4"',
  contentHash = 'sha256:shown',
): GeneratedScriptSource {
  return { content: { script_id: id, content_hash: contentHash, content: text }, etag };
}

export type ListQuery = GeneratedScriptsQuery;

type ListFn = (
  projectId: string,
  query: ListQuery,
  signal?: AbortSignal,
) => Promise<GeneratedScriptListResponse>;
type ReadFn = (
  projectId: string,
  scriptId: string,
  signal?: AbortSignal,
) => Promise<GeneratedScriptHead>;
type ContentFn = (
  projectId: string,
  scriptId: string,
  signal?: AbortSignal,
) => Promise<GeneratedScriptSource>;
type TestabilityFn = (projectId: string, signal?: AbortSignal) => Promise<ProjectTestabilityDto>;
type ApproveFn = (
  projectId: string,
  scriptId: string,
  hash: string,
  etag: string,
  intent: Intent,
) => Promise<unknown>;
type CheckFn = (projectId: string, scriptId: string, intent: Intent) => Promise<unknown>;
type ActivateFn = (
  projectId: string,
  scriptId: string,
  etag: string,
  intent: Intent,
) => Promise<unknown>;
type RetireFn = (
  projectId: string,
  scriptId: string,
  reason: ScriptRetireReason,
  intent: Intent,
) => Promise<unknown>;
type FilesFn = (
  projectId: string,
  scriptId: string,
  signal?: AbortSignal,
) => Promise<GeneratedScriptArtifactList>;

export interface ScriptsData {
  readonly list: Mock<ListFn>;
  readonly read: Mock<ReadFn>;
  readonly content: Mock<ContentFn>;
  readonly testability: Mock<TestabilityFn>;
  readonly approve: Mock<ApproveFn>;
  readonly checkStability: Mock<CheckFn>;
  readonly activate: Mock<ActivateFn>;
  readonly retire: Mock<RetireFn>;
  readonly files: Mock<FilesFn>;
  readonly downloadUrl: Mock<(artifactId: string) => Promise<DownloadUrlResponse>>;
  readonly readFile: Mock<PresignedRead>;
  readonly followDownload: Mock<(url: string) => boolean>;
}

export function scriptsData(): ScriptsData {
  const data: ScriptsData = {
    list: vi.fn(),
    read: vi.fn(),
    content: vi.fn(),
    testability: vi.fn(),
    approve: vi.fn(),
    checkStability: vi.fn(),
    activate: vi.fn(),
    retire: vi.fn(),
    files: vi.fn(),
    downloadUrl: vi.fn(),
    readFile: vi.fn(),
    followDownload: vi.fn(),
  };
  data.files.mockResolvedValue({ items: [] });
  data.downloadUrl.mockImplementation((artifactId) =>
    Promise.resolve({
      artifact_id: artifactId,
      download_url: `https://storage.test/${artifactId}?sig=x`,
      expires_at: '2026-12-01T00:05:00Z',
    }),
  );
  data.readFile.mockResolvedValue({ kind: 'blocked' });
  data.followDownload.mockReturnValue(true);
  data.testability.mockResolvedValue(TESTABILITY);
  data.approve.mockResolvedValue({ state: 'draft', changed: true });
  data.checkStability.mockResolvedValue({ changed: false });
  data.activate.mockResolvedValue({ changed: true });
  data.retire.mockResolvedValue({ changed: true });
  return data;
}

/** Mounts the product list page on `SCRIPT_URL` with the given grants and data seam. */
export async function mountScripts(
  data: ScriptsData,
  permissions: readonly string[],
  url: string = SCRIPT_URL,
): Promise<RouterTestingHarness> {
  TestBed.configureTestingModule({
    providers: [
      provideZonelessChangeDetection(),
      provideRouter([{ path: 'projects/:projectId/scripts', component: ScriptListPage }]),
      { provide: GeneratedScriptsDataService, useValue: data },
      { provide: ArtifactDataService, useValue: { getDownloadUrl: data.downloadUrl } },
      { provide: PRESIGNED_READ, useValue: data.readFile },
      { provide: OPEN_DOWNLOAD, useValue: data.followDownload },
      {
        provide: SessionStore,
        useValue: {
          currentProject: signal({ id: PROJECT, name: 'Storefront' }),
          has: (code: string) => permissions.includes(code),
          onSessionEnd: () => () => undefined,
        },
      },
    ],
  });
  const router = await RouterTestingHarness.create();
  await router.navigateByUrl(url);
  await settle(router);
  return router;
}

export async function settle(router: RouterTestingHarness): Promise<void> {
  await router.fixture.whenStable();
  await new Promise((resolve) => setTimeout(resolve));
  await router.fixture.whenStable();
}

/** The dialog lives in the overlay, outside the page fixture. */
export function dialog(): HTMLElement | null {
  return document.querySelector<HTMLElement>('[data-script-dialog]');
}

/** A control of the dialog or of a dialog it opened over it; both live in the document overlay. */
export function inDialog<T extends HTMLElement = HTMLElement>(selector: string): T | null {
  return dialog()?.querySelector<T>(selector) ?? document.querySelector<T>(selector);
}

export function pressEscape(): void {
  dialog()?.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
}
