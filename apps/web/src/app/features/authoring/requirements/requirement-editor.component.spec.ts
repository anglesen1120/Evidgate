import { LiveAnnouncer } from '@angular/cdk/a11y';
import type { RequirementListItemDto } from '@evidgate/sdk';
import { provideZonelessChangeDetection, signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Router } from '@angular/router';
import { ComponentHarness, type TestElement } from '@angular/cdk/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { ApiRequestError } from '../../../core/http/api-error';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow';
import { AuthoringDataService } from '../authoring-data.service';
import { RequirementEditorComponent } from './requirement-editor.component';
import { RequirementEditorStore } from './requirement-editor.store';
import {
  RequirementConflict,
  RequirementsDataService,
} from '../../../core/data/requirements-data.service';
import { REQUIREMENT_KIND_LABELS } from './requirements.copy';
import { REQUIREMENTS_EDITOR_COPY as copy } from './requirements-editor.copy';
import { RequirementsRoute } from './requirements-route';
import { RequirementsStore } from './requirements.store';
import { NARROW_ALLOWED, failure, fakeRoute, headOf, listRow } from './requirements.testing';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';

provideLayoutTestStubs();

class EditorHarness extends ComponentHarness {
  static hostSelector = 'app-requirement-editor';
  readonly titleInput = this.locatorFor('#requirement-title');
  readonly parentInput = this.locatorFor('input#requirement-parent_requirement_id');
  readonly referenceInput = this.locatorFor('#requirement-external_ref');
  readonly bodyInput = this.locatorFor('#requirement-body');
  readonly reasonInput = this.locatorFor('#requirement-reason');
  readonly kindTrigger = this.locatorFor('button#requirement-kind');
  readonly parentChoice = this.locatorFor('button#requirement-parent_requirement_id');
  readonly saveButton = this.locatorForOptional('button[type="submit"]');
  readonly readOnlyNote = this.locatorForOptional('.requirement-editor__readonly');
}

async function fill(field: TestElement, value: string): Promise<void> {
  await field.setInputValue(value);
  await field.dispatchEvent('input');
  await field.dispatchEvent('blur');
}

class ConflictHarness extends ComponentHarness {
  static hostSelector = '[role="alertdialog"]';
  async text(): Promise<string> {
    return (await this.host()).text();
  }
  /** The text of the elements the dialog names itself by; empty when the IDs point nowhere. */
  async labelText(): Promise<string> {
    const ids = (await (await this.host()).getAttribute('aria-labelledby')) ?? '';
    return ids
      .split(' ')
      .map((id) => document.getElementById(id)?.textContent?.trim() ?? '')
      .join('');
  }
}

function refused(path: string, reason: string): ApiRequestError {
  const { error } = failure('validation', 'validation_failed');
  return new ApiRequestError({ ...error, details: [{ path, reason }] });
}

function firstCall(mock: { mock: { calls: unknown[][] } }): unknown[] {
  const call = mock.mock.calls[0];
  if (!call) throw new Error('mock was not called');
  return call;
}

describe('RequirementEditorComponent', () => {
  const route = fakeRoute();
  const data = {
    getRequirement: vi.fn(),
    createRequirement: vi.fn(),
    updateRequirement: vi.fn(),
    deleteRequirement: vi.fn(),
  };
  // Empty by default, so the parent is typed; a test that picks one fills it.
  const list = { noteChanged: vi.fn(), rows: signal<RequirementListItemDto[]>([]) };
  const authoring = { listTree: vi.fn() };
  const announcer = { announce: vi.fn() };

  async function mount(requirementId: string | null) {
    const fixture: ComponentFixture<RequirementEditorComponent> = TestBed.createComponent(
      RequirementEditorComponent,
    );
    fixture.componentRef.setInput('requirementId', requirementId);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    const harness = await TestbedHarnessEnvironment.harnessForFixture(fixture, EditorHarness);
    return { fixture, harness };
  }

  function newMode(): void {
    route.mode.set('new');
    route.requirementId.set(null);
  }

  function editMode(): void {
    route.mode.set('selected');
    route.requirementId.set('r1');
    data.getRequirement.mockResolvedValue(headOf({ title: 'Original title' }, '"7"'));
  }

  async function clickSave(harness: EditorHarness): Promise<void> {
    const button = await harness.saveButton();
    if (!button) throw new Error('Save is not rendered');
    await button.click();
  }

  beforeEach(() => {
    vi.resetAllMocks();
    route.canWrite.set(true);
    list.rows.set([]);
    data.getRequirement.mockResolvedValue(headOf());
    data.createRequirement.mockResolvedValue({ requirement_id: 'r9', version_no: 1 });
    data.updateRequirement.mockResolvedValue({ version_no: 8 });
    authoring.listTree.mockResolvedValue({ items: [], next_cursor: null });
    TestBed.configureTestingModule({
      providers: [
        provideZonelessChangeDetection(),
        { provide: RequirementsRoute, useValue: route },
        { provide: RequirementsDataService, useValue: data },
        { provide: RequirementsStore, useValue: list },
        { provide: AuthoringDataService, useValue: authoring },
        { provide: LiveAnnouncer, useValue: announcer },
        { provide: NarrowMutationPolicy, useValue: NARROW_ALLOWED },
        { provide: Router, useValue: { navigate: vi.fn().mockResolvedValue(true) } },
        RequirementEditorStore,
      ],
    });
  });

  afterEach(() => TestBed.resetTestingModule());

  describe('create mode', () => {
    it('blocks a blank title with the required error and sends no create', async () => {
      newMode();
      const { harness } = await mount(null);

      await clickSave(harness);

      expect(await (await harness.host()).text()).toContain(copy.errorRequired);
      expect(data.createRequirement).not.toHaveBeenCalled();
    });

    it('creates once with the typed title and one idempotency key', async () => {
      newMode();
      const { harness } = await mount(null);
      await fill(await harness.titleInput(), 'Login flow');

      await clickSave(harness);

      expect(data.createRequirement).toHaveBeenCalledTimes(1);
      const [, body, key] = firstCall(data.createRequirement);
      expect(body).toEqual(expect.objectContaining({ title: 'Login flow' }));
      expect(typeof key).toBe('string');
    });

    it('rejects a reference with characters outside the allowed set', async () => {
      newMode();
      const { harness } = await mount(null);
      await fill(await harness.titleInput(), 'Login flow');
      await fill(await harness.referenceInput(), 'bad ref!');

      await clickSave(harness);

      expect(await (await harness.host()).text()).toContain(copy.errorReference);
      expect(data.createRequirement).not.toHaveBeenCalled();
    });

    it('accepts a reference made only of allowed characters', async () => {
      newMode();
      const { harness } = await mount(null);
      await fill(await harness.titleInput(), 'Login flow');
      await fill(await harness.referenceInput(), 'REQ-1.a:b/c#d');

      await clickSave(harness);

      expect(data.createRequirement).toHaveBeenCalledTimes(1);
    });

    it('counts the body in code points, so 20000 emoji fit the limit', async () => {
      newMode();
      const { harness } = await mount(null);
      await fill(await harness.titleInput(), 'Login flow');
      await fill(await harness.bodyInput(), '\u{1F600}'.repeat(20000));

      expect(await (await harness.host()).text()).toContain(copy.bodyCount(20000));
      expect(await (await harness.host()).text()).not.toContain(copy.errorBodyLimit);

      await clickSave(harness);

      expect(data.createRequirement).toHaveBeenCalledTimes(1);
    });

    it('rejects a body of 20001 code points with the length error', async () => {
      newMode();
      const { harness } = await mount(null);
      await fill(await harness.titleInput(), 'Login flow');
      await fill(await harness.bodyInput(), 'a'.repeat(20001));

      await clickSave(harness);

      expect(await (await harness.host()).text()).toContain(copy.errorBodyLimit);
      expect(data.createRequirement).not.toHaveBeenCalled();
    });

    it('does not mark the untouched required title invalid', async () => {
      newMode();
      const { harness } = await mount(null);
      const title = await harness.titleInput();

      expect(await title.getAttribute('aria-required')).toBe('true');
      expect(await title.getAttribute('aria-invalid')).toBeNull();

      await clickSave(harness);

      expect(await title.getAttribute('aria-invalid')).toBe('true');
    });

    it('rejects an over-long title and a partial parent ID before sending', async () => {
      newMode();
      const { harness } = await mount(null);
      await fill(await harness.titleInput(), 'a'.repeat(201));
      await fill(await harness.parentInput(), 'a7130000');

      await clickSave(harness);

      const text = await (await harness.host()).text();
      expect(text).toContain(copy.errorTextLimit(200));
      expect(text).toContain(copy.errorId);
      expect(data.createRequirement).not.toHaveBeenCalled();
    });

    it('keeps a server parent cycle on the parent field until the parent changes', async () => {
      newMode();
      data.createRequirement.mockRejectedValue(refused('parent_requirement_id', 'cycle'));
      const { fixture, harness } = await mount(null);
      await fill(await harness.titleInput(), 'Login flow');

      await clickSave(harness);
      await fill(await harness.titleInput(), 'Login flows');

      const parent = await harness.parentInput();
      expect(await parent.getAttribute('aria-invalid')).toBe('true');
      expect(await (await harness.host()).text()).toContain(copy.errorCycle);
      expect((fixture.nativeElement as HTMLElement).textContent).not.toContain(copy.saveFailed);

      await fill(parent, '00000000-0000-4000-8000-000000000001');

      expect(await (await harness.host()).text()).not.toContain(copy.errorCycle);
      expect(await parent.getAttribute('aria-invalid')).toBeNull();
    });

    it('announces that there is nothing to save instead of staying silent', async () => {
      editMode();
      const { fixture, harness } = await mount('r1');
      const status = (fixture.nativeElement as HTMLElement).querySelector('[data-save-unchanged]')!;
      expect(status.getAttribute('role')).toBe('status');
      expect(status.textContent?.trim()).toBe('');

      await clickSave(harness);

      expect(status.textContent?.trim()).toBe(copy.noChanges);
      expect(data.updateRequirement).not.toHaveBeenCalled();

      await fill(await harness.titleInput(), 'Another title');
      expect(status.textContent?.trim()).toBe('');
    });

    it('announces the saved version once the requirement is created', async () => {
      newMode();
      const { harness } = await mount(null);
      await fill(await harness.titleInput(), 'Login flow');

      await clickSave(harness);

      expect(announcer.announce).toHaveBeenCalledExactlyOnceWith(copy.saved(1));
    });

    it('shows the server wait and holds Save until it passes', async () => {
      newMode();
      const { error } = failure('unavailable');
      data.createRequirement.mockRejectedValue(
        new ApiRequestError({ ...error, retryAfterSeconds: 30 }),
      );
      const { harness } = await mount(null);
      await fill(await harness.titleInput(), 'Login flow');

      await clickSave(harness);

      expect(await (await harness.host()).text()).toContain('Retry after: 30 s');
      expect(await (await harness.saveButton())!.getProperty<boolean>('disabled')).toBe(true);
    });

    it('offers known parents by kind, title and ID, and sends the one picked', async () => {
      newMode();
      const epic = '00000000-0000-4000-8000-000000123456';
      list.rows.set([listRow(epic, { title: 'Checkout', kind: 'epic' })]);
      const { fixture, harness } = await mount(null);
      await fill(await harness.titleInput(), 'Login flow');

      await (await harness.parentChoice()).click();
      const option = await vi.waitFor(() => {
        const found = [...document.querySelectorAll<HTMLElement>('[role="option"]')].find((item) =>
          item.textContent?.includes('Checkout'),
        );
        if (!found) throw new Error('the parent list is not open');
        return found;
      });
      expect(option.textContent?.trim()).toBe(
        `${REQUIREMENT_KIND_LABELS.epic} · Checkout · …123456`,
      );
      option.click();
      await fixture.whenStable();
      await clickSave(harness);

      const [, body] = firstCall(data.createRequirement);
      expect(body).toEqual(expect.objectContaining({ parent_requirement_id: epic }));
    });

    it('names the kind in words on the closed select', async () => {
      newMode();
      const { harness } = await mount(null);

      expect(await (await harness.kindTrigger()).text()).toContain(
        REQUIREMENT_KIND_LABELS.user_story,
      );
    });
  });

  describe('edit mode', () => {
    it('sends the loaded etag as If-Match with the edited title', async () => {
      editMode();
      const { harness } = await mount('r1');
      await fill(await harness.titleInput(), 'Changed title');

      await clickSave(harness);

      expect(data.updateRequirement).toHaveBeenCalledTimes(1);
      const [projectId, requirementId, body, etag] = firstCall(data.updateRequirement);
      expect(projectId).toBe('p1');
      expect(requirementId).toBe('r1');
      expect(body).toEqual(expect.objectContaining({ title: 'Changed title' }));
      expect(etag).toBe('"7"');
    });

    it('a 412 keeps the typed title and reason and opens the conflict dialog', async () => {
      editMode();
      data.updateRequirement.mockRejectedValue(
        new RequirementConflict(
          failure('precondition_failed').error,
          headOf({ title: 'Latest title' }, '"8"'),
        ),
      );
      const { fixture, harness } = await mount('r1');
      await fill(await harness.titleInput(), 'Changed title');
      await fill(await harness.reasonInput(), 'Fixing wording');

      await clickSave(harness);

      const dialog =
        await TestbedHarnessEnvironment.documentRootLoader(fixture).getHarness(ConflictHarness);
      expect(await dialog.text()).toContain(copy.conflictTitle);
      expect(await (await harness.titleInput()).getProperty<string>('value')).toBe('Changed title');
      expect(await (await harness.reasonInput()).getProperty<string>('value')).toBe(
        'Fixing wording',
      );
    });

    it('a save in flight disables Save and a second click sends no second write', async () => {
      editMode();
      data.updateRequirement.mockReturnValue(new Promise(() => undefined));
      const { harness } = await mount('r1');
      await fill(await harness.titleInput(), 'Changed title');

      await clickSave(harness);
      const button = await harness.saveButton();
      if (!button) throw new Error('Save is not rendered');
      expect(await button.getProperty<boolean>('disabled')).toBe(true);
      expect(await button.getAttribute('aria-busy')).toBe('true');

      await clickSave(harness);

      expect(data.updateRequirement).toHaveBeenCalledTimes(1);
    });

    it('keeps what is typed while a save is in flight and then saves it', async () => {
      editMode();
      let finish: (value: { version_no: number }) => void = () => undefined;
      data.updateRequirement.mockReturnValue(new Promise((resolve) => (finish = resolve)));
      const { fixture, harness } = await mount('r1');
      await fill(await harness.titleInput(), 'Changed title');
      await clickSave(harness);

      await fill(await harness.titleInput(), 'Changed title again');
      expect(TestBed.inject(RequirementEditorStore).draft()?.title).toBe('Changed title again');

      data.getRequirement.mockResolvedValue(headOf({ title: 'Changed title' }, '"8"'));
      finish({ version_no: 8 });
      await fixture.whenStable();

      expect(await (await harness.titleInput()).getProperty<string>('value')).toBe(
        'Changed title again',
      );
    });

    it('focuses the heading of the requirement it just created', async () => {
      newMode();
      data.createRequirement.mockResolvedValue({ requirement_id: 'r1', version_no: 1 });
      const created = await mount(null);
      await fill(await created.harness.titleInput(), 'Login flow');
      await clickSave(created.harness);
      created.fixture.destroy();

      editMode();
      await mount('r1');

      await vi.waitFor(() => expect(document.activeElement?.tagName).toBe('H2'));
    });

    it('returns focus to Save after a save that left it on the body', async () => {
      editMode();
      let finish: (value: { version_no: number }) => void = () => undefined;
      data.updateRequirement.mockReturnValue(new Promise((resolve) => (finish = resolve)));
      const { harness } = await mount('r1');
      await fill(await harness.titleInput(), 'Changed title');
      await clickSave(harness);
      (document.activeElement as HTMLElement | null)?.blur();

      finish({ version_no: 8 });

      await vi.waitFor(() => expect(document.activeElement?.getAttribute('type')).toBe('submit'));
    });

    it('keeps the conflict open on an outside click; Escape keeps the draft editable', async () => {
      editMode();
      data.updateRequirement.mockRejectedValue(
        new RequirementConflict(
          failure('precondition_failed').error,
          headOf({ title: 'Latest title' }, '"8"'),
        ),
      );
      const { fixture, harness } = await mount('r1');
      await fill(await harness.titleInput(), 'Changed title');
      await clickSave(harness);
      const loader = TestbedHarnessEnvironment.documentRootLoader(fixture);
      const dialog = await loader.getHarness(ConflictHarness);
      expect(await dialog.labelText()).toBe(copy.conflictTitle);

      document.body.click();
      await fixture.whenStable();
      expect(await loader.getAllHarnesses(ConflictHarness)).toHaveLength(1);

      document
        .querySelector('[role="alertdialog"]')!
        .dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', keyCode: 27, bubbles: true }));
      await vi.waitFor(async () => {
        expect(await loader.getAllHarnesses(ConflictHarness)).toHaveLength(0);
      });
      const title = await harness.titleInput();
      expect(await title.getProperty<boolean>('readOnly')).toBe(false);
      expect(await title.getProperty<string>('value')).toBe('Changed title');
      await vi.waitFor(() => expect(document.activeElement?.getAttribute('type')).toBe('submit'));
    });

    it('hides Save and shows the read-only note once the route cannot write', async () => {
      editMode();
      const { fixture, harness } = await mount('r1');
      expect(await harness.saveButton()).not.toBeNull();

      route.canWrite.set(false);
      fixture.detectChanges();
      await fixture.whenStable();

      expect(await harness.saveButton()).toBeNull();
      const note = await harness.readOnlyNote();
      expect(note).not.toBeNull();
      expect(await note?.text()).toContain(copy.readOnly);
    });

    it('keeps the leave prompt after the editor component is destroyed with its store alive', async () => {
      editMode();
      const { fixture, harness } = await mount('r1');
      await fill(await harness.titleInput(), 'Unsaved title');

      fixture.destroy();
      const event = new Event('beforeunload', { cancelable: true });
      window.dispatchEvent(event);

      expect(event.defaultPrevented).toBe(true);
    });
  });
});
