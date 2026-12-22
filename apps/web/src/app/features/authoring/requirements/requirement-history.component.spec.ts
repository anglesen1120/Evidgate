import { provideZonelessChangeDetection, signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { ApiRequestError } from '../../../core/http/api-error';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow';
import { RequirementEditorStore } from './requirement-editor.store';
import {
  REQUIREMENT_HISTORY_COPY as copy,
  requirementSourceLabel,
} from './requirement-history.copy';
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
      author_membership_id: 'author-7',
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
    const dialog = document.querySelector('hlm-dialog-content')!.textContent;
    expect(dialog).toContain(requirementSourceLabel(versions[0]!.source));
    expect(dialog).toContain('author-7');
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

  const dialogs = () => [
    ...document.querySelectorAll<HTMLElement>('[role="dialog"], [role="alertdialog"]'),
  ];
  const dialogName = () => {
    const id = dialogs()[0]?.getAttribute('aria-labelledby');
    return id ? document.getElementById(id)?.textContent?.trim() : undefined;
  };
  const textarea = () => document.querySelector<HTMLTextAreaElement>('textarea');
  const conflictRefusal = () => failure('precondition_failed', 'precondition_failed');

  async function pressEscape(fixture: ComponentFixture<RequirementHistoryComponent>) {
    document.body.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    await settle(fixture);
  }

  it('reopens the same version after Escape and after an outside click', async () => {
    const fixture = await mount();
    for (const dismiss of [
      () => pressEscape(fixture),
      async () => {
        document.querySelector<HTMLElement>('.cdk-overlay-backdrop')?.click();
        await settle(fixture);
      },
    ]) {
      clickButton(copy.viewNamed(2));
      await settle(fixture);
      expect(bodyText()).toContain('Second body');
      await dismiss();
      expect(dialogs()).toHaveLength(0);
    }
    clickButton(copy.viewNamed(2));
    await settle(fixture);
    expect(dialogs()).toHaveLength(1);
  });

  it('keeps the restore dialog on an outside click and reopens it after Escape', async () => {
    const fixture = await mount();
    await openRestoreFrom(fixture);
    setReason('Typed text');
    document.querySelector<HTMLElement>('.cdk-overlay-backdrop')?.click();
    await settle(fixture);
    expect(textarea()?.value).toBe('Typed text');

    await pressEscape(fixture);
    expect(dialogs()).toHaveLength(0);
    await openRestoreFrom(fixture);
    expect(textarea()).not.toBeNull();
  });

  it('names each dialog and returns focus to the row action after close', async () => {
    const fixture = await mount();
    const invoker = button(copy.viewNamed(2));
    invoker?.focus();
    invoker?.click();
    await settle(fixture);
    expect(dialogName()).toBe(copy.versionTitle);

    clickButton(copy.restoreBody);
    await settle(fixture);
    expect(dialogName()).toBe(copy.restoreTitle);
    expect(document.activeElement).toBe(textarea());

    clickButton(copy.cancel);
    await settle(fixture);
    expect(document.activeElement).toBe(invoker);
  });

  it('states the version being restored and the current head', async () => {
    const fixture = await mount();
    await openRestoreFrom(fixture);
    expect(document.querySelector('[data-restore-from]')?.textContent?.trim()).toBe('2');
    expect(document.querySelector('[data-restore-head]')?.textContent?.trim()).toBe('2');
    expect(textarea()?.getAttribute('aria-required')).toBe('true');
  });

  it('shows one disabled, busy Restoring button while the restore is in flight', async () => {
    let finish: (value: { version_no: number }) => void = () => undefined;
    data.restoreRequirement.mockReturnValueOnce(
      new Promise((resolve) => {
        finish = resolve;
      }),
    );
    const fixture = await mount();
    await openRestoreFrom(fixture);
    setReason('Audit');
    clickButton(copy.restore);
    fixture.detectChanges();
    const confirm = document.querySelector<HTMLButtonElement>('[data-restore-confirm]');
    expect(confirm?.textContent?.trim()).toBe(copy.restoring);
    expect(confirm?.disabled).toBe(true);
    expect(confirm?.getAttribute('aria-busy')).toBe('true');
    expect(bodyText()).not.toContain(copy.unavailable);
    finish({ version_no: 3 });
    await settle(fixture);
    expect(dialogs()).toHaveLength(0);
  });

  it('replaces the restore dialog with the conflict and shows a second 412 again', async () => {
    data.restoreRequirement
      .mockRejectedValueOnce(conflictRefusal())
      .mockRejectedValueOnce(conflictRefusal());
    const fixture = await mount();
    await openRestoreFrom(fixture);
    setReason('Clarified scope');
    for (const attempt of [1, 2]) {
      clickButton(copy.restore);
      await settle(fixture);
      expect(data.restoreRequirement).toHaveBeenCalledTimes(attempt);
      expect(dialogs()).toHaveLength(1);
      expect(bodyText()).toContain('Review conflict');
      expect(textarea()).toBeNull();

      clickButton('Keep editing');
      await settle(fixture);
      expect(dialogs()).toHaveLength(1);
      expect(bodyText()).not.toContain('Review conflict');
      expect(textarea()?.value).toBe('Clarified scope');
      expect(bodyText()).toContain(copy.conflict);
    }
  });

  it('does not reopen a conflict left behind by a closed restore dialog', async () => {
    data.restoreRequirement.mockRejectedValueOnce(conflictRefusal());
    const fixture = await mount();
    await openRestoreFrom(fixture);
    setReason('Clarified scope');
    clickButton(copy.restore);
    await settle(fixture);
    await pressEscape(fixture);
    await pressEscape(fixture);
    await openRestoreFrom(fixture);
    expect(bodyText()).not.toContain('Review conflict');
    expect(textarea()).not.toBeNull();
  });

  it.each([
    ['required', copy.reasonError],
    ['length', copy.reasonTooLong],
    ['invalid_text', copy.reasonRefused],
  ])('shows the server reason refusal %s on the field until it is edited', async (code, text) => {
    const refusal = failure('validation', 'request_invalid');
    data.restoreRequirement.mockRejectedValueOnce(
      new ApiRequestError({ ...refusal.error, details: [{ path: '/reason', reason: code }] }),
    );
    const fixture = await mount();
    await openRestoreFrom(fixture);
    setReason('Audit');
    clickButton(copy.restore);
    await settle(fixture);
    expect(textarea()?.getAttribute('aria-invalid')).toBe('true');
    expect(bodyText()).toContain(text);
    expect(bodyText()).not.toContain(copy.restoreFailed);

    setReason('Audit again');
    await settle(fixture);
    expect(textarea()?.getAttribute('aria-invalid')).toBeNull();
  });

  it('refuses a reason longer than 500 code points without calling the server', async () => {
    const fixture = await mount();
    await openRestoreFrom(fixture);
    setReason('\u{1F600}'.repeat(501));
    clickButton(copy.restore);
    await settle(fixture);
    expect(data.restoreRequirement).not.toHaveBeenCalled();
    expect(bodyText()).toContain(copy.reasonTooLong);

    setReason('\u{1F600}'.repeat(500));
    clickButton(copy.restore);
    await settle(fixture);
    expect(data.restoreRequirement).toHaveBeenCalledTimes(1);
  });

  it('drops the open dialog and the restored message when the requirement changes', async () => {
    const fixture = await mount();
    await openRestoreFrom(fixture);
    setReason('Audit');
    clickButton(copy.restore);
    await settle(fixture);
    expect(bodyText()).toContain(copy.restored(3));
    clickButton(copy.viewNamed(2));
    await settle(fixture);

    route.requirementId.set('r2');
    fixture.componentRef.setInput('requirementId', 'r2');
    await settle(fixture);
    expect(dialogs()).toHaveLength(0);
    expect(bodyText()).not.toContain(copy.restored(3));
    route.requirementId.set('r1');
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
    expect(textarea()?.value).toBe('Clarified scope');

    clickButton(copy.restore);
    await settle(fixture);
    expect(data.restoreRequirement).toHaveBeenCalledTimes(2);
    expect(bodyText()).toContain(copy.restored(3));
  });
});
