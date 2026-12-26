import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { provideZonelessChangeDetection, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap } from '@angular/router';
import { of } from 'rxjs';
import type { ManualCaseDetailDto, UpdateManualCaseRequest } from '@evidgate/sdk';
import { AuthoringEditorDataService } from '../../../core/data/authoring-editor-data.service';
import { ApiRequestError } from '../../../core/http/api-error';
import { SessionStore } from '../../../core/session/session.store';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { provideNoLinkedBugs } from '../../../shared/testing/tracker-bugs.testing';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow';
import { EditorPage } from './editor.page';
import { EditorHarness, provideNoCaseContext } from './editor.page.testing';

provideLayoutTestStubs();

const CASE: ManualCaseDetailDto = {
  case_id: 'a4430000-0000-4000-8000-000000000001',
  code: 'AUTH-001',
  checklist_item_id: 'a4430000-0000-4000-8000-000000000010',
  node_id: 'a4430000-0000-4000-8000-000000000011',
  title: 'Review checkout total',
  description: null,
  precondition: null,
  priority: 'high',
  steps: [
    { no: 1, action: 'Confirm order', expected: 'Total is shown' },
    { no: 2, action: 'Open the receipt', expected: '' },
  ],
  state: 'draft',
  version: 2,
  created_at: '2026-11-18T00:00:00Z',
  updated_at: '2026-11-19T00:00:00Z',
};

const refusedAt = (path: string) =>
  new ApiRequestError({
    kind: 'validation',
    status: 422,
    code: 'request_invalid',
    message: 'Refused',
    requestId: 'request-1',
    retryable: false,
    retryAfterSeconds: null,
    details: [{ path, reason: 'value_invalid' }],
  });

describe('EditorPage expected results and refused saves', () => {
  const updateCase = vi.fn<AuthoringEditorDataService['updateCase']>();

  beforeEach(() => {
    updateCase.mockReset();
    updateCase.mockResolvedValue({ view: { ...CASE, version: 3 }, etag: '"3"' });
    TestBed.configureTestingModule({
      imports: [EditorPage],
      providers: [
        provideZonelessChangeDetection(),
        {
          provide: AuthoringEditorDataService,
          useValue: {
            readCase: () => Promise.resolve({ view: CASE, etag: '"2"' }),
            updateCase,
            versions: () => Promise.resolve({ items: [], next_cursor: null }),
          },
        },
        provideNoCaseContext(),
        provideNoLinkedBugs(),
        {
          provide: ActivatedRoute,
          useValue: {
            paramMap: of(convertToParamMap({ caseId: CASE.case_id })),
            snapshot: { data: { pageHeadingLevel: 1 } },
          },
        },
        {
          provide: SessionStore,
          useValue: {
            currentOrg: signal({ id: 'o1' }),
            currentProject: signal({ id: 'p1' }),
            resolveScope: () => Promise.resolve('resolved'),
            has: () => true,
          },
        },
        {
          provide: NarrowMutationPolicy,
          useValue: { narrow: signal(false), canMutate: () => true, allowsMutation: () => true },
        },
      ],
    });
  });

  async function mount() {
    const fixture = TestBed.createComponent(EditorPage);
    await fixture.whenStable();
    return TestbedHarnessEnvironment.harnessForFixture(fixture, EditorHarness);
  }

  it('marks only the steps with no expected result and saves them as empty text', async () => {
    const editor = await mount();
    expect(await editor.hints()).toEqual(['No expected result yet']);

    await editor.fill('case-step-0-expected', '');
    expect(await editor.hints()).toHaveLength(2);
    await editor.click('[data-editor-save]');

    const body: UpdateManualCaseRequest | undefined = updateCase.mock.calls[0]?.[2];
    expect(body?.steps?.map((step) => step.expected)).toEqual(['', '']);
  });

  it('focuses the first refused field when the form refuses the press', async () => {
    const editor = await mount();
    await editor.fill('case-step-1-action', '');
    await editor.fill('case-step-0-action', '');
    await editor.click('[data-editor-save]');

    expect(await editor.focused('case-step-0-action')).toBe(true);
    await editor.fill('case-title', '');
    await editor.click('[data-editor-save]');
    expect(await editor.focused('case-title')).toBe(true);
    expect(updateCase).not.toHaveBeenCalled();
  });

  it.each([
    ['/reason', 'case-reason'],
    ['/description', 'case-description'],
    ['/priority', 'case-priority'],
    ['/steps/1/expected', 'case-step-1-expected'],
    ['/steps/1', 'case-step-1-action'],
    ['/steps', 'case-step-0-action'],
  ])('focuses the field the server refused at %s', async (path, id) => {
    updateCase.mockRejectedValue(refusedAt(path));
    const editor = await mount();
    await editor.click('[data-editor-save]');

    expect(await editor.focused(id)).toBe(true);
  });
});
