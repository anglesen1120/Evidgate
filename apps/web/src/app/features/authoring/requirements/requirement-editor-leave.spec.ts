import { Component, inject, provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter, type Route, Router } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { RequirementsDataService } from '../../../core/data/requirements-data.service';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow';
import { RequirementLeaveState } from './requirement-editor-leave';
import { RequirementEditorStore } from './requirement-editor.store';
import { RequirementsRoute } from './requirements-route';
import { RequirementsStore } from './requirements.store';
import { requirementsRoutes } from './requirements.routes';
import { fakeRoute, NARROW_ALLOWED } from './requirements.testing';

@Component({ selector: 'app-test-store-host', template: '', providers: [RequirementEditorStore] })
class StoreHost {
  readonly store = inject(RequirementEditorStore);
}

@Component({ selector: 'app-test-screen', template: '' })
class Screen {}

async function setup(start = '/requirements/r1', blockElsewhere = false) {
  const editor = { dirty: vi.fn(() => true), conflict: vi.fn(() => null), discardDraft: vi.fn() };
  // The real route entry, with the page swapped out: guard wiring is what is under test.
  const entry: Route = { ...requirementsRoutes[0], component: Screen };
  delete entry.loadComponent;
  TestBed.configureTestingModule({
    providers: [
      provideZonelessChangeDetection(),
      provideRouter([
        entry,
        {
          path: 'elsewhere',
          component: Screen,
          ...(blockElsewhere ? { canActivate: [() => false] } : {}),
        },
      ]),
    ],
  });
  const harness = await RouterTestingHarness.create(start);
  const router = TestBed.inject(Router);
  const leave = TestBed.inject(RequirementLeaveState);
  leave.attach(editor);
  return { harness, router, leave, editor };
}

async function answer(choice: 'cancel' | 'discard'): Promise<void> {
  const button = await vi.waitFor(() => {
    const found = document.querySelector<HTMLButtonElement>(`[data-leave-${choice}]`);
    if (!found) throw new Error('the leave dialog is not open');
    return found;
  });
  button.click();
}

describe('requirementsUnsavedGuard', () => {
  afterEach(() => TestBed.resetTestingModule());

  it.each(['/requirements/r2', '/requirements', '/elsewhere'])(
    'asks before going to %s and stays when the author keeps editing',
    async (url) => {
      const { router, editor } = await setup();

      const navigation = router.navigateByUrl(url);
      await answer('cancel');

      expect(await navigation).toBe(false);
      expect(router.url).toBe('/requirements/r1');
      expect(editor.discardDraft).not.toHaveBeenCalled();
    },
  );

  it('leaves and drops the draft when the author says so', async () => {
    const { router, editor } = await setup();

    const navigation = router.navigateByUrl('/elsewhere');
    await answer('discard');

    expect(await navigation).toBe(true);
    expect(editor.discardDraft).toHaveBeenCalledOnce();
  });

  it('lets a panel of the same requirement open without asking', async () => {
    const { router, editor } = await setup();

    expect(await router.navigateByUrl('/requirements/r1?panel=history')).toBe(true);
    expect(editor.discardDraft).not.toHaveBeenCalled();
  });

  it('asks when a new requirement changes its preselected parent', async () => {
    const { router } = await setup('/requirements/new?parent=p1');

    const navigation = router.navigateByUrl('/requirements/new?parent=p2');
    await answer('cancel');

    expect(await navigation).toBe(false);
  });

  it('does not ask for the navigation the editor makes after creating', async () => {
    const { router, leave, editor } = await setup('/requirements/new');

    expect(await leave.release(() => router.navigateByUrl('/requirements/r9'))).toBe(true);
    expect(editor.discardDraft).not.toHaveBeenCalled();
  });

  it('asks again when a later guard refuses a navigation this guard allowed', async () => {
    const { router, editor } = await setup('/requirements/r1', true);

    const blocked = router.navigateByUrl('/elsewhere');
    await answer('discard');
    expect(await blocked).toBe(false);
    expect(router.url).toBe('/requirements/r1');

    const retried = router.navigateByUrl('/elsewhere');
    await answer('cancel');
    expect(await retried).toBe(false);
    expect(editor.discardDraft).toHaveBeenCalledOnce();
  });

  it('drops the leave prompt only when the editor store is destroyed', () => {
    const route = fakeRoute();
    route.mode.set('new');
    route.requirementId.set(null);
    TestBed.configureTestingModule({
      providers: [
        provideZonelessChangeDetection(),
        { provide: RequirementsRoute, useValue: route },
        { provide: RequirementsDataService, useValue: {} },
        { provide: RequirementsStore, useValue: { noteChanged: vi.fn() } },
        { provide: NarrowMutationPolicy, useValue: NARROW_ALLOWED },
      ],
    });
    const fixture = TestBed.createComponent(StoreHost);
    fixture.detectChanges();
    fixture.componentInstance.store.edit({ title: 'Unsaved' });
    const unload = () => {
      const event = new Event('beforeunload', { cancelable: true });
      window.dispatchEvent(event);
      return event.defaultPrevented;
    };

    expect(unload()).toBe(true);
    fixture.destroy();
    expect(unload()).toBe(false);
  });

  it('warns on closing the tab only while there is a draft to lose', async () => {
    const { editor } = await setup();
    const unload = () => {
      const event = new Event('beforeunload', { cancelable: true });
      window.dispatchEvent(event);
      return event.defaultPrevented;
    };

    expect(unload()).toBe(true);
    editor.dirty.mockReturnValue(false);
    expect(unload()).toBe(false);
  });
});
