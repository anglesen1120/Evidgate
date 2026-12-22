import { provideZonelessChangeDetection } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { ApiRequestError } from '../../../core/http/api-error';
import { RequirementsDataService } from '../../../core/data/requirements-data.service';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { RequirementViewDialogComponent } from './requirement-view-dialog.component';
import { REQUIREMENT_VIEW_DIALOG_COPY } from './requirement-view-dialog.copy';
import { REQUIREMENTS_LIST_COPY } from './requirements-list.copy';
import { RequirementsRoute } from './requirements-route';
import { failure, fakeRoute, headOf } from './requirements.testing';

provideLayoutTestStubs();

const copy = REQUIREMENTS_LIST_COPY.dialog;

async function settle(fixture: ComponentFixture<RequirementViewDialogComponent>) {
  await fixture.whenStable();
  fixture.detectChanges();
  await fixture.whenStable();
  fixture.detectChanges();
}

const dialog = () => document.querySelector<HTMLElement>('[role="dialog"]');
const dialogText = () => dialog()?.textContent ?? '';
const retry = () =>
  [...(dialog()?.querySelectorAll<HTMLButtonElement>('button') ?? [])].find(
    (candidate) => candidate.textContent?.trim() === 'Retry',
  );

describe('RequirementViewDialogComponent', () => {
  const data = { getRequirement: vi.fn() };

  beforeEach(() => {
    data.getRequirement.mockReset().mockResolvedValue(headOf({ title: 'Login story' }));
    TestBed.configureTestingModule({
      imports: [RequirementViewDialogComponent],
      providers: [
        provideZonelessChangeDetection(),
        provideRouter([]),
        { provide: RequirementsRoute, useValue: fakeRoute() },
        { provide: RequirementsDataService, useValue: data },
      ],
    });
  });
  afterEach(() => TestBed.resetTestingModule());

  async function mount() {
    const fixture = TestBed.createComponent(RequirementViewDialogComponent);
    fixture.componentRef.setInput('requirementId', 'r1');
    const closed = vi.fn();
    fixture.componentInstance.closed.subscribe(closed);
    await settle(fixture);
    return { fixture, closed };
  }

  it('shows the requirement in a named dialog with a link to its workspace', async () => {
    await mount();
    const nameId = dialog()?.getAttribute('aria-labelledby') ?? '';
    expect(document.getElementById(nameId)?.textContent?.trim()).toBe(copy.title);
    expect(dialogText()).toContain('Login story');
    const link = dialog()?.querySelector('a[data-open-workspace]');
    expect(link?.textContent?.trim()).toBe(REQUIREMENT_VIEW_DIALOG_COPY.openWorkspace);
  });

  it('shows the failure with Retry and recovers', async () => {
    data.getRequirement.mockRejectedValueOnce(failure('unavailable'));
    const { fixture } = await mount();
    expect(dialogText()).not.toContain(copy.loading);
    expect(dialog()?.querySelector('a[data-open-workspace]')).toBeNull();
    retry()?.click();
    await settle(fixture);
    expect(dialogText()).toContain('Login story');
  });

  it.each([
    ['not_found', 'app-not-found-pattern'],
    ['forbidden', 'app-forbidden-pattern'],
  ])('shows the %s state instead of loading', async (kind, pattern) => {
    const base = failure('not_found').error;
    data.getRequirement.mockRejectedValueOnce(
      new ApiRequestError({ ...base, kind: kind as 'not_found' | 'forbidden' }),
    );
    await mount();
    expect(dialog()?.querySelector(pattern)).not.toBeNull();
    expect(dialogText()).not.toContain(copy.loading);
  });

  it.each(['escape', 'backdrop'])('reports a %s dismissal to its owner', async (how) => {
    const { fixture, closed } = await mount();
    if (how === 'escape') {
      document.body.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    } else {
      document.querySelector<HTMLElement>('.cdk-overlay-backdrop')?.click();
    }
    await settle(fixture);
    expect(closed).toHaveBeenCalledTimes(1);
  });
});
