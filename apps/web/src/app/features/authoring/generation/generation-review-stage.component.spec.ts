import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import type { AcceptGenerationResponse, GenerationDetailDto } from '@evidgate/sdk';

import {
  AuthoringGenerationDataService,
  type GenerationRead,
} from '../../../core/data/authoring-generation-data.service';
import { AuthoringPendingDataService } from '../../../core/data/authoring-pending-data.service';
import { SessionStore } from '../../../core/session/session.store';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow/narrow-mutation-policy';
import { GenerationFlowStore } from './generation-flow.store';
import { GenerationReviewStageComponent } from './generation-review-stage.component';
import { GenerationReviewStore } from './generation-review.store';
import { GenerationRunStore } from './generation-run.store';
import {
  PROJECT,
  RUN,
  apiFailure,
  checklistItem,
  detailWith,
  narrowStub,
  outputRef,
  sessionStub,
} from './generation-stages.testing';

const HOSTILE = '<img src=x onerror=alert(1)> https://evil.example/a \u202Etxt.exe';

provideLayoutTestStubs();
describe('GenerationReviewStageComponent', () => {
  const listChecklistItems = vi.fn<AuthoringGenerationDataService['listChecklistItems']>();
  const accept = vi.fn<AuthoringGenerationDataService['accept']>();
  const read = vi.fn<AuthoringGenerationDataService['read']>();
  const refresh = vi.fn().mockResolvedValue(undefined);

  beforeEach(() => {
    vi.clearAllMocks();
    listChecklistItems.mockResolvedValue({
      items: [checklistItem('c1'), checklistItem('c2')],
      complete: true,
    });
    accept.mockResolvedValue({
      changed: true,
      accepted: [
        { entity_kind: 'checklist_item', entity_id: 'c2', version_id: 'v', version_no: 2 },
      ],
    } satisfies AcceptGenerationResponse);
  });

  async function setup(
    detail: GenerationDetailDto = detailWith([
      outputRef('checklist_item', 'c1'),
      outputRef('checklist_item', 'c2'),
    ]),
    { permissions = ['authoring:write'], narrow = false } = {},
  ) {
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        GenerationFlowStore,
        GenerationReviewStore,
        {
          provide: AuthoringGenerationDataService,
          useValue: { listChecklistItems, accept, read, readManualCase: vi.fn() },
        },
        { provide: GenerationRunStore, useValue: { refresh } },
        { provide: SessionStore, useValue: sessionStub(permissions) },
        { provide: NarrowMutationPolicy, useValue: narrowStub(narrow) },
        {
          provide: AuthoringPendingDataService,
          useValue: {
            queue: vi.fn(),
            listPending: vi.fn().mockResolvedValue({ items: [], next_cursor: null }),
            itemCases: vi.fn().mockResolvedValue({ items: [], next_cursor: null }),
          },
        },
      ],
    });
    const store = TestBed.inject(GenerationReviewStore);
    store.configure({ canWrite: permissions.includes('authoring:write'), narrow });
    store.setRun(PROJECT, RUN, detail, '"1"');
    const fixture = TestBed.createComponent(GenerationReviewStageComponent);
    await vi.waitFor(() => expect(store.loading()).toBe(false));
    await fixture.whenStable();
    const root = fixture.nativeElement as HTMLElement;
    const draft = (id: string) =>
      root.querySelector<HTMLElement>(`[data-draft="checklist_item:${id}"]`) as HTMLElement;
    const box = (id: string) => draft(id).querySelector<HTMLElement>('[role="checkbox"]');
    const click = async (element: Element | null) => {
      (element as HTMLElement).click();
      await fixture.whenStable();
    };
    return { fixture, root, store, draft, box, click };
  }

  it('accepts exactly the chosen drafts and re-reads the run', async () => {
    const { root, box, draft, click } = await setup();

    await click(box('c2'));
    await click(root.querySelector('[data-accept]'));

    expect(accept).toHaveBeenCalledTimes(1);
    expect(accept.mock.calls[0]?.[2]).toEqual({
      refs: [{ entity_kind: 'checklist_item', entity_id: 'c2', version_no: 1 }],
    });
    await vi.waitFor(() => expect(refresh).toHaveBeenCalled());
    expect(root.querySelector('[data-accepted]')?.textContent).toContain('Title c2');
    expect(draft('c2').getAttribute('data-readiness')).toBe('accepted');
  });

  it.each([
    ['not_a_draft', 'conflict', 409, true],
    ['not_in_generation', 'validation', 422, true],
    ['checklist_item_retired', 'validation', 422, false],
  ] as const)(
    'offers a reload after a %s refusal only if stale',
    async (reason, kind, status, offered) => {
      accept.mockRejectedValue(
        apiFailure({ kind, status, retryable: false, details: [{ path: '/refs/0', reason }] }),
      );
      const { root, box, click } = await setup();
      await click(box('c1'));
      await click(root.querySelector('[data-accept]'));

      const reload = root.querySelector('[data-refusal] button');
      expect(reload !== null).toBe(offered);
      if (!offered) return;
      read.mockResolvedValue({
        detail: detailWith([outputRef('checklist_item', 'c1'), outputRef('checklist_item', 'c2')]),
        etag: '"2"',
        retryAfterSeconds: null,
      } satisfies GenerationRead);
      await click(reload);

      await vi.waitFor(() => expect(read).toHaveBeenCalled());
    },
  );

  it('keeps the accept button off while the server asks to wait', async () => {
    accept.mockRejectedValue(
      apiFailure({ kind: 'rate_limited', status: 429, retryAfterSeconds: 30 }),
    );
    const { root, box, click } = await setup();
    await click(box('c1'));
    await click(root.querySelector('[data-accept]'));

    await click(root.querySelector('[data-accept]'));

    expect(root.querySelector<HTMLButtonElement>('[data-accept]')?.disabled).toBe(true);
    expect(accept).toHaveBeenCalledTimes(1);
  });

  it('keeps the button off and the reason shown after unreadable drafts are reloaded', async () => {
    listChecklistItems.mockResolvedValue({ items: [checklistItem('c1')], complete: false });
    accept.mockRejectedValue(
      apiFailure({ kind: 'rate_limited', status: 429, retryAfterSeconds: 30 }),
    );
    read.mockResolvedValue({
      detail: detailWith([outputRef('checklist_item', 'c1'), outputRef('checklist_item', 'c2')]),
      etag: '"1"',
      retryAfterSeconds: null,
    } satisfies GenerationRead);
    const { root, store, box, click } = await setup();
    await click(box('c1'));
    await click(root.querySelector('[data-accept]'));

    await click(root.querySelector('[data-read-failed] button'));
    await vi.waitFor(() => expect(store.loading()).toBe(false));
    await click(root.querySelector('[data-accept]'));

    expect(read).toHaveBeenCalledTimes(1);
    expect(accept).toHaveBeenCalledTimes(1);
    expect(root.querySelector<HTMLButtonElement>('[data-accept]')?.disabled).toBe(true);
    expect(root.querySelector('app-retry-after')?.textContent).toContain('30');
  });

  it('does not offer to reload the drafts while an accept is in flight', async () => {
    listChecklistItems.mockResolvedValue({ items: [checklistItem('c1')], complete: false });
    accept.mockReturnValue(new Promise(() => undefined));
    const { root, box, click } = await setup();
    const reload = () => root.querySelector<HTMLButtonElement>('[data-read-failed] button');
    expect(reload()?.disabled).toBe(false);

    await click(box('c1'));
    await click(root.querySelector('[data-accept]'));

    expect(reload()?.disabled).toBe(true);
  });

  it('accepts nothing on a stale version, keeps the selection and reloads only on request', async () => {
    accept.mockRejectedValue(apiFailure({ kind: 'precondition_failed', status: 412 }));
    const { root, box, click } = await setup();

    await click(box('c1'));
    await click(root.querySelector('[data-accept]'));

    expect(root.querySelector('[data-conflict]')).not.toBeNull();
    expect(root.querySelector('[data-accepted]')).toBeNull();
    expect(box('c1')?.getAttribute('aria-checked')).toBe('true');
    expect(refresh).not.toHaveBeenCalled();
    expect(read).not.toHaveBeenCalled();

    read.mockResolvedValue({
      detail: detailWith([outputRef('checklist_item', 'c1'), outputRef('checklist_item', 'c2')]),
      etag: '"2"',
      retryAfterSeconds: null,
    } satisfies GenerationRead);
    await click(root.querySelector('[data-conflict] button'));

    await vi.waitFor(() => expect(refresh).toHaveBeenCalled());
    expect(read).toHaveBeenCalledWith(PROJECT, RUN, expect.any(AbortSignal));
  });

  it('does not let a moved or unreadable draft be chosen and says why', async () => {
    listChecklistItems.mockResolvedValue({
      items: [checklistItem('c1'), checklistItem('c2', { version: 4 })],
      complete: false,
    });
    const { root, store, box, draft, click } = await setup(
      detailWith([
        outputRef('checklist_item', 'c1'),
        outputRef('checklist_item', 'c2'),
        outputRef('checklist_item', 'c3'),
      ]),
    );

    await click(box('c2'));
    await click(box('c3'));
    expect(store.selectedKeys()).toEqual([]);
    expect(draft('c2').textContent).toContain('changed or removed after generation');
    expect(draft('c3').textContent).toContain('could not be read');

    await click(root.querySelector('[data-select-all]'));
    expect(store.selectedKeys()).toEqual(['checklist_item:c1']);
  });

  it('renders hostile markup, addresses and bidi overrides as inert text', async () => {
    listChecklistItems.mockResolvedValue({
      items: [checklistItem('c1', { title: HOSTILE, description: HOSTILE })],
      complete: true,
    });
    const { draft } = await setup(detailWith([outputRef('checklist_item', 'c1')]));

    expect(draft('c1').querySelector('bdi')?.textContent).toBe(HOSTILE);
    expect(draft('c1').querySelector('[dir="auto"]')?.textContent).toBe(HOSTILE);
    expect(draft('c1').querySelector('img, a, script, iframe')).toBeNull();
  });

  it.each([
    ['a reader without authoring:write', { permissions: ['authoring:read'] }],
    ['a narrow screen', { narrow: true }],
  ])('offers no accept or queue action to %s', async (_who, options) => {
    const { root, draft } = await setup(undefined, options);

    expect(draft('c1').textContent).toContain('Title c1');
    expect(root.querySelector('[role="checkbox"], [data-accept], [data-queue]')).toBeNull();
    expect(root.querySelector('app-checklist-review-tab')).toBeNull();
  });

  it('labels a cache hit as a reuse at no cost and shows the producing snapshot', async () => {
    const { root } = await setup(
      detailWith([outputRef('checklist_item', 'c1')], { cache_hit: true, cost_micro: 0 }),
    );

    expect(root.querySelector('[data-cache-hit]')?.textContent).toContain('cost of 0 AI credits');
    const provenance = (id: string) =>
      root.querySelector(`[data-provenance="${id}"]`)?.textContent ?? '';
    expect(provenance('profile')).toContain('qa');
    expect(provenance('settings')).toContain('general-en');
    expect(provenance('prompt')).toContain('checklist.2026-12');
    expect(provenance('cost')).toContain('0');
  });

  it('says a running generation is still running, never that it produced nothing', async () => {
    const { root } = await setup(detailWith([], { state: 'running' }));

    expect(root.querySelector('[data-run-live]')).not.toBeNull();
    expect(root.querySelector('app-empty-pattern')).toBeNull();
    expect(root.querySelector('[data-accept]')).toBeNull();
  });

  it('opens the queued-change review only for the draft chosen', async () => {
    const { root, draft, click } = await setup();

    expect(root.querySelector('app-checklist-review-tab')).toBeNull();
    await click(draft('c2').querySelector('[data-queue]'));

    expect(root.querySelector('app-checklist-review-tab')).not.toBeNull();
    expect(document.activeElement).toBe(root.querySelector('[data-queue-panel]'));
    expect(draft('c2').querySelector('[data-queue]')?.getAttribute('aria-expanded')).toBe('true');
    expect(draft('c1').querySelector('[data-queue]')?.getAttribute('aria-expanded')).toBe('false');
    expect(accept).not.toHaveBeenCalled();
  });
});
