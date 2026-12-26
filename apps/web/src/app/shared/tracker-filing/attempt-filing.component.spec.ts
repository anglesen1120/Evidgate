// The attempt inspector offers filing only where the route provides the action: for a failed
// attempt, one dialog at a time, with focus back on the button that opened the inspector.
import { ApplicationRef, computed, provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { HlmDialogService } from '@evidgate/ui/dialog';
import { vi } from 'vitest';
import { TrackerDataService } from '../../core/data/tracker-data.service';
import { TrackerFilingDataService } from '../../core/data/tracker-filing-data.service';
import { SessionStore } from '../../core/session/session.store';
import { NarrowMutationPolicy } from '../ui/narrow/narrow-mutation-policy';
import { ATTEMPT_ACTION } from '../ui/run/attempts/attempt-action';
import { AttemptInspectorHandle } from '../ui/run/attempts/attempt-inspector.dialog';
import { row } from '../ui/run/attempts/attempts-table.test-support';
import { ATTEMPT_FILING_PROVIDER } from './attempt-filing.component';
import { provideNoRunFiles } from '../testing/run-files.testing';

async function settle(): Promise<void> {
  for (let turn = 0; turn < 4; turn += 1) {
    await TestBed.inject(ApplicationRef).whenStable();
    await new Promise((resolve) => setTimeout(resolve));
  }
}

function setup(provided: boolean, permissions = ['tracker:create_issue']) {
  const preview = vi.fn<TrackerFilingDataService['preview']>().mockResolvedValue({
    provider: 'linear',
    title: 'T',
    description: 'D',
    evidence_url: 'https://evidgate.test/e',
    content_hash: 'h',
  });
  const list = vi.fn<TrackerDataService['listConnections']>().mockResolvedValue({
    items: [
      {
        id: 'c1',
        provider: 'linear',
        state: 'active',
        capabilities: { create_issue: true },
        granted_scopes: [],
        created_at: '2026-12-01T00:00:00Z',
      },
    ],
  });
  TestBed.configureTestingModule({
    providers: [
      provideNoRunFiles(),
      provideZonelessChangeDetection(),
      provideRouter([]),
      provided ? ATTEMPT_FILING_PROVIDER : [],
      { provide: TrackerDataService, useValue: { listConnections: list } },
      { provide: TrackerFilingDataService, useValue: { preview, issueUrl: vi.fn() } },
      {
        provide: NarrowMutationPolicy,
        useValue: { allowsMutation: () => true, canMutate: computed(() => true) },
      },
      {
        provide: SessionStore,
        useValue: {
          has: (code: string) => permissions.includes(code),
          currentOrg: () => ({ id: 'o1' }),
          currentProject: () => ({ id: 'p1' }),
          onSessionEnd: () => () => undefined,
        },
      },
    ],
  });
  const main = document.createElement('main');
  const opener = document.createElement('button');
  main.append(opener);
  document.body.append(main);
  const handle = TestBed.runInInjectionContext(
    () =>
      new AttemptInspectorHandle(TestBed.inject(HlmDialogService), {
        action: TestBed.inject(ATTEMPT_ACTION, null, { optional: true }),
        runId: () => 'run-1',
        refresh: () => undefined,
      }),
  );
  const inspect = async (status: string) => {
    opener.focus();
    const attempt = row({ normalisedStatus: status, attemptNo: 2 });
    handle.open({ attempt, attempts: [attempt] });
    await settle();
  };
  return { inspect, handle, opener, preview, list };
}

describe('attempt inspector filing', () => {
  afterEach(() => {
    TestBed.resetTestingModule();
    document.body.innerHTML = '';
  });

  it.each(['failed', 'timed_out', 'error'])(
    'files a %s attempt in place of the inspector and returns focus to its opener',
    async (status) => {
      const { inspect, opener, preview } = setup(true);
      await inspect(status);

      document.querySelector<HTMLButtonElement>('[data-attempt-action] [data-file-bug]')?.click();
      await settle();

      expect(document.querySelector('app-attempt-inspector')).toBeNull();
      expect(document.querySelectorAll('app-filing-dialog')).toHaveLength(1);
      expect(preview.mock.calls[0]?.[1]).toEqual({
        connectionId: 'c1',
        source: {
          run_id: 'run-1',
          execution_key: 'checkout',
          attempt_no: 2,
        },
      });

      document.querySelector<HTMLButtonElement>('[data-filing-close]')?.click();
      await settle();
      expect(document.querySelector('app-filing-dialog')).toBeNull();
      expect(document.activeElement).toBe(opener);
    },
  );

  it.each([
    ['a passed attempt', true, 'passed', ['tracker:create_issue']],
    ['a member without the right to file', true, 'failed', []],
    ['a route that does not provide the action', false, 'failed', ['tracker:create_issue']],
  ])('has no footer for %s', async (_case, provided, status, permissions) => {
    const { inspect, list } = setup(provided, permissions);

    await inspect(status);

    expect(document.querySelector('app-attempt-inspector')).not.toBeNull();
    expect(document.querySelector('[data-attempt-action]')).toBeNull();
    expect(list).not.toHaveBeenCalled();
  });
});
