import { provideZonelessChangeDetection, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import type { ManualRunSummaryDto } from '@evidgate/sdk';
import { vi } from 'vitest';

import { ManualRunsDataService } from '../../../core/data/manual-runs-data.service';
import { SessionStore } from '../../../core/session/session.store';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { ManualRunListPage } from './manual-run-list.page';

const BASE = '/orgs/o1/projects/p1/authoring/manual-runs';

const run: ManualRunSummaryDto = {
  run_id: 'r1',
  name: 'Sprint 12',
  build_label: '1.4.0',
  state: 'open',
  environment_revision_id: null,
  release_id: null,
  case_count: 3,
  counts: { total: 3, passed: 1, failed: 0, blocked: 0, skipped: 0, not_executed: 2 },
  created_at: '2026-12-20T09:00:00Z',
  closed_at: null,
};

async function setup(permissions: readonly string[], items: readonly ManualRunSummaryDto[]) {
  const runs = {
    list: vi.fn().mockResolvedValue({ items, next_cursor: null }),
  };
  TestBed.configureTestingModule({
    providers: [
      provideZonelessChangeDetection(),
      provideRouter([
        {
          path: 'orgs/:o/projects/:p/authoring/manual-runs',
          component: ManualRunListPage,
          data: { pageHeadingLevel: 1 },
        },
      ]),
      { provide: ManualRunsDataService, useValue: runs },
      {
        provide: SessionStore,
        useValue: {
          has: (permission: string) => permissions.includes(permission),
          currentOrg: signal({ id: 'o1' }),
          currentProject: signal({ id: 'p1' }),
          onSessionEnd: () => () => undefined,
        },
      },
    ],
  });
  const router = await RouterTestingHarness.create();
  await router.navigateByUrl(BASE);
  await router.fixture.whenStable();
  router.detectChanges();
  return { runs, host: router.routeNativeElement as HTMLElement };
}

describe('ManualRunListPage', () => {
  provideLayoutTestStubs();

  it('lists a run with its link, state, results and release, and lets a writer start one', async () => {
    const { host } = await setup(['authoring:read', 'manual_run:write'], [run]);

    expect(host.querySelector('[data-run-link]')?.getAttribute('href')).toBe(`${BASE}/r1`);
    const text = host.textContent ?? '';
    for (const words of ['Sprint 12', '1.4.0', 'Open', 'Passed', 'Not bound', 'Not closed']) {
      expect(text).toContain(words);
    }
    expect(host.querySelector('[data-new-run]')?.getAttribute('href')).toBe(`${BASE}/new`);
  });

  it('gives a reader one sentence and no way to start a run', async () => {
    const { host } = await setup(['authoring:read'], []);

    expect(host.textContent).toContain('Your role can view manual runs but cannot change them.');
    expect(host.textContent).toContain('No manual runs yet');
    expect(host.querySelector('[data-new-run]')).toBeNull();
    expect(host.textContent).not.toContain('Start manual run');
  });

  it('asks for nothing without authoring read', async () => {
    const { host, runs } = await setup([], []);

    expect(host.querySelector('app-forbidden-pattern')).not.toBeNull();
    expect(runs.list).not.toHaveBeenCalled();
  });
});
