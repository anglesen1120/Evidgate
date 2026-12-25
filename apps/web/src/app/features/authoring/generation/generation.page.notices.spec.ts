// What the screen keeps saying around a run: the unreviewed-output notice and the answers to a
// cancel, on whichever step the page shows.
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';

import { AiCreditDataService } from '../../../core/data/ai-credit-data.service';
import { AiSettingsDataService } from '../../../core/data/ai-settings-data.service';
import { AuthoringAttachmentDataService } from '../../../core/data/authoring-attachment-data.service';
import { AuthoringGenerationDataService } from '../../../core/data/authoring-generation-data.service';
import { SessionStore } from '../../../core/session/session.store';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow/narrow-mutation-policy';
import { AuthoringDataService } from '../authoring-data.service';
import { attachmentStub } from './generation-attachment.testing';
import { GenerationRunStore } from './generation-run.store';
import { apiFailure, detailWith, narrowStub, PROJECT, RUN } from './generation-stages.testing';
import { deferred } from './generation.testing';
import { GenerationPage } from './generation.page';

describe('GenerationPage notices', () => {
  provideLayoutTestStubs();
  const read = vi.fn<AuthoringGenerationDataService['read']>();
  const cancel = vi.fn<AuthoringGenerationDataService['cancel']>();
  let harness: RouterTestingHarness;

  beforeEach(() => {
    read.mockReset().mockResolvedValue({
      detail: detailWith([], {
        state: 'running',
        outcome_code: null,
        progress: { stage: 'generate', eta_class: null },
      }),
      etag: '"1"',
      retryAfterSeconds: null,
    });
    cancel.mockReset();
    TestBed.configureTestingModule({
      providers: [
        provideRouter([
          { path: 'orgs/:orgId/projects/:projectId/generation', component: GenerationPage },
        ]),
        { provide: AuthoringGenerationDataService, useValue: { read, cancel } },
        { provide: AuthoringAttachmentDataService, useValue: attachmentStub() },
        {
          provide: AuthoringDataService,
          useValue: { listTree: () => Promise.resolve({ items: [], next_cursor: null }) },
        },
        { provide: AiCreditDataService, useValue: { read: vi.fn() } },
        {
          provide: AiSettingsDataService,
          useValue: { read: () => Promise.resolve({ view: { version_no: 4 }, etag: '"4"' }) },
        },
        {
          provide: SessionStore,
          useValue: {
            currentProject: signal({ id: PROJECT, name: 'Storefront' }),
            currentOrg: signal({ id: 'org-1' }),
            has: (code: string) => ['authoring:read', 'authoring:generate'].includes(code),
          },
        },
        { provide: NarrowMutationPolicy, useValue: narrowStub(false) },
      ],
    });
  });

  async function settle(): Promise<void> {
    for (let n = 0; n < 5; n += 1) {
      await new Promise((resolve) => setTimeout(resolve));
      await harness.fixture.whenStable();
    }
  }

  async function openRun(): Promise<void> {
    harness = await RouterTestingHarness.create();
    await harness.navigateByUrl(
      `/orgs/org-1/projects/${PROJECT}/generation?run=${RUN}`,
      GenerationPage,
    );
    await settle();
  }

  function find(selector: string): HTMLElement | null {
    return document.querySelector<HTMLElement>(selector);
  }

  async function cancelRun(): Promise<void> {
    find('[data-generation-cancel]')!.click();
    await settle();
    find('[data-cancel-confirm]')!.click();
    await settle();
  }

  it('marks the unreviewed-output notice with an information icon', async () => {
    await openRun();
    expect(find('[data-generation-unreviewed] > hlm-icon')).not.toBeNull();
  });

  it('keeps Cancel disabled for the Retry-After of a failed cancel', async () => {
    cancel.mockRejectedValue(
      apiFailure({ status: 429, kind: 'rate_limited', retryable: true, retryAfterSeconds: 30 }),
    );
    await openRun();
    await cancelRun();
    expect(find('[data-generation-cancel]')).toHaveProperty('disabled', true);
  });

  it('keeps "nothing was canceled" on screen when the run had already succeeded', async () => {
    await openRun();
    cancel.mockResolvedValue({ changed: false, state: 'succeeded' });
    read.mockResolvedValue({ detail: detailWith([]), etag: '"2"', retryAfterSeconds: null });
    await cancelRun();
    expect(find('[data-run-succeeded]')).not.toBeNull();
    expect(find('[data-cancel-unchanged]')).not.toBeNull();
    expect(find('[data-generation-cancel]')).toBeNull();
  });

  it('stays on the progress step when the run succeeds while the cancel is in flight', async () => {
    await openRun();
    const answer = deferred<{ state: 'succeeded'; changed: boolean }>();
    cancel.mockReturnValue(answer.promise);
    await cancelRun();
    read.mockResolvedValue({ detail: detailWith([]), etag: '"2"', retryAfterSeconds: null });
    await harness.routeDebugElement!.injector.get(GenerationRunStore).refresh();
    await settle();
    expect(find('[data-run-succeeded]')).not.toBeNull();
    answer.resolve({ state: 'succeeded', changed: false });
    await settle();
    expect(find('[data-cancel-unchanged]')).not.toBeNull();
  });
});
