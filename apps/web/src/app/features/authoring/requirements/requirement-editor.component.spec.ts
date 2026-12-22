import { provideZonelessChangeDetection } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Router } from '@angular/router';
import { ComponentHarness, type TestElement } from '@angular/cdk/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow';
import { RequirementEditorComponent } from './requirement-editor.component';
import { RequirementEditorStore } from './requirement-editor.store';
import {
  RequirementConflict,
  RequirementsDataService,
} from '../../../core/data/requirements-data.service';
import { REQUIREMENTS_EDITOR_COPY as copy } from './requirements-editor.copy';
import { RequirementsRoute } from './requirements-route';
import { RequirementsStore } from './requirements.store';
import { NARROW_ALLOWED, failure, fakeRoute, headOf } from './requirements.testing';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';

provideLayoutTestStubs();

class EditorHarness extends ComponentHarness {
  static hostSelector = 'app-requirement-editor';
  readonly titleInput = this.locatorFor('[formControlName="title"]');
  readonly referenceInput = this.locatorFor('[formControlName="external_ref"]');
  readonly bodyInput = this.locatorFor('[formControlName="body"]');
  readonly reasonInput = this.locatorFor('[formControlName="reason"]');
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
  const list = { noteChanged: vi.fn() };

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
    data.getRequirement.mockResolvedValue(headOf());
    data.createRequirement.mockResolvedValue({ requirement_id: 'r9', version_no: 1 });
    data.updateRequirement.mockResolvedValue({ version_no: 8 });
    TestBed.configureTestingModule({
      providers: [
        provideZonelessChangeDetection(),
        { provide: RequirementsRoute, useValue: route },
        { provide: RequirementsDataService, useValue: data },
        { provide: RequirementsStore, useValue: list },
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
  });
});
