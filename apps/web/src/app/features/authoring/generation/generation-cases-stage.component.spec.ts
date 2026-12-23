import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import type { AcceptGenerationResponse, GenerationDetailDto } from '@evidgate/sdk';

import { AuthoringGenerationDataService } from '../../../core/data/authoring-generation-data.service';
import { SessionStore } from '../../../core/session/session.store';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow/narrow-mutation-policy';
import { GenerationCasesStageComponent } from './generation-cases-stage.component';
import { GenerationFlowStore } from './generation-flow.store';
import { GenerationReviewStore } from './generation-review.store';
import { GenerationRunStore } from './generation-run.store';
import {
  PROJECT,
  RUN,
  checklistItem,
  detailWith,
  manualCase,
  narrowStub,
  outputRef,
  sessionStub,
} from './generation-stages.testing';

const HOSTILE = '<a href="javascript:alert(1)">x</a> https://evil.example \u202Eexe.txt';
const APPLIED = Array.from({ length: 12 }, (_, index) =>
  checklistItem(`i${index}`, { state: 'active' }),
);

provideLayoutTestStubs();
describe('GenerationCasesStageComponent', () => {
  const listChecklistItems = vi.fn<AuthoringGenerationDataService['listChecklistItems']>();
  const readManualCase = vi.fn<AuthoringGenerationDataService['readManualCase']>();
  const accept = vi.fn<AuthoringGenerationDataService['accept']>();

  beforeEach(() => {
    vi.clearAllMocks();
    listChecklistItems.mockResolvedValue({ items: APPLIED, complete: true });
    readManualCase.mockImplementation((_project, id) => Promise.resolve(manualCase(id)));
  });

  async function setup(
    detail: GenerationDetailDto | null,
    { permissions = ['authoring:write', 'authoring:generate'], narrow = false } = {},
  ) {
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        GenerationFlowStore,
        GenerationReviewStore,
        {
          provide: AuthoringGenerationDataService,
          useValue: { listChecklistItems, readManualCase, accept, read: vi.fn() },
        },
        { provide: GenerationRunStore, useValue: { refresh: vi.fn() } },
        { provide: SessionStore, useValue: sessionStub(permissions) },
        { provide: NarrowMutationPolicy, useValue: narrowStub(narrow) },
      ],
    });
    const flow = TestBed.inject(GenerationFlowStore);
    flow.configure({ projectId: PROJECT, canGenerate: true, narrow });
    const store = TestBed.inject(GenerationReviewStore);
    store.configure({ canWrite: permissions.includes('authoring:write'), narrow });
    if (detail) store.setRun(PROJECT, RUN, detail, '"1"');
    const fixture = TestBed.createComponent(GenerationCasesStageComponent);
    const requested = vi.fn();
    fixture.componentInstance.estimateRequested.subscribe(requested);
    await vi.waitFor(() => expect(store.loading()).toBe(false));
    await fixture.whenStable();
    const root = fixture.nativeElement as HTMLElement;
    const click = async (element: Element | null) => {
      (element as HTMLElement).click();
      await fixture.whenStable();
    };
    const itemBox = (id: string) =>
      root.querySelector<HTMLElement>(`[data-item="${id}"] [role="checkbox"]`);
    return { fixture, root, flow, store, click, itemBox, requested };
  }

  const caseDetail = (ids: string[]) =>
    detailWith(
      ids.map((id) => outputRef('manual_test_case', id)),
      { action: 'test_case' },
    );

  it('writes the chosen items to the flow and asks for an estimate', async () => {
    const { root, flow, click, itemBox, requested } = await setup(null);
    const request = root.querySelector<HTMLButtonElement>('[data-request-estimate]');
    expect(listChecklistItems).toHaveBeenCalledWith(
      PROJECT,
      { state: 'active' },
      expect.any(AbortSignal),
    );
    expect(request?.disabled).toBe(true);

    await click(itemBox('i1'));
    await click(itemBox('i3'));
    await click(request);

    expect(flow.outputKind()).toBe('test_case');
    expect(flow.selectedItemIds()).toEqual(['i1', 'i3']);
    expect(requested).toHaveBeenCalledTimes(1);
  });

  it('allows no more than ten items', async () => {
    const { flow, click, itemBox } = await setup(null);

    for (let index = 0; index < 11; index += 1) await click(itemBox(`i${index}`));

    expect(flow.selectedItemIds()).toHaveLength(10);
    expect(flow.selectedItemIds()).not.toContain('i10');
  });

  it('shows each case in full with an editor link and accepts exactly the chosen case', async () => {
    accept.mockResolvedValue({
      changed: true,
      accepted: [
        { entity_kind: 'manual_test_case', entity_id: 'm2', version_id: 'v', version_no: 2 },
      ],
    } satisfies AcceptGenerationResponse);
    const { root, click } = await setup(caseDetail(['m1', 'm2']));
    const second = root.querySelector('[data-draft="manual_test_case:m2"]') as HTMLElement;

    expect(second.textContent).toContain('Signed in');
    expect(second.textContent).toContain('Open the cart');
    expect(second.textContent).toContain('The total is shown');
    expect(second.querySelector('[data-case-link]')?.getAttribute('href')).toBe(
      `/orgs/org-1/projects/${PROJECT}/authoring/cases/m2`,
    );

    await click(second.querySelector('[role="checkbox"]'));
    await click(root.querySelector('[data-accept]'));

    expect(accept.mock.calls[0]?.[2]).toEqual({
      refs: [{ entity_kind: 'manual_test_case', entity_id: 'm2', version_no: 1 }],
    });
    expect(second.getAttribute('data-readiness')).toBe('accepted');
    expect(second.textContent).toContain('Open the cart');
  });

  it('renders hostile case text as inert text', async () => {
    readManualCase.mockResolvedValue(
      manualCase('m1', {
        title: HOSTILE,
        precondition: HOSTILE,
        steps: [{ no: 1, action: HOSTILE, expected: HOSTILE, data: HOSTILE }],
      }),
    );
    const { root } = await setup(caseDetail(['m1']));
    const draft = root.querySelector('[data-draft="manual_test_case:m1"]') as HTMLElement;

    expect(draft.textContent).toContain(HOSTILE);
    expect(draft.querySelectorAll('a')).toHaveLength(1);
    expect(draft.querySelector('a')?.hasAttribute('data-case-link')).toBe(true);
  });

  it.each([
    ['a reader', { permissions: ['authoring:read'] }],
    ['a narrow screen', { narrow: true }],
  ])('offers %s the cases but no picker or accept action', async (_who, options) => {
    const { root } = await setup(caseDetail(['m1']), options);

    expect(root.querySelector('[data-draft]')).not.toBeNull();
    expect(
      root.querySelector('[role="checkbox"], [data-accept], [data-request-estimate]'),
    ).toBeNull();
    expect(listChecklistItems).not.toHaveBeenCalled();
  });
});
