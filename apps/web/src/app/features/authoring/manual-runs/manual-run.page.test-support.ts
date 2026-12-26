// The run page in a router harness with stubbed data: shared by the run page specs.
import { ApplicationRef, provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import type { ManualResultDto, ManualRunCaseDto, ManualRunDetailDto } from '@evidgate/sdk';
import { vi } from 'vitest';

import { IdentityDataService } from '../../../core/data/identity-data.service';
import { ManualRunsDataService } from '../../../core/data/manual-runs-data.service';
import { MembersDataService } from '../../../core/data/members-data.service';
import { ReleasesDataService } from '../../../core/data/releases-data.service';
import { TrackerDataService } from '../../../core/data/tracker-data.service';
import { SessionStore } from '../../../core/session/session.store';
import { ENTRY_ACTIVE } from '../../../shell/nav/entry-active';
import { ManualRunPage } from './manual-run.page';
import { manualRunLeaveGuard } from './manual-run-leave';
import { releaseSummary } from './manual-run.testing';

export const RELEASE_ID = '0192f3a0-0000-7000-8000-000000000001';
export const HOSTILE = '<img src=x onerror=alert(1)> \u202Eevil';
export const ALL = ['authoring:read', 'authoring:write', 'manual_run:write', 'artifact:read'];

export function row(position: number, latest: ManualResultDto | null = null): ManualRunCaseDto {
  return {
    run_case_id: `rc-${position}`,
    manual_test_case_id: `mtc-${position}`,
    authoring_version_id: 'av1',
    version_no: 1,
    position,
    content: { title: position === 1 ? HOSTILE : `Case ${position}`, steps: { steps: [] } },
    latest_result: latest,
  };
}

export function detail(
  state: 'open' | 'closed' = 'open',
  latest: ManualResultDto | null = null,
): ManualRunDetailDto {
  return {
    run_id: 'r1',
    project_id: 'p1',
    name: 'Sprint \u202E12',
    build_label: '1.4.0',
    state,
    environment_revision_id: null,
    release_id: null,
    case_count: 3,
    counts: { total: 3, passed: 0, failed: 0, blocked: 0, skipped: 0, not_executed: 3 },
    created_at: '2026-12-20T09:00:00Z',
    closed_at: state === 'closed' ? '2026-12-21T09:00:00Z' : null,
    manual_evidence_revision_id: null,
    content_hash: null,
    cases: [row(1, latest), row(2), row(3)],
    next_cursor: null,
  };
}

export function saved(status: ManualResultDto['status']): ManualResultDto {
  return {
    result_id: 'res-1',
    run_case_id: 'rc-1',
    status,
    note: null,
    executed_by: 'user-1',
    executed_at: '2026-12-20T10:00:00Z',
    sequence: 1,
    files: [],
  };
}

export async function open(
  permissions: readonly string[] = ALL,
  state: 'open' | 'closed' = 'open',
  latest: ManualResultDto | null = null,
  projectId = 'p1',
  releasesOpen = false,
) {
  const data = {
    get: vi.fn().mockResolvedValue(detail(state, latest)),
    record: vi.fn(),
    bind: vi.fn(),
    summary: vi.fn(),
    close: vi.fn(),
    requestUpload: vi.fn(),
    send: vi.fn(),
    complete: vi.fn(),
    getArtifactDownloadUrl: vi.fn(),
  };
  const releases = {
    get: vi.fn().mockResolvedValue({ name: 'Release 1', state: 'active' }),
    list: vi.fn().mockResolvedValue({
      items: [releaseSummary(RELEASE_ID, 'Storefront 12')],
      next_cursor: null,
    }),
  };
  const identity = {
    getMyProfile: vi
      .fn()
      .mockResolvedValue({ id: 'u-me', display_name: 'Ada Lovelace', email: 'ada@acme.test' }),
  };
  const members = {
    listAllMemberships: vi
      .fn()
      .mockResolvedValue([{ id: 'user-2', user_id: 'u-2', invited_email: 'grace@acme.test' }]),
  };
  const trackers = { listConnections: vi.fn().mockResolvedValue({ items: [] }) };
  TestBed.configureTestingModule({
    providers: [
      provideZonelessChangeDetection(),
      provideRouter([
        {
          path: 'manual-runs/:manualRunId',
          component: ManualRunPage,
          canDeactivate: [manualRunLeaveGuard],
        },
        { path: 'elsewhere', children: [] },
      ]),
      { provide: ManualRunsDataService, useValue: data },
      { provide: ReleasesDataService, useValue: releases },
      { provide: TrackerDataService, useValue: trackers },
      { provide: IdentityDataService, useValue: identity },
      { provide: MembersDataService, useValue: members },
      { provide: ENTRY_ACTIVE, useValue: () => releasesOpen },
      {
        provide: SessionStore,
        useValue: {
          has: (permission: string) => permissions.includes(permission),
          currentOrg: () => ({ id: 'o1' }),
          currentProject: () => ({ id: projectId }),
          onSessionEnd: () => () => undefined,
        },
      },
    ],
  });
  const harness = await RouterTestingHarness.create();
  const page = await harness.navigateByUrl('/manual-runs/r1', ManualRunPage);
  const root = harness.routeNativeElement as HTMLElement;
  document.body.append(root);
  await settle();
  return { data, page, root, releases, trackers, identity, members };
}

/** Zoneless: let promises, navigation and after-render focus work finish. */
export async function settle(): Promise<void> {
  for (let turn = 0; turn < 4; turn += 1) {
    await TestBed.inject(ApplicationRef).whenStable();
    await new Promise((resolve) => setTimeout(resolve));
  }
}

export function press(key: string, target: Element = document.body): void {
  target.dispatchEvent(new KeyboardEvent('keydown', { key, bubbles: true, cancelable: true }));
}

export function query<T extends Element>(root: ParentNode, selector: string): T {
  const found = root.querySelector<T>(selector);
  if (!found) throw new Error(`missing ${selector}`);
  return found;
}

export function liveText(root: ParentNode): string {
  return query(root, 'app-live-status').textContent.trim();
}

export async function chooseRelease(name: string): Promise<void> {
  query<HTMLButtonElement>(document, '#manual-run-bind-release').click();
  await settle();
  const option = [...document.querySelectorAll<HTMLElement>('[role="option"]')].find((item) =>
    item.textContent?.includes(name),
  );
  if (!option) throw new Error(`no option ${name}`);
  option.click();
  await settle();
}
