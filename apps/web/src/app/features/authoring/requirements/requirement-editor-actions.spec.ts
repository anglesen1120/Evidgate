import { LiveAnnouncer } from '@angular/cdk/a11y';
import { provideZonelessChangeDetection, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import type { RequirementListItemDto } from '@evidgate/sdk';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import { RequirementsDataService } from '../../../core/data/requirements-data.service';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow';
import { AuthoringDataService } from '../authoring-data.service';
import { RequirementEditorComponent } from './requirement-editor.component';
import { RequirementEditorStore } from './requirement-editor.store';
import { REQUIREMENTS_EDITOR_COPY as copy } from './requirements-editor.copy';
import { RequirementsRoute } from './requirements-route';
import { RequirementsStore } from './requirements.store';
import { NARROW_ALLOWED, fakeRoute, headOf } from './requirements.testing';

provideLayoutTestStubs();

describe('RequirementEditorComponent actions', () => {
  const route = fakeRoute();
  const data = {
    getRequirement: vi.fn(),
    createRequirement: vi.fn(),
    updateRequirement: vi.fn(),
    deleteRequirement: vi.fn(),
  };
  const list = { noteChanged: vi.fn(), rows: signal<RequirementListItemDto[]>([]) };
  const authoring = { listTree: vi.fn() };

  beforeEach(() => {
    vi.resetAllMocks();
    route.canWrite.set(true);
    route.mode.set('selected');
    route.requirementId.set('r1');
    data.getRequirement.mockResolvedValue(headOf({ title: 'Original title' }, '"7"'));
    data.updateRequirement.mockResolvedValue({ version_no: 8 });
    authoring.listTree.mockResolvedValue({ items: [], next_cursor: null });
    TestBed.configureTestingModule({
      providers: [
        provideZonelessChangeDetection(),
        { provide: RequirementsRoute, useValue: route },
        { provide: RequirementsDataService, useValue: data },
        { provide: RequirementsStore, useValue: list },
        { provide: AuthoringDataService, useValue: authoring },
        { provide: LiveAnnouncer, useValue: { announce: vi.fn() } },
        { provide: NarrowMutationPolicy, useValue: NARROW_ALLOWED },
        RequirementEditorStore,
      ],
    });
  });

  async function mount(): Promise<HTMLElement> {
    const fixture = TestBed.createComponent(RequirementEditorComponent);
    fixture.componentRef.setInput('requirementId', 'r1');
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
    return fixture.nativeElement as HTMLElement;
  }

  it('confirms a save beside Save and scrolls it into view', async () => {
    const host = await mount();
    const title = host.querySelector<HTMLInputElement>('#requirement-title')!;
    title.value = 'Changed title';
    title.dispatchEvent(new Event('input'));
    const scroll = vi.spyOn(Element.prototype, 'scrollIntoView');
    scroll.mockClear();

    host.querySelector('form')!.dispatchEvent(new Event('submit'));
    await vi.waitFor(() => expect(scroll).toHaveBeenCalled());

    const notice = host.querySelector('.requirement-editor__saved')!;
    expect(notice.textContent?.trim()).toBe(copy.saved(8));
    expect(notice.parentElement?.classList.contains('requirement-editor__actions')).toBe(true);
    expect(host.querySelectorAll('.requirement-editor__saved')).toHaveLength(1);
    expect(scroll.mock.contexts).toContain(notice);
  });

  it('offers neither Cancel nor Save to a reader', async () => {
    route.canWrite.set(false);
    const host = await mount();

    expect(host.querySelector('.requirement-editor__readonly')).not.toBeNull();
    expect(host.querySelectorAll('.requirement-editor__actions button')).toHaveLength(0);
  });

  it('offers a writer both Cancel and Save', async () => {
    const host = await mount();

    const buttons = host.querySelectorAll('.requirement-editor__actions button');
    expect([...buttons].map((button) => button.textContent?.trim())).toEqual([
      copy.cancel,
      copy.save,
    ]);
  });
});
