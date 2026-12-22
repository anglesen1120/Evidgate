import { ComponentHarness } from '@angular/cdk/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { computed, provideZonelessChangeDetection, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { vi } from 'vitest';
import type {
  TrackerImportPreviewItem,
  TrackerImportPreviewResponse,
  TrackerImportResponse,
  TrackerResourceDto,
  TrackerSyncStatusDto,
} from '@evidgate/sdk';
import { TrackerDataService, TrackerRequestError } from '../../core/data/tracker-data.service';
import type { ApiError } from '../../core/http/api-error';
import { NarrowMutationPolicy } from '../../shared/ui/narrow/narrow-mutation-policy';
import { TrackerWorkComponent } from './tracker-work.component';

export const COUNTS = {
  read: 8,
  created: 5,
  updated: 1,
  unchanged: 2,
  items_only: 3,
  skipped: 0,
  removed: 0,
};

export const sync = (extra: Partial<TrackerSyncStatusDto> = {}): TrackerSyncStatusDto => ({
  state: 'idle',
  trigger: null,
  next_sync_at: '2099-01-01T00:00:00Z',
  last_finished_at: '2026-12-01T08:00:00Z',
  last_completed_at: '2026-12-01T08:00:00Z',
  last_outcome: 'completed',
  last_reason: null,
  last_counts: COUNTS,
  ...extra,
});

export const issue = (
  key: string,
  extra: Partial<TrackerImportPreviewItem> = {},
): TrackerImportPreviewItem => ({
  key,
  kind: 'story',
  title: 'Title ' + key,
  body_excerpt: 'Excerpt ' + key,
  acceptance_criteria_count: 2,
  becomes: 'requirement',
  ...extra,
});

export const previewPage = (
  keys: readonly string[],
  next: string | null = null,
): TrackerImportPreviewResponse => ({ items: keys.map((key) => issue(key)), next_cursor: next });

export const imported = (extra: Partial<TrackerImportResponse> = {}): TrackerImportResponse => ({
  issues_read: 4,
  requirements_created: 3,
  requirements_updated: 0,
  issues_unchanged: 0,
  tracker_items: 1,
  skipped: 0,
  parents_unresolved: 0,
  partial: false,
  next_cursor: null,
  stop_reason: null,
  ...extra,
});

export const refused = (extra: Partial<ApiError>): TrackerRequestError =>
  new TrackerRequestError({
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

/** The project's TS lib predates `Promise.withResolvers`. */
export function deferred<T>() {
  let resolve!: (value: T) => void;
  const promise = new Promise<T>((done) => {
    resolve = done;
  });
  return { promise, resolve };
}

export class TrackerWorkHarness extends ComponentHarness {
  static hostSelector = 'app-tracker-work';

  async click(selector: string): Promise<void> {
    await (await this.locatorFor(selector)()).click();
  }
  async exists(selector: string): Promise<boolean> {
    return (await this.locatorForOptional(selector)()) !== null;
  }
  async text(selector: string): Promise<string> {
    return (await this.locatorFor(selector)()).text();
  }
  async texts(selector: string): Promise<string[]> {
    const found = await this.locatorForAll(selector)();
    return Promise.all(found.map((element) => element.text()));
  }
  async attribute(selector: string, name: string): Promise<string | null> {
    return (await this.locatorFor(selector)()).getAttribute(name);
  }
  async hasClass(selector: string, name: string): Promise<boolean> {
    return (await this.locatorFor(selector)()).hasClass(name);
  }
  async focused(selector: string): Promise<boolean> {
    return (await this.locatorFor(selector)()).isFocused();
  }
  async type(field: string, value: string): Promise<void> {
    const input = await this.locatorFor(`input[data-field="${field}"]`)();
    await input.setInputValue(value);
    await input.dispatchEvent('input');
  }
  async chooseResource(name: string): Promise<void> {
    await this.click('hlm-select-trigger button');
    const items = this.documentRootLocatorFactory().locatorForAll('hlm-select-item');
    for (const item of await items()) {
      if ((await item.text()) === name) {
        await item.click();
        return;
      }
    }
    throw new Error('No resource named ' + name);
  }
  /** The count shown under `data-count`, inside the block matching `within`. */
  async count(within: string, id: string): Promise<string> {
    return this.text(`${within} [data-count="${id}"] dd`);
  }
}

export interface TrackerSetupOptions {
  readonly provider?: 'jira_cloud' | 'linear';
  readonly state?: 'active' | 'needs_reauth';
  readonly canWrite?: boolean;
  readonly desktop?: boolean;
  /** Answers in order; the last one repeats. */
  readonly syncs?: readonly TrackerSyncStatusDto[];
  readonly resources?: readonly TrackerResourceDto[];
}

/** The work block over a fake data service; fake timers drive polling and Retry-After waits. */
export async function setupTrackerWork(options: TrackerSetupOptions = {}) {
  const answers = [...(options.syncs ?? [sync()])];
  const resources = options.resources ?? [{ id: 'site-1', name: 'Minh Châu' }];
  const data = {
    getSyncStatus: vi.fn<TrackerDataService['getSyncStatus']>(() => {
      const next = answers.length > 1 ? answers.shift() : answers[0];
      return Promise.resolve(next ?? sync());
    }),
    requestSync: vi.fn<TrackerDataService['requestSync']>().mockResolvedValue(sync()),
    listResources: vi
      .fn<TrackerDataService['listResources']>()
      .mockResolvedValue({ resources: [...resources] }),
    previewImport: vi
      .fn<TrackerDataService['previewImport']>()
      .mockResolvedValue(previewPage(['PAY-1', 'PAY-2'])),
    importIssues: vi.fn<TrackerDataService['importIssues']>().mockResolvedValue(imported()),
  };
  const desktop = signal(options.desktop ?? true);
  TestBed.configureTestingModule({
    providers: [
      provideZonelessChangeDetection(),
      { provide: TrackerDataService, useValue: data },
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
  const fixture = TestBed.createComponent(TrackerWorkComponent);
  fixture.componentRef.setInput('projectId', 'p1');
  fixture.componentRef.setInput('connectionId', 'c1');
  fixture.componentRef.setInput('provider', options.provider ?? 'jira_cloud');
  fixture.componentRef.setInput('connectionState', options.state ?? 'active');
  fixture.componentRef.setInput('canWrite', options.canWrite ?? true);
  const stale = vi.fn();
  fixture.componentInstance.connectionStale.subscribe(stale);
  const work = await TestbedHarnessEnvironment.harnessForFixture(fixture, TrackerWorkHarness);
  /** Lets time pass, then renders what it produced. */
  const advance = async (ms = 0): Promise<void> => {
    await vi.advanceTimersByTimeAsync(ms);
    fixture.detectChanges();
  };
  const announced = () => work.text('app-live-status');
  return { fixture, work, data, desktop, stale, advance, announced };
}
