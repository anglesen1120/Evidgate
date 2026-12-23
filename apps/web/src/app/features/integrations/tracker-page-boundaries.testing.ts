// Shared harness for the boundary specs of the project Integrations page. Follows the page spec's fake
// data service, with the project exposed so a spec can switch it mid-request.
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { computed, provideZonelessChangeDetection, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { By } from '@angular/platform-browser';
import { expect, vi } from 'vitest';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';

import {
  TrackerDataService,
  type TrackerConnectionDto,
  type TrackerProviderId,
} from '../../core/data/tracker-data.service';
import { ApiRequestError, type ApiErrorKind } from '../../core/http/api-error';
import { SessionStore } from '../../core/session/session.store';
import { NarrowMutationPolicy } from '../../shared/ui/narrow/narrow-mutation-policy';
import { TRACKER_NAVIGATE } from './tracker-connections.store';
import { TrackerIntegrationsPage } from './tracker-integrations.page';
import { PageHarness, WorkStubComponent } from './tracker-page.testing';
import { TrackerProviderCardComponent } from './tracker-provider-card.component';
import { TrackerWorkComponent } from './tracker-work.component';

const IDS: Readonly<Record<TrackerProviderId, string>> = { jira_cloud: 'c-jira', linear: 'c-lin' };

export function pageConnection(
  provider: TrackerProviderId,
  state: TrackerConnectionDto['state'],
): TrackerConnectionDto {
  return {
    id: IDS[provider],
    provider,
    state,
    capabilities: { create_issue: false },
    granted_scopes: ['read'],
    created_at: '2026-11-01T12:00:00Z',
  };
}

export interface PageSetupOptions {
  readonly lists?: readonly (readonly TrackerConnectionDto[] | Error)[];
  readonly permissions?: readonly string[];
  readonly query?: string;
  readonly narrow?: boolean;
}

export function pageFailure(
  kind: ApiErrorKind,
  code: string,
  retryAfterSeconds: number | null = null,
): ApiRequestError {
  return new ApiRequestError({
    kind,
    status: kind === 'conflict' ? 409 : kind === 'forbidden' ? 403 : 429,
    code,
    message: 'Server says ' + code,
    requestId: 'req-1',
    retryable: true,
    details: [],
    retryAfterSeconds,
  });
}

export async function pageSetup(options: PageSetupOptions = {}) {
  const lists = options.lists ?? [[]];
  const list = vi.fn<TrackerDataService['listConnections']>();
  let calls = 0;
  list.mockImplementation(() => {
    const answer = lists[Math.min(calls++, lists.length - 1)] ?? [];
    return answer instanceof Error
      ? Promise.reject(answer)
      : Promise.resolve({ items: [...answer] });
  });
  const authorize = vi.fn<TrackerDataService['authorize']>();
  const disconnect = vi.fn<TrackerDataService['disconnect']>();
  const navigate = vi.fn<(url: string) => void>();
  const granted = new Set(options.permissions ?? ['project:read', 'project:write']);
  const project = signal({ id: 'p1' });
  const desktop = signal(!options.narrow);
  TestBed.configureTestingModule({
    providers: [
      provideZonelessChangeDetection(),
      provideRouter([{ path: 'trackers', component: TrackerIntegrationsPage }]),
      { provide: TrackerDataService, useValue: { listConnections: list, authorize, disconnect } },
      { provide: TRACKER_NAVIGATE, useValue: navigate },
      {
        provide: SessionStore,
        useValue: {
          has: (code: string) => granted.has(code),
          currentOrg: signal({ id: 'o1' }),
          currentProject: project,
          onSessionEnd: () => () => undefined,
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
  TestBed.overrideComponent(TrackerProviderCardComponent, {
    remove: { imports: [TrackerWorkComponent] },
    add: { imports: [WorkStubComponent] },
  });
  const router = await RouterTestingHarness.create('/trackers' + (options.query ?? ''));
  const harness = await TestbedHarnessEnvironment.loader(router.fixture).getHarness(PageHarness);
  const works = () =>
    router.fixture.debugElement
      .queryAll(By.directive(WorkStubComponent))
      .map((element) => element.componentInstance as WorkStubComponent);
  const settle = async () => {
    await router.fixture.whenStable();
    router.fixture.detectChanges();
  };
  return {
    router,
    harness,
    list,
    authorize,
    disconnect,
    navigate,
    works,
    project,
    desktop,
    settle,
  };
}

export async function pageClick(element: { click(): Promise<void> } | null): Promise<void> {
  expect(element).not.toBeNull();
  await element?.click();
}
