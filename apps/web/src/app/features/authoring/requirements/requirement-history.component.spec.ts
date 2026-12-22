import { provideZonelessChangeDetection, signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow';
import { RequirementEditorStore } from './requirement-editor.store';
import { REQUIREMENT_HISTORY_COPY as copy } from './requirement-history.copy';
import { RequirementHistoryComponent } from './requirement-history.component';
import { RequirementHistoryStore } from './requirement-history.store';
import { RequirementsDataService } from '../../../core/data/requirements-data.service';
import { RequirementsRoute } from './requirements-route';
import { RequirementsStore } from './requirements.store';
import { failure, fakeRoute, headOf, NARROW_ALLOWED, versionRow } from './requirements.testing';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';

provideLayoutTestStubs();

// Pager button label from shared/ui/data-table/data-table-pager.component.ts.
const NEXT_PAGE = 'Next page';

function button(label: string) {
  return [...document.querySelectorAll<HTMLButtonElement>('button')].find(
    (candidate) =>
      (candidate.getAttribute('aria-label') ?? (candidate.textContent ?? '').trim()) === label,
  );
}

function clickButton(label: string) {
  const target = button(label);
  if (!target) throw new Error('Missing button: ' + label);
  target.click();
}

function bodyText(): string {
  return document.body.textContent ?? '';
}

function setReason(text: string) {
  const area = document.querySelector<HTMLTextAreaElement>('textarea');
  if (!area) throw new Error('Missing reason field');
  area.value = text;
  area.dispatchEvent(new Event('input'));
}

async function settle(fixture: ComponentFixture<RequirementHistoryComponent>) {
  await fixture.whenStable();
  fixture.detectChanges();
  await fixture.whenStable();
  fixture.detectChanges();
}

describe('RequirementHistoryComponent', () => {
  const route = fakeRoute();
  const data = { listRequirementVersions: vi.fn(), restoreRequirement: vi.fn() };
  const editor = {
    base: signal(headOf()),
    removed: signal(false),
    dirty: signal(false),
    busy: signal(false),
    head: { reload: vi.fn() },
  };
  const list = { noteChanged: vi.fn() };
  const versions = [
    versionRow(2, {
      version_id: 'v2',
      body: 'Second body',
      content_hash: 'hash-two',
      reason: 'Clarified scope',
    }),
    versionRow(1, { version_id: 'v1', body: 'First body' }),
  ];

  beforeEach(() => {
    route.canWrite.set(true);
    route.panel.set('history');
    data.listRequirementVersions
      .mockReset()
      .mockResolvedValue({ items: versions, next_cursor: null });
    data.restoreRequirement.mockReset().mockResolvedValue({ version_no: 3 });
    editor.head.reload.mockClear();
    list.noteChanged.mockClear();
    TestBed.configureTestingModule({
      imports: [RequirementHistoryComponent],
      providers: [
        provideZonelessChangeDetection(),
        { provide: RequirementsRoute, useValue: route },
        { provide: RequirementsDataService, useValue: data },
        { provide: RequirementEditorStore, useValue: editor },
        { provide: RequirementsStore, useValue: list },
        { provide: NarrowMutationPolicy, useValue: NARROW_ALLOWED },
        RequirementHistoryStore,
      ],
    });
  });
  afterEach(() => TestBed.resetTestingModule());

  async function mount() {
    const fixture = TestBed.createComponent(RequirementHistoryComponent);
    fixture.componentRef.setInput('requirementId', 'r1');
    await settle(fixture);
    return fixture;
  }

  async function openRestoreFrom(fixture: ComponentFixture<RequirementHistoryComponent>) {
    clickButton(copy.viewNamed(2));
    await settle(fixture);
    clickButton(copy.restoreBody);
    await settle(fixture);
  }

  it('pages with the server cursor even when the page is short', async () => {
    data.listRequirementVersions.mockResolvedValueOnce({
      items: [versions[0]],
      next_cursor: 'cursor-2',
    });
    const fixture = await mount();
    clickButton(NEXT_PAGE);
    await settle(fixture);
    expect(data.listRequirementVersions.mock.calls.at(-1)?.[2]).toEqual(
      expect.objectContaining({ cursor: 'cursor-2' }),
    );
  });

  it('does not offer a next page when the server returns no cursor', async () => {
    const fixture = await mount();
    await settle(fixture);
    expect(button(copy.viewNamed(2))).toBeDefined();
    expect(button(NEXT_PAGE)?.disabled ?? true).toBe(true);
  });

  it('opens the version dialog with the immutable body and full hash', async () => {
    const fixture = await mount();
    clickButton(copy.viewNamed(2));
    await settle(fixture);
    expect(bodyText()).toContain('Second body');
    expect(bodyText()).toContain('hash-two');
    expect(bodyText()).toContain('Clarified scope');
  });

  it('refuses a blank reason and sends no restore until a reason is entered', async () => {
    const fixture = await mount();
    await openRestoreFrom(fixture);
    clickButton(copy.restore);
    await settle(fixture);
    expect(data.restoreRequirement).not.toHaveBeenCalled();
    expect(bodyText()).toContain(copy.reasonError);

    setReason('Restore for audit');
    clickButton(copy.restore);
    await settle(fixture);
    expect(data.restoreRequirement).toHaveBeenCalledTimes(1);
  });

  it('restores as a new head and reports the new version number', async () => {
    const fixture = await mount();
    await openRestoreFrom(fixture);
    setReason('Clarified scope');
    clickButton(copy.restore);
    await settle(fixture);
    const [, , body, etag] = data.restoreRequirement.mock.calls[0] as unknown[];
    expect(body).toEqual({ version_id: 'v2', reason: 'Clarified scope' });
    expect(etag).toBe('"5"');
    expect(bodyText()).toContain(copy.restored(3));
    expect(editor.head.reload).toHaveBeenCalled();
    expect(list.noteChanged).toHaveBeenCalled();
  });

  it('hides Restore in read-only mode while keeping the version readable', async () => {
    route.canWrite.set(false);
    const fixture = await mount();
    clickButton(copy.viewNamed(2));
    await settle(fixture);
    expect(bodyText()).toContain('Second body');
    expect(button(copy.restoreBody)).toBeUndefined();

    route.canWrite.set(true);
    await settle(fixture);
    expect(button(copy.restoreBody)).toBeDefined();
  });

  it('keeps the typed reason through a 412 conflict and lets the user retry', async () => {
    data.restoreRequirement.mockRejectedValueOnce(
      failure('precondition_failed', 'precondition_failed'),
    );
    const fixture = await mount();
    await openRestoreFrom(fixture);
    setReason('Clarified scope');
    clickButton(copy.restore);
    await settle(fixture);
    expect(data.restoreRequirement).toHaveBeenCalledTimes(1);
    expect(document.querySelector('app-conflict-dialog')).not.toBeNull();
    expect(bodyText()).toContain('Review conflict');

    clickButton('Keep editing');
    await settle(fixture);
    expect(document.querySelector('app-conflict-dialog')).toBeNull();
    expect(document.querySelector<HTMLTextAreaElement>('textarea')?.value).toBe('Clarified scope');

    clickButton(copy.restore);
    await settle(fixture);
    expect(data.restoreRequirement).toHaveBeenCalledTimes(2);
    expect(bodyText()).toContain(copy.restored(3));
  });
});
